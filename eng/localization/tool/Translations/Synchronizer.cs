using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>Brings the translation files of one language in line with the English texts (<c>CATALOG_FORMAT.md</c> §6.2 and §6.5).</summary>
internal sealed class Synchronizer(Repository repository, SourceSet set, Language language)
{
    private readonly EntryNotes _notes = new(set, language);
    private readonly IReadOnlyList<bool> _hasOneNumber = CldrPlurals.HaveOneNumber(set.Plurals, language);

    /// <summary>
    /// The files that are not as they have to be, each with its right text; null for one that has no entry left. A file that
    /// cannot be read is a finding.
    /// </summary>
    public IReadOnlyList<(string Path, string? Text)> Outdated(bool dropsObsolete, Findings findings)
    {
        var areas = set.Translated.Where(c => c.Messages.Any(m => !m.English)).ToDictionary(c => (c.Component, c.Area));
        var files = repository.FoldersIn($"lang/{language.Id}").Where(Repository.Components.ContainsKey)
            .SelectMany(c => repository.FilesIn($"lang/{language.Id}/{c}").Where(p => p.EndsWith(PoFile.Ending, StringComparison.Ordinal))
                .Select(p => (Component: c, Area: p[(p.LastIndexOf('/') + 1)..^PoFile.Ending.Length])));
        var outdated = new List<(string, string?)>();
        foreach (var (component, area) in areas.Keys.Union(files).OrderBy(a => a.Component, StringComparer.Ordinal).ThenBy(a => a.Area, StringComparer.Ordinal))
        {
            string path = TranslationFile.PathOf(language.Id, component, area);
            byte[]? bytes = repository.Has(path) ? File.ReadAllBytes(repository.Full(path)) : null;
            var old = bytes is null ? null : Read(path, bytes, findings);
            if (bytes is not null && old is null) continue;
            var file = Updated(component, area, areas.GetValueOrDefault((component, area))?.Messages.SelectMany(set.EntriesOf) ?? [], old, dropsObsolete);
            string? text = file is null ? null : PoWriter.Write(file);
            if (text is null ? bytes is not null : bytes is null || !bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text))) outdated.Add((path, text));
        }
        return outdated;
    }

    /// <summary>The file with an entry for each English text; null when it has none, and no obsolete one either.</summary>
    public PoFile? Updated(string component, string area, IEnumerable<SourceEntry> sources, PoFile? old, bool dropsObsolete)
    {
        var known = old?.Entries ?? [];
        var kept = new HashSet<PoEntry>(ReferenceEqualityComparer.Instance);
        var entries = new List<PoEntry>();
        var current = known.Where(e => !e.IsObsolete).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var obsolete = known.Where(e => e.IsObsolete).ToLookup(e => e.Id, StringComparer.Ordinal);
        foreach (var source in sources.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            // A message that comes back as it was finds its translation, with the state that it had.
            var entry = current.GetValueOrDefault(source.Id) ?? obsolete[source.Id].LastOrDefault(e => e.English.SequenceEqual(source.English));
            if (entry is not null) kept.Add(entry);
            entries.Add(Updated(source, entry));
        }
        if (!dropsObsolete) entries.AddRange(known.Where(e => !kept.Contains(e)).Select(Retired));
        return entries.Count == 0 ? null : new PoFile { Header = PoWriter.HeaderOf(language, component, area, old?.Header), Entries = entries };
    }

    /// <summary>
    /// The present text of a file as the rules want its bytes: without a byte-order mark, with LF, in NFC. An editor may
    /// have written it otherwise.
    /// </summary>
    private static PoFile? Read(string path, byte[] bytes, Findings findings)
    {
        if (SourceText.Of(path, bytes, new Findings()) is { } read) bytes = Encoding.UTF8.GetBytes(read.Text.Replace("\r\n", "\n").Normalize(NormalizationForm.FormC));
        return SourceText.Of(path, bytes, findings) is { } source ? PoReader.Read(source, findings) : null;
    }

    private PoEntry Updated(SourceEntry source, PoEntry? old)
    {
        var texts = old is { HasText: true } ? InForms(old.Texts, source) : [];
        var (isFuzzy, previous) = (old?.IsFuzzy == true, old?.Previous);
        bool hasNewEnglish = old is not null && !old.English.SequenceEqual(source.English);
        if (old is not null && (hasNewEnglish || EntryNotes.ContractCommentOf(old) != EntryNotes.ContractComment(source)))
        {
            // The translation was right for something else, so a person looks at it again. One that shows other values than the
            // English text cannot stay.
            (isFuzzy, previous) = (true, hasNewEnglish ? old.English : previous ?? old.English);
            if (texts.Index().Any(t => PlaceholderCheck.Problem(source, MessageText.Parse(t.Item), source.IsPlural && _hasOneNumber[t.Index]) is not null)) texts = [];
        }
        bool hasText = texts.Count > 0;
        return new PoEntry
        {
            Id = source.Id,
            English = source.English,
            Texts = hasText ? texts : [.. Enumerable.Repeat("", source.FormsIn(language))],
            Comments = old?.Comments ?? [],
            Extracted = _notes.Comments(source),
            Flags = EntryNotes.Flags(source, isFuzzy && hasText),
            Previous = hasText ? previous : null,
        };
    }

    /// <summary>A translation in as many texts as the entry has now. Each new plural form begins with the text for most numbers.</summary>
    private IReadOnlyList<string> InForms(IReadOnlyList<string> texts, SourceEntry source) =>
        source.IsPlural ? [.. Enumerable.Range(0, language.Plural.Count).Select(i => texts[Math.Min(i, texts.Count - 1)])] : [texts[^1]];

    private static PoEntry Retired(PoEntry entry) => entry with
    {
        IsObsolete = true,
        Extracted = EntryNotes.ContractCommentOf(entry) is { } contract ? [contract] : [],
        Flags = entry.IsFuzzy ? [PoEntry.Fuzzy] : [],
    };
}
