using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>A message, or a whole area, with its old name and its new one. The component stays.</summary>
/// <param name="Message">Null when the area is renamed.</param>
internal sealed partial record Renaming(string Component, string Area, string? Message, string NewArea, string? NewMessage)
{
    private const string Accessors = "Msg", Deferred = "Text";

    private bool IsOtherArea => Area != NewArea;
    private string ShortName => SourceCatalog.ShortNameOf(Component);

    /// <exception cref="UsageException">The two are no IDs of the same kind and component.</exception>
    public static Renaming Of(string from, string to)
    {
        if (MessageId.Parse(from) is { } message)
            return MessageId.Parse(to) is { } other && other.Component == message.Component && other != message ? new Renaming(message.Component, message.Area, message.Name, other.Area, other.Name)
                : throw new UsageException($"{to} is no other ID of a message of {SourceCatalog.ShortNameOf(message.Component)}");
        string? component = Repository.Components.Keys.FirstOrDefault(c => AreaIn(c, from) is not null) ?? throw new UsageException($"{from} is neither the ID of a message nor an area");
        return AreaIn(component, to) is { } area && from != to ? new Renaming(component, AreaIn(component, from)!, null, area, null)
            : throw new UsageException($"{to} is no other area of {SourceCatalog.ShortNameOf(component)}");
    }

    private static string? AreaIn(string component, string id) =>
        id.StartsWith(SourceCatalog.ShortNameOf(component) + ".", StringComparison.Ordinal) && id[(SourceCatalog.ShortNameOf(component).Length + 1)..] is var area && CatalogSchema.IsPascalName(area, CatalogSchema.LongestAreaName) ? area : null;

    /// <summary>The source catalogs that change, with their new texts; a null text is a file that goes.</summary>
    public IReadOnlyDictionary<string, string?> Catalogs(SourceSet sources, CatalogBook book, Findings findings)
    {
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (sources.CatalogsOf(Component).FirstOrDefault(c => c.Area == Area) is not { } catalog) throw new UsageException($"there is no area {ShortName}.{Area}");
        string folder = catalog.Source.Path[..catalog.Source.Path.LastIndexOf('/')], text = catalog.Source.Text;
        if (Message is null)
        {
            if (sources.CatalogsOf(Component).Any(c => c.Area == NewArea)) throw new UsageException($"there is an area {ShortName}.{NewArea} already");
            files[catalog.Source.Path] = null;
            files[$"{folder}/{NewArea}{Repository.CatalogEnding}"] = AreaField().Replace(text, m => m.Groups[1].Value + JsonText.Quote(NewArea), 1);
        }
        else
        {
            var message = catalog.Messages.FirstOrDefault(m => m.Name == Message) ?? throw new UsageException($"there is no message {ShortName}.{Area}.{Message}");
            var others = sources.CatalogsOf(Component).Where(c => c.Area == NewArea).SelectMany(c => c.Messages).Where(m => m != message);
            if (AccessorNames.Collides(NewMessage!, AccessorNames.TakenBy(others.Select(m => m.Name)))) throw new UsageException($"{ShortName}.{NewArea} has a message already whose accessor {NewMessage} would hide");
            var (name, entry, whole) = PlaceOf(catalog.Source, message.Offset);
            if (IsOtherArea)
            {
                files[catalog.Source.Path] = catalog.Messages.Count > 1 ? text.Remove(whole.Start, whole.Length) : null;
                book.Add(new MessageId(Component, NewArea, NewMessage!), JsonNode.Parse(text.Substring(entry.Start, entry.Length))!.AsObject());
                foreach (var (path, added) in book.Files((_, _, finding) => findings.Add(finding)))
                    if (path.EndsWith(Repository.CatalogEnding, StringComparison.Ordinal)) files[path] = added;
            }
            else files[catalog.Source.Path] = text.Remove(name.Start, name.Length).Insert(name.Start, JsonText.Quote(NewMessage!));
        }

        // Other messages quote this one, and notes name it.
        foreach (var other in sources.Catalogs)
            if (files.GetValueOrDefault(other.Source.Path, other.Source.Text) is { } now && InText(now) is var changed && changed != other.Source.Text) files[other.Source.Path] = changed;
        foreach (string path in files.Keys.Where(p => files[p] is not null).ToArray()) files[path] = InText(files[path]!);
        return files;
    }

    /// <summary>Puts the new ID in the place of the old one, wherever it stands as a whole.</summary>
    public string InText(string text) => Regex.Replace(text, Message is null ? $@"(?<![\w.]){Regex.Escape($"{ShortName}.{Area}")}(?=\.[A-Z]\w*)" : $@"(?<![\w.]){Regex.Escape($"{ShortName}.{Area}.{Message}")}(?!\w)",
        Message is null ? $"{ShortName}.{NewArea}" : $"{ShortName}.{NewArea}.{NewMessage}", RegexOptions.CultureInvariant);

