namespace FileCat.Localization.Tool;

/// <summary>
/// The translations of a message or an area that gets another name, with the approvals and second passes that they have. A new
/// name changes nothing that a person has read, so every approval stays.
/// </summary>
internal sealed class RenamedTranslations
{
    private const int LedgerColumns = 7;

    private readonly Repository _repository;
    private readonly Renaming _renaming;
    private readonly SourceSet _before;
    private readonly List<(TranslationSet Translations, IReadOnlyList<(string Path, IReadOnlyList<TsvRow> Rows)> Ledgers)> _languages = [];

    /// <summary>Reads the files of every language, before any of them changes. One that cannot be read is a finding.</summary>
    public RenamedTranslations(Repository repository, SourceSet before, Renaming renaming, Findings findings)
    {
        (_repository, _before, _renaming) = (repository, before, renaming);
        foreach (var language in TranslationSet.Translated(before.Languages))
            _languages.Add((TranslationSet.Read(repository, before, language, _ => true, findings),
                [.. new[] { ReviewLedger.PathOf(language.Id), SecondPassLedger.PathOf(language.Id) }.Where(repository.Has).Select(p => (p, Rows(p)))]));

        IReadOnlyList<TsvRow> Rows(string path) => SourceText.Read(repository, path, findings) is { } source ? [.. TsvFile.Rows(source, LedgerColumns, findings)] : [];
    }

    /// <summary>The files that change, with their new texts; a null text is a file that goes.</summary>
    /// <param name="after">The English texts with the new name.</param>
    /// <param name="findings">Takes a warning for each record of a review that keeps the old name.</param>
    public IReadOnlyDictionary<string, string?> Changed(SourceSet after, Findings findings)
    {
        // An entry's contract has the IDs of the messages that it quotes and those that its note names, so it can change too.
        var contracts = _before.Translated.SelectMany(c => c.Messages).SelectMany(_before.EntriesOf)
            .Select(e => (e.Id, Old: e.Contract, New: after.FindEntry(_renaming.InText(e.Id))?.Contract ?? e.Contract)).Where(e => e.New != e.Old)
            .ToDictionary(e => e.Id, e => (e.Old, e.New), StringComparer.Ordinal);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (translations, ledgers) in _languages)
        {
            foreach (var (path, text) in Files(translations, after, contracts)) files[path] = text;
            foreach (var (path, rows) in ledgers)
                if (rows.Select(r => Renamed(r.Cells, contracts)).ToList() is var renamed && !renamed.SelectMany(r => r).SequenceEqual(rows.SelectMany(r => r.Cells)))
                    // A message of an earlier time can have had the new name, and its line goes.
                    files[path] = TsvFile.Text(renamed.Zip(rows).OrderBy(r => r.First[0] == r.Second[0]).Select(r => r.First).DistinctBy(r => r[0]).OrderBy(r => r[0], StringComparer.Ordinal));
            foreach (var tier in new[] { Tier.B, Tier.C })
                foreach (var row in Population.Read(_repository, translations.Language.Id, tier, new Findings())?.Rows ?? [])
                    if (_renaming.InText(row.Id) is var id && id != row.Id)
                        findings.Warning(Population.PathOf(translations.Language.Id, tier), 1, "L10N-RENAME", $"{row.Id} keeps its old name here, because the draw follows from the names; {id} counts as a message that was added after the review");
        }
        return files;
    }

    private IEnumerable<(string Path, string? Text)> Files(TranslationSet translations, SourceSet after, IReadOnlyDictionary<string, (string Old, string New)> contracts)
    {
        var entries = translations.Files.SelectMany(f => f.Po.Entries.Select(e => (f.Component, f.Area, Old: e, New: Renamed(e, contracts)))).Select(e => (e.Component, e.Area, NewArea: AreaOf(e.Component, e.Area, e.Old), e.Old, e.New)).ToList();
        var synchronizer = new Synchronizer(_repository, after, translations.Language);
        var given = entries.Where(e => e.Old.Id != e.New.Id && !e.Old.IsObsolete).Select(e => e.New.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (component, area) in entries.Where(e => e.Area != e.NewArea || e.Old != e.New).SelectMany(e => new[] { (e.Component, e.Area), (e.Component, e.NewArea) }).Distinct())
        {
            var header = (FileOf(area) ?? FileOf(_renaming.Area))?.Po.Header;
            var sources = after.Translated.Where(c => c.Component == component && c.Area == area).SelectMany(c => c.Messages).SelectMany(after.EntriesOf);
            var file = new PoFile { Header = header, Entries = [.. entries.Where(e => e.Component == component && e.NewArea == area).Select(e => IsInTheWay(e.Old, e.New) ? e.New with { IsObsolete = true } : e.New)] };
            yield return (TranslationFile.PathOf(translations.Language.Id, component, area), synchronizer.Updated(component, area, sources, file, dropsObsolete: false) is { } updated ? PoWriter.Write(updated) : null);

            TranslationFile? FileOf(string name) => translations.Files.FirstOrDefault(f => f.Component == component && f.Area == name);
        }

        // An entry of an earlier message with the new name, in a file that nobody has brought in line since.
        bool IsInTheWay(PoEntry old, PoEntry renamed) => old.Id == renamed.Id && given.Contains(old.Id);
    }

    private string AreaOf(string component, string area, PoEntry entry) =>
        component == _renaming.Component && area == _renaming.Area && (_renaming.Message is null || _renaming.InText(entry.Id) != entry.Id) ? _renaming.NewArea : area;

    private PoEntry Renamed(PoEntry entry, IReadOnlyDictionary<string, (string Old, string New)> contracts)
    {
        string id = _renaming.InText(entry.Id);
        bool isInStep = contracts.TryGetValue(entry.Id, out var contract) && EntryNotes.ContractOf(entry) == contract.Old;
        return id == entry.Id && !isInStep ? entry
            : entry with { Id = id, Extracted = isInStep ? [.. entry.Extracted.Select(c => c.Replace(contract.Old, contract.New, StringComparison.Ordinal))] : entry.Extracted };
    }

    /// <summary>A line of a ledger, which begins with the ID and the contract of its entry.</summary>
    private IReadOnlyList<string> Renamed(IReadOnlyList<string> line, IReadOnlyDictionary<string, (string Old, string New)> contracts) =>
        [_renaming.InText(line[0]), contracts.TryGetValue(line[0], out var contract) && line[1] == contract.Old ? contract.New : line[1], .. line.Skip(2)];
}
