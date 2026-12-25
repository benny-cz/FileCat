using System.Text;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-47 and I-08 at the real terminal host, in a PTY: with <c>"navigation": "vi"</c> in the fixture's key file, hjkl,
/// gg/G and Ctrl+D/U move the panels, the viewer, disk usage and Find's results as a terminal sends them (plain bytes, 0x04
/// and 0x15); q closes the viewer and Help; : opens the palette, where :120 goes to line 120 in the viewer; ? opens Help on
/// the panels and searches backward in the viewer and in Help. Without the key file, : opens nothing and ? still opens Help.
/// </summary>
public sealed class TerminalViKeysPtyTests
{
    private const string CtrlD = "\u0004", CtrlU = "\u0015";

    /// <summary>The fixture's settings folder is its root: the key file goes beside src.</summary>
    private static void ViKeys(string source) =>
        File.WriteAllText(Path.Join(Path.GetDirectoryName(source)!, TerminalKeyOverrides.FileName), "{ \"navigation\": \"vi\" }");

    /// <summary>Whether the host wrote <paramref name="text"/> after <paramref name="mark"/>, within the time given.</summary>
    private static bool After(PrivateHostPty pty, int mark, string text, int seconds = 15) =>
        pty.WaitFor(output => output.Length > mark && output.IndexOf(text, mark, StringComparison.Ordinal) >= 0,
            TimeSpan.FromSeconds(seconds));

    private static string Numbered(int count)
    {
        var lines = new StringBuilder();
        for (int i = 1; i <= count; i++) lines.Append($"line {i:000}: ").Append(i % 50 == 0 ? "mark" : "words").Append('\n');
        return lines.ToString();
    }