    /// <summary>Renames the accessor in code that is no C# of the product, where only its name can be looked for.</summary>
    public string InCode(string text) => Message is null ? Regex.Replace(text, $@"\b{Area}{Accessors}\b", NewArea + Accessors, RegexOptions.CultureInvariant)
        : Regex.Replace(text, $@"\b{Area}{Accessors}(\s*\.\s*){Message}({Deferred})?\b", $"{NewArea}{Accessors}$1{NewMessage}$2", RegexOptions.CultureInvariant);

    /// <summary>The changes of a file of the product. The compiler says what each name stands for.</summary>
    public IReadOnlyList<CodeEdit> Edits(ProductFile file)
    {
        if (!file.Tree.GetText().ToString().Contains(Area + Accessors, StringComparison.Ordinal)) return [];
        var model = file.Compilation.GetSemanticModel(file.Tree);
        var edits = new List<CodeEdit>();
        foreach (var name in file.Tree.GetRoot().DescendantNodes(descendIntoTrivia: true).OfType<SimpleNameSyntax>())
        {
            string written = name.Identifier.ValueText;
            if (Message is null)
            {
                if (written == Area + Accessors && SymbolOf(name) is INamedTypeSymbol type && IsAccessor(type)) edits.Add(new CodeEdit(name.Identifier.Span, NewArea + Accessors));
                continue;
            }
            if (written != Message && written != Message + Deferred || SymbolOf(name) is not { ContainingType: { } owner } symbol || !IsAccessor(owner)
                || AccessorMessages.IdOf(symbol) != $"{ShortName}.{Area}.{Message}") continue;
            string renamed = written == Message ? NewMessage! : NewMessage + Deferred;
            edits.Add(new CodeEdit(name.Identifier.Span, renamed));
            if (!IsOtherArea) continue;
            var qualifier = name.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Name == name => access.Expression.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Last(),
                QualifiedCrefSyntax { Container: var container } => container.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Last(),
                _ => null,
            };
            edits.Add(qualifier is null ? new CodeEdit(new Microsoft.CodeAnalysis.Text.TextSpan(name.SpanStart, 0), $"{NewArea}{Accessors}.") : new CodeEdit(qualifier.Identifier.Span, NewArea + Accessors));
        }
        return edits;

        ISymbol? SymbolOf(SimpleNameSyntax name) => model.GetSymbolInfo(name) is var found && found.Symbol is { } one ? one : found.CandidateSymbols.FirstOrDefault();
    }

    private bool IsAccessor(INamedTypeSymbol type) => type.Name == Area + Accessors && SymbolNames.Full(type) == $"{Component}.Messages.{Area}{Accessors}";

    /// <summary>The area's rows and those of the parts that name it.</summary>
    public PartsFile In(PartsFile parts) => parts.With(
        [.. parts.Areas.Select(a => a.Component == Component && a.Area == Area ? a with { Area = NewArea } : a)],
        [.. parts.Parts.Select(p => p.Component == Component ? p with { Areas = [.. p.Areas.Select(a => a == Area ? NewArea : a)] } : p)]);

    public AcceptedConversion In(AcceptedConversion conversion) => conversion with
    {
        Messages = [.. conversion.Messages.Select(InText)],
        Replacement = ProductCode.ProjectOf(conversion.File) == Component ? InCode(conversion.Replacement) : conversion.Replacement,
    };

    /// <summary>The place of a message's name and entry, and of the two with the comma that goes with them.</summary>
    private static ((int Start, int Length) Name, (int Start, int Length) Entry, (int Start, int Length) Whole) PlaceOf(SourceText source, int offset)
    {
        var reader = new Utf8JsonReader(source.Bytes);
        while (reader.Read() && (reader.TokenType != JsonTokenType.PropertyName || reader.TokenStartIndex != offset)) { }
        int name = At(source, offset), nameEnd = At(source, (int)reader.BytesConsumed);
        nameEnd = source.Text.LastIndexOf('"', nameEnd - 1) + 1;
        reader.Read();
        int entry = At(source, (int)reader.TokenStartIndex);
        reader.Skip();
        int end = At(source, (int)reader.BytesConsumed);
        // The entry goes with the comma after it, or as the last one with the comma before it.
        int start = source.Text.LastIndexOf('\n', name) + 1;
        bool isLast = source.Text[end] != ',';
        var whole = isLast ? (source.Text.LastIndexOf(',', start) is > 0 and var comma ? comma : start, end) : (start, source.Text.IndexOf('\n', end) + 1);
        return ((name, nameEnd - name), (entry, end - entry), (whole.Item1, whole.Item2 - whole.Item1));

        static int At(SourceText source, int offset) => Encoding.UTF8.GetCharCount(source.Bytes[..offset]);
    }

    /// <summary>The first "area" of a catalog, which stands before its messages.</summary>
    [GeneratedRegex(@"(""area""\s*:\s*)""[^""]*""", RegexOptions.CultureInvariant)]
    private static partial Regex AreaField();
}
