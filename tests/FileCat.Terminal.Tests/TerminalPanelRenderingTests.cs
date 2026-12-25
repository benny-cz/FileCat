using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

public sealed class TerminalPanelRenderingTests
{
    /// <summary>
    /// A panned line marks only text really cut off: an indent scrolled off the left draws no "‹" over the first
    /// character (the fourteenth review), and text past the right edge ends in "›".
    /// </summary>
    [Fact]
    public void A_panned_line_marks_only_text_cut_off()
    {
        Assert.Equal("abc", TerminalText.PanCells("  abc", 2, 10));
        Assert.Equal("‹bc", TerminalText.PanCells("xxabc", 2, 10));
        Assert.Equal("abcd›", TerminalText.PanCells("abcdefghij", 0, 5));
        Assert.Equal("‹def›", TerminalText.PanCells("abcdefghij", 2, 5));
        Assert.Equal("abcdefghij", TerminalText.PanCells("abcdefghij", 0, 10));
    }

    /// <summary>A quoted path shortened at its start keeps its opening quote (the thirteenth review found it lost).</summary>
    [Fact]
    public void A_shortened_quoted_path_keeps_its_opening_quote()
    {
        string shown = TerminalText.TailCell("\"/private/tmp/fc-footer-frames-ahfxuj9j/right/long.txt\"", 30);
        Assert.Equal(30, TerminalText.Width(shown));
        Assert.StartsWith("\"...", shown, StringComparison.Ordinal);
        Assert.EndsWith("/right/long.txt\"", shown, StringComparison.Ordinal);
        // Unquoted text is shortened as before.
        Assert.Equal("...g.txt", TerminalText.TailCell("/tmp/long.txt", 8));
    }

    [Theory]
    [InlineData("name↑", "*.txt", 500000, 1000000, 36)]
    [InlineData("name↑↻", "a-very-long-filter-mask-*.txt", 500000, 1000000, 36)]
    public void Filter_heading_preserves_exact_count_at_eighty_columns(
        string order, string mask, int shown, int total, int width)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string heading = LocalTerminalSession.FilteredPanelHeading(order, mask, shown, total, width).Text;
            // The numbers follow the regional format (rule E-09); this region groups with a narrow no-break space.
            string counts = DisplayMsg.ShownOfTotal(shown, total);
            Assert.EndsWith(counts, heading, StringComparison.Ordinal);
            Assert.StartsWith(order, heading, StringComparison.Ordinal);
            Assert.True(TerminalText.Width(heading) <= width);
            Assert.Equal("name^R", TerminalText.AsciiSymbols("name↑↻"));
            // FileCat's own separator keeps reading as a separator in ASCII, not as a stray full stop.
            Assert.Equal("SOURCE - item.", TerminalText.AsciiSymbols("SOURCE · item…"));
            // A long name keeps its start and its extension around the cut mark (M-67).
            Assert.Equal("long-nam" + TerminalText.CutMark + "name.txt", TerminalText.NameCell("long-name-of-a-file-name.txt", 17));
            Assert.Equal("report-xxxxx" + TerminalText.CutMark + "xx-final.pdf",
                TerminalText.NameCell("report-" + new string('x', 83) + "-final.pdf", 25));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    /// <summary>A wrap keeps a number with its unit, unless nothing else fits. A break keeps its space.</summary>
    [Fact]
    public void Wrap_keeps_a_size_with_its_unit()
    {
        var size = LocalizedText.Of(MessageArg.Size(142 * 1024, SizeStyle.BinaryWhole)).ToSegments();
        var sentence = new TextSegments([Words("It reads "), .. size, Words(" now.")], leftToRightBase: true);
        Assert.Equal(["It reads ", "142 KiB now."], TerminalText.WordWrap(sentence, 12).Select(line => line.Text));
        Assert.Equal(["142 ", "KiB"], TerminalText.WordWrap(size, 5).Select(line => line.Text));

        static TextSegment Words(string words) => new(words, SegmentKind.Literal, null, null);
    }

    [Fact]
    public void Panel_formats_only_visible_rows()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The private terminal fixture requires Linux.");
            return;
        }
        using var fixture = new TerminalSessionFixture("render-budget");
        for (int i = 0; i < 100; i++)
        {
            File.WriteAllText(Path.Join(fixture.Source, $"source-{i:D3}.txt"), "s");
            File.WriteAllText(Path.Join(fixture.Destination, $"target-{i:D3}.txt"), "t");
        }
        LocalTerminalSession session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Split("100 items", StringSplitOptions.None).Length == 3));
        fixture.Frame();
        Assert.Equal(new[] { 18, 18 }, session.LastPanelFormattedRows);
        fixture.Key("PAGEDOWN");
        fixture.Frame();
        Assert.Equal(new[] { 18, 18 }, session.LastPanelFormattedRows);
    }

    [Fact]
    public void Sixty_column_panel_keeps_both_mark_counts_and_target_visible()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("narrow-panel-marks");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "b.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal) &&
            frame.Contains("b.txt", StringComparison.Ordinal)));

        string row = fixture.Frame(60, 18).Split('\n')[15];
        Assert.Contains("TARGET R", row, StringComparison.Ordinal);
        Assert.Contains("dst", row, StringComparison.Ordinal);
        Assert.Contains("Left 0 marked", row, StringComparison.Ordinal);
        Assert.Contains("Right 0 marked", row, StringComparison.Ordinal);

        fixture.Key("End");
        fixture.Key("Space");
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Space");
        row = fixture.Frame(60, 18).Split('\n')[15];
        Assert.Contains("TARGET L", row, StringComparison.Ordinal);
        Assert.Contains("src", row, StringComparison.Ordinal);
        Assert.Contains("Left 1 marked", row, StringComparison.Ordinal);
        Assert.Contains("Right 1 marked", row, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Large_marked_F5_review_has_readable_counts_in_a_space_grouping_locale()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("grouped-f5");
        for (int i = 0; i < 1006; i++)
            File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:D4}.bin"), [0x4D]);

        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            fixture.Start();
            string count = Fmt.Number(1006);
            Assert.True(fixture.WaitListed(count + " items"), fixture.Frame());
            fixture.Key("A", KeyMods.Ctrl);
            Assert.True(fixture.WaitFor(frame => frame.Contains(count + " marked", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains($"Copy {count} items", StringComparison.Ordinal)), fixture.Frame());
            Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("Mapping 1/" + count, StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), fixture.Frame(60, 18));
            fixture.Key("Escape");
            Assert.Empty(fixture.Journals());
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
            Assert.Equal(1006, Directory.GetFiles(fixture.Source).Length);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
