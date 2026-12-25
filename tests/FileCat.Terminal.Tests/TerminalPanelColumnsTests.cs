using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Panel density (M-33, M-34): at 80×24 both panels show sizes and times, no width from 60 to 200 columns loses a column,
/// Alt+T cycles the listing modes, the marks row totals the marked files exactly, and Ctrl+Space counts a folder's size
/// into the Size column and the total.
/// </summary>
public sealed class TerminalPanelColumnsTests
{
    private static string Row(string frame, int row) => frame.Split('\n')[row];

    private static string LineWith(string frame, string text) =>
        frame.Split('\n').First(line => line.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void A_long_name_keeps_its_start_and_extension_around_a_cut_mark_in_39_column_panels()
    {
        // A name too long for its cell is cut in its middle with the cut mark, keeping its extension (M-67).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("panel-long-name");
        string name = "report-" + new string('x', 83) + "-final.pdf";
        Assert.Equal(100, name.Length);
        File.WriteAllText(Path.Join(fixture.Source, name), "pdf");
        fixture.Start();
        Assert.True(fixture.WaitListed("report-"), fixture.Frame());
        // At 80 columns each panel is 39 columns wide; the left one lists the name.
        string row = fixture.Frame(80, 24).Split('\n').First(line => line.Contains("report-", StringComparison.Ordinal));
        string left = row[..39];
        Assert.Contains("report-x", left, StringComparison.Ordinal);
        Assert.Contains(TerminalText.CutMark + "x", left, StringComparison.Ordinal);
        Assert.Contains("x-final.pdf", left, StringComparison.Ordinal);
        Assert.DoesNotContain("...", left, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_panels_show_sizes_and_times_at_80_columns_no_width_loses_a_column_and_alt_t_cycles_the_listing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("columns");
        File.WriteAllBytes(Path.Join(fixture.Source, "a.txt"), new byte[1000]);
        string old = Path.Join(fixture.Source, "old.txt");
        File.WriteAllBytes(old, new byte[2048]);
        File.SetLastWriteTimeUtc(old, new DateTime(2020, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        File.WriteAllBytes(Path.Join(fixture.Destination, "b.txt"), new byte[3000]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("old.txt", StringComparison.Ordinal) &&
            frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());

        string panels = fixture.Frame(80, 24);
        Assert.Contains("Size", Row(panels, 2)[..39], StringComparison.Ordinal);
        Assert.Contains("Time", Row(panels, 2)[..39], StringComparison.Ordinal);
        Assert.Contains("Size", Row(panels, 2)[40..], StringComparison.Ordinal);
        Assert.Contains("Time", Row(panels, 2)[40..], StringComparison.Ordinal);
        string a = LineWith(panels, "a.txt")[..39];
        Assert.Contains("1.0K", a, StringComparison.Ordinal);
        Assert.Matches(@"\d\d:\d\d", a);
        Assert.Contains("2020", LineWith(panels, "old.txt")[..39], StringComparison.Ordinal);
        Assert.Contains("2.9K", LineWith(panels, "b.txt")[40..], StringComparison.Ordinal);

        // Every width from 60 to 200 columns: a column, once shown, stays shown.
        bool sizes = false, times = false;
        for (int width = 60; width <= 200; width++)
        {
            string header = Row(fixture.Frame(width, 24), 2);
            bool size = header.Contains("Size", StringComparison.Ordinal);
            bool time = header.Contains("Time", StringComparison.Ordinal) || header.Contains("Modified", StringComparison.Ordinal);
            Assert.True(size || !sizes, $"The Size column went away at {width} columns: {header}");
            Assert.True(time || !times, $"The time column went away at {width} columns: {header}");
            sizes |= size;
            times |= time;
        }
        Assert.True(sizes && times);

        // Alt+T: long (mode), brief (names only), and full again; the other panel keeps its listing.
        fixture.Key("T", KeyMods.Alt);
        string longListing = fixture.Frame(80, 24);
        Assert.Contains("Mode", Row(longListing, 2)[..39], StringComparison.Ordinal);
        Assert.Contains("Listing: long", longListing, StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => LineWith(fixture.Frame(80, 24), "a.txt")[..39].Contains("-rw", StringComparison.Ordinal)),
            fixture.Frame(80, 24));
        fixture.Key("T", KeyMods.Alt);
        string brief = fixture.Frame(80, 24);
        Assert.DoesNotContain("Size", Row(brief, 2)[..39], StringComparison.Ordinal);
        Assert.Contains("Size", Row(brief, 2)[40..], StringComparison.Ordinal);
        fixture.Key("T", KeyMods.Alt);
        Assert.Contains("Size", Row(fixture.Frame(80, 24), 2)[..39], StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_times_show_the_time_today_the_day_within_half_a_year_and_the_year_otherwise()
    {
        var now = new DateTime(2026, 12, 8, 22, 52, 0, DateTimeKind.Local);
        Assert.Equal("21:05", LocalTerminalSession.CompactTimeText(new DateTime(2026, 12, 8, 21, 5, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("Dec 07", LocalTerminalSession.CompactTimeText(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("Jul 01", LocalTerminalSession.CompactTimeText(new DateTime(2026, 7, 1, 9, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("2025", LocalTerminalSession.CompactTimeText(new DateTime(2025, 12, 1, 9, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("2027", LocalTerminalSession.CompactTimeText(new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("", LocalTerminalSession.CompactTimeText(null, now));
    }

    [Fact]
    public void The_marks_row_totals_the_marked_files_and_a_counted_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("marks-total");
        for (int i = 0; i < 60; i++) File.WriteAllBytes(Path.Join(fixture.Source, $"file{i:00}.bin"), new byte[1000]);
        string data = Path.Join(fixture.Source, "data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Join(data, "one.bin"), new byte[3000]);
        File.WriteAllBytes(Path.Join(data, "two.bin"), new byte[2000]);
        fixture.Start();
        Assert.True(fixture.WaitListed("data/"), fixture.Frame());

        // + marks every file the mask * matches: 60 of 1,000 bytes.
        fixture.Type("+");
        Assert.Contains("Mark files >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 60 marked, 60,000 bytes", StringComparison.Ordinal)), fixture.Frame());

        // A marked folder not counted yet is named; Ctrl+Space counts it into its Size column and the total.
        fixture.Key("Home");
        fixture.Key("Down");
        Assert.StartsWith(">", LineWith(fixture.Frame(), "data/"), StringComparison.Ordinal);
        fixture.Key("Space");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 61 marked, 60,000 bytes +1 folder", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Space", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 61 marked, 65,000 bytes", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("4.9K", LineWith(fixture.Frame(), "data/")[..39], StringComparison.Ordinal);
        Assert.Contains("Counted 1 folder.", fixture.Frame(120, 24), StringComparison.Ordinal);
    }
}
