using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Pages in a language whose characters take two cells each, as Chinese ones do
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.1): rows are measured in cells and never in characters.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class WideTextTests : IDisposable
{
    private const string Wide = "qps-ploca";

    private readonly IDisposable _language;

    public WideTextTests()
    {
        TerminalTextPolicy.Reset();
        _language = Loc.UseForTest(Wide, keyNames: KeyNameUse.Terminal);
    }

    public void Dispose()
    {
        _language.Dispose();
        TerminalTextPolicy.Reset();
    }

    private static readonly LocalizedText Status = ArchivesMsg.OneLocalFileCompleteCompressedStreamText;

    private static ComposedFrame Drawn(int width, int height, Action<TerminalFrame> draw)
    {
        var frame = new TerminalFrame(width, height);
        draw(frame);
        return frame.Compose(TerminalLook.Build(new LookInputs()));
    }

    [Fact]
    public void Rows_have_the_terminal_width_in_qps_ploca()
    {
        var run = TerminalScenarioRun.In(Wide);
        Assert.Contains(run.Frames, shown => shown.Frame.Rows.Any(row => row.Contains('文')));
        foreach (var (scenario, frame) in run.Frames)
            foreach (var (number, row) in frame.Rows.Index())
                Assert.True(TerminalText.Width(row) == frame.Width, $"{scenario} {frame.Width}x{frame.Height} row {number}: {TerminalText.Width(row)} cells: {row}");
    }

    /// <summary>A character of two cells is shown whole or not at all, and the cell that it leaves free is a space.</summary>
    [Fact]
    public void No_half_wide_character_at_a_cut()
    {
        string whole = TerminalText.Shown(Status);
        Assert.True(TerminalText.Width(whole) > whole.Length);
        for (int cells = 1; cells <= TerminalText.Width(whole) + 2; cells++)
            foreach (int row in new[] { 0, 1 }) // the last row holds a page's keys
            {
                string shown = Drawn(cells, 2, frame => frame.Put(row, 0, Status)).RowText(row);
                Assert.Equal(cells, TerminalText.Width(shown));
                string words = shown.TrimEnd().EndsWith("...", StringComparison.Ordinal) ? shown.TrimEnd()[..^3] : shown.TrimEnd();
                Assert.StartsWith(words, whole, StringComparison.Ordinal);
                Assert.True(cells > TerminalText.Width(whole) || cells - TerminalText.Width(shown.TrimEnd()) is 0 or 1, $"{cells} in row {row}: {shown}|");
            }
        // The same on both sides of the cut in a name's middle, and at both ends of a row that is moved sideways.
        const string Name = "报告文件夹二零二六.txt";
        for (int cells = 2; cells < TerminalText.Width(Name); cells++)
        {
            Assert.InRange(TerminalText.Width(TerminalText.NameCell(Name, cells)), cells - 2, cells);
            for (int column = 0; column < 6; column++) Assert.InRange(TerminalText.Width(TerminalText.PanCells(Name, column, cells)), 0, cells);
        }
    }

    /// <summary>What stands behind a wide heading begins in the same cell as what stands behind a narrow value.</summary>
    [Fact]
    public void Columns_align_with_wide_headers()
    {
        var heading = TerminalText.Row(new TerminalCell(Status, 24), new TerminalCell("|", 1), new TerminalCell(LanguageMsg.LanguageTitleText, 12, AtEnd: true), new TerminalCell("|", 1));
        var values = TerminalText.Row(new TerminalCell("a.txt", 24), new TerminalCell("|", 1), new TerminalCell("1,234", 12, AtEnd: true), new TerminalCell("|", 1));
        var composed = Drawn(60, 2, frame =>
        {
            frame.Put(0, 0, heading);
            frame.Put(1, 0, values);
        });
        int[] first = Bars(0), second = Bars(1);
        Assert.Equal(2, first.Length);
        Assert.Equal(second, first);

        int[] Bars(int row) => [.. composed.Rows[row].Index().Where(cell => cell.Item.Text == "|").Select(cell => cell.Index)];
    }

    [Fact]
    public void Pad_helpers_count_cells()
    {
        const string Name = "文件夹"; // six cells
        Assert.Equal(6, TerminalText.Width(Name));
        Assert.Equal(Name + "    ", TerminalText.PadCell(Name, 10));
        Assert.Equal(Name, TerminalText.PadCell(Name, 5));
        Assert.Equal(Name + "    ", new TerminalLine(Name).Pad(10).Text);
        Assert.Equal("    " + Name, new TerminalLine(Name).PadStart(10).Text);
        Assert.Equal(12, ((TerminalLine)Status).Cut(12).Pad(12).Width);
        Assert.Equal(12, ((TerminalLine)Status).Cut(11).PadStart(12).Width);
        // The lines of a wrapped text fill the cells, though no space divides its words.
        foreach (int cells in new[] { 7, 12, 30 })
            Assert.All(TerminalText.WordWrap(Status, cells), line => Assert.InRange(line.Width, 1, cells));
        Assert.Equal(TerminalText.Shown(Status).Replace(" ", "", StringComparison.Ordinal),
            string.Concat(TerminalText.WordWrap(Status, 12).Select(line => line.Text)).Replace(" ", "", StringComparison.Ordinal));
    }
}
