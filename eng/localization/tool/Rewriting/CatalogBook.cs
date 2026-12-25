using System.Text;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// The source catalogs while the rewriter adds messages to them. It names a message, or finds the one that says the same
/// already (<c>CONVERSION_RULES.md</c> §2.2). Entries that are there stay byte for byte as they are.
/// </summary>
internal sealed class CatalogBook
{
    // The areas that hold messages of the plan's own; the rewriter neither adds to them nor takes from them.
    private static readonly string[] s_closed = ["FileCat.Core/Units", "FileCat.Core/Lists"];

    private const string Schema = "../../../eng/localization/messages.schema.json";
    private const string End = "\n  }\n}\n";

    // The end of a catalog whose area has no message yet.
    private const string EmptyEnd = "}\n}\n";

    private readonly Repository _repository;
    private readonly SourceSet _sources;
    private readonly Dictionary<string, Area> _areas = new(StringComparer.Ordinal);
    private readonly Measure _measure;

    private CatalogBook(Repository repository, SourceSet sources) => (_repository, _sources, _measure) = (repository, sources, new Measure(sources, sources.English));

    /// <summary>An area with what the rewriter adds to it.</summary>
    private sealed class Area(string component, string name, string path, string? text)
    {
        public string Component { get; } = component;
        public string Name { get; } = name;
        public string Path { get; } = path;

        /// <summary>The file; null for one that the rewriter begins.</summary>
        public string? Text { get; set; } = text;

        /// <summary>The messages of the file.</summary>
        public HashSet<string> Names { get; init; } = new(StringComparer.Ordinal);

        /// <summary>The names that a new message cannot have.</summary>
        public HashSet<string> Taken { get; init; } = [];

        /// <summary>The names by the entries in their canonical form.</summary>
        public Dictionary<string, string> ByEntry { get; init; } = new(StringComparer.Ordinal);

        public List<(string Name, JsonObject Entry)> Added { get; init; } = [];

        public void Add(string name, JsonObject entry, string canonical)
        {
            Taken.UnionWith(AccessorNames.TakenBy([name]));
            ByEntry.TryAdd(canonical, name);
            Added.Add((name, entry));
        }

        public Area Copy() => new(Component, Name, Path, Text) { Names = [.. Names], Taken = [.. Taken], ByEntry = new Dictionary<string, string>(ByEntry, StringComparer.Ordinal), Added = [.. Added] };
    }

    public static CatalogBook Read(Repository repository, SourceSet sources) => new(repository, sources);

    /// <summary>The same book, for messages that may be taken back.</summary>
    public CatalogBook Copy()
    {
        var copy = new CatalogBook(_repository, _sources);
        foreach (var (key, area) in _areas) copy._areas[key] = area.Copy();
        return copy;
    }

    /// <summary>The message's name: a new one, or that of a message which agrees with it in everything.</summary>
    public string NameOf(MessageDraft draft)
    {
        var area = AreaOf(draft.Area.Component, draft.Area.Area);
        if (draft.Role == "hint") draft.Cells ??= Math.Max(Measure.NarrowestRow, WidthOf(draft, area) ?? 0);
        var entry = draft.ToJson();
        string canonical = Canonical(entry);
        if (area.ByEntry.TryGetValue(canonical, out string? known)) return known;
        string name = draft.MemberName is { } member ? MessageNames.Free(MessageNames.OfMember(member), n => AccessorNames.Collides(n, area.Taken))
            : MessageNames.Of(draft.MainText, n => AccessorNames.Collides(n, area.Taken));
        area.Add(name, entry, canonical);
        return name;
    }

    /// <summary>Adds a message under its name. False when another one has the name.</summary>
    public bool Add(MessageId id, JsonObject entry)
    {
        var area = AreaOf(id.Component, id.Area);
        string canonical = Canonical(entry);
        if (area.ByEntry.TryGetValue(canonical, out string? known) && known == id.Name) return true;
        if (AccessorNames.Collides(id.Name, area.Taken)) return false;
        area.Add(id.Name, entry.DeepClone().AsObject(), canonical);
        return true;
    }

    /// <summary>There is a message with this ID: <c>Core.Jobs.Paused</c>.</summary>
    public bool Has(string id) => MessageId.Parse(id) is { } known && AreaOf(known.Component, known.Area) is var area && (area.Names.Contains(known.Name) || area.Added.Any(a => a.Name == known.Name));

    /// <summary>How wide the narrowest form of a row of keys is.</summary>
    private int? WidthOf(MessageDraft row, Area area)
    {
        var findings = new Findings();
        string text = TextOf(new Area(area.Component, area.Name, area.Path, text: null) { Added = [("Row", row.ToJson())] }, out _);
        var catalog = SourceCatalogReader.Read(SourceText.Of(area.Path, Encoding.UTF8.GetBytes(text), findings)!, new CatalogFile(area.Path, area.Component, area.Name), Repository.Components[area.Component], findings);
        return findings.Errors == 0 && catalog is { Messages: [var message] } ? _measure.NarrowestWidth(message) : null;
    }

