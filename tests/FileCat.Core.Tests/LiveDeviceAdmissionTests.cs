using System.Diagnostics;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.State;
using FileCat.Recovery;
using FileCat.Recovery.Unix;

namespace FileCat.Core.Tests;

/// <summary>
/// Terminal gate 1, the mixed-version live-device gate: what lets a Linux live-disk scan proceed and what refuses it. The
/// reader holds the kernel's exclusive claim (O_EXCL, directly or through UDisks2's flags), a device in use is named before
/// the question, the strict census asks root when it cannot see every process, the scan owner's writes stay off the disk,
/// and an ordinary build never waits at a trace checkpoint. The claim itself on a real block device needs root and a loop
/// device: <see cref="A_held_loop_disk_cannot_be_mounted_and_a_mounted_one_cannot_be_held"/>.
/// </summary>
public sealed class LiveDeviceAdmissionTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    [Fact]
    public void UDisks2_is_asked_for_an_exclusive_descriptor_with_O_EXCL_and_O_CLOEXEC()
    {
        var body = new DBusWriter();
        body.Value(new DBusValue.Str("r"));
        body.Value(UDisks.Options(interactive: true, exclusive: true));
        // "r", then a{sv} with one entry: "flags" -> variant "i" 0x00080080 (O_EXCL 0x80 | O_CLOEXEC 0x80000), the integer
        // aligned to 4 after the variant's signature.
        Assert.Equal(Hex("01000000 72 00 0000 14000000 00000000 05000000" +
            Convert.ToHexString("flags"u8) + "00 016900 000000 80000800"), body.Bytes);
        var reader = new DBusReader(body.Bytes, 0);
        Assert.Equal("r", reader.String());
        Assert.Equal(20u, reader.UInt32());
        reader.Pad(8);
        Assert.Equal("flags", reader.String());
        Assert.Equal("i", reader.Signature());
        Assert.Equal(0x80080u, reader.UInt32());

        // Not exclusive (macOS has its own route; tests of older behaviour): no flags entry at all.
        Assert.Empty(UDisks.Options(interactive: true, exclusive: false).Entries);
        Assert.Equal(["auth.no_user_interaction", "flags"], UDisks.Options(interactive: false, exclusive: true).Entries.Select(e => e.Key));
    }

    [Fact]
    public void A_busy_exclusive_open_is_a_device_in_use_and_refused_access_asks_the_system()
    {
        Assert.IsType<DeviceInUseException>(UnixNative.ExclusiveOpenError(16, "/dev/sdx"));
        Assert.IsType<UnauthorizedAccessException>(UnixNative.ExclusiveOpenError(13, "/dev/sdx"));
        Assert.IsType<UnauthorizedAccessException>(UnixNative.ExclusiveOpenError(1, "/dev/sdx"));
        Assert.Contains("not present", UnixNative.ExclusiveOpenError(2, "/dev/sdx").Message, StringComparison.Ordinal);
        Assert.Contains("no medium", UnixNative.ExclusiveOpenError(123, "/dev/sdx").Message, StringComparison.Ordinal);
        var inUse = Assert.IsType<DeviceInUseException>(UnixNative.ExclusiveOpenError(16, "/dev/sdx"));
        Assert.Equal("/dev/sdx", inUse.Device);
        Assert.Contains("mounted", inUse.Message, StringComparison.Ordinal);
        Assert.Contains("older one", inUse.Message, StringComparison.Ordinal);

        // UDisks2 opens the device itself: the kernel's EBUSY comes back as text in its Error.Failed.
        var inner = new IOException("fixture");
        Assert.IsType<DeviceInUseException>(UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.Failed",
            "Error opening device /dev/sdx: Device or resource busy", exclusive: true, inner));
        var other = UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.Failed", "Error opening device /dev/sdx: I/O error", exclusive: true,
            inner, inUse: _ => false);
        Assert.IsNotType<DeviceInUseException>(other);
        Assert.Contains("unmount it first", other.Message, StringComparison.Ordinal);
        // In another language (the daemon's own) the text has no "busy": what visibly uses the device decides.
        const string Translated = "Error opening device /dev/sdx: Zarizeni nebo zdroj je pouzivan";
        Assert.IsType<DeviceInUseException>(UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.Failed", Translated, exclusive: true,
            inner, inUse: device => device == "/dev/sdx"));
        var unexplained = UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.Failed", Translated, exclusive: true, inner, inUse: _ => false);
        Assert.IsNotType<DeviceInUseException>(unexplained);
        Assert.Contains("unmount it first", unexplained.Message, StringComparison.Ordinal);
        Assert.IsNotType<DeviceInUseException>(UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.Failed",
            "Error opening device /dev/sdx: Device or resource busy", exclusive: false, inner));
        Assert.IsType<UnauthorizedAccessException>(UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.NotAuthorized", "no", true, inner));
        Assert.IsType<OperationCanceledException>(UDisks.Failure("/dev/sdx", "org.freedesktop.UDisks2.Error.NotAuthorizedDismissed", "no", true, inner));
    }

    [Fact]
    public void The_Linux_reader_reports_its_exclusive_claim_until_it_closes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The exclusive device claim is Linux's."); return; }
        // On a regular file Linux ignores O_EXCL without O_CREAT: the same open path reads an image (CI's loop device and the
        // root-only test below show the claim on a block device).
        string image = Path.Combine(_dir.Path, "claim.img");
        var bytes = Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(image, bytes);
        var source = UnixDeviceSource.Open(image, "claim image", TestContext.Current.CancellationToken);
        Assert.True(source.HoldsExclusiveClaim);
        var read = new byte[bytes.Length];
        Assert.Equal(read.Length, source.Read(0, read));
        Assert.Equal(bytes, read);
        source.Dispose();
        Assert.False(source.HoldsExclusiveClaim);

        // A reader opened another way (a fixture's own opener) claims nothing.
        using var plain = UnixDeviceSource.Open(image, "plain image", TestContext.Current.CancellationToken,
            (path, _) => File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Assert.False(plain.HoldsExclusiveClaim);
    }

    [Fact]
    public void What_uses_a_disk_is_named_before_the_question_mounts_holders_and_swap()
    {
        string sys = Path.Combine(_dir.Path, "sys");
        Directory.CreateDirectory(Path.Combine(sys, "class", "block", "sdb", "holders"));
        Directory.CreateDirectory(Path.Combine(sys, "class", "block", "sdb1", "holders"));
        Directory.CreateDirectory(Path.Combine(sys, "class", "block", "sdb2", "holders", "dm-3"));
        Directory.CreateDirectory(Path.Combine(sys, "class", "block", "dm-3", "dm"));
        File.WriteAllText(Path.Combine(sys, "class", "block", "dm-3", "dm", "name"), "luks-cafe\n");
        string swaps = Path.Combine(_dir.Path, "swaps");
        File.WriteAllText(swaps, "Filename\tType\tSize\tUsed\tPriority\n/dev/sdb3 partition 1024 0 -2\n/swap.img file 2048 0 -3\n");
        var disk = new UnixBlockDevice("/dev/sdb", 8L << 30, "Silicon-Power8G", DiskBus.Usb, true, null, [], null);
        var first = new UnixBlockDevice("/dev/sdb1", 1L << 30, "Silicon-Power8G", DiskBus.Usb, true, "/dev/sdb", ["/media/user/STICK"], "vfat");
        var second = new UnixBlockDevice("/dev/sdb2", 1L << 30, "Silicon-Power8G", DiskBus.Usb, true, "/dev/sdb", [], null);
        var third = new UnixBlockDevice("/dev/sdb3", 1L << 30, "Silicon-Power8G", DiskBus.Usb, true, "/dev/sdb", [], null);
        var other = new UnixBlockDevice("/dev/sdc1", 1L << 30, null, DiskBus.Usb, true, "/dev/sdc", ["/media/user/OTHER"], "vfat");
        var all = new[] { disk, first, second, third, other };

        var reasons = UnixDisks.LinuxUse(disk, all, sys, swaps);
        Assert.Equal(["/dev/sdb1 is mounted at /media/user/STICK", "/dev/sdb2 is used by /dev/dm-3 (luks-cafe)",
            "/dev/sdb3 is swap space in use"], reasons.Select(reason => reason.ToString()));
        // A mounted partition chosen as a volume names its own mount; an unused disk has nothing to name.
        Assert.Equal(["/dev/sdb1 is mounted at /media/user/STICK"], UnixDisks.LinuxUse(first, all, sys, swaps).Select(reason => reason.ToString()));
        var clean = new UnixBlockDevice("/dev/sdd", 1L << 30, null, DiskBus.Usb, true, null, [], null);
        Assert.Empty(UnixDisks.LinuxUse(clean, [clean], sys, Path.Combine(_dir.Path, "no-swaps")));
    }

    [Fact]
    public void The_strict_census_takes_an_unknown_answer_again_and_root_decides_what_stays_unknown()
    {
        int calls = 0;
        Assert.Null(LinuxRecoveryCensus.Ordinary(() => { calls++; return null; }, () => { }));
        Assert.Equal(3, calls);
        calls = 0;
        Assert.False(LinuxRecoveryCensus.Ordinary(() => ++calls < 2 ? null : false, () => { }));
        Assert.Equal(2, calls);
        Assert.True(LinuxRecoveryCensus.Ordinary(() => true, () => { }));

        const string nonce = "0123456789ABCDEF0123456789ABCDEF";
        Assert.False(LinuxRecoveryCensus.ParseReply($"FileCatRecoveryProcessCensusV1:{nonce}:clear\n", nonce, 0));
        Assert.True(LinuxRecoveryCensus.ParseReply($"FileCatRecoveryProcessCensusV1:{nonce}:running\n", nonce, 0));
        // Another nonce, another exit, a dismissed pkexec (126/127), or nothing at all: unknown, so the scan is refused.
        Assert.Null(LinuxRecoveryCensus.ParseReply($"FileCatRecoveryProcessCensusV1:{nonce}:clear", nonce.Replace('0', '1'), 0));
        Assert.Null(LinuxRecoveryCensus.ParseReply($"FileCatRecoveryProcessCensusV1:{nonce}:clear", nonce, 3));
        Assert.Null(LinuxRecoveryCensus.ParseReply("", nonce, 126));
        Assert.Null(LinuxRecoveryCensus.ParseReply(null, nonce, 0));
        Assert.Null(LinuxRecoveryCensus.ParseReply($"FileCatRecoveryProcessCensusV1:{nonce}:clear", "short", 0));
    }

    [Fact]
    public void The_root_census_answers_only_as_root_for_a_live_parent_and_leaves_that_parent_out()
    {
        const string nonce = "0123456789ABCDEF0123456789ABCDEF";
        // The helper runs in this test process here, so a live fixture process stands in for the FileCat that asked.
        using var sleeper = StartSleeper();
        string pid = sleeper.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var output = new StringWriter();
        Assert.Equal(2, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, pid, nonce], output, _ => false, root: false));
        Assert.Equal(2, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, "1", nonce], output, _ => false, root: true));
        Assert.Equal(2, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, pid, "bad"], output, _ => false, root: true));
        Assert.Equal(2, LinuxRecoveryCensus.RunHelper(["--other", pid, nonce], output, _ => false, root: true));
        Assert.Equal("", output.ToString());

        int? excluded = null;
        Assert.Equal(0, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, pid, nonce], output,
            parentPid => { excluded = parentPid; return false; }, root: true));
        Assert.Equal(sleeper.Id, excluded);
        Assert.Equal($"FileCatRecoveryProcessCensusV1:{nonce}:clear", output.ToString().Trim());
        output = new StringWriter();
        Assert.Equal(0, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, pid, nonce], output, _ => true, root: true));
        Assert.Equal($"FileCatRecoveryProcessCensusV1:{nonce}:running", output.ToString().Trim());
        output = new StringWriter();
        Assert.Equal(3, LinuxRecoveryCensus.RunHelper([LinuxRecoveryCensus.Argument, pid, nonce], output, _ => null, root: true));
        Assert.Equal("", output.ToString());
        sleeper.Kill();
        sleeper.WaitForExit(10_000);
    }

    private static Process StartSleeper()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 > nul")
            : new ProcessStartInfo("/bin/sleep", "30");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        return Process.Start(start)!;
    }

    [Fact]
    public void The_root_census_command_runs_this_program_through_pkexec_with_a_fresh_nonce()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("pkexec and the root census are Linux's."); return; }
        string pkexec = Path.Combine(_dir.Path, "pkexec");
        File.WriteAllText(pkexec, "");
        Assert.Null(LinuxRecoveryCensus.RootCommand("/opt/filecat/filecat-tui", null, Path.Combine(_dir.Path, "missing")));
        Assert.Null(LinuxRecoveryCensus.RootCommand(null, null, pkexec));
        Assert.Null(LinuxRecoveryCensus.RootCommand("relative/filecat-tui", null, pkexec));
        var command = Assert.NotNull(LinuxRecoveryCensus.RootCommand("/opt/filecat/filecat-tui", null, pkexec));
        Assert.Equal(pkexec, command.Executable);
        Assert.Equal(["/opt/filecat/filecat-tui", LinuxRecoveryCensus.Argument,
            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), command.Nonce], command.Arguments);
        Assert.Matches("^[0-9A-F]{32}$", command.Nonce);
        Assert.NotEqual(command.Nonce, LinuxRecoveryCensus.RootCommand("/opt/filecat/filecat-tui", null, pkexec)!.Value.Nonce);
        // A program run through dotnet names its entry assembly, which must be absolute.
        Assert.Null(LinuxRecoveryCensus.RootCommand("/usr/bin/dotnet", "FileCat.dll", pkexec));
        Assert.Equal("/opt/filecat/FileCat.dll",
            LinuxRecoveryCensus.RootCommand("/usr/bin/dotnet", "/opt/filecat/FileCat.dll", pkexec)!.Value.Arguments[1]);
    }

    [Fact]
    public void While_a_disk_is_held_the_scan_owners_writes_go_only_to_other_disks()
    {
        string scanned = Path.GetFullPath(Path.Combine(_dir.Path, "scanned")), unknown = Path.GetFullPath(Path.Combine(_dir.Path, "unknown"));
        string elsewhere = Path.GetFullPath(Path.Combine(_dir.Path, "elsewhere"));
        bool? Shares(string device, string folder) => folder.StartsWith(scanned, StringComparison.Ordinal) ? true
            : folder.StartsWith(unknown, StringComparison.Ordinal) ? null : false;
        string[] held = ["/dev/sdb"];
        Assert.Null(DeviceScanWrites.Admit([scanned], [], Shares));
        Assert.Contains("is on the disk being scanned", DeviceScanWrites.Admit([Path.Combine(scanned, "x")], held, Shares), StringComparison.Ordinal);
        Assert.Contains("cannot tell whether", DeviceScanWrites.Admit([unknown], held, Shares), StringComparison.Ordinal);
        Assert.Contains("does not say where it writes", DeviceScanWrites.Admit(null, held, Shares), StringComparison.Ordinal);
        Assert.Contains("cannot tell which disk", DeviceScanWrites.Admit(["<all locations>"], held, Shares), StringComparison.Ordinal);
        Assert.Null(DeviceScanWrites.Admit([elsewhere, "sftp:/home/user/x", Path.Combine(elsewhere, "a.zip") + "!inner/x"], held, Shares));
        Assert.Equal(elsewhere, DeviceScanWrites.DiskPath(elsewhere, out bool remote));
        Assert.False(remote);
        Assert.Null(DeviceScanWrites.DiskPath("ftp:/x", out remote));
        Assert.True(remote);
    }

    [Fact]
    public async Task A_held_live_disks_items_match_their_review_only_while_its_reader_holds_the_claim()
    {
        // The terminal's reviewed F5 recovers a live disk's item only while the scan that listed it still holds the disk
        // exclusively (nothing can have mounted it since); a closed scan or a reader without the claim refuses.
        if (OperatingSystem.IsWindows()) { Assert.Skip("Native descriptor identities require Linux or macOS."); return; }
        string image = Path.Combine(_dir.Path, "held-disk.img");
        UnixHeldSourcePathTests.WriteImage(image, "recovered from a held disk"u8.ToArray());
        string identity = Core.FileSystem.UnixFiles.Stat(image, followLinks: true)!.Value.Identity.ToString();
        bool claim = true;
        var recovery = new RecoveryProvider();
        recovery.OpenDevice = (path, description, ct) => new ClaimingSource(UnixDeviceSource.Open(path, description, ct,
            (p, _) => File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)), () => claim);
        var location = recovery.ForDevice(image, "held disk", volume: 1, length: new FileInfo(image).Length, identity: identity);
        try
        {
            var docs = location.WithPath("docs");
            var sink = new UnixHeldSourcePathTests.Sink();
            await recovery.EnumerateAsync(docs, sink, TestContext.Current.CancellationToken);
            var entry = sink.Entries.Single(row => row.Name == "_EPORT.TXT");
            var item = recovery.GetItemRef(docs, entry);
            Assert.True(recovery.MatchesSelectedSources([item], TestContext.Current.CancellationToken));
            claim = false;
            Assert.False(recovery.MatchesSelectedSources([item], TestContext.Current.CancellationToken));
            claim = true;
            Assert.True(recovery.MatchesSelectedSources([item], TestContext.Current.CancellationToken));
            recovery.CloseAll();
            Assert.False(recovery.MatchesSelectedSources([item], TestContext.Current.CancellationToken));
        }
        finally { recovery.CloseAll(); }
    }

    [Fact]
    public async Task Choosing_a_held_disk_again_closes_its_earlier_reader_first_so_the_new_exclusive_open_succeeds()
    {
        // Each Linux reader holds the device exclusively: a second reader of the same device cannot open while the first is
        // held. A new choice of the device releases the earlier scan's reader (and one opened but not yet scanned) first.
        if (OperatingSystem.IsWindows()) { Assert.Skip("Native descriptor identities require Linux or macOS."); return; }
        string image = Path.Combine(_dir.Path, "chosen-twice.img");
        UnixHeldSourcePathTests.WriteImage(image, "chosen twice"u8.ToArray());
        string identity = Core.FileSystem.UnixFiles.Stat(image, followLinks: true)!.Value.Identity.ToString();
        HeldDisk? held = null;
        var recovery = new RecoveryProvider();
        recovery.OpenDevice = (path, description, ct) =>
        {
            // The kernel's rule, simulated: another exclusive open of a held device is refused.
            if (held is { HoldsExclusiveClaim: true }) throw new DeviceInUseException(path);
            return held = new HeldDisk(UnixDeviceSource.Open(path, description, ct,
                (p, _) => File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)));
        };
        long length = new FileInfo(image).Length;
        try
        {
            var first = recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity);
            await recovery.EnumerateAsync(first, new UnixHeldSourcePathTests.Sink(), TestContext.Current.CancellationToken);
            var earlier = held!;
            Assert.True(earlier.HoldsExclusiveClaim);
            Assert.IsType<DeviceInUseException>(Assert.ThrowsAny<IOException>(() => recovery.OpenDevice!(image, "disk", CancellationToken.None)));
            recovery.ReleaseDevice(image);
            Assert.False(earlier.HoldsExclusiveClaim);
            var again = recovery.OpenDevice!(image, "disk", CancellationToken.None);
            var second = recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: again);
            var sink = new UnixHeldSourcePathTests.Sink();
            await recovery.EnumerateAsync(second.WithPath("docs"), sink, TestContext.Current.CancellationToken);
            Assert.Contains(sink.Entries, row => row.Name == "_EPORT.TXT");
            // A reader opened for a choice that is then replaced is closed too, before its successor opens.
            recovery.ReleaseDevice(image);
            var pending = recovery.OpenDevice!(image, "disk", CancellationToken.None);
            recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: pending);
            recovery.ReleaseDevice(image);
            Assert.False(((IExclusiveDeviceClaim)pending).HoldsExclusiveClaim);
        }
        finally { recovery.CloseAll(); }
    }

    [Fact]
    public async Task A_released_choice_is_never_opened_afresh_and_a_dropped_one_leaves_a_newer_choice()
    {
        // ReleaseDevice closes a choice with its reader: a listing that comes later refuses (the hosts' checks ran under that
        // reader's claim) instead of opening the disk again. With the dropped reader named, only that reader and its choice
        // close, never a newer choice of the same disk.
        if (OperatingSystem.IsWindows()) { Assert.Skip("Native descriptor identities require Linux or macOS."); return; }
        string image = Path.Combine(_dir.Path, "released.img");
        UnixHeldSourcePathTests.WriteImage(image, "released choice"u8.ToArray());
        string identity = Core.FileSystem.UnixFiles.Stat(image, followLinks: true)!.Value.Identity.ToString();
        long length = new FileInfo(image).Length;
        int opens = 0;
        var recovery = new RecoveryProvider();
        HeldDisk Open() => new(UnixDeviceSource.Open(image, "disk", CancellationToken.None,
            (p, _) => File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)));
        recovery.OpenDevice = (_, _, _) => { Interlocked.Increment(ref opens); return Open(); };
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var held = Open();
            var root = recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: held);
            recovery.ReleaseDevice(image);
            Assert.False(held.HoldsExclusiveClaim);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => recovery.EnumerateAsync(root, new UnixHeldSourcePathTests.Sink(), ct));

            var older = Open();
            recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: older);
            var newer = Open();
            var chosen = recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: newer);
            Assert.False(older.HoldsExclusiveClaim); // the newer choice replaced it
            recovery.ReleaseDevice(image, older);
            Assert.True(newer.HoldsExclusiveClaim);
            var sink = new UnixHeldSourcePathTests.Sink();
            await recovery.EnumerateAsync(chosen.WithPath("docs"), sink, ct);
            Assert.Contains(sink.Entries, row => row.Name == "_EPORT.TXT");
            // Read by its scan, the newer reader stays when that choice is dropped late.
            recovery.ReleaseDevice(image, newer);
            Assert.True(newer.HoldsExclusiveClaim);

            recovery.ReleaseDevice(image);
            Assert.False(newer.HoldsExclusiveClaim);
            var dropped = Open();
            var again = recovery.ForDevice(image, "disk", volume: 1, length: length, identity: identity, opened: dropped);
            recovery.ReleaseDevice(image, dropped);
            Assert.False(dropped.HoldsExclusiveClaim);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => recovery.EnumerateAsync(again, new UnixHeldSourcePathTests.Sink(), ct));
            Assert.Equal(0, Volatile.Read(ref opens));
        }
        finally { recovery.CloseAll(); }
    }

    /// <summary>A reader that holds its device until it is closed, as the Linux reader's exclusive claim does.</summary>
    private sealed class HeldDisk(UnixDeviceSource inner) : IBlockSource, IDeviceSelectionIdentity, IDevicePathGuard, IExclusiveDeviceClaim
    {
        private int _closed;
        public string Description => inner.Description;
        public long Length => inner.Length;
        public string? SelectionIdentity => inner.SelectionIdentity;
        public bool HoldsExclusiveClaim => Volatile.Read(ref _closed) == 0;
        public bool IsCurrentDevicePath(string path) => inner.IsCurrentDevicePath(path);
        public int Read(long offset, Span<byte> buffer) => inner.Read(offset, buffer);
        public void Dispose()
        {
            Interlocked.Exchange(ref _closed, 1);
            inner.Dispose();
        }
    }

    /// <summary>A device reader whose exclusive claim a test switches.</summary>
    private sealed class ClaimingSource(UnixDeviceSource inner, Func<bool> claim) : IBlockSource, IDeviceSelectionIdentity, IDevicePathGuard,
        IExclusiveDeviceClaim
    {
        public string Description => inner.Description;
        public long Length => inner.Length;
        public string? SelectionIdentity => inner.SelectionIdentity;
        public bool HoldsExclusiveClaim => claim();
        public bool IsCurrentDevicePath(string path) => inner.IsCurrentDevicePath(path);
        public int Read(long offset, Span<byte> buffer) => inner.Read(offset, buffer);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void An_ordinary_build_never_waits_or_writes_at_a_trace_checkpoint()
    {
        // The release build has no call to a checkpoint (Conditional), and the members themselves do nothing there.
        string trace = Path.Combine(_dir.Path, "trace");
        Directory.CreateDirectory(trace);
        string? before = Environment.GetEnvironmentVariable("FILECAT_TRACE_DIR");
        Environment.SetEnvironmentVariable("FILECAT_TRACE_DIR", trace);
        try
        {
            var clock = Stopwatch.StartNew();
            typeof(TraceCheckpoints).GetMethod(nameof(TraceCheckpoints.Pass))!.Invoke(null, ["startup-before-write"]);
            typeof(TraceCheckpoints).GetMethod(nameof(TraceCheckpoints.Record))!.Invoke(null, ["event"]);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
#if FILECAT_TEST_HOOKS
            Assert.Skip("This build has the trace hooks.");
#else
            Assert.Empty(Directory.EnumerateFileSystemEntries(trace));
            Assert.Null(typeof(TraceCheckpoints).GetMethod("Answer"));
#endif
        }
        finally { Environment.SetEnvironmentVariable("FILECAT_TRACE_DIR", before); }
    }

    /// <summary>
    /// The claim on a real disk (root, a loop device with a FAT partition): held, the partition cannot be mounted and another
    /// exclusive opener is refused, while a plain reader still reads; released, it mounts; mounted, the disk cannot be held.
    /// The same through UDisks2 where it runs. Set FILECAT_TEST_LOOP_CLAIM=1 and run as root on a disposable machine.
    /// </summary>
    [Fact]
    public void A_held_loop_disk_cannot_be_mounted_and_a_mounted_one_cannot_be_held()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FILECAT_TEST_LOOP_CLAIM") != "1" ||
            !Environment.IsPrivilegedProcess)
        { Assert.Skip("Set FILECAT_TEST_LOOP_CLAIM=1 and run as root on a disposable Linux machine (loop devices, mount)."); return; }
        string image = Path.Combine(_dir.Path, "claim-disk.img"), point = Path.Combine(_dir.Path, "mnt");
        Directory.CreateDirectory(point);
        using (var file = File.Create(image)) file.SetLength(64L << 20);
        Assert.Equal(0, Run("/usr/sbin/sfdisk", ["--quiet", image], "label: dos\n,,c\n").Exit);
        string loop = Run("/usr/sbin/losetup", ["--find", "--show", "--partscan", image]).Output.Trim();
        Assert.StartsWith("/dev/loop", loop, StringComparison.Ordinal);
        string part = loop + "p1";
        try
        {
            Assert.True(SpinWait.SpinUntil(() => File.Exists(part), TimeSpan.FromSeconds(10)));
            Assert.Equal(0, Run("/usr/sbin/mkfs.vfat", ["-n", "GATE1", part]).Exit);
            using (var held = UnixDeviceSource.Open(loop, "loop disk", TestContext.Current.CancellationToken))
            {
                Assert.True(held.HoldsExclusiveClaim);
                Assert.NotEqual(0, Run("/usr/bin/mount", ["-t", "vfat", part, point]).Exit);
                Assert.IsType<DeviceInUseException>(Assert.ThrowsAny<IOException>(() => UnixNative.OpenLinuxExclusive(part)));
                using var plain = File.OpenHandle(loop, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                Assert.Equal(512, RandomAccess.Read(plain, new byte[512], 0));
                var sector = new byte[512];
                Assert.Equal(512, held.Read(0, sector));
                Assert.Equal(0x55, sector[510]);
                Assert.Equal(0xAA, sector[511]);
            }
            Assert.Equal(0, Run("/usr/bin/mount", ["-t", "vfat", part, point]).Exit);
            try
            {
                Assert.IsType<DeviceInUseException>(Assert.ThrowsAny<IOException>(() =>
                    UnixDeviceSource.Open(loop, "loop disk", TestContext.Current.CancellationToken)));
                if (File.Exists("/usr/bin/udisksctl") || File.Exists("/usr/libexec/udisks2/udisksd"))
                    Assert.IsType<DeviceInUseException>(Assert.ThrowsAny<IOException>(() =>
                        UDisks.Open(loop, TestContext.Current.CancellationToken, interactive: false, exclusive: true)));
            }
            finally { Run("/usr/bin/umount", [point]); }
            if (File.Exists("/usr/bin/udisksctl"))
            {
                using var handed = UDisks.Open(loop, TestContext.Current.CancellationToken, interactive: false, exclusive: true);
                Assert.NotEqual(0, Run("/usr/bin/mount", ["-t", "vfat", part, point]).Exit);
                Assert.IsType<DeviceInUseException>(Assert.ThrowsAny<IOException>(() => UnixNative.OpenLinuxExclusive(loop)));
            }
        }
        finally
        {
            Run("/usr/bin/umount", [point]);
            Run("/usr/sbin/losetup", ["-d", loop]);
        }
    }

    private static (int Exit, string Output) Run(string program, string[] arguments, string? input = null)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input is not null };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        string output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit(60_000);
        return (process.ExitCode, output);
    }
}
