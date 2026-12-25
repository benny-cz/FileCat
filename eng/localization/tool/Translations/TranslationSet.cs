namespace FileCat.Localization.Tool;

/// <summary>How far a translation has come (<c>CATALOG_FORMAT.md</c> §6.3), from the least. A message is as far as the last of its entries.</summary>
internal enum EntryState
{
    /// <summary>There is no text; FileCat shows the English one.</summary>
    Missing,

    /// <summary>The English text or its contract has changed since the translation was made.</summary>
    NeedsReview,

    /// <summary>No reviewer has approved the text.</summary>
    Draft,

    /// <summary>A reviewer has approved exactly this text for exactly this English.</summary>
    Reviewed,
}

/// <summary>One translation file with its place.</summary>
internal sealed record TranslationFile(string Component, string Area, SourceText Source, PoFile Po)
{
    public static string PathOf(string language, string component, string area) => $"lang/{language}/{component}/{area}{PoFile.Ending}";
}

/// <summary>An entry of a translation file with the English text that it translates.</summary>
internal sealed class TranslatedEntry(SourceEntry source, PoEntry entry, TranslationFile file, EntryState state, bool lacksReview)
{
    private MessageText[]? _texts;

    public SourceEntry Source { get; } = source;
    public PoEntry Entry { get; } = entry;
    public TranslationFile File { get; } = file;
    public EntryState State { get; } = state;

    /// <summary>The entry has no flag, but the ledger has no line for it as it stands (rule V-13). It counts as a draft.</summary>
    public bool LacksReview { get; } = lacksReview;

    public string Id => Entry.Id;

    /// <summary>The entry has the present English text and names its present contract, as <c>sync</c> leaves it.</summary>
    public bool IsInStep => Entry.English.SequenceEqual(Source.English) && EntryNotes.ContractOf(Entry) == Source.Contract;

    /// <summary>The text, or one for each plural category of the language. An entry in the state Missing has empty ones.</summary>
    public IReadOnlyList<MessageText> Texts => _texts ??= [.. Entry.Texts.Select(MessageText.Parse)];
}

/// <summary>The translations of one language, as far as they have been read.</summary>
internal sealed class TranslationSet
{
    private readonly Dictionary<string, TranslatedEntry> _entries = new(StringComparer.Ordinal);
    private readonly List<TranslationFile> _files = [];

    private TranslationSet(Language language, ReviewLedger ledger) => (Language, Ledger) = (language, ledger);

    public Language Language { get; }
    public ReviewLedger Ledger { get; }

    /// <summary>In the order of the components and their areas.</summary>
    public IReadOnlyList<TranslationFile> Files => _files;

    /// <summary>The entries whose IDs are those of English texts, in the order of the files.</summary>
    public IEnumerable<TranslatedEntry> Entries => _files.SelectMany(f => f.Po.Entries).Where(e => !e.IsObsolete).Select(e => Find(e.Id)).OfType<TranslatedEntry>();

    public TranslatedEntry? Find(string id) => _entries.GetValueOrDefault(id);

    /// <summary>The state of an English text's translation.</summary>
    public EntryState StateOf(SourceEntry source) => Find(source.Id)?.State ?? EntryState.Missing;

    /// <summary>The state of a message: that of its entry that has come the least far.</summary>
    public EntryState StateOf(SourceSet set, SourceMessage message) => set.EntriesOf(message).Select(StateOf).DefaultIfEmpty(EntryState.Reviewed).Min();

    /// <summary>The languages that have translation files: all but the source and those whose texts the tool makes.</summary>
    public static IEnumerable<Language> Translated(LanguageList? languages) => (languages?.Languages ?? []).Where(l => l.State != LanguageState.Source && l.Pseudo is null);

    /// <exception cref="UsageException">There is no such language, or it has no translation files.</exception>
    public static Language Named(LanguageList? languages, string id) => Translated(languages).FirstOrDefault(l => l.Id == id) ?? throw new UsageException($"there is no language {id} with translation files");

    /// <summary>Reads a language's files and its ledger.</summary>
    /// <param name="selected">The components whose files are read. A few texts of <c>FileCat.Core</c> that values are made of are always read.</param>
    public static TranslationSet Read(Repository repository, SourceSet set, Language language, Func<string, bool> selected, Findings findings)
    {
        var translations = new TranslationSet(language, ReviewLedger.Read(repository, language.Id, findings));
        foreach (string component in repository.FoldersIn($"lang/{language.Id}").Where(Repository.Components.ContainsKey))
            foreach (string path in repository.FilesIn($"lang/{language.Id}/{component}").Where(p => p.EndsWith(PoFile.Ending, StringComparison.Ordinal)))
            {
                string area = path[(path.LastIndexOf('/') + 1)..^PoFile.Ending.Length];
                bool isValue = component == ComponentCompiler.RegistryComponent && area is "Units" or "Lists";
                if (selected(component) || isValue) translations.Read(repository, set, path, component, area, selected(component) ? findings : new Findings());
            }
        return translations;
    }

    /// <summary>The same files with other entries in the place of those that have their IDs, and with other reviews.</summary>
    public TranslationSet With(SourceSet set, IEnumerable<PoEntry> entries, ReviewLedger ledger)
    {
        var changed = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var translations = new TranslationSet(Language, ledger);
        foreach (var file in _files)
            translations.Add(set, changed.Count == 0 ? file : file with { Po = file.Po with { Entries = [.. file.Po.Entries.Select(e => e.IsObsolete ? e : changed.GetValueOrDefault(e.Id, e))] } });
        return translations;
    }

    private void Read(Repository repository, SourceSet set, string path, string component, string area, Findings findings)
    {
        if (SourceText.Read(repository, path, findings) is { } source && PoReader.Read(source, findings) is { } po) Add(set, new TranslationFile(component, area, source, po));
    }

    private void Add(SourceSet set, TranslationFile file)
    {
        _files.Add(file);
        foreach (var entry in file.Po.Entries.Where(e => !e.IsObsolete))
            if (set.FindEntry(entry.Id) is { } english && english.Message.Catalog.Component == file.Component && english.Message.Catalog.Area == file.Area)
            {
                bool lacksReview = entry.HasText && !entry.IsFuzzy && Ledger.Find(entry.Id)?.Fits(english, entry) != true;
                var state = !entry.HasText ? EntryState.Missing
                    : entry.IsFuzzy ? entry.Previous is null ? EntryState.Draft : EntryState.NeedsReview
                    : lacksReview ? EntryState.Draft : EntryState.Reviewed;
                _entries.TryAdd(entry.Id, new TranslatedEntry(english, entry, file, state, lacksReview));
            }
    }

    /// <summary>The language's texts for the compiler. A text whose braces or placeholders are wrong is a finding elsewhere and none here.</summary>
    public (MessageText Text, SlotState State)? Text(SourceMessage message, string? member, string? category, int? step)
    {
        if (Find(message.Id + SourceEntry.KeyOf(member, step)) is not { State: not EntryState.Missing } entry) return null;
        int form = category is null ? 0 : Language.Plural.Index().Where(c => c.Item == category).Select(c => c.Index).FirstOrDefault(-1);
        if (form < 0 || form >= entry.Texts.Count || entry.Texts[form] is not { Problem: null, Raw.Length: > 0 } text || text.Placeholders.Any(p => message.Arg(p) is null)) return null;
        return (text, entry.State switch { EntryState.Reviewed => SlotState.Reviewed, EntryState.NeedsReview => SlotState.NeedsReview, _ => SlotState.Draft });
    }
}
