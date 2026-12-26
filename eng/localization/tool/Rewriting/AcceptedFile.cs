using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>A conversion that a person accepted or wrote.</summary>
/// <param name="Messages">The IDs of the messages that the new code uses.</param>
/// <param name="Replacement">
/// The code that stands in the statement's place, nothing where the statement is gone. Its lines after the first are indented
/// as if the statement began at the start of a line. For a statement with others inside it, it is the head, with
/// <see cref="SiteKey.Inner"/> for each list of them.
/// </param>
/// <param name="Group">Conversions of a file with one name belong together: each of them is made, or none.</param>
internal sealed partial record AcceptedConversion(string File, SiteKey Key, IReadOnlyList<string> Messages, string Replacement, string? Group = null)
{
    /// <summary>The replacement that code gives which was written already.</summary>
    /// <param name="code">Beside one another.</param>
    public static string ReplacementOf(IReadOnlyList<SyntaxNode> code)
    {
        if (code.Count == 0) return "";
        var text = code[0].SyntaxTree.GetText();
        var spans = code.Count == 1 ? HeadOf(code[0]) : [TextSpan.FromBounds(code[0].SpanStart, code[^1].Span.End)];
        string replacement = string.Join(SiteKey.Inner, spans.Select(text.ToString)).ReplaceLineEndings("\n");
        return IndentOf(code[0]) is { Length: > 0 } indent ? replacement.Replace("\n" + indent, "\n", StringComparison.Ordinal) : replacement;
    }

    /// <summary>The change of a statement; null when it has not the lists of statements inside it that the replacement has.</summary>
    public IReadOnlyList<CodeEdit>? EditsAt(SyntaxNode site)
    {
        var text = site.SyntaxTree.GetText();
        if (Replacement.Length == 0)
        {
            // The line goes with what stood on it alone.
            var (first, last) = (text.Lines.GetLineFromPosition(site.SpanStart), text.Lines.GetLineFromPosition(site.Span.End));
            bool isAlone = string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(first.Start, site.SpanStart))) && string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(site.Span.End, last.End)));
            return [new CodeEdit(isAlone ? TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak) : site.Span, "")];
        }
        string[] pieces = LineStart().Replace(Replacement, IndentOf(site)).Split(SiteKey.Inner);
        var spans = HeadOf(site);
        return pieces.Length == spans.Count ? [.. spans.Zip(pieces, (s, p) => new CodeEdit(s, p))] : null;
    }

    /// <summary>What is around the lists of statements inside a node; the whole node when it has none.</summary>
    private static IReadOnlyList<TextSpan> HeadOf(SyntaxNode node)
    {
        var head = new List<TextSpan>();
        int at = node.SpanStart;
        foreach (var (span, _) in SiteKey.ListsIn(node))
        {
            head.Add(TextSpan.FromBounds(at, span.Start));
            at = span.End;
        }
        return [.. head, TextSpan.FromBounds(at, node.Span.End)];
    }

    private static string IndentOf(SyntaxNode site)
    {
        string line = site.SyntaxTree.GetText().Lines.GetLineFromPosition(site.SpanStart).ToString();
        return line[..^line.TrimStart().Length];
    }

    /// <summary>The start of a line after the first that is not empty.</summary>
    [GeneratedRegex(@"(?<=\n)(?=[^\n])")]
    private static partial Regex LineStart();
}

/// <summary>
/// <c>eng/localization/accepted/&lt;part&gt;.json</c> (<c>CONVERSION_RULES.md</c> §8.6): what the rules do not decide, so that a
/// file which a merge replaces is converted again as it was.
/// </summary>
internal static class AcceptedFile
{
    private const int Version = 1;
    private const string Folder = "eng/localization/accepted", Ending = ".json";

    public static string PathOf(string part) => $"{Folder}/{part}{Ending}";

