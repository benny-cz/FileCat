using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>One line of a review ledger: who approved a translation, for exactly which English and which text.</summary>
/// <param name="Note">Empty, or who carried the review over a change of the English text.</param>
internal sealed record ReviewLine(string Id, string Source, string Translation, string Reviewer, string Date, string Reference, string Note)
{
    public bool Fits(SourceEntry source, PoEntry entry) => Translation == Fingerprint.Of(entry.Texts) && Source == source.Contract;
}

/// <summary>A language's review ledger, <c>lang/&lt;language&gt;/REVIEW.tsv</c> (<c>CATALOG_FORMAT.md</c> §6.4).</summary>
internal sealed class ReviewLedger
{
    public const string FileName = "REVIEW.tsv";
    public const string DateForm = "yyyy-MM-dd";
    private const string Rule = "V-02";

    private readonly Dictionary<string, ReviewLine> _lines = new(StringComparer.Ordinal);

    public ReviewLedger() { }

    /// <summary>A copy with some more lines, each in the place of its entry's old one.</summary>
    public ReviewLedger(ReviewLedger other, IEnumerable<ReviewLine> lines)
    {
        foreach (var line in other._lines.Values.Concat(lines)) _lines[line.Id] = line;
    }

    /// <summary>In ordinal order of the entries.</summary>
    public IReadOnlyList<ReviewLine> Lines => [.. _lines.Values.OrderBy(l => l.Id, StringComparer.Ordinal)];

    public ReviewLine? Find(string id) => _lines.GetValueOrDefault(id);

    /// <summary>Adds a line, in the place of the entry's old one.</summary>
    public void Set(ReviewLine line) => _lines[line.Id] = line;

    public void Remove(string id) => _lines.Remove(id);

    public static string PathOf(string language) => $"lang/{language}/{FileName}";

    /// <summary>An empty ledger when the language has none.</summary>
    public static ReviewLedger Read(Repository repository, string language, Findings findings)
    {
        string path = PathOf(language);
        return repository.Has(path) && SourceText.Read(repository, path, findings) is { } source ? Read(source, findings) : new ReviewLedger();
    }

    public static ReviewLedger Read(SourceText source, Findings findings)
    {
        var ledger = new ReviewLedger();
        foreach (var row in TsvFile.Rows(source, 7, findings))
        {
            var line = new ReviewLine(row[0], row[1], row[2], row[3], row[4], row[5], row[6]);
            string? problem = !Fingerprint.IsOne(line.Source) || !Fingerprint.IsOne(line.Translation) ? "has no two fingerprints"
                : line.Reviewer.Length == 0 || line.Reference.Length == 0 ? "names no reviewer or no merge request"
                : !IsDate(line.Date) ? $"has no date: {Findings.Quote(line.Date)}"
                : null;
            if (problem is not null) findings.Error(source, row.Offset, Rule, $"the line of {line.Id} {problem}");
            else ledger._lines.TryAdd(line.Id, line);
        }
        return ledger;
    }

    public string Text => TsvFile.Text(Lines.Select(l => new[] { l.Id, l.Source, l.Translation, l.Reviewer, l.Date, l.Reference, l.Note }));

    public static bool IsDate(string text) => DateOnly.TryParseExact(text, DateForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>The day in UTC, which the ledger's lines name.</summary>
    public static string Today => DateTime.UtcNow.ToString(DateForm, CultureInfo.InvariantCulture);
}
