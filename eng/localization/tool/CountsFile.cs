using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>How much of one project is left to convert, and how much of it is declared technical by hand.</summary>
/// <param name="Findings">What the analyzer reports in the project.</param>
/// <param name="Exemptions">The markers, and the uses of the attributes that declare a string technical.</param>
internal sealed record ProjectCount(int Findings, int Exemptions)
{
    public JsonObject ToJson() => new() { ["findings"] = Findings, ["exemptions"] = Exemptions };

    public static ProjectCount? Read(JsonValue value, string what, SourceText source, Findings findings)
    {
        var fields = new Fields(value, what, source, findings);
        int? found = fields.Integer("findings", 0, int.MaxValue, required: true), exempted = fields.Integer("exemptions", 0, int.MaxValue, required: true);
        fields.Done();
        return found is null || exempted is null ? null : new ProjectCount(found.Value, exempted.Value);
    }
}

/// <summary>
/// <c>artifacts/l10n/counts.json</c>: what <c>check --counts</c> has counted (<c>CONVERSION_RULES.md</c> §8.6). The verb
/// <c>ratchet</c> reads it, and two machines have counted alike when their files are equal.
/// </summary>
internal sealed class CountsFile
{
    public const string DefaultPath = "artifacts/l10n/counts.json";

    private const int Version = 1;
    private const string What = "the file";

    /// <summary>Every project and every component without a project, also one with nothing left.</summary>
    public IReadOnlyDictionary<string, ProjectCount> Projects { get; private init; } = new Dictionary<string, ProjectCount>();

    /// <summary>The findings of each file that has any, by rule.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Files { get; private init; } = new Dictionary<string, IReadOnlyDictionary<string, int>>();

    public static IReadOnlyDictionary<string, ProjectCount> Count(IEnumerable<FileReport> files) =>
        files.GroupBy(f => f.Project).OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(p => p.Key, p => new ProjectCount(p.Sum(f => f.Findings.All.Count(IsCounted)), p.Sum(f => f.Exemptions)));

    /// <summary>A finding of a rule of the conversion. A marker that cannot be read is no such finding: it is an error anywhere.</summary>
    public static bool IsCounted(Finding finding) => finding.Rule.StartsWith("A-", StringComparison.Ordinal);

    public static string Write(IReadOnlyList<FileReport> files)
    {
        var projects = new JsonObject(Count(files).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value.ToJson())));
        var byFile = new JsonObject();
        var markers = new JsonArray();
        foreach (var file in files)
        {
            var rules = file.Findings.All.Where(IsCounted).GroupBy(f => f.Rule).OrderBy(r => r.Key, StringComparer.Ordinal);
            if (rules.Any()) byFile[file.Path] = new JsonObject(rules.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)r.Count())));
            foreach (var marker in file.Markers)
                markers.Add((JsonNode)new JsonObject { ["file"] = file.Path, ["line"] = marker.Line, ["kind"] = marker.Kind, ["reason"] = marker.Reason });
        }
        return JsonText.File(new JsonObject
        {
            ["version"] = Version, ["configuration"] = ProductCode.Configuration, ["projects"] = projects, ["files"] = byFile, ["markers"] = markers,
        });
    }

    /// <summary>A file with an error is read as far as it goes.</summary>
    public static CountsFile Read(SourceText source, Findings findings)
    {
        if (JsonValue.Parse(source, findings) is not { } root) return new CountsFile();
        var fields = new Fields(root, What, source, findings);
        fields.Integer("version", Version, Version, required: true);
        fields.Choice("configuration", [ProductCode.Configuration], required: true);
        var projects = new Dictionary<string, ProjectCount>(StringComparer.Ordinal);
        foreach (var project in fields.Object("projects", required: true)?.Members ?? [])
            if (ProjectCount.Read(project.Value, $"the project {project.Name}", source, findings) is { } count) projects.Add(project.Name, count);
        var files = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var file in fields.Object("files", required: true)?.Members ?? [])
        {
            var rules = new Fields(file.Value, $"the file {file.Name}", source, findings);
            files.Add(file.Name, file.Value.Members.Select(r => (r.Name, Count: rules.Integer(r.Name, 1, int.MaxValue) ?? 0)).ToDictionary(r => r.Name, r => r.Count));
        }
        fields.List("markers", required: true);
        fields.Done();
        return new CountsFile { Projects = projects, Files = files };
    }
}
