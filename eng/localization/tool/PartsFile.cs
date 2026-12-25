using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>A component that is no product component: a program of the repository's own with a source catalog.</summary>
/// <param name="Messages">The folder of its source catalogs.</param>
internal sealed record ExtraComponent(string Component, string Messages);

/// <summary>Which area the texts of some files belong to, and what every message of the row gets.</summary>
/// <param name="Member">The row is for this member alone, by its name: for what is handed to it and, without <paramref name="Parameter"/>, for what stands in it.</param>
/// <param name="Context">A member of <c>CommandContext</c>, <c>command</c> for the command's own, or <c>none</c>.</param>
/// <param name="Where">The words of a first note that say where the text is shown.</param>
/// <param name="Split">The most texts of one area. More are divided by files, which <c>inventory --areas</c> writes.</param>
internal sealed record AreaRow(FileSet Files, string? Member, string? Parameter, string Component, string Area, string Context, string Where,
    int? Max, int? Cells, int? Split)
{
    /// <summary>The row decides for a text that is handed to one member and stands in another.</summary>
    public bool Fits(string? sink, string? parameter, string? container) =>
        Member is null || IsNamed(sink) && (Parameter is null || Parameter == parameter) || Parameter is null && IsNamed(container);

    private bool IsNamed(string? member) => member is not null && (member == Member || member.EndsWith("." + Member, StringComparison.Ordinal));
}

/// <summary>What one commit of the conversion covers: some files, and the files of some areas of a component.</summary>
internal sealed record ConversionPart(string Id, FileSet Files, string? Component, IReadOnlyList<string> Areas);

/// <summary><c>eng/localization/parts.json</c> (<c>CONVERSION_RULES.md</c> §8.4 and §8.6).</summary>
internal sealed class PartsFile
{
    public const int Version = 1;

    private readonly ConcurrentDictionary<string, AreaRow?> _areaOf = new(StringComparer.Ordinal);

    public IReadOnlyList<ExtraComponent> ExtraComponents { get; private init; } = [];

    /// <summary>The components whose every assembly holds the English catalog alone.</summary>
    public IReadOnlyList<string> EnglishOnlyComponents { get; private init; } = [];

    /// <summary>The assemblies that hold the English catalog alone.</summary>
    public IReadOnlyList<string> EnglishOnlyAssemblies { get; private init; } = [];

    /// <summary>The rows in the file's order: the first that fits a text decides.</summary>
    public IReadOnlyList<AreaRow> Areas { get; private init; } = [];

    public IReadOnlyList<ConversionPart> Parts { get; private init; } = [];

    /// <summary>The row for the texts of a file that no row for a member fits.</summary>
    public AreaRow? AreaOf(string file) => _areaOf.GetOrAdd(file, f => Areas.FirstOrDefault(a => a.Member is null && a.Files.Contains(f)));

    /// <summary>The row for a text.</summary>
    /// <param name="sink">The full name of the member that takes the text.</param>
    /// <param name="container">The full name of the member that the text stands in.</param>
    public AreaRow? AreaOf(string file, string? sink, string? parameter, string? container) =>
        Areas.FirstOrDefault(a => a.Member is not null && a.Fits(sink, parameter, container) && a.Files.Contains(file)) ?? AreaOf(file);

    public bool IsIn(ConversionPart part, string file) => !part.Files.Excludes(file)
        && (part.Files.Contains(file) || AreaOf(file) is { } area && part.Component == area.Component && part.Areas.Contains(area.Area));

    /// <summary>The parts that a file belongs to; a sound table gives one for every file of the product.</summary>
    public IEnumerable<ConversionPart> PartsOf(string file) => Parts.Where(p => IsIn(p, file));

    /// <exception cref="UsageException">There is no such part.</exception>
    public ConversionPart Part(string id) => Parts.FirstOrDefault(p => p.Id == id) ?? throw new UsageException($"there is no part {id}");

    /// <summary>A file with an error is read as far as it goes.</summary>
    public static PartsFile Read(Repository repository, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.Parts, findings);
        if (source is null || root is null) return new PartsFile();
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("version", Version, Version, required: true);
        var parts = new PartsFile
        {
            ExtraComponents = Rows("extraComponents", v => Extra(v, source, findings)),
            EnglishOnlyComponents = Names(fields, "englishOnlyComponents"),
            EnglishOnlyAssemblies = Names(fields, "englishOnlyAssemblies"),
            Areas = Rows("areas", v => Area(v, source, findings)),
            Parts = Rows("parts", v => Part(v, source, findings)),
        };
        fields.Done();
        return parts;

