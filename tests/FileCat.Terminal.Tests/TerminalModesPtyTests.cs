using System.Diagnostics;
using System.Text;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-66 at the real terminal host, in a PTY: the modes go out before the first frame and come back as found at exit, a
/// shell handoff and its return; a reply split by a pause types nothing; the width probe's answer switches the lists to
/// escapes; and leaving while the terminal may still answer waits, saying so.
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalModesPtyTests
{
    private static readonly string Esc = ((char)0x1B).ToString();
    private static readonly string F10 = Esc + "[21~";

    private static readonly string FirstStart =
        TerminalModes.AutowrapQuery + TerminalModes.GraphemeQuery + TerminalModes.NumericKeypad +
        TerminalModes.ExplicitBidi + TerminalModes.AutowrapOff;

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    [Fact]
    public void The_modes_go_out_before_the_first_frame_and_come_back_as_the_terminal_had_them()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"));
        Assert.True(pty.WaitFor(output => output.Contains(FirstStart, StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        // The terminal answers at once: autowrap was off; mode 2027 is there, switched off. FileCat switches it on.
        pty.Keys(Esc + "[?7;2$y", Esc + "[?2027;2$y");
        Assert.True(pty.WaitFor(output => output.Contains(TerminalModes.GraphemesOn, StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
            pty.Printable);
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        Assert.True(pty.Output.IndexOf(FirstStart, StringComparison.Ordinal) < pty.Output.IndexOf("a.txt", StringComparison.Ordinal),
            pty.Printable);
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
        string output = pty.Output;
        int end = output.LastIndexOf(TerminalModes.ImplicitBidi, StringComparison.Ordinal);
        Assert.True(end > output.IndexOf(TerminalModes.GraphemesOn, StringComparison.Ordinal), pty.Printable);
        Assert.Contains(TerminalModes.GraphemesOff, output[end..], StringComparison.Ordinal);
        // Autowrap was off when FileCat started, so FileCat never turns it on.
        Assert.DoesNotContain(TerminalModes.AutowrapOn, output, StringComparison.Ordinal);
        Assert.Equal(1, Count(output, TerminalModes.AutowrapQuery));
    }

    [Fact]
    public void Without_answers_autowrap_comes_back_on_a_split_reply_types_nothing_and_leaving_waits()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"));
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        // A reply split by a pause: without the guard its tail would type '?', which opens Help, then "7;2$y". Read as an
        // answer it would say autowrap was off, and FileCat would leave it off at exit.
        pty.Keys(Esc + "[", "?7;2$y");
        // F10 while the guard lasts: the screen says it waits, then quits.
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
        string output = pty.Output;
        Assert.DoesNotContain("KEY ATLAS", output, StringComparison.Ordinal);
        Assert.Contains("Waiting for the terminal's replies", output, StringComparison.Ordinal);
        // The answer came in parts, so it is not read: autowrap is turned on again, as when no answer comes.
        int end = output.LastIndexOf(TerminalModes.ImplicitBidi, StringComparison.Ordinal);
        Assert.True(end >= 0, pty.Printable);
        Assert.StartsWith(TerminalModes.ImplicitBidi + TerminalModes.AutowrapOn, output[end..], StringComparison.Ordinal);
    }

    [Fact]
    public void The_width_probe_answer_switches_names_in_lists_to_escapes()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "café.txt"), "a"));
        // The output is read one character per byte: the probe's é is its two UTF-8 bytes.
        string probe = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(TerminalModes.WidthProbe));
        Assert.True(pty.WaitFor(output => output.Contains(probe, StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        pty.Keys(Esc + "[2;3R");
        Assert.True(pty.WaitFor(output => output.Contains(@"caf\u{E9}.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
            pty.Printable);
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
    }

    [Fact]
    public void Without_a_locale_FILECAT_CHARSET_utf8_shows_names_as_themselves()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        string name = "caf" + (char)0xE9 + ".txt";
        var unset = new Dictionary<string, string> { ["LANG"] = "", ["LC_ALL"] = "", ["LC_CTYPE"] = "" };
        using (var plain = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, name), "a"), unset))
        {
            // No locale: ASCII, and the name's é as its escape.
            Assert.True(plain.WaitFor(output => output.Contains("caf" + (char)0x5C + "u{E9}.txt", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30)), plain.Printable);
            plain.Keys(F10);
            Assert.True(plain.WaitForExit(TimeSpan.FromSeconds(30)), plain.Printable);
        }
        var chosen = new Dictionary<string, string>(unset) { ["FILECAT_CHARSET"] = "utf-8" };
        using var utf8 = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, name), "a"), chosen);
        // The output is read one character per byte: the name's é is its two UTF-8 bytes.
        string bytes = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(name));
        Assert.True(utf8.WaitFor(output => output.Contains(bytes, StringComparison.Ordinal), TimeSpan.FromSeconds(30)), utf8.Printable);
        Assert.DoesNotContain("u{E9}", utf8.Output, StringComparison.Ordinal);
        utf8.Keys(F10);
        Assert.True(utf8.WaitForExit(TimeSpan.FromSeconds(30)), utf8.Printable);
    }

    [Fact]
    public void An_editor_handoff_restores_the_modes_and_the_return_sets_them_again()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        var editor = new Dictionary<string, string> { ["VISUAL"] = "/bin/true", ["EDITOR"] = "/bin/true" };
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"), editor);
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        pty.Keys(PrivateHostPty.End);
        int before = pty.Output.Length;
        pty.Keys(Esc + "[14~");
        Assert.True(pty.WaitFor(output => output.Length > before && After(output, before,
            TerminalModes.ImplicitBidi + TerminalModes.AutowrapOn, TerminalModes.ExplicitBidi + TerminalModes.AutowrapOff),
            TimeSpan.FromSeconds(20)), pty.Printable);
        Assert.Equal(1, Count(pty.Output, TerminalModes.AutowrapQuery));
        // The return opened the reply guard again (review round 2): a reply split right after it types nothing, where its
        // '?' would open Help.
        int returned = pty.Output.Length;
        SplitReply(pty);
        Assert.DoesNotContain("KEY ATLAS", pty.Output[returned..], StringComparison.Ordinal);
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
    }

    /// <summary>Sends a signal to the host started for <paramref name="fixture"/>: its command line names that folder.</summary>
    private static bool Signal(string fixture, string signal)
    {
        using var find = Process.Start(new ProcessStartInfo("pgrep") { ArgumentList = { "-f", fixture }, RedirectStandardOutput = true, UseShellExecute = false })!;
        string found = find.StandardOutput.ReadToEnd();
        find.WaitForExit();
        if (found.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is not { } pid) return false;
        using var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-" + signal, pid.Trim() }, UseShellExecute = false })!;
        kill.WaitForExit();
        return kill.ExitCode == 0;
    }

    /// <summary>A DECRQM reply split after its CSI, the rest a moment later: Esc [ then ?7;2$y, whose '?' opens Help as a key.</summary>
    private static void SplitReply(PrivateHostPty pty)
    {
        pty.Keys(Esc + "[");
        Thread.Sleep(300);
        pty.Keys("?7;2$y");
        Thread.Sleep(700);
    }

    [Fact]
    public void A_suspend_restores_the_modes_and_fg_sets_them_again()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        if (!File.Exists("/bin/bash")) { Assert.Skip("The suspend test runs the host as a bash job."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"), jobControlShell: true);
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        int before = pty.Output.Length;
        // Z suspends FileCat on the panels; bash then stops the job.
        pty.Keys("z");
        Assert.True(pty.WaitFor(output => output.Length > before &&
            output[before..].Contains(TerminalModes.ImplicitBidi + TerminalModes.AutowrapOn, StringComparison.Ordinal),
            TimeSpan.FromSeconds(20)), pty.Printable);
        int suspended = pty.Output.Length;
        pty.Keys("fg\r");
        Assert.True(pty.WaitFor(output => output.Length > suspended &&
            output[suspended..].Contains(TerminalModes.ExplicitBidi + TerminalModes.AutowrapOff, StringComparison.Ordinal),
            TimeSpan.FromSeconds(20)), pty.Printable);
        Assert.Equal(1, Count(pty.Output, TerminalModes.AutowrapQuery));
        // fg opened the reply guard again (review round 2): a reply split right after it types nothing.
        int resumed = pty.Output.Length;
        SplitReply(pty);
        Assert.DoesNotContain("KEY ATLAS", pty.Output[resumed..], StringComparison.Ordinal);
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        pty.Keys(F10);
        Assert.True(pty.WaitFor(output => output.Length > suspended &&
            output.LastIndexOf(TerminalModes.ImplicitBidi, StringComparison.Ordinal) > output.LastIndexOf(TerminalModes.ExplicitBidi, StringComparison.Ordinal),
            TimeSpan.FromSeconds(30)), pty.Printable);
    }

    [Fact]
    public void A_sigterm_replaces_a_suspend_that_waits_for_the_reply_guard()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        if (!File.Exists("/bin/bash")) { Assert.Skip("The suspend test runs the host as a bash job."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"), jobControlShell: true);
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        // Z while the guard still reads replies waits for it, with keys dropped (M-66); SIGTERM meanwhile ends FileCat
        // instead (infra round 1, #10): the host ends with its modes restored, and bash reports no stopped job.
        int before = pty.Output.Length;
        pty.Keys("z");
        Thread.Sleep(200);
        Assert.True(Signal(pty.Fixture, "TERM"), "The host process was not found.");
        Assert.True(pty.WaitFor(output => output.Length > before &&
            output[before..].Contains(TerminalModes.ImplicitBidi + TerminalModes.AutowrapOn, StringComparison.Ordinal),
            TimeSpan.FromSeconds(20)), pty.Printable);
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 1000);
        Assert.DoesNotContain("Stopped", pty.Output[before..], StringComparison.Ordinal);
    }

    /// <summary>Whether <paramref name="first"/> and then <paramref name="second"/> follow position <paramref name="from"/>.</summary>
    private static bool After(string output, int from, string first, string second)
    {
        int at = output.IndexOf(first, from, StringComparison.Ordinal);
        return at >= 0 && output.IndexOf(second, at + first.Length, StringComparison.Ordinal) >= 0;
    }

    [Fact]
    public void Normalization_twins_reach_the_terminal_as_two_different_names()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        string nfc = "caf" + (char)0xE9 + ".txt", nfd = "cafe" + (char)0x301 + ".txt";
        using var pty = new PrivateHostPty(100, 24, source =>
        {
            File.WriteAllText(Path.Join(source, nfc), "a");
            File.WriteAllText(Path.Join(source, nfd), "b");
        });
        // Terminal.Gui normalizes every cell to NFC, so the twins are told apart by their escapes, in the bytes themselves.
        Assert.True(pty.WaitFor(output => output.Contains("caf" + (char)0x5C + "u{E9}.txt", StringComparison.Ordinal) &&
            output.Contains("cafe" + (char)0x5C + "u{301}.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
    }

    [Fact]
    public void A_shell_handoff_restores_the_modes_and_the_return_sets_them_again_without_asking()
    {
        if (!PrivateHostPty.Available) { Assert.Skip("The PTY tests use util-linux script."); return; }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, "a.txt"), "a"));
        Assert.True(pty.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        // Past the guard, Ctrl+O hands the terminal to the shell at once.
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        int before = pty.Output.Length;
        pty.Keys(((char)0x0F).ToString());
        Assert.True(pty.WaitFor(output => output.Length > before &&
            output[before..].Contains(TerminalModes.ImplicitBidi + TerminalModes.AutowrapOn, StringComparison.Ordinal), TimeSpan.FromSeconds(15)),
            pty.Printable);
        // The shell reads what is typed once it shows its prompt; until then FileCat still closes its screen and may take it.
        Assert.True(pty.WaitFor(output => output.EndsWith("$ ", StringComparison.Ordinal) || output.EndsWith("# ", StringComparison.Ordinal),
            TimeSpan.FromSeconds(15)), pty.Printable);
        int handedOver = pty.Output.Length;
        pty.Keys("exit\r");
        Assert.True(pty.WaitFor(output => output.Length > handedOver &&
            output[handedOver..].Contains(TerminalModes.ExplicitBidi + TerminalModes.AutowrapOff, StringComparison.Ordinal) &&
            output[handedOver..].Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(15)), pty.Printable);
        // The questions went out once, at the first start.
        Assert.Equal(1, Count(pty.Output, TerminalModes.AutowrapQuery));
        Assert.Equal(1, Count(pty.Output, TerminalModes.GraphemeQuery));
        Thread.Sleep(TerminalReplyGuard.WindowMilliseconds + 500);
        pty.Keys(F10);
        Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
    }
}
