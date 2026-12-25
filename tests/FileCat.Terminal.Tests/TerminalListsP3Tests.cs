using System.Text.RegularExpressions;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings in the file buffer, Properties and Operations: a completed move empties the cut buffer (L-49), A shows the
/// focused item when the only mark is hidden (L-53), job details page by the rows they show (L-55), and Operations names
/// every key on two rows and pages its list (L-56).
/// </summary>
public sealed partial class TerminalListsP3Tests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    [Fact]
    public void A_completed_move_from_the_cut_buffer_empties_it_and_a_copy_buffer_stays()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-move-clears");
        string moved = Path.Join(fixture.Source, "move.bin"), copied = Path.Join(fixture.Source, "copy.bin");
        File.WriteAllBytes(moved, "move me"u8.ToArray());
        File.WriteAllBytes(copied, "copy me"u8.ToArray());
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("move.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End"); // move.bin
        fixture.Key("X", KeyMods.Ctrl);
        fixture.Key("Tab");
        fixture.Key("B");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains("Move 1 item", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "move.bin")) && !File.Exists(moved)),
            fixture.Frame());
        // The items were moved: a second B has nothing to paste, and reviews no move of items that are gone.
        fixture.Key("B");
        Assert.Contains("clipboard is empty", session.StatusForTests, StringComparison.Ordinal);
        Assert.DoesNotContain("F8 Start", fixture.Frame(), StringComparison.Ordinal);
        Assert.Single(fixture.Journals());

        // A copied buffer stays after its paste: B reviews another copy of the same item.
        fixture.Key("Tab");
        fixture.Key("Home");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("copy.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("C", KeyMods.Ctrl);
        Assert.Contains("1 item to copy", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("Tab");
        fixture.Key("B");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "copy.bin"))), fixture.Frame());
        fixture.Key("B");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
    }

    [Fact]
    public void A_shows_the_focused_item_when_the_only_mark_is_hidden_by_the_filter()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("properties-hidden-mark");
        File.WriteAllText(Path.Join(fixture.Source, "alpha.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "beta.txt"), "b");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("beta.txt", StringComparison.Ordinal)),
            fixture.Frame());
        // alpha.txt is marked, then the filter hides it: beta.txt is focused, and the only mark is out of sight.
        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Contains("\"alpha.txt\"", StringComparison.Ordinal); i++) fixture.Key("Down");
        Assert.Contains("\"alpha.txt\"", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Space");
        Assert.Contains("1 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("/");
        fixture.Type("beta");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 hidden by filter", StringComparison.Ordinal) &&
            !frame.Contains("alpha.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES", StringComparison.Ordinal)), fixture.Frame());
        string properties = fixture.Frame();
        Assert.Contains("beta.txt", Rows(properties)[1], StringComparison.Ordinal);
        Assert.DoesNotContain("alpha.txt", properties, StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [GeneratedRegex(@"^([> ]) (\d+)\. ")]
    private static partial Regex RootRow();

    [Fact]
    public void Job_details_page_by_the_rows_they_show_so_no_root_is_skipped()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("details-paging");
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Join(fixture.Source, $"root-{i:D2}.bin"), i.ToString());
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("root-00.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "root-29.bin"))), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("D");
        foreach ((int width, int height) in new[] { (80, 24), (60, 18), (100, 30) })
        {
            fixture.Key("Home");
            var shown = Rows(fixture.Frame(width, height)).Select(row => RootRow().Match(row)).Where(match => match.Success).ToList();
            Assert.Equal("1", Assert.Single(shown, match => match.Groups[1].Value == ">").Groups[2].Value);
            int last = shown.Max(match => int.Parse(match.Groups[2].Value));
            // PgDn selects the first root the page did not show; every root is seen while paging.
            fixture.Key("PageDown");
            var after = Rows(fixture.Frame(width, height)).Select(row => RootRow().Match(row)).Where(match => match.Success).ToList();
            Assert.Equal((last + 1).ToString(), Assert.Single(after, match => match.Groups[1].Value == ">").Groups[2].Value);
            fixture.Key("PageUp");
            Assert.Contains(Rows(fixture.Frame(width, height)), row => row.StartsWith("> 1. ", StringComparison.Ordinal));
        }
        fixture.Key("Escape");
        fixture.Key("Escape");
    }

    [Fact]
    public void Operations_names_every_key_on_two_rows_where_one_is_short()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operations-two-key-rows");
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), new byte[8 << 20]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)), fixture.Frame());
        // A finished job first, so Operations lists two and offers Up/Down, as it does once work piles up.
        fixture.Key("T");
        session.OnPaste("first.txt");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, "first.txt"))), fixture.Frame());
        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Contains("\"large.bin\"", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 MiB/s", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.Jobs.Any(job => job.State == JobState.Running); },
            TimeSpan.FromSeconds(10)), fixture.Frame());
        fixture.Key("F12");
        foreach ((int width, int height) in new[] { (80, 24), (60, 18) })
        {
            string[] rows = Rows(fixture.Frame(width, height));
            string keys = rows[^2].TrimEnd() + "\n" + rows[^1].TrimEnd();
            // Y and E were lost at 80 columns, and U, I, Y and E at 60; "I" opens interrupted-job evidence.
            foreach (string pair in new[] { "Up/Down Choose", "D Details", "P Pause", "C Cancel", "I Interrupted", "E Edits",
                "Y Hex recovery", "Esc Back" })
                Assert.Contains(pair, keys, StringComparison.Ordinal);
            Assert.DoesNotContain("I Jobs", keys, StringComparison.Ordinal);
            Assert.All(rows[^2..], row => Assert.True(TerminalText.Width(row.TrimEnd()) <= width, row));
        }
        fixture.Key("Escape");
        session.Jobs.First(job => job.State == JobState.Running).Cancel();
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
    }

    [Fact]
    public void Operations_pages_a_long_job_list_and_shows_the_position()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operations-paging");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        const int count = 12;
        for (int i = 0; i < count; i++)
        {
            fixture.Key("T");
            session.OnPaste($"made-{i:D2}.txt");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Enter");
            Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, $"made-{i:D2}.txt"))), fixture.Frame());
        }
        Assert.Equal(count, session.Jobs.Count);
        fixture.Key("F12");
        fixture.Key("Home");
        string first = fixture.Frame(60, 18);
        Assert.EndsWith($"1/{count}", Rows(first)[0].TrimEnd(), StringComparison.Ordinal);
        Assert.Contains("PgUp/PgDn Page", first, StringComparison.Ordinal);
        fixture.Key("PageDown");
        string paged = fixture.Frame(60, 18);
        string[] rows = Rows(paged);
        string position = rows[0].TrimEnd()[(rows[0].TrimEnd().LastIndexOf(' ') + 1)..];
        int at = int.Parse(position.Split('/')[0]);
        Assert.True(at > 1 && at <= count, paged);
        // The row PgDn selected is the first one the page did not show.
        var selected = session.Jobs[at - 1];
        Assert.Contains(rows, row => row.StartsWith("> " + selected.ShortId, StringComparison.Ordinal));
        Assert.DoesNotContain(Rows(first), row => row.Contains(selected.ShortId + " ", StringComparison.Ordinal));
        fixture.Key("PageUp");
        Assert.EndsWith($"1/{count}", Rows(fixture.Frame(60, 18))[0].TrimEnd(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }
}
