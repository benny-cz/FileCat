using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Recovery;
using FileCat.Recovery.Unix;

namespace FileCat.Terminal;

/// <summary>
/// Linux live-disk recovery (terminal gate 1). R on a whole disk's block device in a local panel (/dev/sdb) reviews a scan
/// of it, behind the conditions the mixed-version gate qualified:
/// <list type="bullet">
/// <item>the disk is unmounted and nothing else uses it, and this session's own folders are on other disks;</item>
/// <item>the strict census finds no other FileCat, of this version or an older one (1.0.0 takes no machine guard); where
/// this account cannot see every process, the root census through pkexec decides, and anything but "clear" refuses;</item>
/// <item>this session holds the machine guard's exclusive scan before the review shows: no other FileCat window or terminal
/// session runs then, and none can start until the hold ends (for good once a disk was scanned: when the session ends);</item>
/// <item>Enter takes all of that again, then the scan tab opens. Its reader holds the kernel's exclusive claim on the disk,
/// so no file system on it can be mounted while it is read: a FileCat started later, of any version, cannot write to it.</item>
/// </list>
/// While the hold lasts, this session's own file changes may write only to other disks. Esc on the review ends the hold.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>The disk R reviews, its name in messages, and whether the system will ask to approve reading it.</summary>
    private sealed class DeviceScanView(UnixBlockDevice device, string name, bool authorize)
    {
        internal UnixBlockDevice Device { get; } = device;
        internal string Name { get; } = name;
        internal bool Authorize { get; } = authorize;

        /// <summary>Enter's recheck runs: keys wait for its answer.</summary>
        internal bool Checking { get; set; }

        /// <summary>
        /// Every check passed under the claim and the scan's tab is opening: the held reader is the scan's now, and Esc no
        /// longer withdraws it (from here a listing of the disk may read it).
        /// </summary>
        internal bool Opening { get; set; }
    }

    private DeviceScanView? _deviceScanView;

    /// <summary>A disk's checks run (before the review or after Enter); R waits for them.</summary>
    private bool _deviceScanBusy;

    /// <summary>
    /// The panel and folder R was pressed in. The checks run off the loop; what they lead to (root's census asked on the
    /// terminal, the review) happens only while the same panel still shows the same folder as the working page, so it never
    /// replaces a page the person opened meanwhile.
    /// </summary>
    private (int Panel, Location? Location) _deviceScanOrigin;

    /// <summary>A reader held through Enter's checks while root's census is asked: it closes if the session ends first.</summary>
    private IBlockSource? _deviceScanHeld;

    /// <summary>This session's hold on the machine-wide exclusive scan; kept once a disk was scanned, until the session ends.</summary>
    private IDisposable? _deviceScanHold;

    /// <summary>A disk's scan opened: what is held for it stays held until the session ends.</summary>
    private bool _deviceScanned;

    /// <summary>The disks this session holds the exclusive scan for (reviewed or scanned).</summary>
    private readonly List<string> _scanDevices = [];

    /// <summary>For tests: the census this account takes (true: a FileCat runs, null: unknown), in place of /proc.</summary>
    internal Func<bool?>? DeviceCensusForTests { get; set; }

    /// <summary>For tests: the disks the session sees, in place of sysfs and the mount table.</summary>
    internal Func<IReadOnlyList<UnixBlockDevice>>? DeviceListForTests { get; set; }

    /// <summary>For tests: what visibly uses a disk, in place of mounts, holders and swap.</summary>
    internal Func<UnixBlockDevice, IReadOnlyList<UnixBlockDevice>, IReadOnlyList<LocalizedText>>? DeviceUseForTests { get; set; }

    /// <summary>For tests: whether a folder lies on the disk (true, false, or null when unknown).</summary>
    internal Func<string, string, bool?>? DeviceSharesDiskForTests { get; set; }

    /// <summary>For tests: whether the system must approve reading the device.</summary>
    internal Func<string, bool>? DeviceNeedsApprovalForTests { get; set; }

    /// <summary>For tests: the session's recovery provider, whose device reader a test replaces.</summary>
    internal RecoveryProvider RecoveryForTests => _recovery;

    /// <summary>For tests: whether this session holds the machine-wide exclusive scan.</summary>
    internal bool HoldsDeviceScanForTests => Volatile.Read(ref _deviceScanHold) is not null;

    /// <summary>For tests: a disk's checks before its review are still running (R waits for them).</summary>
    internal bool DeviceScanBusyForTests => _deviceScanBusy;

    /// <summary>Live disks are scanned on Linux, by an installed session that holds the machine launch guard.</summary>
    private bool DeviceScansAvailable => OperatingSystem.IsLinux() && _paths.EnterDeviceScan is not null;

    /// <summary>The device reader: the claim-holding Linux reader, with the trace checkpoints around its open.</summary>
    private void RegisterDeviceRecovery()
    {
        if (!DeviceScansAvailable) return;
        _recovery.OpenDevice = (device, name, ct) =>
        {
            TraceCheckpoints.Pass("before-open");
            var source = UnixDeviceSource.Open(device, name, ct);
            TraceCheckpoints.Pass("after-open");
            return source;
        };
        _recovery.SharesDisk = (device, folder) => (DeviceSharesDiskForTests ?? UnixDisks.SharesDisk)(device, folder);
    }

    /// <summary>Whether this session admitted <paramref name="location"/>'s disk for a scan (R, then Enter).</summary>
    private bool AdmittedDeviceLocation(Location location)
    {
        if (!RecoveryProvider.IsDevice(location) || location.Container is not { } source) return false;
        lock (_scanDevices) return _scanDevices.Contains(source.Path);
    }

    /// <summary>R on a block device in a local panel: the disk's checks off the loop, then its review, or why not.</summary>
    internal void BeginDeviceScan(string path)
    {
        if (!DeviceScansAvailable)
        {
            _status = FitKeys(_width, RecoveryMsg.LiveDiskNeedsInstalledProgram());
            return;
        }
        if (_deviceScanBusy || _deviceScanView is not null) { _status = RecoveryMsg.DisksChecksRunningWaitThemText; return; }
        if (!CanHandOff(out var refusal)) { _status = refusal; return; }
        _deviceScanBusy = true;
        _deviceScanOrigin = (_active, Active.Location);
        _status = RecoveryMsg.CheckingDiskText(TerminalEvidence.Path(path));
        var scan = ScanKey;
        _ = Task.Run(() =>
        {
            var check = CheckDevice(path, review: null, scan);
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                ContinueDeviceScan(check, path);
                Changed?.Invoke();
            });
        });
    }

    /// <summary>
    /// What a disk's checks found: the disk, its name and approval, a refusal (evidence: its names and paths escaped), or
    /// a census that needs root.
    /// </summary>
    private sealed record DeviceCheck(UnixBlockDevice? Device, string Name, bool Authorize, LocalizedText? Refusal, bool CensusUnknown);

    /// <summary>
    /// The checks, off the loop: the path names a whole disk the session lists, unmounted and unused; this session's folders
    /// are on other disks; the census this account can take. With <paramref name="review"/> (Enter's recheck), the same
    /// disk must still be there. <paramref name="scan"/> is the key of a scan, for a refusal to name.
    /// </summary>
    private DeviceCheck CheckDevice(string path, DeviceScanView? review, LocalizedText scan)
    {
        var shown = TerminalEvidence.Path(path);
        try
        {
            if (UnixFiles.Stat(path) is not { FileType: 0x6000 })
                return new(null, path, false, RecoveryMsg.NotBlockDeviceText(shown, scan), false);
            string real = UnixFiles.RealPath(path) ?? path;
            var all = (DeviceListForTests ?? UnixDisks.List)();
            var device = all.FirstOrDefault(d => d.Device == real) ?? all.FirstOrDefault(d => d.Device == path);
            if (device is null)
                return new(null, path, false, RecoveryMsg.NotListedDiskText(shown, scan), false);
            if (device.Disk is { } whole)
                return new(null, path, false, RecoveryMsg.IsPartitionText(shown, scan, TerminalEvidence.Path(whole)), false);
            if (device.Identity is null)
                return new(null, path, false, RecoveryMsg.NoDiskIdentityText(shown), false);
            var kind = device.IsLayeredVolume ? ScannedDisk.MappedSource : ScannedDisk.Disk;
            string name = device.Model is null ? RecoveryMsg.DiskName(kind, device.Name)
                : RecoveryMsg.DiskNameAndModel(kind, device.Name, LocalizedText.Foreign(device.Model));
            var named = TerminalEvidence.OutsideText(name);
            if (review is not null && (review.Device.Device != device.Device || review.Device.Identity != device.Identity))
                return new(null, name, false, RecoveryMsg.DiskChangedDuringReviewText(scan), false);
            var use = (DeviceUseForTests ?? UnixDisks.LinuxUse)(device, all);
            if (use.Count > 0)
                return new(null, name, false, RecoveryMsg.DiskInUseText(named, Fmt.Clauses([.. use]), scan), false);
            var shares = DeviceSharesDiskForTests ?? UnixDisks.SharesDisk;
            var known = new List<LocalizedText>();
            var unknown = new List<LocalizedText>();
            foreach (var group in _paths.WriteFolders.GroupBy(folder => folder.What))
            {
                var answers = group.Select(folder => shares(device.Device, folder.Folder)).ToList();
                var folder = RecoveryMsg.OwnFolderText(group.Key, TerminalEvidence.Path(group.First().Folder));
                if (answers.Contains(true)) known.Add(folder);
                else if (answers.Contains(null)) unknown.Add(folder);
            }
            if (known.Count > 0 || unknown.Count > 0)
                return new(null, name, false, Fmt.Sentences(
                    known.Count > 0 ? RecoveryMsg.OwnFoldersOnDiskText(named, Fmt.Clauses([.. known])) : null,
                    unknown.Count == 0 ? null : known.Count > 0 ? RecoveryMsg.MoreFoldersMaybeOnDiskText(Fmt.Clauses([.. unknown]))
                        : RecoveryMsg.OwnFoldersMaybeOnDiskText(named, Fmt.Clauses([.. unknown])),
                    RecoveryMsg.StartWithDataElsewhereText), false);
            // The census before the disk is opened even to see whether reading it needs approval: another FileCat found
            // refuses before anything opens the disk.
            bool? running = LinuxRecoveryCensus.Ordinary(DeviceCensusForTests);
            if (running == true)
                return new(null, name, false, RecoveryMsg.OtherFileCatRunsText(named, scan), false);
            bool authorize = (DeviceNeedsApprovalForTests ?? NeedsDeviceApproval)(device.Device);
            return new(device, name, authorize, null, running is null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, path, false, RecoveryMsg.DiskCheckFailedText(shown, ErrorText.ForPeople(ex)), false);
        }
    }

    /// <summary>The keys that start a scan from a panel, for a sentence to name.</summary>
    private LocalizedText ScanKey => PanelKeyText(new KeyChord("R", KeyMods.None));

    /// <summary>Whether reading needs the system's approval: the reader asks UDisks2 only when this user may not open it.</summary>
    private static bool NeedsDeviceApproval(string device)
    {
        try
        {
            using var handle = File.OpenHandle(device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Whether the panels R was pressed on are still the working page, on the same panel and folder.</summary>
    private bool DeviceScanOriginShown() =>
        _page == Page.Panels && _active == _deviceScanOrigin.Panel && Equals(Active.Location, _deviceScanOrigin.Location);

    /// <summary>The panels changed while a disk's checks ran: nothing was read, and nothing is held for it.</summary>
    private void DeviceScanOriginLeft() =>
        _status = FitKeys(_width, RecoveryMsg.PanelsChangedDuringCheck(ScanKey));

    /// <summary>After the first checks: refuse, ask root for the census, or take the exclusive scan and show the review.</summary>
    private void ContinueDeviceScan(DeviceCheck check, string path)
    {
        if (check.Refusal is not null || check.Device is not { } device)
        {
            _deviceScanBusy = false;
            _status = check.Refusal ?? RecoveryMsg.DiskCouldNotCheckedText;
            return;
        }
        if (!DeviceScanOriginShown())
        {
            _deviceScanBusy = false;
            DeviceScanOriginLeft();
            return;
        }
        if (check.CensusUnknown)
        {
            AskRootCensus(check.Name, clear =>
            {
                if (clear) EnterDeviceScanAndReview(device, check.Name, check.Authorize);
                else _deviceScanBusy = false;
            });
            return;
        }
        EnterDeviceScanAndReview(device, check.Name, check.Authorize);
    }

    /// <summary>
    /// This account cannot see every process: pkexec runs this program as root to take the census (the desktop's way), with
    /// FileCat's screen closed so pkexec can ask for a password on the terminal. <paramref name="then"/> gets true only for
    /// a positive "clear"; any other answer is said and refuses.
    /// </summary>
    private void AskRootCensus(string name, Action<bool> then)
    {
        var named = TerminalEvidence.OutsideText(name);
        string? entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        // l10n: technical (where the program is usually installed)
        string pkexec = FileCat.Core.Platform.SystemPrograms.FindSetuid("pkexec") ?? "/usr/bin/pkexec";
        var root = (RootCensusCommandForTests ?? LinuxRecoveryCensus.RootCommand)(Environment.ProcessPath, entry, pkexec);
#if FILECAT_TEST_HOOKS
        // Release-test-only (terminal gate 1's traces on a VM with no polkit agent): the same root census through sudo -n.
        if (root is { } asked && Environment.GetEnvironmentVariable("FILECAT_TRACE_ROOT_CENSUS") == "sudo")
            root = (FileCat.Core.Platform.SystemPrograms.FindSetuid("sudo") ?? "/usr/bin/sudo", ["-n", .. asked.Arguments], asked.Nonce);
#endif
        if (!CanHandOff(out var refusal) || root is not { } command)
        {
            _status = refusal ?? RecoveryMsg.RootCheckUnavailableText(named);
            then(false);
            return;
        }
        _handoff = new TerminalHandoff(command.Executable, command.Arguments, "/",
            RecoveryMsg.RootCheckBannerText(named),
            null, null)
        {
            CaptureOutput = true,
            Completed = (exit, output, failure) =>
            {
                bool? running = failure is null ? LinuxRecoveryCensus.ParseReply(output, command.Nonce, exit) : null;
                if (running == false) { then(true); return; }
                _status = running == true ? RecoveryMsg.OtherFileCatRunsText(named, ScanKey) : RecoveryMsg.RootCheckNotDoneText(named, ScanKey);
                then(false);
            },
        };
        HandoffRequested?.Invoke();
    }

    /// <summary>For tests: the root census's command (program, entry assembly, pkexec), in place of pkexec's.</summary>
    internal Func<string?, string?, string, (string Executable, IReadOnlyList<string> Arguments, string Nonce)?>? RootCensusCommandForTests { get; set; }

    /// <summary>The machine guard's exclusive scan (off the loop: it repeats the paired census), then the review.</summary>
    private void EnterDeviceScanAndReview(UnixBlockDevice device, string name, bool authorize)
    {
        var enter = _paths.EnterDeviceScan;
        _ = Task.Run(() =>
        {
            IDisposable? hold = null;
            LocalizedText? refusal = null;
            if (Volatile.Read(ref _deviceScanHold) is null)
            {
                try { hold = enter?.Invoke(out refusal); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refusal = ErrorText.ForPeople(ex); }
                if (hold is null) refusal ??= RecoveryMsg.ThisSessionHasNoMachineLaunchText;
            }
            if (refusal is null) TraceCheckpoints.Pass("before-consent");
            // A hold this post never applies (the session stopped first) ends with it.
            if (!_owner.TryPost(() =>
            {
                if (_disposed) { hold?.Dispose(); return; }
                _deviceScanBusy = false;
                if (refusal is not null)
                {
                    _status = RecoveryMsg.FileCatDoesNotScanYetText(TerminalEvidence.OutsideText(name), refusal);
                    ReleaseDeviceScanHold();
                    Changed?.Invoke();
                    return;
                }
                if (!DeviceScanOriginShown())
                {
                    // Another page was opened meanwhile: the review does not replace it, and a hold taken for it ends.
                    hold?.Dispose();
                    DeviceScanOriginLeft();
                    Changed?.Invoke();
                    return;
                }
                if (hold is not null && Interlocked.CompareExchange(ref _deviceScanHold, hold, null) is not null) hold.Dispose();
                lock (_scanDevices) if (!_scanDevices.Contains(device.Device)) _scanDevices.Add(device.Device);
                _jobs.WriteAdmission = AdmitWritesDuringDeviceScan;
                _deviceScanView = new DeviceScanView(device, name, authorize);
                _page = Page.DeviceScanReview;
                TraceCheckpoints.Record("review shown " + device.Device);
                Changed?.Invoke();
            }, () => hold?.Dispose())) hold?.Dispose();
        });
    }

    /// <summary>While a disk is held: this session's own changes may write only to other disks.</summary>
    private LocalizedText? AdmitWritesDuringDeviceScan(IReadOnlyList<string>? writes)
    {
        string[] devices;
        lock (_scanDevices) devices = [.. _scanDevices];
        return DeviceScanWrites.Admit(writes, devices, _recovery.SharesDisk ?? UnixDisks.SharesDisk);
    }

    private void DeviceScanReviewKey(KeyChord key)
    {
        if (_deviceScanView is not { } view || key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape" when view.Opening:
                _status = FitKeys(_width, RecoveryMsg.ScanIsOpening());
                break;
            case "Escape":
                CloseDeviceScanReview();
                ClosePage(Page.DeviceScanReview);
                _status = RecoveryMsg.ScanNotStartedNothingDiskReadText;
                break;
            case "Enter" when !view.Checking:
                view.Checking = true;
                ConfirmDeviceScan(view);
                break;
        }
    }

    /// <summary>The review closes unanswered: the hold ends, unless a disk was scanned in this session already.</summary>
    private void CloseDeviceScanReview()
    {
        _deviceScanView = null;
        ReleaseDeviceScanHold();
    }

    private void ReleaseDeviceScanHold()
    {
        if (_deviceScanned) return;
        lock (_scanDevices) _scanDevices.Clear();
        _jobs.WriteAdmission = null;
        Interlocked.Exchange(ref _deviceScanHold, null)?.Dispose();
    }

    /// <summary>
    /// Enter: the disk opens, held exclusively but not read; then every check again while it is held (the review could stay
    /// open while another FileCat started): a FileCat found then is refused before any byte is read, and one that starts
    /// later cannot write to the disk. Then the scan's tab reads the held reader.
    /// </summary>
    private void ConfirmDeviceScan(DeviceScanView view)
    {
        var open = _recovery.OpenDevice;
        var scan = ScanKey;
        _ = Task.Run(() =>
        {
            // An earlier scan of this disk holds it exclusively: this choice replaces it, so it closes first. Every call into
            // the provider here runs off the loop: its lock waits while a scan in another tab runs.
            _recovery.ReleaseDevice(view.Device.Device);
            TraceCheckpoints.Pass("after-consent");
            IBlockSource? held = null;
            DeviceCheck check;
            try
            {
                held = (open ?? throw Fault.New<NotSupportedException>(RecoveryMsg.ThisSessionCannotReadDisksText))(view.Device.Device, view.Name, CancellationToken.None);
                check = CheckDevice(view.Device.Device, view, scan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException)
            {
                check = new(null, view.Name, false, ex is OperationCanceledException
                    ? RecoveryMsg.ReadingDiskNotApprovedText(TerminalEvidence.OutsideText(view.Name))
                    : ex is DeviceInUseException ? ErrorText.ForPeople(ex)
                    : RecoveryMsg.DiskNotScannedText(TerminalEvidence.OutsideText(view.Name), ErrorText.ForPeople(ex)), false);
            }
            if (check.Refusal is not null || check.Device is null) { held?.Dispose(); held = null; }
            // Nothing has the reader but this flow: until the loop takes it for the scan, closing it leaves the disk unread.
            if (!_owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_deviceScanView, view)) { held?.Dispose(); return; }
                if (check.Refusal is not null || check.Device is null)
                {
                    RefuseDeviceScan(check.Refusal ?? RecoveryMsg.DiskCouldNotCheckedText);
                    Changed?.Invoke();
                    return;
                }
                if (check.CensusUnknown)
                {
                    // This account cannot see every process: root's census decides, the disk held (and unread) meanwhile.
                    Interlocked.Exchange(ref _deviceScanHeld, held)?.Dispose();
                    AskRootCensus(view.Name, clear =>
                    {
                        var stillHeld = Interlocked.Exchange(ref _deviceScanHeld, null);
                        if (!ReferenceEquals(_deviceScanView, view)) { stillHeld?.Dispose(); return; }
                        if (clear) StartDeviceScan(view, stillHeld);
                        else
                        {
                            // The census said why (as evidence): the reader closes unread, the review and its hold end.
                            stillHeld?.Dispose();
                            CloseDeviceScanReview();
                            ClosePage(Page.DeviceScanReview);
                        }
                    });
                    Changed?.Invoke();
                    return;
                }
                StartDeviceScan(view, held);
                Changed?.Invoke();
            }, () => held?.Dispose())) held?.Dispose();
        });
    }

    /// <summary>
    /// Every check passed under the claim, the review still open: from here the reader is the scan's, and Esc no longer
    /// withdraws it. The scan's location takes it off the loop (the provider's lock waits while a scan in another tab
    /// runs), then its tab opens. With no tab free, nothing is taken: the reader closes unread.
    /// </summary>
    private void StartDeviceScan(DeviceScanView view, IBlockSource? held)
    {
        if (held is null)
        {
            RefuseDeviceScan(RecoveryMsg.DiskReaderGoneText(TerminalEvidence.OutsideText(view.Name), ScanKey));
            return;
        }
        if (_tabs[_active].Count >= 8)
        {
            held.Dispose();
            RefuseDeviceScan(FitKeys(_width, RecoveryMsg.EightTabsNothingRead(ScanKey)));
            return;
        }
        view.Opening = true;
        _ = Task.Run(() =>
        {
            var root = _recovery.ForDevice(view.Device.Device, view.Name, null, view.Device.Length, view.Device.Identity, held);
            void Drop() => _recovery.ReleaseDevice(view.Device.Device, held);
            if (!_owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_deviceScanView, view)) { _ = Task.Run(Drop); return; }
                OpenDeviceScan(view, root, held);
                Changed?.Invoke();
            }, () => Task.Run(Drop))) Drop();
        });
    }

    private void RefuseDeviceScan(LocalizedText refusal)
    {
        CloseDeviceScanReview();
        ClosePage(Page.DeviceScanReview);
        _status = refusal;
    }

    /// <summary>
    /// The scan's tab: it reads the reader held through the checks (the disk's exclusive claim). The review closes in its own
    /// place on the page stack (a page Operations opened meanwhile stays).
    /// </summary>
    private void OpenDeviceScan(DeviceScanView view, Location root, IBlockSource? held)
    {
        _deviceScanView = null;
        ClosePage(Page.DeviceScanReview);
        var device = view.Device;
        int panel = _active;
        var origin = _tabs[panel][_tabIndex[panel]];
        bool scannedBefore = _deviceScanned;
        _deviceScanned = true;
        OpenNewTab(root, pathChecked: true);
        if (_tabs[panel][_tabIndex[panel]] is not { } opened || ReferenceEquals(opened, origin))
        {
            // Its tab did not open (StartDeviceScan saw a tab free): the reader closes, off the loop, unless a scan of the
            // same disk took it meanwhile, and the hold ends unless a disk was scanned before.
            _deviceScanned = scannedBefore;
            _ = Task.Run(() => _recovery.ReleaseDevice(device.Device, held));
            ReleaseDeviceScanHold();
            _status = FitKeys(_width, RecoveryMsg.EightTabsScanNotOpened(ScanKey));
            return;
        }
        opened.OpenedFrom = origin;
        TraceCheckpoints.Record("scan opened " + device.Device);
#if FILECAT_TEST_HOOKS
        var listing = opened.Listing;
        void Traced(object? sender, Core.Listing.ListingChange change)
        {
            if (listing.State is Core.Listing.ListingState.Loading or Core.Listing.ListingState.Empty) return;
            listing.Changed -= Traced;
            TraceCheckpoints.Record($"scan outcome {listing.State} items={listing.TotalCount} error={listing.Error}");
        }
        listing.Changed += Traced;
#endif
        _status = FitKeys(_width, RecoveryMsg.ReadingDiskReadOnly());
    }

    private void DrawDeviceScanReview(TerminalFrame frame)
    {
        if (_deviceScanView is not { } view) return;
        frame.PutTitle(RecoveryMsg.LiveDiskTitleText);
        var lines = new List<(TerminalLine Text, FrameTone Tone)>();
        void Add(LocalizedText text, FrameTone tone)
        {
            foreach (var line in TerminalText.WordWrap(text, Math.Max(1, _width - 2))) lines.Add((line, tone));
        }
        var device = view.Device;
        var disk = TerminalEvidence.OutsideText(view.Name);
        Add(device.BusText is { Length: > 0 } bus ? RecoveryMsg.ScanSourceOnBusText(disk, device.Length, TerminalEvidence.OutsideText(bus))
            : RecoveryMsg.ScanSourceText(disk, device.Length), FrameTone.Default);
        Add(RecoveryMsg.ScanListsDisksPartitionsLooksWhereText, FrameTone.Default);
        if (view.Authorize) Add(RecoveryMsg.LinuxMayAskYouToApproveText, FrameTone.Default);
        lines.Add(("", FrameTone.Default));
        Add(RecoveryMsg.WhileFileCatReadsDiskItHoldsText, FrameTone.Target);
        Add(RecoveryMsg.NoOtherFileCatWindowTerminalSessionText, FrameTone.Default);
        Add(RecoveryMsg.RecoverFilesToAnotherDiskF5Text(), FrameTone.Warning);
        if (view.Opening)
        {
            lines.Add(("", FrameTone.Default));
            Add(RecoveryMsg.EveryCheckPassedWithDiskHeldText, FrameTone.Muted);
        }
        else if (view.Checking)
        {
            lines.Add(("", FrameTone.Default));
            Add(RecoveryMsg.CheckingAgainThatNothingElseUsesText, FrameTone.Muted);
        }
        for (int i = 0; i < lines.Count && 2 + i < _height - 1; i++)
            frame.Put(2 + i, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        frame.Put(_height - 1, 0, view.Opening ? RecoveryMsg.OpeningScanText : view.Checking ? RecoveryMsg.CheckingText :
            view.Authorize ? RecoveryMsg.EnterAuthorizeScanEscCancelText() : RecoveryMsg.EnterScanEscCancelText(),
            tone: FrameTone.Accent);
    }
}
