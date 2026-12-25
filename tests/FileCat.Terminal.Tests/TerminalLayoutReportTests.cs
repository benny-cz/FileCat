using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The layout report of filecat-tui itself (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.10), on frames that are made
/// here: what it records of a text, and what a comparison of two reports finds.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalLayoutReportTests : IDisposable
{
    public TerminalLayoutReportTests() => TerminalTextPolicy.Reset();

    public void Dispose() => TerminalTextPolicy.Reset();

    private static readonly LocalizedText Status = ArchivesMsg.OneLocalFileCompleteCompressedStreamText, Safety = ArchivesMsg.ExistingPayloadReplacedOnlyAfterNativeText;

    /// <summary>What a page that <paramref name="draw"/> draws leaves in a report.</summary>
    private static List<TerminalLayoutRecord> Records(int width, int height, Action<TerminalFrame> draw, string scenario = "page")
    {
        var texts = new List<TerminalPutRecord>();
        var frame = new TerminalFrame(width, height);
        TerminalFrame.PutObserver = texts.Add;
        try
        {
            draw(frame);
            frame.Complete();
        }
        finally { TerminalFrame.PutObserver = null; }
        return [.. TerminalLayoutReport.Of(scenario, new TerminalScenarioFrame(width, height, "", [], texts))];
    }

    [Fact]
    public void Records_a_cut_text_with_and_without_the_cut_mark()
    {
        string whole = Status.ToString();
        var records = Records(80, 8, frame =>
        {
            frame.Put(0, 0, Status);
            frame.Put(1, 0, Status, limit: 20);
            frame.Put(2, 0, Status, limit: 3); // no room for a mark
            frame.Put(3, 0, ((TerminalLine)Status).Cut(24));
            frame.Put(4, 0, "a name that is data, and " + whole);
        });
        Assert.Equal([(0, false, false), (1, true, true), (2, true, false), (3, true, true)], records.Select(record => (record.Row, record.Cut, record.CutMark)));
        Assert.Equal([1, 2, 3, 4], records.Select(record => record.Occurrence));
        Assert.All(records, record => Assert.Equal(("page", "80x8", "Terminal.Archives.OneLocalFileCompleteCompressedStream", whole), (record.Scenario, record.Size, record.Message, record.Text)));
        Assert.Equal(TerminalText.Cell(whole, 20), records[1].Shown);

        // Two texts share a row, and only the second is cut. What joins them is no text of its own.
        var pair = Records(80, 2, frame => frame.Put(0, 0, Fmt.Gap(Safety, Status), limit: Safety.ToString().Length + 20));
        Assert.Equal([("Terminal.Archives.ExistingPayloadReplacedOnlyAfterNative", false), ("Terminal.Archives.OneLocalFileCompleteCompressedStream", true)],
            pair.Select(record => (record.Message, record.Cut)));
    }

    [Fact]
    public void Records_the_step_a_row_took()
    {
        var steps = SessionMsg.FindAgainForwardKeys();
        var records = Records(80, 3, frame =>
        {
            frame.Put(0, 0, steps[0]);
            frame.Put(2, 0, steps[1]);
        });
        Assert.Equal([(0, 2), (1, 2)], records.Select(record => (record.Step, record.Steps)));
        // A row of keys that is too wide drops items and keeps the way out, which is no cut; one that has no room for the way out loses it.
        var row = LanguageMsg.LanguageKeys()[0];
        foreach (var (width, isKept) in new[] { (80, true), (20, true), (6, false) })
        {
            var record = Assert.Single(Records(width, 1, frame => frame.Put(0, 0, row)));
            Assert.Equal((isKept, !isKept), (record.KeptRequired, record.Cut));
        }
    }

    [Fact]
    public void Records_a_wrapped_text_and_its_rows()
    {
        TerminalLine[] lines = [.. TerminalText.WordWrap(Safety, 24)];
        Assert.InRange(lines.Length, 3, 5);
        var whole = Assert.Single(Records(80, 9, frame =>
        {
            foreach (var (row, line) in lines.Index()) frame.Put(row + 1, 0, line);
        }));
        Assert.Equal((1, lines.Length, false), (whole.Row, whole.Rows, whole.Cut));
        // The page had no room for the last line, and nothing says so.
        var cut = Assert.Single(Records(80, 9, frame =>
        {
            foreach (var (row, line) in lines[..^1].Index()) frame.Put(row, 0, line);
        }));
        Assert.Equal((lines.Length - 1, true, false), (cut.Rows, cut.Cut, cut.CutMark));
        // The same text in two places is two records.
        Assert.Equal([1, 2], Records(80, 9, frame =>
        {
            foreach (var (row, line) in lines.Index()) frame.Put(row, 0, line);
            foreach (var (row, line) in TerminalText.WordWrap(Safety, 40).Index()) frame.Put(row, 30, line);
        }).Select(record => record.Occurrence));
    }

    [Fact]
    public void Rule_follows_the_role_and_the_safety_mark()
    {
        foreach (var (role, isSafety, rule) in new[]
        {
            ("hint", false, TerminalLayoutReport.KeyRow), ("hint", true, TerminalLayoutReport.KeyRow),
            ("question", false, TerminalLayoutReport.ReadBeforeActing), ("dialogBody", false, TerminalLayoutReport.ReadBeforeActing),
            ("status", true, TerminalLayoutReport.ReadBeforeActing), ("label", true, TerminalLayoutReport.ReadBeforeActing),
            ("status", false, TerminalLayoutReport.OneRow), ("title", false, TerminalLayoutReport.OneRow),
        })
            Assert.Equal(rule, TerminalLayoutReport.RuleOf(new MessageInfo("FileCat.Terminal", "Session", "Any", role)
            {
                Safety = isSafety, VariantKeys = [""], Steps = 1, Placeholders = [], Texts = new Dictionary<string, string>(),
            }));
        Assert.Equal(TerminalLayoutReport.OneRow, TerminalLayoutReport.RuleOf(null));
        Assert.Equal([TerminalLayoutReport.OneRow, TerminalLayoutReport.ReadBeforeActing, TerminalLayoutReport.KeyRow], Records(120, 3, frame =>
        {
            frame.Put(0, 0, Status);
            frame.Put(1, 0, Safety);
            frame.Put(2, 0, LanguageMsg.LanguageKeys()[0]);
        }).Select(record => record.Rule));
    }

    /// <summary>The report of a page whose rows are as wide as given, as a run in one language writes it.</summary>
    private static TerminalLayoutReport Report(int status, int safety, int keys = 80) => new("en",
    [
        .. new[] { 60, 80 }.SelectMany(width => Records(width, width == 60 ? 18 : 24, frame =>
        {
            frame.Put(0, 0, Status, limit: Math.Min(status, width));
            frame.Put(1, 0, Safety, limit: Math.Min(safety, width));
            // No row is empty, or a warning would take it.
            for (int row = 2; row < frame.Height; row++) frame.Put(row, 0, "a.txt");
        })),
        .. Records(keys, 1, frame => frame.Put(0, 0, LanguageMsg.LanguageKeys()[0]), "keys").Select(record => record with { Size = "80x24" }),
    ]);

    [Fact]
    public void Comparison_lists_what_English_shows_whole_and_the_other_language_cuts()
    {
        var english = Report(80, 80);
        var none = new TerminalLayoutComparison(english, Report(80, 80));
        Assert.Empty(none.Unmatched.Concat(none.LostWaysOut).Concat(none.CutBeforeActing).Concat(none.CutWithoutMark));
        Assert.Equal(0, none.CutOneRow);

        var cut = new TerminalLayoutComparison(english, Report(30, 30, keys: 6));
        Assert.Empty(cut.Unmatched);
        // At 60 x 18 English cuts the sentence too, and the rule looks at the two larger sizes only.
        Assert.Equal([("Terminal.Archives.ExistingPayloadReplacedOnlyAfterNative", "80x24")], cut.CutBeforeActing.Select(record => (record.Message, record.Size)));
        Assert.Equal(["keys"], cut.LostWaysOut.Select(record => record.Scenario));
        Assert.Equal(2, cut.CutOneRow - (Status.ToString().Length > 60 ? -1 : 0));
        Assert.Empty(cut.CutWithoutMark);
        Assert.Equal(4, new TerminalLayoutComparison(english, Report(3, 3)).CutWithoutMark.Count);
        // What English cuts as well is no loss of the translation.
        Assert.Empty(new TerminalLayoutComparison(Report(30, 30), Report(30, 30)).CutBeforeActing);
    }

    [Fact]
    public void A_record_without_its_twin_is_unmatched()
    {
        TerminalLayoutReport english = OnPage("Review"), other = OnPage("Review") with { Records = [.. Report(80, 80).Records.Where(record => record.Rule == TerminalLayoutReport.KeyRow)] };
        // The sentence that a person has to read is missing at the size that the rule looks at. The status text is a number only.
        var comparison = new TerminalLayoutComparison(english, other);
        Assert.Equal([("Terminal.Archives.ExistingPayloadReplacedOnlyAfterNative", "80x24")], comparison.Unmatched.Select(record => (record.Message, record.Size)));
        Assert.Equal(3, comparison.LeftOut);
        Assert.Empty(comparison.OtherPages);
        // A page that says it has more shows the sentence after a key.
        Assert.Empty(new TerminalLayoutComparison(english, OnPage("Review", saysMore: true) with { Records = other.Records }).Unmatched);
        Assert.Equal(["page 60x18: Review, List", "page 80x24: Review, List"], new TerminalLayoutComparison(english, OnPage("List")).OtherPages.Order());

        static TerminalLayoutReport OnPage(string page, bool saysMore = false) => Report(80, 80) with
        {
            Pages = new[] { "60x18", "80x24" }.ToDictionary(size => ("page", size), _ => new TerminalLayoutPage(page, saysMore)),
        };
    }

    /// <summary>A sentence that goes on below the last row is not cut where the page says that it has more.</summary>
    [Fact]
    public void A_page_that_moves_does_not_cut_its_lines()
    {
        TerminalLine[] lines = [.. TerminalText.WordWrap(Safety, 24)];
        foreach (bool saysMore in new[] { false, true })
            Assert.Equal(!saysMore, Records(80, 9, frame =>
            {
                foreach (var (row, line) in lines[..^1].Index()) frame.Put(row, 0, line);
                if (saysMore) frame.Put(lines.Length - 2, 79, "▼");
            })[0].Cut);
    }

    /// <summary>Where a page has rows for a part of a sentence, the last of them says that it goes on.</summary>
    [Fact]
    public void Lines_that_have_no_row_leave_a_mark()
    {
        TerminalLine[] whole = [.. TerminalText.WordWrap(Safety, 24)], two = TerminalText.WordWrap(Safety, 24, 2);
        Assert.Equal(whole.Select(line => line.Text), TerminalText.WordWrap(Safety, 24, 9).Select(line => line.Text));
        Assert.Equal(whole[0].Text, two[0].Text);
        Assert.Equal((TextCut.None, TextCut.Marked), (two[0].IsCut, two[1].IsCut));
        Assert.EndsWith("...", two[1].Text, StringComparison.Ordinal);
        Assert.InRange(two[1].Width, 20, 24);
        var record = Assert.Single(Records(80, 9, frame =>
        {
            foreach (var (row, line) in two.Index()) frame.Put(row, 0, line);
        }));
        Assert.Equal((2, true, true), (record.Rows, record.Cut, record.CutMark));
    }

    [Fact]
    public void The_file_has_a_line_for_each_record()
    {
        string file = Path.Join(Path.GetTempPath(), $"filecat-layout-{Guid.NewGuid():N}.json");
        try
        {
            var report = Report(30, 80);
            report.Write(file);
            using var written = JsonDocument.Parse(File.ReadAllBytes(file));
            Assert.Equal((1, "en"), (written.RootElement.GetProperty("version").GetInt32(), written.RootElement.GetProperty("language").GetString()));
            var records = written.RootElement.GetProperty("records").EnumerateArray().ToList();
            Assert.Equal(report.Records.Count, records.Count);
            Assert.Equal(report.Records.Count, File.ReadLines(file).Count(line => line.Contains("\"occurrence\"", StringComparison.Ordinal)));
            Assert.Equal(["scenario", "size", "message", "occurrence", "row", "rule", "text", "shown", "cut", "cutMark", "step", "steps", "rows", "keptRequired"],
                records[0].EnumerateObject().Select(member => member.Name));
            Assert.Equal((true, true, "T-L5"), (records[0].GetProperty("cut").GetBoolean(), records[0].GetProperty("cutMark").GetBoolean(), records[0].GetProperty("rule").GetString()));
        }
        finally { File.Delete(file); }
    }
}