    /// <summary>An area that the plan writes by hand.</summary>
    public static bool IsClosed(string component, string area) => s_closed.Contains($"{component}/{area}");

    /// <summary>The catalogs with new messages, and their accessor files. A finding stands at the message that it is about.</summary>
    public IReadOnlyList<(string Path, string Text)> Files(Action<string, string, Finding> report)
    {
        var files = new List<(string, string)>();
        foreach (var area in _areas.Values.Where(a => a.Added.Count > 0).OrderBy(a => a.Path, StringComparer.Ordinal))
        {
            string text = TextOf(area, out var lines);
            var findings = new Findings();
            var file = new CatalogFile(area.Path, area.Component, area.Name);
            var source = SourceText.Of(area.Path, Encoding.UTF8.GetBytes(text), findings);
            var catalog = source is null ? null : SourceCatalogReader.Read(source, file, Repository.Components[area.Component], findings);
            if (catalog is not null) _sources.Rules(findings).Check(catalog);
            foreach (var finding in findings.All)
                if (lines.LastOrDefault(l => l.Line <= finding.Line) is { Name: { } name }) report($"{area.Component}/{area.Name}", name, finding);
            files.Add((area.Path, text));
            if (catalog is not null && findings.Errors == 0) files.Add((area.Path[..^Repository.CatalogEnding.Length] + Generated.AccessorEnding, AccessorWriter.Write(catalog)));
        }
        return files;
    }

    /// <summary>The new messages of an area count as those of its file from now on.</summary>
    public void Close()
    {
        foreach (var area in _areas.Values)
        {
            area.Text = area.Added.Count > 0 ? TextOf(area, out _) : area.Text;
            area.Added.Clear();
        }
    }

    private Area AreaOf(string component, string name)
    {
        string key = $"{component}/{name}";
        if (_areas.TryGetValue(key, out var area)) return area;
        string path = $"{_sources.MessagesFolder(component) ?? $"{Repository.OtherCatalogs}/{component}"}/{name}{Repository.CatalogEnding}";
        string? text = _repository.Has(path) ? File.ReadAllText(_repository.Full(path)).ReplaceLineEndings("\n") : null;
        if (text?.EndsWith("{" + EmptyEnd, StringComparison.Ordinal) == true) text = text[..^EmptyEnd.Length] + End;
        if (text?.EndsWith(End, StringComparison.Ordinal) == false) throw new ToolFailure($"{path}: the file does not end as the tool writes it, with the messages last; the rewriter cannot add to it");
        area = new Area(component, name, path, text);
        if (text is not null)
            foreach (var (message, entry) in JsonNode.Parse(text)!["messages"]!.AsObject())
            {
                area.Names.Add(message);
                area.Taken.UnionWith(AccessorNames.TakenBy([message]));
                area.ByEntry.TryAdd(Canonical(entry!), message);
            }
        return _areas[key] = area;
    }

    private static string TextOf(Area area, out IReadOnlyList<(int Line, string Name)> lines)
    {
        var text = new StringBuilder(area.Text?[..^End.Length] ?? $"{{\n  \"$schema\": {JsonText.Quote(Schema)},\n  \"component\": {JsonText.Quote(area.Component)},\n  \"area\": {JsonText.Quote(area.Name)},\n  \"messages\": {{");
        bool isFirst = text[^1] == '{';
        var starts = new List<(int, string)>();
        int line = 1 + text.ToString().Count(c => c == '\n');
        foreach (var (name, entry) in area.Added)
        {
            string written = $"{(isFirst ? "" : ",")}\n    {JsonText.Quote(name)}: {{\n      {string.Join(",\n      ", entry.Select(f => $"{JsonText.Quote(f.Key)}: {JsonText.Value(f.Value, level: 3, lead: 9 + f.Key.Length)}"))}\n    }}";
            text.Append(written);
            starts.Add((line + 1, name));
            line += written.Count(c => c == '\n');
            isFirst = false;
        }
        lines = starts;
        return text.Append(End).ToString();
    }

    /// <summary>
    /// The entry with its keys in ordinal order and its texts in Normalization Form C. The placeholders keep their order, which
    /// is that of the accessor's parameters.
    /// </summary>
    private static string Canonical(JsonNode? value, bool isOrdered = false) => value switch
    {
        JsonObject o => "{" + string.Join(",", (isOrdered ? o.AsEnumerable() : o.OrderBy(m => m.Key, StringComparer.Ordinal)).Select(m => $"{JsonText.Quote(m.Key)}:{Canonical(m.Value, m.Key == "args")}")) + "}",
        JsonArray list => "[" + string.Join(",", list.Select(i => Canonical(i))) + "]",
        System.Text.Json.Nodes.JsonValue text when text.TryGetValue(out string? words) => JsonText.Quote(words.Normalize(NormalizationForm.FormC)),
        null => "null",
        _ => value.ToJsonString(),
    };
}