    [Fact]
    public void The_real_host_takes_vi_keys_on_the_panels_in_the_viewer_and_in_Help()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        // .., aa/, f01..f30 and numbers.txt: f01 is row 2, so fNN is row NN + 1.
        using var pty = new PrivateHostPty(80, 24, source =>
        {
            ViKeys(source);
            Directory.CreateDirectory(Path.Join(source, "aa"));
            File.WriteAllText(Path.Join(source, "aa", "inside-aa.txt"), "aa");
            for (int i = 1; i <= 30; i++) File.WriteAllText(Path.Join(source, $"f{i:00}.txt"), $"content of f{i:00}");
            File.WriteAllText(Path.Join(source, "numbers.txt"), Numbered(300));
        });
        Assert.True(pty.WaitFor(output => output.Contains("f01.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)),
            pty.Printable);
        // j to aa/, l opens it, h goes back up.
        int mark = pty.Output.Length;
        pty.Keys("j", "l");
        Assert.True(After(pty, mark, "inside-aa.txt"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("h");
        Assert.True(After(pty, mark, "f01.txt"), pty.Printable);
        // gg, then j j to f01; F3 shows it; q closes the viewer.
        mark = pty.Output.Length;
        pty.Keys("g", "g", "j", "j", PrivateHostPty.F3);
        Assert.True(After(pty, mark, "content of f01"), pty.Printable);
        pty.Keys("q");
        // Ctrl+D twice and Ctrl+U once from the top: half of the 18 rows, row 9, which is f08.
        mark = pty.Output.Length;
        pty.Keys("g", "g", CtrlD, CtrlD, CtrlU, PrivateHostPty.F3);
        Assert.True(After(pty, mark, "content of f08"), pty.Printable);
        pty.Keys("q");

        // G is the end, numbers.txt. In the viewer (17 rows at 80x24) j and k move a line, G and gg go to the end and the
        // top, :120 goes to line 120, Ctrl+D and Ctrl+U move half a page, and l and h pan.
        mark = pty.Output.Length;
        pty.Keys("G", PrivateHostPty.F3);
        Assert.True(After(pty, mark, "line 001: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("j");
        Assert.True(After(pty, mark, "line 018: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("k");
        Assert.True(After(pty, mark, "line 001: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("G");
        Assert.True(After(pty, mark, "line 300: mark"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("g", "g");
        Assert.True(After(pty, mark, "line 001: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys(":");
        Assert.True(After(pty, mark, "VIEWER / COMMANDS"), pty.Printable);
        pty.Keys("1", "2", "0", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "Line 120 at byte"), pty.Printable);
        Assert.True(After(pty, mark, "line 120: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys(CtrlD);
        Assert.True(After(pty, mark, "line 144: words"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys(CtrlU);
        Assert.True(After(pty, mark, "line 120: words"), pty.Printable);
        mark = pty.Output.Length;
        // l pans; these lines are 15 characters, so the pan stops with the last one in view (L-48).
        pty.Keys("l");
        Assert.True(After(pty, mark, "pan +14"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("h");
        Assert.True(After(pty, mark, "line 120 at"), pty.Printable);
        // ? searches backward: from line 120, the mark on line 100.
        mark = pty.Output.Length;
        pty.Keys("?");
        Assert.True(After(pty, mark, "Find text backward"), pty.Printable);
        pty.Keys("m", "a", "r", "k", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "line 100:"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("q");
        Assert.True(After(pty, mark, "f30.txt"), pty.Printable);

        // ? opens Help on the panels; there j moves a row, ? searches backward, and q closes it.
        mark = pty.Output.Length;
        pty.Keys("?");
        Assert.True(After(pty, mark, "KEY ATLAS"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("j");
        Assert.True(After(pty, mark, "Key atlas 2-19 /"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("G", "?");
        Assert.True(After(pty, mark, "Find backward in Help"), pty.Printable);
        pty.Keys("s", "t", "o", "p", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "Found stop."), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("q");
        Assert.True(After(pty, mark, "f30.txt"), pty.Printable);

        // : on the panels is the Actions palette: typing filters it, and Enter runs the match.
        mark = pty.Output.Length;
        pty.Keys(":");
        Assert.True(After(pty, mark, "FILECAT / ACTIONS"), pty.Printable);
        pty.Keys("p", "r", "o", "p", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "PROPERTIES"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("q");
        Assert.True(After(pty, mark, "f30.txt"), pty.Printable);
    }

    [Fact]
    public void The_real_host_takes_vi_keys_in_disk_usage_and_in_Find_results()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        // big/, mid/ and small/ by size; each holds one x file Find lists.
        using var pty = new PrivateHostPty(80, 24, source =>
        {
            ViKeys(source);
            foreach (var (folder, size) in new[] { ("big", 64 * 1024), ("mid", 16 * 1024), ("small", 4 * 1024) })
            {
                Directory.CreateDirectory(Path.Join(source, folder));
                File.WriteAllBytes(Path.Join(source, folder, "x-" + folder + ".bin"), new byte[size]);
            }
        });
        Assert.True(pty.WaitFor(output => output.Contains("small/", StringComparison.Ordinal), TimeSpan.FromSeconds(30)),
            pty.Printable);
        int mark = pty.Output.Length;
        pty.Keys("D");
        Assert.True(After(pty, mark, "Done:"), pty.Printable);
        // j to mid/, l opens it; h back; G to small/, l; h; gg to big/, l.
        mark = pty.Output.Length;
        pty.Keys("j", "l");
        Assert.True(After(pty, mark, "x-mid.bin"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("h", "G", "l");
        Assert.True(After(pty, mark, "x-small.bin"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("h", "g", "g", "l");
        Assert.True(After(pty, mark, "x-big.bin"), pty.Printable);
        // Ctrl+D from big/: half a page, to the last row, small/.
        mark = pty.Output.Length;
        pty.Keys("h", "g", "g", CtrlD, "l");
        Assert.True(After(pty, mark, "x-small.bin"), pty.Printable);
        // : is disk usage's palette: "back" chooses its entry that returns to the panels.
        mark = pty.Output.Length;
        pty.Keys("h", ":");
        Assert.True(After(pty, mark, "DISK USAGE / COMMANDS"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("b", "a", "c", "k", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "ACTIVE"), pty.Printable);
        // D comes back to the analysis, and q returns to the panels, keeping it.
        mark = pty.Output.Length;
        pty.Keys("D");
        Assert.True(After(pty, mark, "DISK USAGE"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("q");
        Assert.True(After(pty, mark, "ACTIVE"), pty.Printable);

        // Find's results: F, the mask, then j, G, gg and Ctrl+D/U; Enter opens the chosen result.
        mark = pty.Output.Length;
        pty.Keys("F", CtrlU, "x", "-", "*", PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "3 found"), pty.Printable);
        pty.Keys("j", "G", "g", "g", CtrlD, CtrlU, "G");
        mark = pty.Output.Length;
        pty.Keys(PrivateHostPty.Enter);
        Assert.True(After(pty, mark, "Found "), pty.Printable);
    }

    [Fact]
    public void Without_the_key_file_colon_opens_nothing_and_question_mark_opens_Help()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "one.txt"), "one"));
        Assert.True(pty.WaitFor(output => output.Contains("one.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)),
            pty.Printable);
        pty.Keys(":", "j", "l");
        Thread.Sleep(500);
        Assert.DoesNotContain("FILECAT / ACTIONS", pty.Output, StringComparison.Ordinal);
        int mark = pty.Output.Length;
        pty.Keys("?");
        Assert.True(After(pty, mark, "KEY ATLAS"), pty.Printable);
        mark = pty.Output.Length;
        pty.Keys("?");
        Assert.True(After(pty, mark, "Find backward in Help"), pty.Printable);
    }
}
