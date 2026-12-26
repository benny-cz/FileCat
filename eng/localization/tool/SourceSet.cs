using System.Collections.Concurrent;

namespace FileCat.Localization.Tool;

/// <summary>Everything the English side of the repository's texts consists of, read once for a run.</summary>
internal sealed class SourceSet
{
    private readonly Dictionary<string, SourceMessage> _messages = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<SourceMessage, IReadOnlyList<SourceEntry>> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly Lazy<Dictionary<string, SourceEntry>> _entriesById;
    private readonly Lazy<KeyNamesInText> _englishKeys;

    private SourceSet()
    {
        _entriesById = new(() => Translated.SelectMany(c => c.Messages).SelectMany(EntriesOf).DistinctBy(e => e.Id).ToDictionary(e => e.Id, StringComparer.Ordinal));
        _englishKeys = new(() => new KeyNamesInText(KeyNames, English, English));
    }

    public required PartsFile Parts { get; init; }
    public required Glossary Glossary { get; init; }
    public required CldrPlurals? Plurals { get; init; }
    public required KeyNameTables? KeyNames { get; init; }

    /// <summary>Null when the registration list cannot be read.</summary>
    public required LanguageList? Languages { get; init; }

    public IReadOnlyList<SourceCatalog> Catalogs { get; private init; } = [];

    public SourceMessage? Find(string id) => _messages.GetValueOrDefault(id);

    /// <summary>The catalogs whose texts are translated: not those of a component that is in English in every build, nor the extra ones.</summary>
    public IEnumerable<SourceCatalog> Translated => Catalogs.Where(c => Repository.Components.ContainsKey(c.Component) && !Parts.EnglishOnlyComponents.Contains(c.Component));

    /// <summary>The entries that a message has in every language's file.</summary>
    public IReadOnlyList<SourceEntry> EntriesOf(SourceMessage message) => _entries.GetOrAdd(message, SourceEntry.Of);

    /// <summary>The English text of an entry; null for an ID that no translated catalog has.</summary>
    public SourceEntry? FindEntry(string id) => _entriesById.Value.GetValueOrDefault(id);

    /// <summary>A component's areas in the order of their file names.</summary>
    public IEnumerable<SourceCatalog> CatalogsOf(string component) => Catalogs.Where(c => c.Component == component);

    /// <summary>The components that call their messages from C# code. Those have accessors, an index and compiled catalogs.</summary>
    public IEnumerable<string> ComponentsWithCode =>
        Repository.Components.Where(c => c.Value == ComponentKind.Managed).Select(c => c.Key).Concat(Parts.ExtraComponents.Select(e => e.Component));

    /// <summary>The folder of a component's source catalogs, which need not exist; null for a component without C# code.</summary>
    public string? MessagesFolder(string component) =>
        Parts.ExtraComponents.FirstOrDefault(e => e.Component == component)?.Messages
        ?? (ComponentsWithCode.Contains(component) ? $"src/{component}/Messages" : null);

    /// <summary>The language of the source catalogs, also when the registration list cannot be read.</summary>
    public Language English => Languages?.Source ?? new Language { Id = RegistryFormat.SourceLanguage };

    /// <summary>The rules for English texts.</summary>
    public SourceRules Rules(Findings findings) => new(findings, English, Glossary, _englishKeys.Value, new Measure(this, English), Find);

    /// <summary>Reads the shared files and every source catalog.</summary>
    /// <param name="selected">The components whose catalogs report their findings; the others are read for what refers to them.</param>
    public static SourceSet Read(Repository repository, Func<string, bool> selected, Findings findings)
    {
        var parts = PartsFile.Read(repository, findings);
        // Only who asks for it: a product component is also built from sources that come without the tests.
        foreach (var extra in parts.ExtraComponents.Where(e => selected(e.Component)))
            if (!Directory.Exists(repository.Full(extra.Messages)))
                findings.Error(Repository.Parts, "V-02", $"the folder {extra.Messages} of the extra component {extra.Component} is missing");
        var plurals = CldrPlurals.Read(repository, findings);
        var keyNames = KeyNameTables.Read(repository, findings);
        var catalogs = new List<SourceCatalog>();
        foreach (var file in repository.Catalogs(parts.ExtraComponents))
        {
            var own = selected(file.Component) ? findings : new Findings();
            if (Repository.KindOf(file, parts.ExtraComponents) is not { } kind)
                own.Error(file.Path, "V-02", $"no component {file.Component} has its source catalogs in this folder");
            else if (SourceText.Read(repository, file.Path, own) is { } source && SourceCatalogReader.Read(source, file, kind, own) is { } catalog)
                catalogs.Add(catalog);
        }

        var languages = LanguageList.Read(repository, plurals, keyNames, findings);
        var set = new SourceSet
        {
            Parts = parts,
            Glossary = Glossary.Read(repository, languages, findings),
            Plurals = plurals,
            KeyNames = keyNames,
            Languages = languages,
            Catalogs = catalogs,
        };
        foreach (var message in catalogs.SelectMany(c => c.Messages)) set._messages.TryAdd(message.Id, message);
        return set;
    }
}