        IReadOnlyList<T> Rows<T>(string name, Func<JsonValue, T?> read) where T : class =>
            [.. (fields.List(name, required: true)?.Items ?? []).Select(read).OfType<T>()];
    }

    /// <summary>The same file with other rows for the areas, and with other parts when they are given.</summary>
    public PartsFile With(IReadOnlyList<AreaRow> areas, IReadOnlyList<ConversionPart>? parts = null) => new()
    {
        ExtraComponents = ExtraComponents, EnglishOnlyComponents = EnglishOnlyComponents, EnglishOnlyAssemblies = EnglishOnlyAssemblies, Areas = areas, Parts = parts ?? Parts,
    };

    public JsonObject ToJson() => new()
    {
        ["version"] = Version,
        ["extraComponents"] = new JsonArray([.. ExtraComponents.Select(e => new JsonObject { ["component"] = e.Component, ["messages"] = e.Messages })]),
        ["englishOnlyComponents"] = List(EnglishOnlyComponents),
        ["englishOnlyAssemblies"] = List(EnglishOnlyAssemblies),
        ["areas"] = new JsonArray([.. Areas.Select(ToJson)]),
        ["parts"] = new JsonArray([.. Parts.Select(ToJson)]),
    };

    private static JsonObject ToJson(AreaRow row)
    {
        var area = new JsonObject();
        AddFiles(area, row.Files);
        if (row.Member is not null) area["member"] = row.Member;
        if (row.Parameter is not null) area["parameter"] = row.Parameter;
        area["component"] = row.Component;
        area["area"] = row.Area;
        area["context"] = row.Context;
        if (row.Max is not null) area["max"] = row.Max;
        if (row.Cells is not null) area["cells"] = row.Cells;
        if (row.Split is not null) area["split"] = row.Split;
        area["where"] = row.Where;
        return area;
    }

    private static JsonObject ToJson(ConversionPart row)
    {
        var part = new JsonObject { ["id"] = row.Id };
        AddFiles(part, row.Files);
        if (row.Component is not null) part["component"] = row.Component;
        if (row.Areas.Count > 0) part["areas"] = List(row.Areas);
        return part;
    }

    private static void AddFiles(JsonObject row, FileSet files)
    {
        if (files.Files.Any()) row["files"] = List(files.Files);
        if (files.Exclude.Any()) row["exclude"] = List(files.Exclude);
    }

    private static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);

    private static IReadOnlyList<string> Names(Fields fields, string name) => [.. (fields.Texts(name, required: true) ?? []).Select(n => n.Text)];

    private static ExtraComponent? Extra(JsonValue value, SourceText source, Findings findings)
    {
        var fields = new Fields(value, "an extra component", source, findings);
        string? component = fields.Text("component", required: true), messages = fields.Text("messages", required: true);
        fields.Done();
        return component is null || messages is null ? null : new ExtraComponent(component, messages);
    }

    private static AreaRow? Area(JsonValue value, SourceText source, Findings findings)
    {
        var fields = new Fields(value, "an area", source, findings);
        var files = Files(fields, required: true);
        string? member = fields.Text("member"), parameter = fields.Text("parameter");
        string? component = fields.Choice("component", [.. Repository.Components.Keys], required: true), area = fields.Text("area", required: true);
        string? context = fields.Text("context", required: true), where = fields.Text("where", required: true);
        int? max = fields.Integer("max", 1, 10_000), cells = fields.Integer("cells", 1, 1_000), split = fields.Integer("split", 1, 100_000);
        fields.Done();
        return component is null || area is null || context is null || where is null ? null
            : new AreaRow(files, member, parameter, component, area, context, where, max, cells, split);
    }

    private static ConversionPart? Part(JsonValue value, SourceText source, Findings findings)
    {
        var fields = new Fields(value, "a part", source, findings);
        string? id = fields.Text("id", required: true), component = fields.Text("component");
        var areas = fields.Texts("areas");
        var files = Files(fields, required: false);
        if (fields.IsObject && (areas is null) != (component is null)) findings.Error(source, value.Offset, "V-02", "a part has a component and areas, or neither");
        else if (fields.IsObject && areas is null && !files.Files.Any()) findings.Error(source, value.Offset, "V-02", "a part has files, or a component and its areas");
        fields.Done();
        return id is null ? null : new ConversionPart(id, files, component, [.. (areas ?? []).Select(a => a.Text)]);
    }

    private static FileSet Files(Fields fields, bool required) =>
        new((fields.Texts("files", required) ?? []).Select(f => f.Text), (fields.Texts("exclude") ?? []).Select(f => f.Text));
}
