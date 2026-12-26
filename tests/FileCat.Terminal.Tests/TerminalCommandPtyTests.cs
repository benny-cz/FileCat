using System.Text.RegularExpressions;

namespace FileCat.Terminal.Tests;

[Collection(PrivateHostPty.Collection)]
public sealed class TerminalCommandPtyTests
{
    [Fact]
    public void Replacing_the_reviewed_working_folder_with_the_same_spelling_does_not_start_the_child()
    {
        if (!PrivateHostPty.CommandAvailable) { Assert.Skip("The PTY fixture requires Linux or macOS script."); return; }
        using var pty = new PrivateHostPty(60, 18, folder => File.WriteAllText(Path.Join(folder, "note.txt"), "retained source"));
        Assert.True(pty.WaitFor(output => output.Contains("note.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(15)));
        pty.Keys("!", "echo child > marker.txt", PrivateHostPty.Enter);
        Assert.True(pty.WaitFor(output => output.Contains("Run reviewed command", StringComparison.Ordinal), TimeSpan.FromSeconds(8)));
        string retained = pty.Source + "-retained";
        Directory.Move(pty.Source, retained);
        Directory.CreateDirectory(pty.Source);
        pty.Keys("r");
        Assert.True(pty.WaitFor(output =>
        {
            string text = Regex.Replace(output[^Math.Min(2400, output.Length)..], "\u001b\\[[0-9;]*m", "");
            return text.Contains("folder was replaced", StringComparison.Ordinal) || text.Contains("selection changed", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(8)), pty.LastPrinted(2200));
        Assert.False(File.Exists(Path.Join(pty.Source, "marker.txt")));
        Assert.False(File.Exists(Path.Join(retained, "marker.txt")));
        Assert.Equal("retained source", File.ReadAllText(Path.Join(retained, "note.txt")));
    }

    [Theory]
    [InlineData(60, 18)]
    [InlineData(80, 24)]
    public void The_line_that_stays_open_runs_commands_and_a_cd_with_either_Enter(int cols, int rows)
    {
        if (!PrivateHostPty.CommandAvailable) { Assert.Skip("The PTY fixture requires Linux or macOS script."); return; }
        const string numpadEnter = "\u001b[57414u";
        using var pty = new PrivateHostPty(cols, rows, folder =>
        {
            Directory.CreateDirectory(Path.Join(folder, "sub"));
            File.WriteAllText(Path.Join(Path.GetDirectoryName(folder)!, TerminalCommandSettings.FileName), "{\"commandLineAlwaysOpen\":true}");
        });
        void WaitFor(string text, int from = 0) => Assert.True(pty.WaitFor(output => output.IndexOf(text, from, StringComparison.Ordinal) >= 0,
            TimeSpan.FromSeconds(15)), pty.LastPrinted(3000));
        WaitFor("src>");
        WaitFor("sub/");
        pty.Keys("echo LINE-RAN; echo 1 > ran.txt", numpadEnter);
        WaitFor("LINE-RAN\r\n");
        // With its carriage return: the terminal is raw here, and the next command's heading starts where this line ends.
        WaitFor("Press a key to return to FileCat.\r\n");
        // The key that ends the wait is not typed on the panels.
        pty.Keys("x");
        WaitFor("Command finished");
        pty.Keys("cd sub", PrivateHostPty.Enter);
        WaitFor("sub>");
        int before = pty.Output.Length;
        pty.Keys("echo 2 > here.txt", PrivateHostPty.Enter);
        WaitFor("Press a key to return", before);
        pty.Keys("x");
        WaitFor("Command finished", before);
        Assert.Equal("1", File.ReadAllText(Path.Join(pty.Source, "ran.txt")).Trim());
        Assert.Equal("2", File.ReadAllText(Path.Join(pty.Source, "sub", "here.txt")).Trim());
    }

    [Fact]
    public void Reviewed_opener_requires_fresh_approval_and_rechecks_the_rule()
    {
        if (!PrivateHostPty.CommandAvailable) { Assert.Skip("The PTY fixture requires Linux or macOS script."); return; }
        const string witness = "OPENER-ACCESSED-THE-FILE";
        string cat = OperatingSystem.IsMacOS() ? "/bin/cat" : "/usr/bin/cat";
        string original = """{"enterToOpen":true,"openers":[{"extension":".txt","program":"/usr/bin/cat","arguments":["--"]}]}"""
            .Replace("/usr/bin/cat", cat, StringComparison.Ordinal);
        string? configuration = null;
        using var pty = new PrivateHostPty(80, 24, folder =>
        {
            File.WriteAllText(Path.Join(folder, "note.txt"), witness + "\n");
            configuration = Path.Join(Path.GetDirectoryName(folder)!, TerminalCommandSettings.FileName);
            File.WriteAllText(configuration, original);
        });
        void WaitFor(string text) => Assert.True(pty.WaitFor(output => output.Contains(text, StringComparison.Ordinal),
            TimeSpan.FromSeconds(15)), pty.LastPrinted(2600));
        WaitFor("note.txt");
        pty.Keys(PrivateHostPty.End, PrivateHostPty.Enter);
        WaitFor("Open reviewed file");
        Assert.DoesNotContain(witness, pty.Output);
        LeaveReview();
        Assert.DoesNotContain(witness, pty.Output);
        // A terminal tells Escape from the start of a longer key by the pause after it. On a busy computer the host can read an
        // Enter together with it, as Alt+Enter, so the next key waits until the panel with its column header is back.
        void LeaveReview()
        {
            int before = pty.Output.Length;
            pty.Keys("\x1b");
            Assert.True(pty.WaitFor(output => output.AsSpan(before).Contains("[name", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), pty.LastPrinted(2600));
        }
        void OpenAgain()
        {
            int before = pty.Output.Length;
            pty.Keys(PrivateHostPty.Enter);
            Assert.True(pty.WaitFor(output => output.AsSpan(before).Contains("Open reviewed file", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)));
        }
        // Change the executable after the review is visible. The same confirmation must not launch either command.
        OpenAgain();
        File.WriteAllText(configuration!, original.Replace(cat, "/usr/bin/wc", StringComparison.Ordinal));
        pty.Keys("o");
        WaitFor("opener rule, program or file changed");
        Assert.DoesNotContain(witness, pty.Output);
        File.WriteAllText(configuration!, original);
        LeaveReview();
        OpenAgain();
        pty.Keys("o");
        WaitFor(witness);
        Assert.Equal(2, pty.Output.Split(witness, StringSplitOptions.None).Length);
    }

    [Theory]
    [InlineData(60, 18, true)]
    [InlineData(80, 24, false)]
    public void Reviewed_command_gives_the_child_the_terminal_and_resumes_with_a_fresh_input_queue(int cols, int rows, bool waitKey)
    {
        if (!PrivateHostPty.CommandAvailable) { Assert.Skip("The PTY fixture requires Linux or macOS script."); return; }
        using var pty = new PrivateHostPty(cols, rows, folder =>
        {
            File.WriteAllText(Path.Join(folder, "a%s b.txt"), "file");
            File.WriteAllText(Path.Join(Path.GetDirectoryName(folder)!, TerminalCommandSettings.FileName),
                waitKey ? "{}" : "{\"waitAfterCommand\":false}");
        });
        Assert.True(pty.WaitFor(output => output.Contains("a%s b.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(20)), pty.Printable);
        pty.Keys(PrivateHostPty.End, "!");
        Assert.True(pty.WaitFor(output => output.Contains(" Review  ", StringComparison.Ordinal), TimeSpan.FromSeconds(6)), pty.LastPrinted(4000));
        pty.Keys("echo CHILD-READY; read value; printf '%%s/%%s' %f \"$value\" > result.txt", PrivateHostPty.Enter);
        Assert.True(pty.WaitFor(output => output.Contains(" Run reviewed command", StringComparison.Ordinal), TimeSpan.FromSeconds(8)), pty.LastPrinted(4000));
        pty.Keys("r");
        Assert.True(pty.WaitFor(output => output.Contains("CHILD-READY\r\n", StringComparison.Ordinal), TimeSpan.FromSeconds(8)), pty.Printable);
        pty.Keys(waitKey ? "answer\r" : "answer\rx");
        if (waitKey)
        {
            Assert.True(pty.WaitFor(output => output.Contains("Press a key to return", StringComparison.Ordinal), TimeSpan.FromSeconds(8)), pty.Printable);
            pty.Keys("\u001b[", "Ax");
        }
        Assert.True(pty.WaitFor(output => output.Contains("Command finished", StringComparison.Ordinal), TimeSpan.FromSeconds(8)), pty.Printable);
        Assert.Equal("a%s b.txt/answer", File.ReadAllText(Path.Join(pty.Source, "result.txt")));
        Assert.DoesNotContain("HEX /", pty.Output, StringComparison.Ordinal);
    }
}
