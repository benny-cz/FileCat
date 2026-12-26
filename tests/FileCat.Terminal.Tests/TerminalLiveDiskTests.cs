using System.Collections.Concurrent;
using System.Runtime.Versioning;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Recovery;
using FileCat.Recovery.Unix;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Terminal gate 1: the installed Linux terminal scans a live disk (R on its device in /dev) only behind the qualified
/// conditions. The disk is unused and unmounted; the strict census finds no FileCat (an older one included), asking root
/// through pkexec when this account cannot see every process; the session holds the machine guard's exclusive scan from
/// before its review until the review is declined or the session ends; Enter checks everything again before the tab opens,
/// and the tab's reader holds the kernel's exclusive claim. The device itself is never read here: a fixture reader stands in.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class TerminalLiveDiskTests
{
    private const string Device = "/dev/loop0";

    [Fact]
    public void A_live_disk_is_reviewed_under_the_exclusive_scan_and_Esc_ends_the_hold()
    {
        using var run = Run.Start();
        if (run is null) return;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        string frame = run.Frame();
        Assert.Contains("held exclusively", frame, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("older one", frame, StringComparison.Ordinal);
        Assert.Contains("Enter Scan", frame, StringComparison.Ordinal);
        Assert.True(run.Session.HoldsDeviceScanForTests);
        // While the review is open no cooperating FileCat starts: its launch is refused before it writes.
        Assert.Throws<IOException>(() => run.Fixture.OpenGuard());
        run.Key("Escape");
        Assert.True(run.WaitFor(text => text.Contains("Scan not started", StringComparison.Ordinal)), run.Frame());
        Assert.False(run.Session.HoldsDeviceScanForTests);
        using var later = run.Fixture.OpenGuard();
        Assert.Equal(0, run.Opens);
    }

    [Fact]
    public void Enter_checks_again_then_opens_the_scan_whose_reader_holds_the_disk()
    {
        using var run = Run.Start();
        if (run is null) return;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        int censusesBefore = run.Censuses;
        run.Key("Enter");
        Assert.True(run.WaitFor(_ => run.Opens == 1 && run.Session.PanelLocationForTests(0) is { Scheme: Schemes.Recovery }), run.Frame());
        Assert.True(run.Censuses > censusesBefore, "Enter took the census again.");
        var location = Assert.IsType<Location>(run.Session.PanelLocationForTests(0));
        Assert.True(RecoveryProvider.IsDevice(location));
        Assert.Equal(Device, location.Container!.Path);
        // Once scanned, the hold lasts until the session ends; this session's own writes go only to other disks.
        Assert.True(run.Session.HoldsDeviceScanForTests);
        Assert.Throws<IOException>(() => run.Fixture.OpenGuard());
        Assert.NotNull(run.Session.RecoveryForTests.OpenDevice);
        run.Session.Dispose();
        using (var later = run.Fixture.OpenGuard()) { }
    }

    [Fact]
    public void A_deleted_file_on_a_held_disk_is_recovered_to_another_disk_through_the_reviewed_F5()
    {
        // The disk's bytes are the FAT12 recovery fixture, read through a reader that reports the chosen device's identity
        // and holds the claim, as the Linux reader does; F5 reviews the exact deleted file and a TARGET on another disk.
        string image = Path.Join(Path.GetTempPath(), "filecat-live-disk-fat12-" + Guid.NewGuid().ToString("N") + ".img");
        using (var input = new System.IO.Compression.GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery", "fat12.img.gz")),
            System.IO.Compression.CompressionMode.Decompress))
        using (var output = File.Create(image)) input.CopyTo(output);
        try
        {
            using var run = Run.Start(image: image);
            if (run is null) return;
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
            run.Key("Enter");
            Assert.True(run.WaitFor(frame => frame.Contains("Volume 1", StringComparison.Ordinal)), run.Frame());
            run.Focus("Volume 1");
            run.Key("Enter");
            Assert.True(run.WaitFor(frame => frame.Contains("tiny.txt", StringComparison.Ordinal)), run.Frame());
            run.Focus("tiny.txt");
            run.Key("F5");
            Assert.True(run.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), run.Frame());
            run.Key("Enter");
            string recovered = Path.Join(run.Fixture.Destination, "tiny.txt");
            Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return File.Exists(recovered) && !run.Session.HasActiveWork; },
                TimeSpan.FromSeconds(20)), run.Frame());
            Assert.StartsWith("tiny.txt:00000000", File.ReadAllText(recovered), StringComparison.Ordinal);
            Assert.Equal(1, run.Opens);
        }
        finally { File.Delete(image); }
    }

    [Fact]
    public void A_FileCat_found_by_the_recheck_under_the_claim_refuses_and_the_held_disk_closes_unread()
    {
        // The census is clear before the review and finds a FileCat after Enter: the disk was opened, held exclusively,
        // for that census; nothing was read, the reader closed and the machine scan ended.
        int calls = 0;
        using var run = Run.Start(census: () => ++calls > 1);
        if (run is null) return;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        run.Key("Enter");
        Assert.True(run.WaitFor(frame => frame.Contains("another FileCat is running", StringComparison.Ordinal)), run.Frame());
        Assert.Equal(1, run.Opens);
        Assert.Equal(0, run.LastDisk!.Reads);
        Assert.Equal(1, run.LastDisk.Disposals);
        Assert.False(run.Session.HoldsDeviceScanForTests);
        Assert.NotEqual(Schemes.Recovery, run.Session.PanelLocationForTests(0)!.Scheme);
    }

    [Fact]
    public void The_same_disk_scanned_again_replaces_the_earlier_reader_before_the_new_exclusive_open()
    {
        using var run = Run.Start();
        if (run is null) return;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        run.Key("Enter");
        Assert.True(run.WaitFor(_ => run.Opens == 1 && run.LastDisk is { Reads: > 0 }), run.Frame());
        var earlier = run.LastDisk!;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        run.Key("Enter");
        Assert.True(run.WaitFor(_ => run.Opens == 2 && !ReferenceEquals(run.LastDisk, earlier) && run.LastDisk is { Reads: > 0 }), run.Frame());
        Assert.Equal(1, earlier.Disposals);
        Assert.DoesNotContain("in use", run.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_review_never_replaces_a_page_opened_while_the_disk_was_checked()
    {
        using (var run = Run.Start())
        {
            if (run is null) return;
            run.Session.BeginDeviceScan(Device);
            // The checks answer through the loop: S opens the panel's find prompt before they arrive.
            run.Key("S");
            Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return !run.Session.DeviceScanBusyForTests; }, TimeSpan.FromSeconds(10)));
            Assert.Equal("PanelFind", run.Session.PageStackForTests);
            Assert.False(run.Session.HoldsDeviceScanForTests);
            run.Key("Escape");
            Assert.Equal("Panels", run.Session.PageStackForTests);
            using (var other = run.Fixture.OpenGuard()) { }
            // Nothing stayed busy: R works again, and its review shows over the panels.
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.Session.DeviceScanBusyForTests);
            Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
            run.Key("Escape");
            Assert.Equal(0, run.Opens);
        }
        // Root's census is not asked over another page either: pkexec would take the terminal from it.
        using (var run = Run.Start(census: () => null))
        {
            if (run is null) return;
            run.Session.RootCensusCommandForTests = (_, _, _) => ("/bin/false", [], "0123456789ABCDEF0123456789ABCDEF");
            run.Session.BeginDeviceScan(Device);
            run.Key("S");
            Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return !run.Session.DeviceScanBusyForTests; }, TimeSpan.FromSeconds(10)));
            Assert.Equal(0, run.Handoffs);
            Assert.Null(run.Session.TakeHandoff());
            Assert.False(run.Session.HoldsDeviceScanForTests);
        }
    }

    [Fact]
    public void A_page_Operations_opened_during_Enters_checks_stays_and_the_review_closes_in_its_own_place()
    {
        using var run = Run.Start();
        if (run is null) return;
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        run.Key("Enter");
        // Before Enter's checks answer: F12 (Operations), then I (its Interrupted page, above it).
        run.Key("F12");
        run.Key("I");
        Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return run.LastDisk is { Reads: > 0 }; }, TimeSpan.FromSeconds(15)), run.Frame());
        // The page Operations opened is still shown; beneath it the review gave way to the panels, whose new tab scans.
        Assert.Equal("Panels > Operations > Interrupted", run.Session.PageStackForTests);
        Assert.Contains("INTERRUPTED JOBS", run.Frame(), StringComparison.Ordinal);
        run.Key("Escape");
        run.Key("Escape");
        Assert.Equal("Panels", run.Session.PageStackForTests);
        Assert.True(run.WaitFor(_ => run.Session.PanelLocationForTests(0) is { Scheme: Schemes.Recovery }), run.Frame());
        Assert.True(run.Session.HoldsDeviceScanForTests);
    }

    [Fact]
    public void With_eight_tabs_open_no_scan_opens_and_the_disk_and_the_hold_are_released_unread()
    {
        using var run = Run.Start();
        if (run is null) return;
        for (int tabs = 2; tabs <= 8; tabs++)
        {
            run.Session.OnKey(new KeyChord("T", KeyMods.Ctrl), null);
            string opened = $"Opened tab {tabs}/{tabs}";
            Assert.True(run.WaitFor(frame => frame.Contains(opened, StringComparison.Ordinal)), run.Frame());
        }
        run.Session.BeginDeviceScan(Device);
        Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
        run.Key("Enter");
        Assert.True(run.WaitFor(frame => frame.Contains("eight tabs", StringComparison.OrdinalIgnoreCase)), run.Frame());
        Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return run.LastDisk is { Disposals: 1 }; }, TimeSpan.FromSeconds(10)), run.Frame());
        Assert.Equal(0, run.LastDisk!.Reads);
        Assert.False(run.Session.HoldsDeviceScanForTests);
        Assert.Equal("Panels", run.Session.PageStackForTests);
        using var later = run.Fixture.OpenGuard();
    }

    [Fact]
    public void Enter_never_waits_on_the_loop_for_a_scan_running_in_another_tab()
    {
        using var gate = new ManualResetEventSlim(false);
        using var run = Run.Start(firstReadGate: gate);
        if (run is null) return;
        try
        {
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
            run.Key("Enter");
            // The first scan reads, and waits there holding the provider's lock, as a long search does.
            Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return run.LastDisk is { Reads: > 0 }; }, TimeSpan.FromSeconds(15)), run.Frame());
            var first = run.LastDisk!;
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
            // Enter on a thread of its own, so a key that waits on the loop is seen here, bounded, without blocking on a task.
            using var entered = new ManualResetEventSlim();
            var enter = Task.Factory.StartNew(() =>
            {
                try { run.Key("Enter"); }
                finally { entered.Set(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "Enter waited on the loop for the other scan.");
            Assert.True(SpinWait.SpinUntil(() => enter.IsCompleted, TimeSpan.FromSeconds(5)));
            Assert.False(enter.IsFaulted, enter.Exception?.ToString());
            Assert.True(run.WaitFor(frame => frame.Contains("Checking" + (char)0x2026, StringComparison.Ordinal)), run.Frame());
            run.Key("Escape");
            Assert.True(run.WaitFor(frame => frame.Contains("Scan not started", StringComparison.Ordinal)), run.Frame());
            gate.Set();
            // The first scan ends; Enter's choice then replaced it (its reader closed) and, declined, closed its own unread.
            Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return first.Disposals == 1 && run.LastDisk is { Disposals: 1 } second &&
                !ReferenceEquals(second, first); }, TimeSpan.FromSeconds(15)), run.Frame());
            Assert.Equal(0, run.LastDisk!.Reads);
        }
        finally { gate.Set(); }
    }

    [Fact]
    public void A_disk_in_use_or_another_FileCat_refuses_before_the_review_and_holds_nothing()
    {
        using (var run = Run.Start(use: ["/dev/loop0p1 is mounted at /media/user/STICK"]))
        {
            if (run is null) return;
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("while it is in use", StringComparison.Ordinal)), run.Frame());
            Assert.False(run.Session.HoldsDeviceScanForTests);
            Assert.DoesNotContain("SCAN A LIVE DISK", run.Frame(), StringComparison.Ordinal);
            using var other = run.Fixture.OpenGuard();
        }
        using (var run = Run.Start(census: () => true))
        {
            if (run is null) return;
            // The census comes before the disk is opened even to see whether reading it needs approval.
            int approvals = 0;
            run.Session.DeviceNeedsApprovalForTests = _ => { Interlocked.Increment(ref approvals); return false; };
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("another FileCat is running", StringComparison.Ordinal)), run.Frame());
            Assert.False(run.Session.HoldsDeviceScanForTests);
            Assert.Equal(0, Volatile.Read(ref approvals));
        }
        using (var run = Run.Start(shares: true))
        {
            if (run is null) return;
            run.Session.BeginDeviceScan(Device);
            Assert.True(run.WaitFor(frame => frame.Contains("its own folders are on that disk", StringComparison.Ordinal)), run.Frame());
            Assert.False(run.Session.HoldsDeviceScanForTests);
        }
    }

    [Theory]
    [InlineData("clear", 0, true)]
    [InlineData("running", 0, false)]
    [InlineData("clear", 126, false)]
    public void An_unknown_census_asks_root_through_pkexec_and_only_a_clear_answer_admits(string answer, int exit, bool admitted)
    {
        using var run = Run.Start(census: () => null);
        if (run is null) return;
        string? nonce = null;
        run.Session.RootCensusCommandForTests = (program, _, _) =>
        {
            nonce = "0123456789ABCDEF0123456789ABCDEF";
            return ("/bin/sh", ["-c", $"echo FileCatRecoveryProcessCensusV1:{nonce}:{answer}; exit {exit}"], nonce);
        };
        run.Session.BeginDeviceScan(Device);
        Assert.True(SpinWait.SpinUntil(() => { run.Drain(); return run.Handoffs > 0; }, TimeSpan.FromSeconds(10)));
        var handoff = Assert.IsType<TerminalHandoff>(run.Session.TakeHandoff());
        Assert.True(handoff.CaptureOutput);
        Assert.Contains("pkexec asks an administrator", handoff.Banner, StringComparison.Ordinal);
        Assert.False(run.Session.HoldsDeviceScanForTests); // the hold is taken only after a clear census
        int code = handoff.Run();
        run.Session.HandoffFinished(handoff, code);
        if (admitted)
        {
            Assert.True(run.WaitFor(frame => frame.Contains("SCAN A LIVE DISK", StringComparison.Ordinal)), run.Frame());
            Assert.True(run.Session.HoldsDeviceScanForTests);
        }
        else
        {
            Assert.True(run.WaitFor(frame => frame.Contains(answer == "running" ? "another FileCat is running" : "cannot tell whether",
                StringComparison.Ordinal)), run.Frame());
            Assert.False(run.Session.HoldsDeviceScanForTests);
        }
        Assert.Equal(0, run.Opens);
    }

    [Fact]
    public void The_root_census_entry_answers_before_any_terminal_state_and_refuses_an_ordinary_account()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) { Assert.Skip("An ordinary Linux account."); return; }
        var output = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(output);
        try
        {
            Assert.Equal(2, TerminalEntry.RunPaired([LinuxRecoveryCensus.Argument,
                Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "0123456789ABCDEF0123456789ABCDEF"]));
        }
        finally { Console.SetOut(previous); }
        Assert.Equal("", output.ToString());
    }

    /// <summary>An installed terminal session on a private machine guard, with the disk's facts and census given.</summary>
    private sealed class Run : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly OwnerDispatcher _owner;
        private readonly InstalledTerminalPaths _paths;
        private bool _disposed;
        internal Fixture Fixture { get; }
        internal LocalTerminalSession Session { get; }
        internal int Opens;
        internal int Censuses;
        internal int Handoffs;
        internal FixtureDisk? LastDisk;

        private Run(Fixture fixture, IReadOnlyList<string> use, Func<bool?> census, bool? shares, string? image,
            ManualResetEventSlim? firstReadGate)
        {
            Fixture = fixture;
            _paths = InstalledTerminalPaths.Open(LaunchAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot),
                fixture.Data, fixture.Source, fixture.Destination, "live-disk-test");
            _owner = new OwnerDispatcher(action => _pending.Enqueue(action));
            Session = new LocalTerminalSession(_paths, _owner);
            _paths.CompleteStartup();
            var stat = UnixFiles.Stat(Device, followLinks: true)!.Value;
            byte[]? bytes = image is null ? null : File.ReadAllBytes(image);
            long length = bytes?.LongLength ?? 64L << 20;
            var disk = new UnixBlockDevice(Device, length, "fixture disk", DiskBus.LoopDevice, false, null, [], null)
            { Identity = stat.Identity.ToString() };
            Session.DeviceListForTests = () => [disk];
            Session.DeviceUseForTests = (_, _) => [.. use.Select(reason => LocalizedText.Rendered(reason))];
            Session.DeviceSharesDiskForTests = (_, _) => shares;
            Session.DeviceCensusForTests = () => { Interlocked.Increment(ref Censuses); return census(); };
            Session.DeviceNeedsApprovalForTests = _ => false;
            Session.HandoffRequested += () => Interlocked.Increment(ref Handoffs);
            // The device is never read here: the scan's reader is a fixture with the selected disk's identity and size.
            Session.RecoveryForTests.OpenDevice = (path, name, _) =>
            {
                Interlocked.Increment(ref Opens);
                // As the kernel's exclusive claim does: a second reader of a disk that is still held is refused.
                if (LastDisk is { Disposals: 0 }) throw new DeviceInUseException(path);
                return LastDisk = new FixtureDisk(stat.Identity.ToString(), length, name, bytes, Opens == 1 ? firstReadGate : null);
            };
            WaitFor(frame => frame.Contains("src", StringComparison.Ordinal) || frame.Length > 0);
            // The first listing may briefly hold the account; the scan refuses while this session has work in progress.
            SpinWait.SpinUntil(() => { Drain(); return !Session.HasActiveWork; }, TimeSpan.FromSeconds(10));
        }

        internal static Run? Start(IReadOnlyList<string>? use = null, Func<bool?>? census = null, bool? shares = false, string? image = null,
            ManualResetEventSlim? firstReadGate = null)
        {
            if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
            { Assert.Skip("An ordinary Linux account and a private machine guard are required."); return null; }
            if (UnixFiles.Stat(Device) is not { FileType: 0x6000 })
            { Assert.Skip(Device + " is not a block device here."); return null; }
            var fixture = new Fixture();
            try { return new Run(fixture, use ?? [], census ?? (() => false), shares, image, firstReadGate); }
            catch { fixture.Dispose(); throw; }
        }

        internal void Drain() { while (_pending.TryDequeue(out var action)) action(); }
        internal string Frame() { Drain(); return Session.Render(100, 30).AsMonospaceText(); }
        internal bool WaitFor(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        internal void Key(string name) => Session.OnKey(new KeyChord(name, KeyMods.None), null);

        /// <summary>S, the name, Enter: the panel's search focuses the row; Up and Down clear its message.</summary>
        internal void Focus(string name)
        {
            // A listing that still grows ends a search in it.
            Assert.True(WaitFor(_ => Session.ActiveListingEndedForTests), Frame());
            Key("S");
            foreach (char c in name)
                Session.OnKey(new KeyChord(char.IsAsciiLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString(),
                    char.IsAsciiLetterUpper(c) ? KeyMods.Shift : KeyMods.None), c.ToString());
            Key("Enter");
            Assert.True(WaitFor(frame => frame.Contains(">  " + name, StringComparison.Ordinal)), Frame());
            Key("Up");
            Key("Down");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Session.Dispose();
            _owner.Stop();
            _paths.Dispose();
            Fixture.Dispose();
        }
    }

    /// <summary>
    /// The selected disk's size and identity, holding the claim as the Linux reader does: zeros, or a fixture image's bytes.
    /// With a gate, each read waits for it (a scan in progress, holding the provider's lock).
    /// </summary>
    private sealed class FixtureDisk(string identity, long length, string description, byte[]? bytes, ManualResetEventSlim? gate = null)
        : IBlockSource, IDeviceSelectionIdentity, IExclusiveDeviceClaim
    {
        private int _reads, _disposals;
        public string Description => description;
        public long Length => length;
        public string? SelectionIdentity => identity;
        public bool HoldsExclusiveClaim => Volatile.Read(ref _disposals) == 0;
        internal int Reads => Volatile.Read(ref _reads);
        internal int Disposals => Volatile.Read(ref _disposals);
        public int Read(long offset, Span<byte> buffer)
        {
            Interlocked.Increment(ref _reads);
            gate?.Wait(TimeSpan.FromSeconds(30));
            int count = (int)Math.Min(buffer.Length, Math.Max(0, Length - offset));
            if (bytes is null) buffer[..count].Clear();
            else bytes.AsSpan((int)offset, count).CopyTo(buffer);
            return count;
        }
        public void Dispose() => Interlocked.Increment(ref _disposals);
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-live-disk-").FullName;
        internal string Source => Path.Join(_root, "src");
        internal string Destination => Path.Join(_root, "dst");
        internal string Data => Path.Join(_root, "data");
        internal string AccountRoot => Path.Join(_root, "account", "filecat-mutation-v1");

        internal Fixture()
        {
            foreach (string leaf in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
            {
                string path = Path.Join(_root, leaf);
                File.WriteAllBytes(path, []);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
            foreach (string folder in new[] { Source, Destination, Data, Path.GetDirectoryName(AccountRoot)! })
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        internal MachineLaunchGuard OpenGuard() => MachineLaunchGuard.OpenFixture(_root, UnixPermissions.CurrentUserId);
        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
        }
    }
}
