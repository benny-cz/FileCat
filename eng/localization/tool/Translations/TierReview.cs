using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>
/// What shows that people have read tier B or C of a language (<c>CONVERSION_RULES.md</c> §8.6): a sample with its verdicts,
/// or an approval of every message.
/// </summary>
internal sealed class TierReview
{
    /// <summary>So many texts of a sample may have said something else than the English ones.</summary>
    public const int MostMeaning = 6;

    private readonly List<string> _unapproved = [], _unread = [];

    public TierReview(Repository repository, SourceSet set, TranslationSet translations, Tier tier)
    {
        (Tier, string language) = (tier, translations.Language.Id);
        var findings = new Findings();
        Population = Population.Read(repository, language, tier, findings);
        if (Population is not null && Population.Drawn.Count > 0) Sample = SampleRow.Read(repository, language, Population, findings) ?? [];
        Problem = findings.All.Count > 0 ? $"{findings.All[0].File} is damaged in line {findings.All[0].Line.ToString(CultureInfo.InvariantCulture)}: {findings.All[0].Message}" : ProblemOfSample();

        bool hasSample = Problem is null && Sample.Count > 0;
        var before = Population?.Rows.DistinctBy(r => r.Id).ToDictionary(r => r.Id, StringComparer.Ordinal) ?? [];
        foreach (var message in Tiers.Translated(set).Where(m => Tiers.Of(m) == tier && translations.StateOf(set, m) != EntryState.Reviewed))
        {
            bool isNew = before.GetValueOrDefault(message.Id) != PopulationRow.Of(set, translations, message);
            if (isNew || hasSample && Population!.Drawn.Contains(message.Id)) _unapproved.Add(message.Id);
            else if (!hasSample) _unread.Add(message.Id);
        }
    }

    public Tier Tier { get; }
    public Population? Population { get; }

    /// <summary>The rows of the sample's file. A tier without a sample has none.</summary>
    public IReadOnlyList<SampleRow> Sample { get; } = [];

    public int Judged => Sample.Count(r => r.IsJudged);
    public int WithAnotherMeaning => Sample.Count(r => r is { IsJudged: true, Verdict: SampleRow.Meaning });

    /// <summary>Why the sample does not count, or null.</summary>
    public string? Problem { get; }

    /// <summary>
    /// The messages of today that nobody has approved and that the review did not see: they were added or changed after it
    /// began, or they were drawn, which makes each of them a message that a person has to approve.
    /// </summary>
    public IReadOnlyList<string> Unapproved => _unapproved;

    /// <summary>The messages that are as the review found them and that nobody has approved, where no sample speaks for them.</summary>
    public IReadOnlyList<string> Unread => _unread;

    private string? ProblemOfSample()
    {
        if (Population is null) return "the messages were not recorded when the review began";
        if (Population.Drawn.Count == 0) return null; // everybody of a small tier is read
        var ids = Sample.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        return Sample.Count == 0 ? "the sample is missing"
            : ids.Count != Sample.Count || !ids.SetEquals(Population.Drawn) ? "the sample does not have exactly the messages that were drawn"
            : Judged < Sample.Count ? string.Create(CultureInfo.InvariantCulture, $"{Sample.Count - Judged} messages of the sample have no verdict")
            : WithAnotherMeaning > MostMeaning ? string.Create(CultureInfo.InvariantCulture, $"{WithAnotherMeaning} texts of the sample meant something else; the most is {MostMeaning}")
            : null;
    }
}

/// <summary>Rule V-15: what a language owes that calls itself reviewed (<c>CATALOG_FORMAT.md</c> §8, main plan §7.5.2).</summary>
internal static class StateRules
{
    /// <summary>
    /// So many messages of the tiers B and C may have changed since the review without an approval when a release is made.
    /// A language that becomes a reviewed one has none.
    /// </summary>
    public const int MostUnapproved = 20;

    public const string Rule = "V-15";

    /// <param name="isPromotion">The language is about to be called reviewed.</param>
    public static IEnumerable<Finding> Check(Repository repository, SourceSet set, TranslationSet translations, bool isPromotion, FindingLevel level)
    {
        var language = translations.Language;
        if (language.Reviewers.Count == 0) yield return Of(Repository.Languages, $"the language {language.Id} is a reviewed one and names no reviewer");

        var messages = Tiers.Translated(set).Select(m => (Message: m, State: translations.StateOf(set, m))).ToList();
        foreach (var (what, ids) in new[]
                 {
                     ("have no text", messages.Where(m => m.State == EntryState.Missing)),
                     ("are critical for safety and have no approval", messages.Where(m => m.State is EntryState.NeedsReview or EntryState.Draft && m.Message.Safety)),
                     ("are of tier A and have no approval", messages.Where(m => m.State is EntryState.NeedsReview or EntryState.Draft && !m.Message.Safety && Tiers.Of(m.Message) == Tier.A)),
                 })
            if (ids.Select(m => m.Message.Id).ToList() is { Count: > 0 } all) yield return Of(ReviewLedger.PathOf(language.Id), $"{Counted(all)} {what}");

        var reviews = new[] { Tier.B, Tier.C }.Select(t => new TierReview(repository, set, translations, t)).ToList();
        foreach (var review in reviews.Where(r => r.Unread.Count > 0))
            yield return Of(Population.PathOf(language.Id, review.Tier), $"nothing speaks for tier {review.Tier}: {review.Problem ?? "no sample was drawn"}; and {Counted(review.Unread)} have no approval");
        var unapproved = reviews.SelectMany(r => r.Unapproved).Order(StringComparer.Ordinal).ToList();
        int most = isPromotion ? 0 : MostUnapproved;
        if (unapproved.Count > most)
            yield return Of(ReviewLedger.PathOf(language.Id), $"{Counted(unapproved)} of the tiers B and C were drawn, added or changed since the review began and have no approval; the most is {most.ToString(CultureInfo.InvariantCulture)}");

        Finding Of(string path, string message) => new(path, 1, 1, level, Rule, message);
        static string Counted(IReadOnlyList<string> ids) => string.Create(CultureInfo.InvariantCulture, $"{ids.Count} messages ({string.Join(", ", ids.Take(3))}{(ids.Count > 3 ? ", …" : "")})");
    }
}
