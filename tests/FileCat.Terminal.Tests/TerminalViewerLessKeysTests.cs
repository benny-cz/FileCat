using System.Diagnostics;
using System.Text;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The viewer as a pager (M-35): less's keys move it as less does and are case-sensitive, : opens the go-to prompt, -S wraps
/// long lines and -N hides the line numbers, and F follows lines appended to the file within a second.
/// </summary>
public sealed class TerminalViewerLessKeysTests
{
    /// <summary>Numbered lines; every 50th says "mark", so searches have hits to step through.</summary>
    private static string Numbered(int count)
    {
        var lines = new StringBuilder();
        for (int i = 1; i <= count; i++)
            lines.Append($"line {i:000}: ").Append(i % 50 == 0 ? "mark" : "the quick brown fox").Append('\n');
        return lines.ToString();
    }

    private static string Row(string frame, int row) => frame.Split('\n')[row];

    /// <summary>The viewer's first content row, below its title, path, status and rule rows.</summary>
    private static string Top(TerminalSessionFixture fixture) => Row(fixture.Frame(), 4);

    private static void WaitTop(TerminalSessionFixture fixture, int line) =>
        Assert.True(fixture.WaitFor(frame => Row(frame, 4).Contains($"line {line:000}:", StringComparison.Ordinal)), fixture.Frame());

