using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Every page of filecat-tui in a language with wide characters and in one that is written from right to left, and in each
/// language that FileCat ships, beside the English pages (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.10): what a
/// person has to read is there, and a cut is seen.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalPseudoLayoutTests(ITestOutputHelper output)
{
    private const string Wide = "qps-ploca", Mirrored = "qps-plocm";

    /// <summary>A row of keys that is wider than this in its last step is wider than the narrowest terminal that shows pages.</summary>
    private const int NarrowestRow = 59;

    /// <summary>
    /// A file of the release gate: the entries whose rows may be wider, from <c>filecat-l10n validate --language &lt;id&gt;
    /// --width-exceptions &lt;file&gt;</c>. Each line begins with the entry.
    /// </summary>
    private const string ExceptionsVariable = "FILECAT_WIDTH_EXCEPTIONS";

    private static readonly Dictionary<string, (TerminalLayoutReport Report, TerminalLayoutComparison Comparison)> s_compared = [];

    private static (TerminalLayoutReport Report, TerminalLayoutComparison Comparison) Compared(string language)
    {
        if (s_compared.TryGetValue(language, out var known)) return known;
        var report = TerminalLayoutReport.Of(TerminalScenarioRun.In(language));
        return s_compared[language] = (report, new TerminalLayoutComparison(TerminalLayoutReport.Of(TerminalScenarioRun.In("en")), report));
    }

    private static void None(IReadOnlyCollection<TerminalLayoutRecord> records) =>
        Assert.True(records.Count == 0, $"{records.Count}:\n{TerminalLayoutComparison.Lines(records)}");

    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void Every_scenario_draws_in_the_language(string language)
    {
        var run = TerminalScenarioRun.In(language);
        string[] problems = [.. run.Problems];
        Assert.True(problems.Length == 0, string.Join('\n', problems));
        var (report, comparison) = Compared(language);
        output.WriteLine($"{language}: {report.Records.Count} records, {comparison.CutOneRow} texts of one row are cut that English shows whole, " +
            $"{comparison.LeftOut} are left out for their width, {run.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s");
    }

    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void Every_hint_row_keeps_its_required_item(string language) => None(Compared(language).Comparison.LostWaysOut);

    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void No_text_of_rule_T_L4_is_cut_that_English_shows_whole(string language) => None(Compared(language).Comparison.CutBeforeActing);

    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void Every_cut_ends_with_the_cut_mark(string language) => None(Compared(language).Comparison.CutWithoutMark);

    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void No_record_is_unmatched(string language)
    {
        var comparison = Compared(language).Comparison;
        Assert.Empty(comparison.OtherPages);
        None(comparison.Unmatched);
    }

    /// <summary>
    /// At 80 columns a row of keys takes a step that fits. A row whose English last step is wider than the narrowest terminal is an
    /// exception: no test language can be shorter than English.
    /// </summary>
    [Theory]
    [InlineData(Wide)]
    [InlineData(Mirrored)]
    public void Every_hint_row_takes_a_step_that_fits_at_80_columns_or_has_a_width_exception(string language) =>
        None([.. TooWide(language).Where(record => LastEnglishStep(record.Message) <= NarrowestRow)]);

    /// <summary>
    /// All of it for the languages that FileCat ships, before a release: about a minute for each. The accented test language, whose
    /// texts are a third longer than the English ones, goes first. It has no limit for the width of a text (rules V-09 and V-10),
    /// so only its rows of keys may be too wide.
    /// </summary>
    [Fact]
    [Trait("Gate", "release")]
    public void Shipped_languages_lose_nothing_that_a_person_has_to_read()
    {
        HashSet<string> exceptions = Environment.GetEnvironmentVariable(ExceptionsVariable) is { Length: > 0 } file
            ? [.. File.ReadLines(file).Select(line => line.Split('\t')[0])] : [];
        foreach (var language in LanguageRegistry.All.Where(language => language.Id == "qps-ploc" || language.Enabled && language.State is not (LanguageState.Source or LanguageState.Test)))
        {
            Assert.Empty(TerminalScenarioRun.In(language.Id).Problems);
            var (report, comparison) = Compared(language.Id);
            Assert.Empty(comparison.OtherPages);
            None([.. comparison.CutBeforeActing, .. comparison.CutWithoutMark, .. comparison.Unmatched]);
            if (language.State != LanguageState.Test)
                None([.. comparison.LostWaysOut,
                    .. TooWide(language.Id).Where(record => !exceptions.Any(entry => entry.StartsWith(record.Message, StringComparison.Ordinal)))]);
            output.WriteLine($"{language.Id}: {report.Records.Count} records, {comparison.CutOneRow} texts of one row are cut that English shows whole");
        }
    }

    private static List<TerminalLayoutRecord> TooWide(string language) => [.. Compared(language).Report.Records.Where(record =>
        record is { Rule: TerminalLayoutReport.KeyRow, Size: "80x24" } && record.Step == record.Steps - 1 && TerminalText.Width(record.Text) > 80)];

    private static int LastEnglishStep(string id)
    {
        int key = id.IndexOf('[');
        var message = CatalogForTests.Find(key < 0 ? id : id[..key]);
        using var english = Loc.UseForTest("en", keyNames: KeyNameUse.Terminal);
        return TerminalText.Width(CatalogForTests.Sample(message, key < 0 ? "" : id[key..], message.Steps).ToString());
    }
}
