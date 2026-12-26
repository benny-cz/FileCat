namespace FileCat.Localization.Tool;

/// <summary>One line of a second-pass ledger: which text passed, for exactly which English, and which two models read it.</summary>
internal sealed record SecondPassLine(string Id, string Source, string Translation, string Date, string Reader, string Comparer)
{
    public bool Fits(SourceEntry source, PoEntry entry) => Translation == Fingerprint.Of(entry.Texts) && Source == source.Contract;
}

/// <summary>
/// <c>lang/&lt;language&gt;/SECOND_PASS.tsv</c>: the texts about something that cannot be undone whose translation says the same
/// as the English one, by the reading of two that did not write it (<c>TRANSLATION_GUIDE.md</c> §7.5).
/// </summary>
internal sealed class SecondPassLedger
{
    private const string Rule = "V-02", Pass = "pass";

    private readonly Dictionary<string, SecondPassLine> _lines = new(StringComparer.Ordinal);

    private SecondPassLedger(SourceText? source) => Source = source;

    /// <summary>The file as it was read; null when the language has none.</summary>
    public SourceText? Source { get; }

    /// <summary>In ordinal order of the entries.</summary>
    public IReadOnlyList<SecondPassLine> Lines => [.. _lines.Values.OrderBy(l => l.Id, StringComparer.Ordinal)];

    public static string PathOf(string language) => $"lang/{language}/SECOND_PASS.tsv";

    /// <summary>The entry has passed as it stands.</summary>
    public bool Has(TranslatedEntry entry) => _lines.TryGetValue(entry.Id, out var line) && line.Fits(entry.Source, entry.Entry);

    /// <summary>Adds a line, in the place of the entry's old one.</summary>
    public void Set(SecondPassLine line) => _lines[line.Id] = line;

    /// <summary>The entries of a language that need a line: those with a text whose message is marked for safety.</summary>
    public static IEnumerable<TranslatedEntry> EntriesOf(TranslationSet translations) => translations.Entries.Where(e => e.Source.Message.Safety && e.State != EntryState.Missing);

    /// <summary>An empty ledger when the language has none.</summary>
    public static SecondPassLedger Read(Repository repository, string language, Findings findings)
    {
        string path = PathOf(language);
        if (!repository.Has(path) || SourceText.Read(repository, path, findings) is not { } source) return new SecondPassLedger(source: null);
        var ledger = new SecondPassLedger(source);
        foreach (var row in TsvFile.Rows(source, 7, findings))
        {
            string? problem = !Fingerprint.IsOne(row[1]) || !Fingerprint.IsOne(row[2]) ? "has no two fingerprints"
                : row[3] != Pass ? $"does not say “{Pass}”"
                : !ReviewLedger.IsDate(row[4]) ? $"has no date: {Findings.Quote(row[4])}"
                : row[5].Length == 0 || row[6].Length == 0 ? "does not name the two models"
                : null;
            if (problem is not null) findings.Error(source, row.Offset, Rule, $"the line of {row[0]} {problem}");
            else ledger._lines.TryAdd(row[0], new SecondPassLine(row[0], row[1], row[2], row[4], row[5], row[6]));
        }
        return ledger;
    }

    public string Text => TsvFile.Text(Lines.Select(l => new[] { l.Id, l.Source, l.Translation, Pass, l.Date, l.Reader, l.Comparer }));
}
