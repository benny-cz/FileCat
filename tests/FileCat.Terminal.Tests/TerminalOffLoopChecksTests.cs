using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Threading;

namespace FileCat.Terminal.Tests;

/// <summary>Every worker of a path's device lane kept busy, as on a mount that stopped answering, until disposed.</summary>
internal sealed class HeldLane : IDisposable
{
    private readonly ManualResetEventSlim _release = new();
    private readonly Task[] _busy;
    private int _waiting;

    internal HeldLane(DeviceIoScheduler io, string path) : this(io, PathUtil.GetDeviceKey(path), held: true) { }

    private HeldLane(DeviceIoScheduler io, string lane, bool held)
    {
        _ = held;
        _busy = [.. Enumerable.Range(0, io.ThreadsPerDevice).Select(_ => io.Run(lane, IoPriority.Interactive, _ =>
        {
            Interlocked.Increment(ref _waiting);
            _release.Wait();
        }))];
    }

    /// <summary>Whether every worker of the lane waits here: whatever was asked of the lane before is done then.</summary>
    internal bool IsHeld => Volatile.Read(ref _waiting) == _busy.Length;

    /// <summary>Holds the lane named <paramref name="lane"/> itself, such as the terminal's own facts lane.</summary>
    internal static HeldLane Named(DeviceIoScheduler io, string lane) => new(io, lane, held: true);

    /// <summary>Holds the lane the terminal's own checks of <paramref name="path"/> run on (review round 3, M4).</summary>
    internal static HeldLane Check(DeviceIoScheduler io, string path) => Named(io, LocalTerminalSession.CheckLane(path));

    public void Dispose()
    {
        _release.Set();
        Assert.True(SpinWait.SpinUntil(() => _busy.All(task => task.IsCompleted), TimeSpan.FromSeconds(10)));
        _release.Dispose();
    }
}

/// <summary>
/// Review round 2, #3: the file-system checks a key's action waits for (a path refusal stats every folder on the path) are
/// read on the path's device lane, never on the terminal loop. While the lane is held the terminal draws and takes keys,
/// the action waits with "Checking", a check past its deadline is dropped with a message, and the action goes on when the
/// lane answers.
/// </summary>
public sealed class TerminalOffLoopChecksTests
{
    [Fact]
    public void D_waits_for_its_folder_check_off_the_loop_and_a_check_that_never_answers_is_dropped()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-usage");
        File.WriteAllBytes(Path.Join(fixture.Source, "data.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        string checking = "Checking " + TerminalText.PathEvidence(fixture.Source) + "…";
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(400);
        using (HeldLane.Check(session.IoForTests, fixture.Source))
        {
            fixture.Key("D");
            string waiting = fixture.Frame(200, 24);
            Assert.Contains(checking, waiting, StringComparison.Ordinal);
            Assert.Equal("Panels", fixture.Stack);
            // The terminal draws meanwhile; past the deadline the check is dropped, and says so.
            Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24).Contains("did not answer; nothing was done.",
                StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
            Assert.Equal("Panels", fixture.Stack);
        }
        session.PathCheckDeadline = TimeSpan.FromSeconds(10);
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame(200, 24));
        Assert.Equal("DiskUsage", fixture.Stack);
    }

