using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>A message as it was when the review of its tier began: the fingerprints of its English and of its translation.</summary>
internal sealed record PopulationRow(string Id, string Source, string Translation)
{
    /// <summary>The message as it is now. A message with several entries has the fingerprint of the list of theirs.</summary>
    public static PopulationRow Of(SourceSet set, TranslationSet translations, SourceMessage message)
    {
        var entries = set.EntriesOf(message);
        return new PopulationRow(message.Id, Joined(entries.Select(e => e.Contract)), Joined(entries.Select(e => Fingerprint.Of(translations.Find(e.Id)?.Entry.Texts ?? []))));

        static string Joined(IEnumerable<string> fingerprints) => fingerprints.ToList() is var all && all.Count == 1 ? all[0] : Fingerprint.Of(all);
    }
}

/// <summary>
/// The messages of tier B or C at the draw of its sample, <c>lang/&lt;language&gt;/SAMPLE-&lt;tier&gt;.population.tsv</c>
/// (<c>CONVERSION_RULES.md</c> §8.6). It says later which messages the review has not seen, and proves the draw.
/// </summary>
/// <param name="Commit">What the texts were read from.</param>
/// <param name="Size">The number of messages that were asked for; 0 for a tier of which every message has been approved.</param>
/// <param name="Rows">In ordinal order of the messages.</param>
internal sealed partial record Population(string Commit, Tier Tier, string Seed, int Size, IReadOnlyList<PopulationRow> Rows)
{
    private const string Rule = "V-15";

    public static string PathOf(string language, Tier tier) => $"lang/{language}/SAMPLE-{tier}.population.tsv";

    /// <summary>The messages of the sample. There is none when the tier has fewer messages than were asked for: people read all of them.</summary>
    public IReadOnlySet<string> Drawn => field ??= Size > Rows.Count ? new HashSet<string>() : InDrawOrder(Seed, Rows.Select(r => r.Id)).Take(Size).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The order in which messages are drawn: by the SHA-256 of the seed, a line feed and the ID. It is the same on every
    /// machine, and nobody can choose it.
    /// </summary>
    public static IEnumerable<string> InDrawOrder(string seed, IEnumerable<string> ids) =>
        ids.OrderBy(id => Fingerprint.Of(Encoding.UTF8.GetBytes($"{seed}\n{id}")), StringComparer.Ordinal).ThenBy(id => id, StringComparer.Ordinal);

    public string Text => string.Create(CultureInfo.InvariantCulture, $"# version 1, drawn at {Commit}, tier {Tier}, size {Size}, seed {Seed}\n") + TsvFile.Text(Rows.Select(r => new[] { r.Id, r.Source, r.Translation }));

    /// <summary>Null when the language has none; a file that is not as the tool wrote it is a finding.</summary>
    public static Population? Read(Repository repository, string language, Tier tier, Findings findings)
    {
        string path = PathOf(language, tier);
        if (!repository.Has(path) || SourceText.Read(repository, path, findings) is not { } source) return null;
        if (Comment.Match(source.Text) is not { Success: true } comment || comment.Groups[2].Value != tier.ToString())
        {
            findings.Error(source, 0, Rule, "the first line does not say what was drawn, and when");
            return null;
        }
        var rows = TsvFile.Rows(source, 3, findings, hasComment: true).Select(r => new PopulationRow(r[0], r[1], r[2])).ToList();
        return new Population(comment.Groups[1].Value, tier, comment.Groups[4].Value, int.Parse(comment.Groups[3].Value, CultureInfo.InvariantCulture), rows);
    }

    [GeneratedRegex(@"\A# version 1, drawn at ([0-9a-f]{40,64}), tier ([BC]), size ([0-9]{1,6}), seed ([^\n]+)\n")]
    private static partial Regex Comment { get; }
}

/// <summary>What a reviewer says about a message of a sample.</summary>
/// <param name="Verdict">Empty until then; <c>ok</c>, <c>style</c>, or <c>meaning</c> for a text that said something else.</param>
internal sealed record SampleRow(string Id, string Verdict, string Reviewer, string Date)
{
    public const string Meaning = "meaning";

    /// <summary>The verdict is one of the three, and the row says who gave it and when.</summary>
    public bool IsJudged => Verdict is "ok" or "style" or Meaning && Reviewer.Length > 0 && ReviewLedger.IsDate(Date);

    public static string PathOf(string language, Tier tier) => $"lang/{language}/SAMPLE-{tier}.tsv";

    /// <summary>A new sample. Its rows stand in the order of the messages, so that a reviewer meets the texts of one area together.</summary>
    public static string TextOf(string seed, string commit, IEnumerable<string> ids) => Comment(seed, commit) + TsvFile.Text(ids.Order(StringComparer.Ordinal).Select(id => new[] { id, "", "", "" }));

    /// <summary>Null when there is no file.</summary>
    /// <param name="findings">Gets what is wrong with the form, and a first line that does not name the draw.</param>
    public static IReadOnlyList<SampleRow>? Read(Repository repository, string language, Population population, Findings findings)
    {
        string path = PathOf(language, population.Tier);
        if (!repository.Has(path) || SourceText.Read(repository, path, findings) is not { } source) return null;
        if (!source.Text.StartsWith(Comment(population.Seed, population.Commit), StringComparison.Ordinal)) findings.Error(source, 0, "V-15", "the first line names another draw than the population");
        return [.. TsvFile.Rows(source, 4, findings, hasComment: true).Select(r => new SampleRow(r[0], r[1], r[2], r[3]))];
    }

    private static string Comment(string seed, string commit) => $"# seed {seed}, drawn at {commit}\n";
}
