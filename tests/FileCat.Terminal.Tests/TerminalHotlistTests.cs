using FileCat.Core.Commands;
using Terminal.Gui.Drivers;

namespace FileCat.Terminal.Tests;

/// <summary>
/// I-07: the hidden-files toggle (Alt+., the Actions menu, and Esc-prefixed Alt+. through the toolkit's parser) and the
/// hotlist of bookmarked folders (', kept in terminal-bookmarks.json).
/// </summary>
[Collection(PrivateHostPty.Collection)]
public sealed class TerminalHotlistTests
{
    [Fact]
    public void Esc_period_decodes_as_alt_period_instead_of_being_swallowed()
    {
        string sequence = (char)0x1B + ".";
        var parser = new AnsiKeyboardParser();
        Assert.True(LegacyKeyPattern.Install(parser));
        var key = Assert.IsType<LegacyKeyPattern>(parser.IsKeyboard(sequence, false)).GetKey(sequence);
        Assert.NotNull(key);
        Assert.Equal(new KeyChord(".", KeyMods.Alt), TerminalKeyTranslation.Translate(key).Chord);
        // Without the pattern the toolkit has no key for it.
        Assert.Null(new AnsiKeyboardParser().IsKeyboard(sequence, false));
    }

    [Fact]
    public void Alt_period_hides_and_shows_hidden_items_in_every_panel_and_new_tab()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hidden-toggle");
        File.WriteAllText(Path.Join(fixture.Source, ".secret"), "x");
        File.WriteAllText(Path.Join(fixture.Source, "plain.txt"), "x");
        File.WriteAllText(Path.Join(fixture.Destination, ".other"), "x");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(".secret", StringComparison.Ordinal) &&
            frame.Contains(".other", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key(".", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => !frame.Contains(".secret", StringComparison.Ordinal) &&
            !frame.Contains(".other", StringComparison.Ordinal) && frame.Contains("plain.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Hidden files and folders are not shown", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        // A tab opened now hides them too.
        fixture.Key("T", KeyMods.Ctrl);
        Assert.StartsWith("Opened tab 2/2", fixture.Session.StatusForTests, StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("plain.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain(".secret", fixture.Frame(), StringComparison.Ordinal);
        // The Actions menu says what its entry will do, and runs it.
        fixture.Key("C");
        Assert.Contains("Show hidden files and folders", fixture.Frame(100, 60), StringComparison.Ordinal);
        for (int i = 0; i < 80 && !fixture.Frame(100, 60).Contains("> Alt+.", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(".secret", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void The_hotlist_adds_goes_to_and_removes_folders_and_keeps_them_for_the_next_session()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hotlist");
        Directory.CreateDirectory(Path.Join(fixture.Source, "deep"));
        File.WriteAllText(Path.Join(fixture.Source, "deep", "inside.txt"), "x");
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("top.txt"), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("'", KeyMods.None), "'");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HOTLIST", StringComparison.Ordinal) &&
            frame.Contains("No bookmarks yet", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A");
        // The folder is checked on its device's lane, off the terminal loop.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("1  " + TerminalText.BarePathEvidence(fixture.Source), fixture.Frame(200, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Into deep/, then back through the hotlist's 1.
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("D1");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Hotlist: ", fixture.Session.StatusForTests, StringComparison.Ordinal);
        // Saved beside the prompt history, so a new session has it.
        string saved = Path.Join(fixture.Paths!.CoordinationRoot, TerminalBookmarks.FileName);
        Assert.Contains(fixture.Source, File.ReadAllText(saved), StringComparison.Ordinal);
        var next = fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        next.OnKey(new KeyChord("'", KeyMods.None), "'");
        Assert.Contains("1  " + TerminalText.BarePathEvidence(fixture.Source), fixture.Frame(200, 24), StringComparison.Ordinal);
        fixture.Key("D");
        Assert.Contains("Removed", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("No bookmarks yet", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Source, File.ReadAllText(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bookmark_that_is_no_longer_a_folder_is_refused_and_named()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hotlist-gone");
        string gone = Path.Join(fixture.Source, "gone");
        Directory.CreateDirectory(gone);
        File.WriteAllText(Path.Join(fixture.Source, "top.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("gone/"), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[1:gone]", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.txt", StringComparison.Ordinal)), fixture.Frame());
        Directory.Delete(gone);
        fixture.Session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Not an ordinary local folder now", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Contains("HOTLIST", fixture.Frame(200, 24), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bookmark_is_checked_on_its_device_lane_while_the_terminal_draws_and_esc_drops_the_answer()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hotlist-lane");
        Directory.CreateDirectory(Path.Join(fixture.Source, "deep"));
        File.WriteAllText(Path.Join(fixture.Source, "deep", "inside.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        // Every worker of the folder's device lane is busy, as on a mount that stopped answering: the check waits behind
        // them, and the terminal still draws and takes keys.
        var io = session.IoForTests;
        using var release = new ManualResetEventSlim();
        string device = LocalTerminalSession.CheckLane(fixture.Source);
        var busy = Enumerable.Range(0, io.ThreadsPerDevice)
            .Select(_ => io.Run(device, FileCat.Core.Threading.IoPriority.Interactive, _ => release.Wait())).ToArray();
        try
        {
            session.OnKey(new KeyChord("'", KeyMods.None), "'");
            fixture.Key("Enter");
            for (int i = 0; i < 5; i++) fixture.Frame();
            string waiting = fixture.Frame(200, 24);
            Assert.Contains("HOTLIST", waiting, StringComparison.Ordinal);
            Assert.Contains("Checking " + TerminalText.PathEvidence(Path.Join(fixture.Source, "deep")), waiting, StringComparison.Ordinal);
            // Esc leaves; the answer, when it comes, goes nowhere.
            fixture.Key("Escape");
            Assert.Equal("Panels", fixture.Stack);
        }
        finally { release.Set(); }
        Assert.True(SpinWait.SpinUntil(() => busy.All(task => task.IsCompleted), TimeSpan.FromSeconds(10)));
        for (int i = 0; i < 10; i++) fixture.Frame();
        Assert.Equal("Panels", fixture.Stack);
        Assert.Contains("deep/", fixture.Frame(), StringComparison.Ordinal);
        // Without the wait, Enter goes there.
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Hotlist: ", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_answers_under_Help_is_applied_when_the_hotlist_shows_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hotlist-covered");
        Directory.CreateDirectory(Path.Join(fixture.Source, "deep"));
        File.WriteAllText(Path.Join(fixture.Source, "deep", "inside.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        using (HeldLane.Check(session.IoForTests, fixture.Source))
        {
            session.OnKey(new KeyChord("'", KeyMods.None), "'");
            fixture.Key("Enter");
            Assert.Contains("Checking ", fixture.Frame(200, 24), StringComparison.Ordinal);
            // Help covers the hotlist while the bookmark is checked; the answer comes meanwhile (review round 2, #4).
            fixture.Key("F1");
        }
        for (int i = 0; i < 20; i++) { fixture.Frame(); Thread.Sleep(10); }
        Assert.DoesNotContain("inside.txt", fixture.Frame(), StringComparison.Ordinal);
        // Back on the hotlist, the answer is applied: the panel goes to the bookmark.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Hotlist: ", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void The_real_host_takes_esc_period_as_alt_period()
    {
        if (!PrivateHostPty.Available)
        {
            Assert.Skip("The PTY tests use util-linux script.");
            return;
        }
        using var pty = new PrivateHostPty(80, 24, source => File.WriteAllText(Path.Join(source, ".secret"), "x"));
        Assert.True(pty.WaitFor(output => output.Contains(".secret", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), pty.Printable);
        pty.Keys((char)0x1B + ".");
        Assert.True(pty.WaitFor(output => output.Contains("Hidden files and folders are not shown", StringComparison.Ordinal),
            TimeSpan.FromSeconds(15)), pty.Printable);
    }

    [Fact]
    public void The_bookmark_store_keeps_only_absolute_control_free_paths_and_merges_other_sessions()
    {
        string folder = Directory.CreateTempSubdirectory("filecat-bookmarks-").FullName;
        try
        {
            string file = Path.Join(folder, TerminalBookmarks.FileName);
            string first = Path.Join(folder, "a"), second = Path.Join(folder, "b");
            var one = new TerminalBookmarks(file);
            var two = new TerminalBookmarks(file);
            // An elevated or root session keeps its hotlist in memory and writes no settings file.
            if (FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot)
            {
                Assert.False(one.Persists);
                Assert.Null(one.Add(first));
                Assert.Equal([first], one.Folders);
                Assert.False(File.Exists(file));
                return;
            }
            Assert.Null(one.Add(first));
            Assert.Null(two.Add(second));
            // The second session's save kept the first session's bookmark.
            Assert.Equal([first, second], two.Folders);
            Assert.Equal([first, second], new TerminalBookmarks(file).Folders);
            Assert.NotNull(one.Add("relative/path"));
            Assert.NotNull(one.Add(Path.Join(folder, "bad" + (char)0x1B + "name")));
            Assert.Equal("This folder is already in the hotlist.", one.Add(first));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