    [Fact]
    public void A_check_runs_on_its_mounts_own_lane_not_on_the_lane_every_listing_shares()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-own-lane");
        File.WriteAllBytes(Path.Join(fixture.Source, "data.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        // The lane every local listing uses ("/" for every Unix path), held as a stopped mount elsewhere would hold it: D's
        // check runs on the lane of the folder's own mount and still answers (review round 3, M4).
        Assert.NotEqual(PathUtil.GetDeviceKey(fixture.Source), LocalTerminalSession.CheckLane(fixture.Source));
        using (new HeldLane(session.IoForTests, fixture.Source))
        {
            fixture.Key("D");
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Stack == "DiskUsage"; }, TimeSpan.FromSeconds(10)),
                fixture.Frame(200, 24));
        }
    }

    [Fact]
    public void A_hung_check_keeps_its_lane_and_the_next_check_there_says_so_at_once()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-hung");
        File.WriteAllBytes(Path.Join(fixture.Source, "data.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        int reads = 0;
        // Reading src's refusal hangs, as a stat on a mount that stopped answering does.
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path != fixture.Source) return;
            Interlocked.Increment(ref reads);
            release.Wait(TimeSpan.FromSeconds(30));
        };
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
        try
        {
            fixture.Key("D");
            Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24).Contains("did not answer; nothing was done.", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
            // While that read still holds the lane, a check there starts nothing and says so at once (review round 3, M4).
            fixture.Key("D");
            Assert.EndsWith("is still not answering; nothing was done.", session.StatusForTests, StringComparison.Ordinal);
            Assert.Equal(1, Volatile.Read(ref reads));
        }
        finally { release.Set(); }
        fixture.Paths.BeforeRefusal = null;
        // The read returns, the lane is free: D goes on.
        for (int i = 0; i < 20; i++) { fixture.Frame(); Thread.Sleep(10); }
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame(200, 24));
    }

    [Fact]
    public void A_facts_batch_past_its_deadline_keeps_what_it_read_and_asks_again_for_the_rest()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("facts-late");
        string script = Path.Join(fixture.Source, "run.sh");
        File.WriteAllText(script, "#!/bin/sh\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var session = fixture.Start();
        session.FactsDeadline = TimeSpan.FromMilliseconds(300);
        // The facts lane busy, as a slow mount keeps it, when the first frames want run.sh's facts (review round 3, L5).
        using (HeldLane.Named(session.IoForTests, LocalTerminalSession.FactsLane(fixture.Source)))
        {
            Assert.True(fixture.WaitFor(frame => frame.Contains("run.sh", StringComparison.Ordinal)), fixture.Frame());
            for (int i = 0; i < 10; i++) { fixture.Frame(); Thread.Sleep(100); }
            Assert.DoesNotContain("run.sh*", fixture.Frame(), StringComparison.Ordinal);
        }
        // The lane answers again: a later frame asks for the facts the late batch did not read, and the marker comes.
        Assert.True(fixture.WaitFor(frame => frame.Contains("run.sh*", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Keys_whose_paths_are_checked_return_at_once_while_a_refusal_read_hangs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-keys");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        // Every refusal read under the fixture hangs, as a stat on a mount that stopped answering does (review round 3,
        // pages #3): a key that read it on the loop would take the whole hold.
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(5));
        };
        try
        {
            void Quick(Action press, string what)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                press();
                watch.Stop();
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{what} took {watch.Elapsed}");
                Assert.StartsWith("Checking ", session.StatusForTests, StringComparison.Ordinal);
                Assert.Equal("Panels", fixture.Stack);
            }
            fixture.Key("End");
            Quick(() => fixture.Key("F4"), "F4 on a local file");
            Quick(() => fixture.Key("X"), "X, the hex editor");
            Quick(() => fixture.Key("M"), "M, Bulk rename");
            Quick(() => fixture.Key("O", KeyMods.Ctrl), "Ctrl+O");
            Quick(() => fixture.Key("F7", KeyMods.Alt), "Alt+F7");
            Quick(() => fixture.Key("F5", KeyMods.Alt), "Alt+F5");
            fixture.Key("Home");
            fixture.Key("Down");
            Quick(() => fixture.Key("Space", KeyMods.Ctrl), "Ctrl+Space");
            // Keys past the review's list read their checks off the loop too (review round 3).
            Quick(() => fixture.Key("T", KeyMods.Ctrl), "Ctrl+T, a new tab");
            Quick(() => fixture.Key("F7"), "F7, a new folder");
            Quick(() => fixture.Type("="), "=, the folder comparison");
            Quick(() => fixture.Key("Back"), "Backspace, the parent");
            // Review round 4, #7: Enter on "..", Enter into a folder, and F3 on a file.
            fixture.Key("Home");
            Quick(() => fixture.Key("Enter"), "Enter on ..");
            fixture.Key("Down");
            Quick(() => fixture.Key("Enter"), "Enter into sub/");
            fixture.Key("End");
            Quick(() => fixture.Key("F3"), "F3 on a file");
            fixture.Key("L", KeyMods.Ctrl);
            fixture.Key("U", KeyMods.Ctrl);
            session.OnPaste(Path.Join(fixture.Source, "sub"));
            Quick(() => fixture.Key("Enter"), "Ctrl+L's Enter");
        }
        finally { release.Set(); }
        // Free again, the latest key goes on: Ctrl+L opens its folder.
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.StartsWith("Opened ", StringComparison.Ordinal)), session.StatusForTests);
    }

    [Fact]
    public void Hex_save_as_checks_its_new_path_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-hex-save-as");
        File.WriteAllBytes(Path.Join(fixture.Source, "notes.bin"), [0x41, 0x42]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A");
        string page = fixture.Stack;
        using var release = new ManualResetEventSlim();
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(5));
        };
        try
        {
            // The new path's refusal and its name's existence are read off the loop (review round 3, pages #3).
            var watch = System.Diagnostics.Stopwatch.StartNew();
            fixture.Key("Enter");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Enter took {watch.Elapsed}");
            Assert.Equal(page, fixture.Stack);
            Assert.Contains("Checking ", fixture.Frame(200, 24), StringComparison.Ordinal);
        }
        finally { release.Set(); }
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create exact new file", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void A_refused_location_names_the_link_on_its_path()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("refusal-names-link");
        Directory.CreateDirectory(Path.Join(fixture.Source, "real", "deeper"));
        string link = Path.Join(fixture.Source, "lnk");
        Directory.CreateSymbolicLink(link, Path.Join(fixture.Source, "real"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("real/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(Path.Join(link, "deeper"));
        fixture.Key("Enter");
        // The refusal names the folder that is the link, as evidence built where the refusal is made (review round 3,
        // pages #10), where it said only that some folder on the path is one.
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.StartsWith("Location unchanged: ", StringComparison.Ordinal)),
            session.StatusForTests);
        Assert.Equal("Location unchanged: " + TerminalText.PathEvidence(link) + " is a link; links are unavailable in the private copy fixture.",
            session.StatusForTests);
    }

    [Fact]
    public void The_windows_refusal_names_the_junction_and_its_raw_words_hold_no_path()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Junctions of the Windows paths."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-junction-").FullName;
        string target = Path.Join(root, "real"), junction = Path.Join(root, "jn");
        try
        {
            Directory.CreateDirectory(Path.Join(target, "x"));
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true };
            foreach (string argument in new[] { "/c", "mklink", "/J", junction, target }) start.ArgumentList.Add(argument);
            using (var mklink = System.Diagnostics.Process.Start(start)!)
            {
                mklink.StandardOutput.ReadToEnd();
                mklink.WaitForExit();
                Assert.Equal(0, mklink.ExitCode);
            }
            // A junction inside the junction's target: from the drive's root down, the walk stops at the first (review
            // round 4, #4).
            string nested = Path.Join(target, "jn2");
            var second = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true };
            foreach (string argument in new[] { "/c", "mklink", "/J", nested, Path.Join(target, "x") }) second.ArgumentList.Add(argument);
            using (var mklink = System.Diagnostics.Process.Start(second)!)
            {
                mklink.StandardOutput.ReadToEnd();
                mklink.WaitForExit();
                Assert.Equal(0, mklink.ExitCode);
            }
            Assert.Equal(TerminalText.PathEvidence(junction) + " is a junction or link; panels open real folders only.",
                WindowsTerminalPaths.RefuseShown(Path.Join(junction, "jn2", "f")));
            string inside = Path.Join(junction, "x");
            // Shown once, the refusal names the junction, its path built as evidence (review round 3, pages #10 and L12).
            Assert.Equal(TerminalText.PathEvidence(junction) + " is a junction or link; panels open real folders only.",
                WindowsTerminalPaths.RefuseShown(inside));
            // FileCat's raw words name no path: escaped once where they show, they double no separator (L12).
            string words = Assert.IsType<LocalizedText>(WindowsTerminalPaths.RefusePath(inside)).ToString();
            Assert.DoesNotContain(@"\", words, StringComparison.Ordinal);
            Assert.Null(WindowsTerminalPaths.RefuseShown(Path.Join(target, "x")));
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            if (Directory.Exists(Path.Join(target, "jn2"))) Directory.Delete(Path.Join(target, "jn2"));
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Holds every refusal read under the fixture until <paramref name="release"/> is set.</summary>
    private static void HoldRefusals(TerminalSessionFixture fixture, ManualResetEventSlim release) =>
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(10));
        };

    private static void Settle(TerminalSessionFixture fixture)
    {
        for (int i = 0; i < 5; i++) { Thread.Sleep(100); fixture.Frame(); }
    }

    [Fact]
    public void A_history_step_checked_for_one_panel_never_steps_the_other_after_Tab()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-history-tab");
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        Directory.CreateDirectory(Path.Join(fixture.Destination, "a"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("sub/", StringComparison.Ordinal) && frame.Contains("a/", StringComparison.Ordinal)),
            fixture.Frame());
        // The right panel goes dst -> dst/a, the left src -> src/sub: each has a step back.
        void Into(int side, string folder)
        {
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => session.PanelLocationForTests(side)?.Path == folder), session.PanelLocationForTests(side)?.Path);
        }
        fixture.Key("Tab");
        Into(1, Path.Join(fixture.Destination, "a"));
        fixture.Key("Tab");
        Into(0, Path.Join(fixture.Source, "sub"));
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // Back on the left, its check held; then Tab. The answer must not step the right panel back, unchecked (review
            // round 4, #5).
            fixture.Key("Left", KeyMods.Alt);
            fixture.Key("Tab");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.Equal(Path.Join(fixture.Destination, "a"), session.PanelLocationForTests(1)?.Path);
        Assert.Equal(Path.Join(fixture.Source, "sub"), session.PanelLocationForTests(0)?.Path);
    }

    [Fact]
    public void Ctrl_L_checked_for_one_tab_never_moves_the_tab_switched_to()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-location-tab");
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("sub/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("T", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("sub/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(Path.Join(fixture.Source, "sub"));
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // Enter, its check held; then the other tab: the typed path is not carried to it (review round 4, #5).
            fixture.Key("Enter");
            fixture.Key("Tab", KeyMods.Ctrl);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.Equal(fixture.Source, session.PanelLocationForTests(0)?.Path);
    }

    [Fact]
    public void M_checked_for_one_selection_does_nothing_when_another_of_the_same_size_is_marked_meanwhile()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-marks");
        foreach (string name in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // M with a.txt marked and b.txt focused; meanwhile b.txt is marked and a.txt unmarked: the same count and
            // focus, another selection (review round 4, the general rule).
            fixture.Key("M");
            session.OnKey(new KeyChord("Space", KeyMods.None), " ");
            fixture.Key("Up");
            fixture.Key("Up");
            session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void F7s_Enter_does_nothing_when_its_name_changes_while_the_check_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-create");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("F7");
        fixture.Type("newdir");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The pending check shows on the page (review round 4, #9); a name changed meanwhile is another item.
            fixture.Key("Enter");
            Assert.Contains("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
            fixture.Type("x");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.False(Directory.Exists(Path.Join(fixture.Source, "newdir")));
        Assert.False(Directory.Exists(Path.Join(fixture.Source, "newdirx")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void The_exports_Enter_writes_nothing_when_R_changes_the_report_while_the_check_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-export-redact");
        File.WriteAllText(Path.Join(fixture.Source, "only.txt"), "kept");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("only.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        string report = Path.Join(fixture.Destination, "usage.md");
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // Enter (asked first, answered with Y; L-27) approved one report; R meanwhile makes another (review round 4, the
            // general rule).
            fixture.Key("Enter");
            fixture.Key("Y");
            fixture.Key("R");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.False(File.Exists(report));
        Assert.Contains("Nothing was written", fixture.Frame(160, 30), StringComparison.Ordinal);
    }

    [Fact]
    public void The_search_forms_Enter_starts_nothing_when_a_field_changes_while_the_check_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-search-form");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        Assert.True(fixture.WaitFor(_ => fixture.Stack.Contains("Search", StringComparison.Ordinal)), fixture.Stack);
        string form = fixture.Stack;
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // Enter asked for one search; a field typed into meanwhile asks for another (review round 4, the general rule).
            fixture.Key("Enter");
            fixture.Type("x");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.Equal(form, fixture.Stack);
    }

    [Fact]
    public void A_link_follow_held_on_its_targets_mount_says_so_and_leaves_the_links_own_mount_alone()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (MountPoints.Containing("/dev/shm/x") != "/dev/shm") { Assert.Skip("/dev/shm is not a mount of its own here."); return; }
        string shm = Path.Join("/dev/shm", "filecat-follow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Join(shm, "real"));
        try
        {
            using var fixture = new TerminalSessionFixture("offloop-follow-held");
            string link = Path.Join(fixture.Source, "lnk");
            Directory.CreateSymbolicLink(link, Path.Join(shm, "real"));
            var session = fixture.Start();
            Assert.True(fixture.WaitFor(frame => frame.Contains("lnk", StringComparison.Ordinal)), fixture.Frame());
            session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
            using var release = new ManualResetEventSlim();
            // The target's mount stops answering: each hop past the link itself is held there.
            session.HoldFollowForTests = target =>
            {
                if (target.StartsWith(shm, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(10));
            };
            try
            {
                fixture.Key("Home");
                fixture.Key("Down");
                fixture.Key("Enter");
                // Past its deadline the follow says so, naming the target that did not answer (review round 4, #3).
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    fixture.Frame();
                    return session.StatusForTests.Contains("did not answer", StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(5)), session.StatusForTests);
                Assert.Equal("Cannot follow \"lnk\": " + TerminalText.PathEvidence(Path.Join(shm, "real")) +
                    " did not answer; nothing was done.", session.StatusForTests);
                // The hang holds the target's mount: a check of the link's own folder answers, and D opens (review round 5,
                // #3), where every check of the link's mount had said it was "still not answering".
                fixture.Key("D");
                Assert.True(fixture.WaitFor(_ => fixture.Stack.Contains("DiskUsage", StringComparison.Ordinal)), fixture.Stack);
            }
            finally
            {
                session.HoldFollowForTests = null;
                release.Set();
            }
        }
        finally { Directory.Delete(shm, recursive: true); }
    }

    [Fact]
    public void A_link_is_followed_through_a_chain_to_the_real_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-follow-chain");
        Directory.CreateDirectory(Path.Join(fixture.Destination, "real", "inner"));
        // first -> hop (a link in dst) -> real: two hops, each read on its own mount's lane.
        Directory.CreateSymbolicLink(Path.Join(fixture.Destination, "hop"), Path.Join(fixture.Destination, "real"));
        Directory.CreateSymbolicLink(Path.Join(fixture.Source, "first"), Path.Join(fixture.Destination, "hop"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("first", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.StartsWith("Followed", StringComparison.Ordinal)), session.StatusForTests);
        Assert.Equal(Path.Join(fixture.Destination, "real"), session.PanelLocationForTests(0)?.Path);
    }

    [Fact]
    public void Facts_of_a_held_mount_neither_hold_nor_delay_another_mounts_facts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (MountPoints.Containing("/dev/shm/x") != "/dev/shm") { Assert.Skip("/dev/shm is not a mount of its own here."); return; }
        string shm = Path.Join("/dev/shm", "filecat-facts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shm);
        try
        {
            using var fixture = new TerminalSessionFixture("offloop-facts-lanes");
            string first = Path.Join(fixture.Source, "first.txt"), second = Path.Join(fixture.Source, "second.txt");
            File.WriteAllText(first, "1");
            File.WriteAllText(second, "2");
            string other = Path.Join(shm, "other.txt");
            File.WriteAllText(other, "o");
            var session = fixture.Start();
            Assert.True(fixture.WaitFor(frame => frame.Contains("second.txt", StringComparison.Ordinal)), fixture.Frame());
            session.FactsDeadline = TimeSpan.FromMilliseconds(200);
            fixture.FramesAdvanceClock = false;
            using (HeldLane.Named(session.IoForTests, LocalTerminalSession.FactsLane(other)))
            {
                // The held mount's row first: in one batch, on its lane, it held the healthy row behind it (review round 4, #11).
                session.WantFactsForTests(other);
                session.WantFactsForTests(first);
                Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.FactsReadForTests(first); },
                    TimeSpan.FromSeconds(5)));
                Assert.False(session.FactsReadForTests(other));
                // The held batch ran past its deadline: its backoff is its mount's, and the clock stands still, yet the
                // healthy mount's facts are read at once.
                Thread.Sleep(400);
                fixture.Frame();
                session.WantFactsForTests(second);
                Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.FactsReadForTests(second); },
                    TimeSpan.FromSeconds(5)));
            }
        }
        finally { Directory.Delete(shm, recursive: true); }
    }

    [Fact]
    public void A_link_targets_lane_is_its_normalized_targets_mount()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Mount points of Linux."); return; }
        if (MountPoints.Containing("/dev/shm/x") != "/dev/shm") { Assert.Skip("/dev/shm is not a mount of its own here."); return; }
        // "/tmp/../dev/shm/x" is on /dev/shm, not on the mount its first names suggest (review round 4, #11).
        Assert.Equal("link-target:/dev/shm", LocalTerminalSession.LinkTargetLane("/tmp/../dev/shm/x"));
    }

    [Fact]
    public void A_link_target_skipped_while_its_lane_hangs_is_read_when_the_lane_frees()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-target-skipped");
        Directory.CreateDirectory(Path.Join(fixture.Destination, "t1"));
        Directory.CreateSymbolicLink(Path.Join(fixture.Source, "l1"), Path.Join(fixture.Destination, "t1"));
        using var release = new ManualResetEventSlim();
        int calls = 0, before = 0;
        var session = fixture.Start();
        session.FactsDeadline = TimeSpan.FromMilliseconds(300);
        session.LinkTargetReader = target =>
        {
            if (Interlocked.Increment(ref calls) == 1) release.Wait(TimeSpan.FromSeconds(10));
            return (false, true);
        };
        try
        {
            Assert.True(fixture.WaitFor(frame => frame.Contains("l1", StringComparison.Ordinal)), fixture.Frame());
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return Volatile.Read(ref calls) >= 1; }, TimeSpan.FromSeconds(5)));
            // Past its deadline the first read holds its lane; a refresh asks again, and that read is skipped meanwhile. (The
            // facts may have been read twice before that, and the link's target with them.)
            Assert.True(fixture.WaitFor(_ => session.TargetLaneHeldForTests && session.FactsSettledForTests), fixture.Frame());
            // The lane's other worker is through with what was asked before.
            var asked = session.IoForTests.Run(LocalTerminalSession.LinkTargetLane(Path.Join(fixture.Destination, "t1")),
                IoPriority.Interactive, _ => { }, TestContext.Current.CancellationToken);
            Assert.True(SpinWait.SpinUntil(() => asked.IsCompleted, TimeSpan.FromSeconds(10)));
            before = Volatile.Read(ref calls);
            fixture.Key("R", KeyMods.Ctrl);
            for (int i = 0; i < 5; i++) { Thread.Sleep(100); fixture.Frame(); }
            Assert.Equal(before, Volatile.Read(ref calls));
        }
        finally { release.Set(); }
        // The lane frees: the skipped read starts then, not never (review round 4, #11).
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return Volatile.Read(ref calls) > before; }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Archive_keys_read_their_archives_check_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-archive-keys");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Join(tree, "member.txt"), "member");
        System.Formats.Tar.TarFile.CreateFromDirectory(tree, Path.Join(fixture.Source, "bundle.tar"), includeBaseDirectory: false);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("member.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The archive file's refusal is read off the loop for F3 on a member and F7 inside the archive (review round 4, #7).
            foreach (var (key, what) in new[] { ("F3", "F3 on a member"), ("F7", "F7 inside the archive"),
                ("F8", "F8 inside the archive"), ("F2", "F2 inside the archive") })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                fixture.Key(key);
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{what} took {watch.Elapsed}");
                Assert.StartsWith("Checking ", session.StatusForTests, StringComparison.Ordinal);
                Assert.Equal("Panels", fixture.Stack);
            }
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
    }

    [Fact]
    public void F5_into_an_archive_reads_its_archives_check_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-archive-add");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Join(tree, "member.txt"), "member");
        System.Formats.Tar.TarFile.CreateFromDirectory(tree, Path.Join(fixture.Destination, "bundle.tar"), includeBaseDirectory: false);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("member.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // F5 into the TARGET archive: its file's refusal is read off the loop (review round 4, #7; round 5, #9).
            var watch = System.Diagnostics.Stopwatch.StartNew();
            fixture.Key("F5");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"F5 into an archive took {watch.Elapsed}");
            Assert.StartsWith("Checking ", session.StatusForTests, StringComparison.Ordinal);
            Assert.Equal("Panels", fixture.Stack);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
    }

    [Fact]
    public void A_disk_images_tab_reads_its_reopen_check_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-image-tab");
        string image = Path.Join(fixture.Source, "deleted.img");
        using (var input = new System.IO.Compression.GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery",
            "fat12.img.gz")), System.IO.Compression.CompressionMode.Decompress))
        using (var output = File.Create(image))
            input.CopyTo(output);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("deleted.img", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        int reads = 0;
        // R's own volume read passes; the tab's check of the image, which follows it, is held (review round 4, #7; round 5, #9).
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path == image && Interlocked.Increment(ref reads) >= 2) release.Wait(TimeSpan.FromSeconds(10));
        };
        try
        {
            fixture.Key("End");
            fixture.Key("R");
            // Each frame drains what the scan posted, the tab's check among it: none may hold the loop for the check.
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (Volatile.Read(ref reads) < 2 && DateTime.UtcNow < until)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                fixture.Frame();
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"a frame took {watch.Elapsed} while the image's check was held");
                Thread.Sleep(20);
            }
            Assert.True(Volatile.Read(ref reads) >= 2, session.StatusForTests);
        }
        finally
        {
            fixture.Paths.BeforeRefusal = null;
            release.Set();
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("tiny.txt", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void No_question_opens_over_the_exports_submit_while_its_check_runs()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-export-question");
        File.WriteAllText(Path.Join(fixture.Source, "only.txt"), "kept");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(f => f.Contains("only.txt", StringComparison.Ordinal)));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(f => f.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E");
        Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
        string report = Path.Join(fixture.Destination, "usage.md");
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(report);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The submit (Enter, asked first and answered with Y; L-27) waits for its check; Help over the review and closed
            // onto it, then Enter: no question opens over the pending submit, whose Esc would close only the question
            // (review round 5, #1).
            fixture.Key("Enter");
            fixture.Key("Y");
            fixture.Key("F1");
            fixture.Key("Escape");
            fixture.Frame();
            fixture.Frame();
            fixture.Key("Enter");
            Assert.Null(session.OpenQuestionForTests);
            fixture.Key("Escape");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public void A_key_repeated_on_a_slow_lane_runs_only_its_latest_check()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-repeated");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        int reads = 0;
        // Every refusal read takes 400 ms, as on a slow mount that answers.
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (!path.StartsWith(fixture.Root, StringComparison.Ordinal)) return;
            Interlocked.Increment(ref reads);
            Thread.Sleep(400);
        };
        try
        {
            // D ten times, as a held key repeats: the checks a later D superseded never run, and none started for it holds
            // the loop (review round 5, #2).
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) fixture.Key("D");
            Assert.True(fixture.WaitFor(_ => fixture.Stack.Contains("DiskUsage", StringComparison.Ordinal)), fixture.Stack);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2.5), $"DiskUsage opened after {watch.Elapsed}");
            Assert.True(Volatile.Read(ref reads) <= 3, $"{reads} refusal reads for ten keys");
        }
        finally { fixture.Paths.BeforeRefusal = null; }
    }

    [Fact]
    public void An_answer_that_lands_under_Help_says_Help_covered_the_panels()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-help-covered");
        File.WriteAllText(Path.Join(fixture.Source, "z.txt"), "z");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("z.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            fixture.Key("F3");
            fixture.Key("F1");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        fixture.Key("Escape");
        // Nothing the key acted on changed: Help covered the panels as the answer landed (review round 5, #5).
        Assert.Contains("Help covered the page when its folder answered", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_on_a_result_and_on_a_set_row_shows_its_check_on_its_own_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-result-pending");
        File.WriteAllText(Path.Join(fixture.Source, "findme.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("findme.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("findme.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The results page draws no status: its own line shows the pending check, then why nothing was done (review
            // round 5, #6).
            fixture.Key("Enter");
            Assert.Contains("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
            Assert.True(fixture.WaitFor(_ => fixture.Frame(120, 30).Contains("did not answer in time", StringComparison.Ordinal)),
                fixture.Frame(120, 30));
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        session.PathCheckDeadline = TimeSpan.FromSeconds(10);
        Settle(fixture);
        // The set row: collected into a new set, Enter there shows its check on the set page.
        fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("U", KeyMods.Ctrl); fixture.Type("Picks"); fixture.Key("Enter");
        Assert.Contains("findme.txt", fixture.Frame(), StringComparison.Ordinal);
        using var second = new ManualResetEventSlim();
        HoldRefusals(fixture, second);
        try
        {
            fixture.Key("Enter");
            Assert.Contains("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            second.Set();
        }
        Assert.True(fixture.WaitFor(_ => fixture.Stack == "Panels"), fixture.Stack);
    }

    [Fact]
    public void The_find_forms_checking_goes_when_its_check_ends_after_another_began()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-form-stale");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F");
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The form's Enter waits for its check, and the form says so (review round 4, #9; round 5, #9).
            fixture.Key("Enter");
            Assert.Contains("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
            // Another check begins on the results page before the form's ends (review round 5, #7).
            fixture.Key("F2");
            fixture.Key("Enter");
            fixture.Key("Down");
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Settle(fixture);
        fixture.Key("F");
        Assert.DoesNotContain("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
    }

    [Fact]
    public void G_on_a_job_issue_reads_its_folders_check_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-issue-g");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        // A copy whose conflict is skipped leaves an issue that G opens in the panels.
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("S");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("F12");
        fixture.Key("D");
        fixture.Key("I");
        Assert.EndsWith("OperationDetail", fixture.Stack, StringComparison.Ordinal);
        string detail = fixture.Stack;
        using var release = new ManualResetEventSlim();
        HoldRefusals(fixture, release);
        try
        {
            // The issue's folder is checked off the loop (review round 4, #7), and the page, which draws no status, says so
            // on its own row (review round 5, #6).
            var watch = System.Diagnostics.Stopwatch.StartNew();
            fixture.Key("G");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"G took {watch.Elapsed}");
            Assert.Equal(detail, fixture.Stack);
            Assert.Contains("Checking the folder", fixture.Frame(120, 30), StringComparison.Ordinal);
        }
        finally
        {
            fixture.Paths!.BeforeRefusal = null;
            release.Set();
        }
        Assert.True(fixture.WaitFor(_ => fixture.Stack == "Panels"), fixture.Stack);
    }

    [Fact]
    public void A_check_queued_behind_one_that_hangs_hears_at_once_and_never_runs_later()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-queued-hung");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
        using var release = new ManualResetEventSlim();
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(10));
        };
        try
        {
            // D, then D again: the second waits behind the first, whose refusal read hangs. Once the first is past its
            // deadline the second hears at once, naming the path that hung (review round 4, #2 and #4).
            fixture.Key("D");
            fixture.Key("D");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                fixture.Frame();
                return session.StatusForTests.Contains("is still not answering", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(5)), session.StatusForTests);
            Assert.Equal("A check of " + TerminalText.PathEvidence(fixture.Source) + " is still not answering; nothing was done.",
                session.StatusForTests);
        }
        finally
        {
            fixture.Paths.BeforeRefusal = null;
            release.Set();
        }
        // The hung read returns: no D acts on it.
        for (int i = 0; i < 5; i++) { Thread.Sleep(100); fixture.Frame(); }
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void A_check_held_on_another_mount_leaves_this_mounts_checks_alone()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (MountPoints.Containing("/dev/shm/x") != "/dev/shm") { Assert.Skip("/dev/shm is not a mount of its own here."); return; }
        using var fixture = new TerminalSessionFixture("offloop-two-mounts");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("check:/dev/shm", LocalTerminalSession.CheckLane("/dev/shm/x"));
        // The other mount's check lane is held, as by a check that hangs there: D's check of src runs on its own mount's
        // lane and answers (review round 4, #12: a test with a second mount).
        using (HeldLane.Check(session.IoForTests, "/dev/shm/x"))
        {
            fixture.Key("D");
            Assert.True(fixture.WaitFor(_ => fixture.Stack.Contains("DiskUsage", StringComparison.Ordinal)), fixture.Stack);
        }
    }

    [Fact]
    public void The_refusal_walk_names_the_topmost_link_and_never_looks_through_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Symbolic links of the installed Linux paths."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-walk-").FullName;
        try
        {
            // x/l1 -> y, and y/l2 -> z. From the top, the walk stops at l1 and never looks through it; from the path
            // upwards, its first look resolved l1 (into whatever mount it points to) and named l2 (review round 4, #4).
            foreach (string folder in new[] { "x", "y", "z" }) Directory.CreateDirectory(Path.Join(root, folder));
            string l1 = Path.Join(root, "x", "l1");
            Directory.CreateSymbolicLink(l1, Path.Join(root, "y"));
            Directory.CreateSymbolicLink(Path.Join(root, "y", "l2"), Path.Join(root, "z"));
            Assert.Equal(TerminalText.PathEvidence(l1) + " is a symbolic link; panels open real folders only.",
                InstalledTerminalPaths.RefuseShown(Path.Join(l1, "l2", "f")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void The_installed_refusal_names_the_symbolic_link_on_a_path()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Symbolic links of the installed Linux paths."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-refuse-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Join(root, "real", "x"));
            string link = Path.Join(root, "lnk");
            Directory.CreateSymbolicLink(link, Path.Join(root, "real"));
            Assert.Equal(TerminalText.PathEvidence(link) + " is a symbolic link; panels open real folders only.",
                InstalledTerminalPaths.RefuseShown(Path.Join(link, "x")));
            Assert.Null(InstalledTerminalPaths.RefuseShown(Path.Join(root, "real", "x")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void An_answer_for_a_panel_that_changed_meanwhile_starts_nothing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("offloop-moved");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        using (HeldLane.Check(session.IoForTests, fixture.Source))
        {
            // H hashes the focused file; the focus moves before the check answers, so nothing is hashed.
            fixture.Key("H");
            Assert.Contains("Checking ", fixture.Frame(200, 24), StringComparison.Ordinal);
            fixture.Key("Home");
        }
        for (int i = 0; i < 20; i++) { fixture.Frame(); Thread.Sleep(10); }
        Assert.Equal("Panels", fixture.Stack);
        Assert.DoesNotContain("Checking ", fixture.Frame(200, 24), StringComparison.Ordinal);
    }
}