    /// <summary>The accepted conversions of every part.</summary>
    public static IReadOnlyList<AcceptedConversion> ReadAll(Repository repository, Findings findings) =>
        [.. repository.FilesIn(Folder).Where(f => f.EndsWith(Ending, StringComparison.Ordinal)).Order(StringComparer.Ordinal).SelectMany(f => Read(repository, f, findings))];

    /// <summary>Writes the conversions of some files of a part, in the place of all that was known about these files.</summary>
    public static void Replace(Repository repository, string part, IReadOnlySet<string> files, IReadOnlyList<AcceptedConversion> conversions, TextWriter output)
    {
        var findings = new Findings();
        string path = PathOf(part);
        var known = repository.Has(path) ? Read(repository, path, findings) : [];
        if (findings.Errors > 0) throw new ToolFailure($"{path}: the file has an error");
        if (known.Count == 0 && conversions.Count == 0) return;
        repository.Write(path, TextOf(part, known.Where(c => !files.Contains(c.File)).Concat(conversions)), output);
    }

    /// <summary>The files in which a change of the conversions leaves another text.</summary>
    public static IReadOnlyList<(string Path, string Text)> Changed(Repository repository, Func<AcceptedConversion, AcceptedConversion> change, Findings findings)
    {
        var files = new List<(string, string)>();
        foreach (string path in repository.FilesIn(Folder).Where(f => f.EndsWith(Ending, StringComparison.Ordinal)))
        {
            string part = path[(Folder.Length + 1)..^Ending.Length];
            var known = Read(repository, path, findings);
            if (TextOf(part, known.Select(change)) is var text && text != TextOf(part, known)) files.Add((path, text));
        }
        return files;
    }

    private static string TextOf(string part, IEnumerable<AcceptedConversion> conversions)
    {
        var all = conversions.OrderBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.Key.Declaration, StringComparer.Ordinal).ThenBy(c => c.Group, StringComparer.Ordinal)
            .ThenBy(c => c.Replacement.Length == 0).ThenBy(c => c.Key.Statement, StringComparer.Ordinal).ThenBy(c => c.Key.Context, StringComparer.Ordinal);
        return JsonText.File(new JsonObject { ["version"] = Version, ["part"] = part, ["conversions"] = new JsonArray([.. all.Select(ToJson)]) });
    }

    private static JsonObject ToJson(AcceptedConversion conversion)
    {
        var entry = new JsonObject
        {
            ["file"] = conversion.File, ["declaration"] = conversion.Key.Declaration, ["statement"] = conversion.Key.Statement, ["context"] = conversion.Key.Context,
            ["messages"] = new JsonArray([.. conversion.Messages.Select(m => (JsonNode)m)]), ["replacement"] = conversion.Replacement,
        };
        if (conversion.Group is not null) entry["group"] = conversion.Group;
        return entry;
    }

    private static IReadOnlyList<AcceptedConversion> Read(Repository repository, string path, Findings findings)
    {
        var (source, root) = repository.ReadJson(path, findings);
        if (source is null || root is null) return [];
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("version", Version, Version, required: true);
        fields.Text("part", required: true);
        var conversions = new List<AcceptedConversion>();
        foreach (var item in fields.List("conversions", required: true)?.Items ?? [])
        {
            var entry = new Fields(item, "the conversion", source, findings);
            string? file = entry.Text("file", required: true), declaration = entry.Text("declaration", required: true), statement = entry.Text("statement", required: true),
                context = entry.Text("context", required: true), replacement = entry.Text("replacement", required: true), group = entry.Text("group");
            var messages = entry.Texts("messages", required: true) ?? [];
            entry.Done();
            if (file is not null && declaration is not null && statement is not null && context is not null && replacement is not null)
                conversions.Add(new AcceptedConversion(file, new SiteKey(declaration, statement, context), [.. messages.Select(m => m.Text)], replacement, group));
        }
        fields.Done();
        return conversions;
    }
}
