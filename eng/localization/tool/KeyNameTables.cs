using FileCat.Core.Commands;

namespace FileCat.Localization.Tool;

/// <summary>
/// Reads <c>lang/keynames.json</c>, the names of the keys in each language (<c>FORMATTING.md</c> §11.5), and applies its rules,
/// which are a part of V-02.
/// </summary>
internal sealed class KeyNameTables
{
    private const string Rule = "V-02";
    private const int Version = 1;
    private const int LongestName = 24;

    public static IReadOnlyList<string> Modifiers { get; } = ["Ctrl", "Alt", "Shift", "Meta"];

    private readonly Dictionary<string, IReadOnlyList<KeyNameEntry>> _tables = new(StringComparer.Ordinal);
    private readonly SourceText _source;
    private readonly Findings _findings;

    private KeyNameTables(SourceText source, Findings findings) => (_source, _findings) = (source, findings);

    /// <summary>A table's modifiers, then its keys in the file's order.</summary>
    public IReadOnlyList<KeyNameEntry>? Find(string table) => _tables.GetValueOrDefault(table);

    /// <summary>A table's entries by key; none when there is no such table.</summary>
    public static IReadOnlyDictionary<string, KeyNameEntry> ByKey(KeyNameTables? tables, string? table) =>
        (tables?.Find(table ?? "") ?? []).DistinctBy(e => e.Key).ToDictionary(e => e.Key, StringComparer.Ordinal);

    /// <summary>Null, with a finding, when the file cannot be read.</summary>
    public static KeyNameTables? Read(Repository repository, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.KeyNames, findings);
        if (source is null || root is null) return null;
        var tables = new KeyNameTables(source, findings);
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("version", Version, Version, required: true);
        foreach (var table in fields.Object("tables", required: true)?.Members ?? []) tables._tables[table.Name] = tables.Table(table);
        fields.Done();
        return tables;
    }

    private IReadOnlyList<KeyNameEntry> Table(JsonMember table)
    {
        var entries = new List<KeyNameEntry>();
        var fields = new Fields(table.Value, $"the table {table.Name}", _source, _findings);
        if (fields.Object("modifiers", required: true) is { } modifiers)
        {
            var names = new Fields(modifiers, $"“modifiers” of {table.Name}", _source, _findings);
            foreach (string modifier in Modifiers)
                if (names.Object(modifier, required: true) is { } entry) Add(modifier, entry);
            names.Done();
        }
        foreach (var key in fields.Object("keys", required: true)?.Members ?? [])
        {
            if (!KeyChord.TryParse(key.Name, out var chord) || chord != new KeyChord(key.Name, KeyMods.None) || Modifiers.Contains(key.Name))
                _findings.Error(_source, key.Offset, Rule, $"{Findings.Quote(key.Name)} is not the name that KeyChord has for a key");
            Add(key.Name, key.Value);
        }
        fields.Done();
        return entries;

        void Add(string key, JsonValue value)
        {
            var names = new Fields(value, $"{key} of {table.Name}", _source, _findings);
            entries.Add(new KeyNameEntry(key, Name("name", required: true) ?? "")
            {
                Windows = Name("windows"),
                Linux = Name("linux"),
                MacOS = Name("macos"),
                Terminal = Name("terminal"),
                Spoken = Name("spoken"),
                SpokenMacOS = Name("spokenMacos"),
            });
            names.Done();

            string? Name(string field, bool required = false)
            {
                string? name = names.Text(field, required);
                if (name is not null && !IsName(name))
                    _findings.Error(_source, value[field]!.Offset, Rule,
                        $"{Findings.Quote(name)} is no key name: 1 to {LongestName} characters, none of them a control character, and “+” only as the last one");
                return name;
            }
        }
    }

    // A "+" joins the names of a chord, so only a name that ends in it ("Num+") can hold one.
    private static bool IsName(string name) =>
        name.Length is > 0 and <= LongestName && !name.Any(char.IsControl) && !name.AsSpan(0, name.Length - 1).Contains('+');
}
