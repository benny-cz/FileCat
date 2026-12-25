using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>eng/localization/ratchet.json</c> (<c>CONVERSION_RULES.md</c> §10): the files in which no text may come back, how much
/// each project has left, and how many strings it may declare technical.
/// </summary>
internal sealed class RatchetFile
{
    public const string Rule = "L10N-RATCHET";

    /// <summary>In the list of converted files: every file outside <c>src</c> that a scanner reads.</summary>
    public const string Scanned = "scanned";

    private const int Schema = 1;
    private const string Part = "part:";

    private IReadOnlyList<ConversionPart> _parts = [];
    private FileSet _globs = new([]);

    /// <summary>The converted files: parts of the conversion, globs, and <see cref="Scanned"/>.</summary>
    public IReadOnlyList<string> Converted { get; private init; } = [];

    public IReadOnlyDictionary<string, ProjectCount> Projects { get; private init; } = new Dictionary<string, ProjectCount>();

    /// <summary>A file with an error is read as far as it goes.</summary>
    public static RatchetFile Read(SourceText source, PartsFile parts, Findings findings)
    {
        if (JsonValue.Parse(source, findings) is not { } root) return new RatchetFile();
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("schema", Schema, Schema, required: true);
        var converted = fields.Texts("converted", required: true) ?? [];
        var projects = new Dictionary<string, ProjectCount>(StringComparer.Ordinal);
        foreach (var project in fields.Object("projects", required: true)?.Members ?? [])
            if (ProjectCount.Read(project.Value, $"the project {project.Name}", source, findings) is { } count) projects.Add(project.Name, count);
        fields.Done();

        var known = new List<ConversionPart>();
        foreach (var entry in converted.Where(c => c.Text.StartsWith(Part, StringComparison.Ordinal)))
            if (parts.Parts.FirstOrDefault(p => p.Id == entry.Text[Part.Length..]) is { } part) known.Add(part);
            else findings.Error(source, entry.Offset, Rule, $"there is no part {entry.Text[Part.Length..]}");
        return new RatchetFile { Converted = [.. converted.Select(c => c.Text)], Projects = projects }.With(known);
    }

    public bool IsConverted(string path, PartsFile parts) =>
        _globs.Contains(path) || _parts.Any(p => parts.IsIn(p, path)) || Converted.Contains(Scanned) && !path.StartsWith(ProductCode.Source, StringComparison.Ordinal);

    /// <summary>
    /// The record lowered to what was counted. No number goes up: what a project has left is a note for people, and to
    /// exempt more is a change that a person makes and gives the reasons for. A project without a record gets one.
    /// </summary>
    public RatchetFile Updated(CountsFile counts) => new RatchetFile
    {
        Converted = Converted,
        Projects = counts.Projects.ToDictionary(p => p.Key, p => Projects.TryGetValue(p.Key, out var old)
            ? new ProjectCount(Math.Min(old.Findings, p.Value.Findings), Math.Min(old.Exemptions, p.Value.Exemptions)) : p.Value),
    }.With(_parts);

    /// <summary>The file with the converted files of another branch added, as a merge of both has them.</summary>
    public RatchetFile MergedWith(RatchetFile other) =>
        new RatchetFile { Converted = [.. Converted.Union(other.Converted)], Projects = Projects }.With([.. _parts.Union(other._parts)]);

    /// <summary>One entry of a list on a line, so that branches that convert different files seldom meet.</summary>
    public override string ToString()
    {
        var converted = Converted.Distinct().Order(StringComparer.Ordinal).Select(c => "    " + JsonText.Quote(c));
        var projects = Projects.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"    {JsonText.Quote(p.Key)}: {JsonText.Value(p.Value.ToJson(), 2, 0)}");
        return $"{{\n  \"schema\": {Schema},\n  \"converted\": {Lines(converted, '[', ']')},\n  \"projects\": {Lines(projects, '{', '}')}\n}}\n";
    }

    private static string Lines(IEnumerable<string> lines, char start, char end) =>
        lines.Any() ? $"{start}\n{string.Join(",\n", lines)}\n  {end}" : $"{start}{end}";

    private RatchetFile With(IReadOnlyList<ConversionPart> parts)
    {
        _parts = parts;
        _globs = new FileSet(Converted.Where(c => c != Scanned && !c.StartsWith(Part, StringComparison.Ordinal)));
        return this;
    }
}
