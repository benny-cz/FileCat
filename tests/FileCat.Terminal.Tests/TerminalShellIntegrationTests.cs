using System.Diagnostics;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// I-06: cd-on-quit through --choosedir FILE, the panel following the shell's last folder after Ctrl+O, and the opt-in
/// terminal title (FILECAT_TITLE, OSC 2) with the active local folder.
/// </summary>
// One at a time, as every class that starts the real host; it also sets the process-wide --choosedir file.
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalShellIntegrationTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
        return name => map.TryGetValue(name, out string? value) ? value : null;
    }

    [Fact]
    public void Choosedir_is_taken_from_the_arguments_and_the_rest_stays_for_the_entry()
    {
        string? before = TerminalShellIntegration.ChooseDirPath;
        try
        {
            Assert.Equal(["--left", "a", "--theme", "ANSI"],
                TerminalShellIntegration.TakeOptions(["--choosedir", "/tmp/x y", "--left", "a", "--theme", "ANSI"]));
            Assert.Equal("/tmp/x y", TerminalShellIntegration.ChooseDirPath);
            Assert.Empty(TerminalShellIntegration.TakeOptions(["--choosedir=/tmp/z"]));
            Assert.Equal("/tmp/z", TerminalShellIntegration.ChooseDirPath);
            // Without its value the option stays, for the entry's parser to refuse.
            Assert.Equal(["--choosedir"], TerminalShellIntegration.TakeOptions(["--choosedir"]));
        }
        finally { TerminalShellIntegration.ChooseDirPath = before; }
    }

    [Fact]
    public void The_chosen_folder_is_written_exactly_and_a_link_or_folder_is_refused()
    {
        string folder = Directory.CreateTempSubdirectory("filecat-choosedir-").FullName;
        try
        {
            string file = Path.Join(folder, "choice");
            string chosen = Path.Join(folder, "r" + (char)0xE9 + "sum" + (char)0xE9 + " folder");
            Assert.Null(TerminalShellIntegration.WriteChosenDirectory(file, chosen));
            Assert.Equal(new UTF8Encoding(false).GetBytes(chosen), File.ReadAllBytes(file));
            // Written again, it replaces what was there; with no local folder it is left empty.
            Assert.Null(TerminalShellIntegration.WriteChosenDirectory(file, null));
            Assert.Empty(File.ReadAllBytes(file));
            Assert.Contains("names a folder", TerminalShellIntegration.WriteChosenDirectory(folder, chosen), StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                string target = Path.Join(folder, "target");
                File.WriteAllText(target, "kept");
                string link = Path.Join(folder, "link");
                File.CreateSymbolicLink(link, target);
                Assert.Contains("names a link", TerminalShellIntegration.WriteChosenDirectory(link, chosen), StringComparison.Ordinal);
                Assert.Equal("kept", File.ReadAllText(target));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_watch_tick_reads_the_child_by_its_number_and_a_released_child_as_gone()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("The shell's folder is read on Linux and macOS.");
        string folder = Directory.CreateTempSubdirectory("filecat-watch-tick-").FullName;
        try
        {
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            foreach (string argument in new[] { "-c", "cd \"$0\" && exec sleep 30", folder }) start.ArgumentList.Add(argument);
            var child = Process.Start(start)!;
            int pid = child.Id;
            try
            {
                Assert.True(SpinWait.SpinUntil(() => TerminalHandoff.WatchTick(child, pid) == RealPath(folder), TimeSpan.FromSeconds(10)));
            }
            finally
            {
                child.Kill();
                child.WaitForExit();
            }
            Assert.Null(TerminalHandoff.WatchTick(child, pid));
            // Released, as Run releases it once the shell exits: a tick that still reads it gets nothing, and no exception
            // (core review round 1, #8; review round 3, L13).
            child.Dispose();
            Assert.Null(TerminalHandoff.WatchTick(child, pid));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Run_waits_for_a_watch_tick_that_still_runs_as_the_shell_exits()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("The shell's folder is read on Linux and macOS.");
        string folder = Directory.CreateTempSubdirectory("filecat-watch-wait-").FullName;
        try
        {
            int ticks = 0;
            long tickEnded = 0;
            // The second tick is slow: it is still running when the shell exits, and Run releases the child only after it.
            using var handoff = new TerminalHandoff("/bin/sh", ["-c", "sleep 0.3"], folder, LocalizedText.Rendered("test shell"), null, null)
            {
                FollowsDirectory = true,
                WatchTickForTests = () =>
                {
                    if (Interlocked.Increment(ref ticks) != 2) return;
                    Thread.Sleep(700);
                    Volatile.Write(ref tickEnded, System.Diagnostics.Stopwatch.GetTimestamp());
                },
            };
            Assert.Equal(0, handoff.Run());
            long returned = System.Diagnostics.Stopwatch.GetTimestamp();
            long ended = Volatile.Read(ref tickEnded);
            Assert.True(ended != 0 && ended <= returned, "Run returned while a watch tick still read the child.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_shells_last_folder_is_read_while_it_runs()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Assert.Skip("The shell's folder is read on Linux and macOS.");
        string start = Directory.CreateTempSubdirectory("filecat-shell-start-").FullName;
        string next = Directory.CreateTempSubdirectory("filecat-shell-next-").FullName;
        try
        {
            using var handoff = new TerminalHandoff("/bin/sh", ["-c", "cd \"$0\" && sleep 0.6", next], start, LocalizedText.Rendered("test shell"), null, null)
            { FollowsDirectory = true };
            Assert.Equal(0, handoff.Run());
            // macOS reports the folder's real path (/private/var/... for /var/...).
            Assert.Equal(RealPath(next), handoff.LastDirectory);
        }
        finally
        {
            Directory.Delete(start, recursive: true);
            Directory.Delete(next, recursive: true);
        }
    }

    private static string RealPath(string path)
    {
        // The temporary folder may sit below a link (macOS /var); its real path is what the system reports.
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        string current = root ?? "/";
        foreach (string part in full[(root?.Length ?? 0)..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Join(current, part);
            if (new DirectoryInfo(current).LinkTarget is { } target)
                current = Path.GetFullPath(Path.IsPathFullyQualified(target) ? target : Path.Join(Path.GetDirectoryName(current), target));
        }
        return current;
    }

    [Fact]
    public void The_screen_comes_back_from_the_shell_while_its_last_folder_is_checked_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("shell-follow-lane");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE L", StringComparison.Ordinal)), fixture.Frame());
        var handoff = new TerminalHandoff("/bin/sh", [], fixture.Source, LocalizedText.Rendered("shell"), null, null)
        { FollowsDirectory = true, LastDirectory = fixture.Destination };
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            // As when the shell ended in a mount that stopped answering: the return finishes at once, the panel stays.
            session.HandoffFinished(handoff, 0);
            Assert.Equal("Back from the shell; panels rechecked.", session.StatusForTests);
            for (int i = 0; i < 5; i++) fixture.Frame();
            Assert.Equal(fixture.Source, session.ChosenDirectory);
        }
        Assert.True(fixture.WaitFor(_ => session.ChosenDirectory == fixture.Destination), session.StatusForTests);
        Assert.Contains("the panel follows its last folder", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void After_the_shell_the_active_panel_follows_its_last_folder()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("shell-follow");
        File.WriteAllText(Path.Join(fixture.Destination, "there.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE L", StringComparison.Ordinal)), fixture.Frame());
        var handoff = new TerminalHandoff("/bin/sh", [], fixture.Source, LocalizedText.Rendered("shell"), null, null)
        { FollowsDirectory = true, LastDirectory = fixture.Destination };
        session.HandoffFinished(handoff, 0);
        // The folder is checked off the loop (review round 2, #3): the panel follows when it answers.
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.Contains("Back from the shell; the panel follows its last folder",
            StringComparison.Ordinal)), session.StatusForTests);
        Assert.Equal(fixture.Destination, session.ChosenDirectory);
        // A shell that stayed where it started changes nothing.
        var stayed = new TerminalHandoff("/bin/sh", [], fixture.Destination, LocalizedText.Rendered("shell"), null, null)
        { FollowsDirectory = true, LastDirectory = fixture.Destination };
        session.HandoffFinished(stayed, 0);
        Assert.Equal("Back from the shell; panels rechecked.", session.StatusForTests);
    }

    [Fact]
    public void The_title_is_the_active_local_folder_escaped_and_only_when_asked()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("shell-title");
        string odd = "odd" + (char)0x1B + "]0;pwned" + (char)0x07 + "name";
        Directory.CreateDirectory(Path.Join(fixture.Source, odd));
        var session = fixture.Start();
        try
        {
            Assert.True(fixture.WaitFor(frame => frame.Contains("odd", StringComparison.Ordinal)), fixture.Frame());
            TerminalHandoff.EnvironmentForTest.Value = Env();
            Assert.Null(session.WindowTitle);
            TerminalHandoff.EnvironmentForTest.Value = Env(("FILECAT_TITLE", "1"));
            Assert.Equal("FileCat: " + TerminalText.BarePathEvidence(fixture.Source), session.WindowTitle);
            fixture.Key("Down");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => session.WindowTitle?.Contains("pwned", StringComparison.Ordinal) == true), fixture.Frame());
            string title = session.WindowTitle!;
            Assert.DoesNotContain(title, character => character < 0x20 || character is >= (char)0x7F and <= (char)0x9F);
            string sequence = TerminalShellIntegration.TitleSequence(title);
            Assert.Equal((char)0x1B + "]2;" + title + (char)0x07, sequence);
            Assert.Equal(2, sequence.Count(character => character < 0x20));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void The_real_host_writes_choosedir_at_quit_and_sets_the_title_only_when_asked()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        string folder = Directory.CreateTempSubdirectory("filecat-choosedir-pty-").FullName;
        try
        {
            string file = Path.Join(folder, "choice");
            File.WriteAllText(file, "untouched");
            string source;
            using (var pty = new PrivateHostPty(80, 24, src => File.WriteAllText(Path.Join(src, "a.txt"), "a"),
                       new Dictionary<string, string> { ["FILECAT_TITLE"] = "1" }, ["--choosedir", file]))
            {
                source = pty.Source;
                string title = TerminalShellIntegration.TitleSequence("FileCat: " + TerminalText.BarePathEvidence(source));
                Assert.True(pty.WaitFor(output => output.Contains(title, StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
                Assert.Contains(TerminalShellIntegration.TitlePush, pty.Output, StringComparison.Ordinal);
                // F10 quits an idle session at once; the title comes back as the screen closes.
                pty.Keys((char)0x1B + "[21~");
                Assert.True(pty.WaitForExit(TimeSpan.FromSeconds(30)), pty.Printable);
                Assert.True(pty.WaitFor(output => output.Contains(TerminalShellIntegration.TitlePop, StringComparison.Ordinal),
                    TimeSpan.FromSeconds(5)), pty.Printable);
            }
            Assert.Equal(source, File.ReadAllText(file));
            using (var plain = new PrivateHostPty(80, 24, src => File.WriteAllText(Path.Join(src, "a.txt"), "a")))
            {
                Assert.True(plain.WaitFor(output => output.Contains("a.txt", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), plain.Printable);
                Assert.DoesNotContain((char)0x1B + "]2;", plain.Output, StringComparison.Ordinal);
                Assert.DoesNotContain(TerminalShellIntegration.TitlePush, plain.Output, StringComparison.Ordinal);
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