    private static void Open(TerminalSessionFixture fixture, string name, string content)
    {
        File.WriteAllText(Path.Join(fixture.Source, name), content);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(name, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            Row(frame, 4).Length > 0 && !frame.Contains("Loading", StringComparison.Ordinal)), fixture.Frame());
    }

    private static bool Viewing(string frame) => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal);

    [Fact]
    public void Less_keys_move_the_viewer_and_colon_opens_the_go_to_prompt()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("less-keys");
        Open(fixture, "notes.txt", Numbered(300));
        WaitTop(fixture, 1);
        // A line at a time: j and e down, k and y up.
        fixture.Type("j"); WaitTop(fixture, 2);
        fixture.Type("e"); WaitTop(fixture, 3);
        fixture.Type("k"); WaitTop(fixture, 2);
        fixture.Type("y"); WaitTop(fixture, 1);
        // A page is 18 rows at 80x24 (the status row joined the header, L-33): Space and f forward, b back.
        fixture.Type(" "); WaitTop(fixture, 19);
        fixture.Type("b"); WaitTop(fixture, 1);
        fixture.Key("Space"); WaitTop(fixture, 19);
        fixture.Type("f"); WaitTop(fixture, 37);
        fixture.Type("b"); WaitTop(fixture, 19);
        fixture.Type("b"); WaitTop(fixture, 1);
        // Half a page: d and u.
        fixture.Type("d"); WaitTop(fixture, 10);
        fixture.Type("u"); WaitTop(fixture, 1);
        // Letters are case-sensitive: G is the end, g the top.
        fixture.Type("G"); WaitTop(fixture, 283);
        Assert.Contains("line 300:", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("g"); WaitTop(fixture, 1);
        // / finds forward from the top line; n finds the next, N and p the previous.
        fixture.Type("/");
        fixture.Type("mark");
        fixture.Key("Enter");
        WaitTop(fixture, 50);
        Assert.Contains("n next   N previous", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("n"); WaitTop(fixture, 100);
        fixture.Type("n"); WaitTop(fixture, 150);
        fixture.Type("N"); WaitTop(fixture, 100);
        fixture.Type("p"); WaitTop(fixture, 50);
        // ? finds backward from the top line; n then goes on backward and N forward, as in less.
        fixture.Type("G"); WaitTop(fixture, 283);
        fixture.Type("?");
        Assert.Contains("Find text backward >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("mark");
        fixture.Key("Enter");
        WaitTop(fixture, 250);
        Assert.Contains("n previous   N next", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("n"); WaitTop(fixture, 200);
        fixture.Type("N"); WaitTop(fixture, 250);
        // : opens the go-to prompt, which g opened before.
        fixture.Type(":");
        Assert.Contains("Go to line / @byte / 0xhex >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("120");
        fixture.Key("Enter");
        WaitTop(fixture, 120);
        Assert.StartsWith("     120 │ line 120:", Top(fixture), StringComparison.Ordinal);
        // -N hides the line numbers, and shows them again.
        fixture.Type("-");
        fixture.Type("N");
        Assert.StartsWith("line 120:", Top(fixture), StringComparison.Ordinal);
        fixture.Type("-");
        fixture.Type("N");
        Assert.StartsWith("     120 │ line 120:", Top(fixture), StringComparison.Ordinal);
        // q closes the viewer; Q, a command letter, does too.
        fixture.Type("q");
        Assert.True(fixture.WaitFor(frame => !Viewing(frame)), fixture.Frame());
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(Viewing), fixture.Frame());
        fixture.Type("Q");
        Assert.True(fixture.WaitFor(frame => !Viewing(frame)), fixture.Frame());
        // ? still opens Help on the panels (H-14).
        fixture.Type("?");
        Assert.Contains("KEY ATLAS", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Wrap_mode_shows_long_lines_on_further_rows_and_pages_through_a_line_longer_than_the_screen()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("less-wrap");
        // Six-character blocks that name their place, so every part of the 3000-character line is recognizable.
        string longLine = string.Concat(Enumerable.Range(0, 500).Select(i => $"<{i:0000}>"));
        string medium = new('m', 100);
        Open(fixture, "long.txt", "first\n" + medium + "\n" + longLine + "\n");
        // Wrapped (-S), a row holds 69 characters beside the gutter; a line's further rows leave the gutter blank.
        fixture.Type("-");
        fixture.Type("S");
        string page = fixture.Frame();
        Assert.Contains("wrapped", Row(page, 2), StringComparison.Ordinal);
        Assert.Equal("       1 │ first", Row(page, 4));
        Assert.Equal("       2 │ " + medium[..69], Row(page, 5));
        Assert.Equal("         │ " + medium[69..], Row(page, 6));
        Assert.Equal("       3 │ " + longLine[..69], Row(page, 7));
        // The long line fills the rows left (15 of 18) and goes on on the next page.
        Assert.Equal("         │ " + longLine.Substring(13 * 69, 69), Row(page, 20));
        // Nothing pans while lines wrap.
        fixture.Key("Right");
        Assert.DoesNotContain("pan +", Row(fixture.Frame(), 2), StringComparison.Ordinal);
        fixture.Type(" ");
        page = fixture.Frame();
        Assert.Equal("       + │ " + longLine.Substring(15 * 69, 69), Row(page, 4));
        Assert.Equal("         │ " + longLine.Substring(31 * 69, 69), Row(page, 20));
        // G shows the end of the last line, b a screen of rows back within it, and again to the top.
        fixture.Type("G");
        page = fixture.Frame();
        Assert.Equal("       + │ " + longLine.Substring(3000 - 18 * 69, 69), Row(page, 4));
        Assert.Equal("         │ " + longLine[(3000 - 69)..], Row(page, 21));
        fixture.Type("b");
        Assert.Equal("       + │ " + longLine.Substring(3000 - 36 * 69, 69), Row(fixture.Frame(), 4));
        fixture.Type("b");
        Assert.Equal("       1 │ first", Row(fixture.Frame(), 4));
        // Without line numbers, a row is the screen's width.
        fixture.Type("-");
        fixture.Type("N");
        page = fixture.Frame();
        Assert.Equal("first", Row(page, 4));
        Assert.Equal(medium[..80], Row(page, 5));
        Assert.Equal(medium[80..], Row(page, 6));
        // -S again pans long lines instead.
        fixture.Type("-");
        fixture.Type("S");
        fixture.Key("Right");
        Assert.Contains("pan +16", Row(fixture.Frame(), 2), StringComparison.Ordinal);
    }

    [Fact]
    public void F_follows_lines_appended_to_the_file_within_a_second_until_a_key_is_pressed()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("less-follow");
        Open(fixture, "growing.log", Numbered(40));
        string path = Path.Join(fixture.Source, "growing.log");
        WaitTop(fixture, 1);
        // F shows the last screen at once (lines 23 to 40), then each line appended.
        fixture.Type("F");
        WaitTop(fixture, 23);
        Assert.Contains("Following the end", fixture.Frame(), StringComparison.Ordinal);
        File.AppendAllText(path, "line 041: appended\n");
        var clock = Stopwatch.StartNew();
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame().Contains("line 041: appended", StringComparison.Ordinal),
            TimeSpan.FromSeconds(1)), fixture.Frame());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), clock.Elapsed.ToString());
        WaitTop(fixture, 24);
        // Esc only stops following: the viewer stays open, and a line appended then is not followed.
        fixture.Key("Escape");
        string stopped = fixture.Frame();
        Assert.True(Viewing(stopped), stopped);
        Assert.Contains("Stopped following the end.", stopped, StringComparison.Ordinal);
        File.AppendAllText(path, "line 042: after the stop\n");
        Thread.Sleep(800);
        Assert.DoesNotContain("line 042", fixture.Frame(), StringComparison.Ordinal);
        // F again shows it; any other key stops following and then acts (k moves up a line).
        fixture.Type("F");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame().Contains("line 042: after the stop", StringComparison.Ordinal),
            TimeSpan.FromSeconds(1)), fixture.Frame());
        WaitTop(fixture, 25);
        fixture.Type("k");
        WaitTop(fixture, 24);
        File.AppendAllText(path, "line 043: not followed\n");
        Thread.Sleep(800);
        Assert.Contains("line 024:", Top(fixture), StringComparison.Ordinal);
    }
}
