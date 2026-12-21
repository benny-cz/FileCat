using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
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
    internal Func<UnixBlockDevice, IReadOnlyList<UnixBlockDevice>, IReadOnlyList<string>>? DeviceUseForTests { get; set; }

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
            _status = FitKeys(_width,
                "Scanning a live disk needs the installed filecat-tui on Linux and its machine launch guard. Open a disk image here instead.",
                "A live disk needs the installed guard; open an image.");
            return;
        }
        if (_deviceScanBusy || _deviceScanView is not null) { _status = "A disk's checks are running; wait for them."; return; }
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        _deviceScanBusy = true;
        _deviceScanOrigin = (_active, Active.Location);
        StatusEvidence("Checking " + TerminalText.PathEvidence(path) + " for a live-disk scan…");
        _ = Task.Run(() =>
        {
            var check = CheckDevice(path, review: null);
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
    private sealed record DeviceCheck(UnixBlockDevice? Device, string Name, bool Authorize, string? Refusal, bool CensusUnknown);

    /// <summary>
    /// The checks, off the loop: the path names a whole disk the session lists, unmounted and unused; this session's folders
    /// are on other disks; the census this account can take. With <paramref name="review"/> (Enter's recheck), the same
    /// disk must still be there.
    /// </summary>
    private DeviceCheck CheckDevice(string path, DeviceScanView? review)
    {
        string shown = TerminalText.PathEvidence(path);
        try
        {
            if (UnixFiles.Stat(path) is not { FileType: 0x6000 })
                return new(null, path, false, shown + " is not a block device. Press R on a whole disk in /dev, such as sdb.", false);
            string real = UnixFiles.RealPath(path) ?? path;
            var all = (DeviceListForTests ?? UnixDisks.List)();
            var device = all.FirstOrDefault(d => d.Device == real) ?? all.FirstOrDefault(d => d.Device == path);
            if (device is null)
                return new(null, path, false, shown + " is not a disk FileCat lists. Press R on a whole disk in /dev, such as sdb.", false);
            if (device.Disk is { } whole)
                return new(null, path, false, shown + " is a partition. Press R on its disk, " + TerminalText.PathEvidence(whole) +
                    ": the scan lists the disk's partitions and finds deleted ones.", false);
            if (device.Identity is null)
                return new(null, path, false, shown + ": Linux did not give an identity FileCat can check when it opens the disk. Select it again.", false);
            string name = (device.IsLayeredVolume ? "mapped source " : "disk ") + device.Name + (device.Model is null ? "" : $" ({device.Model})");
            string named = TerminalText.Evidence(name);
            if (review is not null && (review.Device.Device != device.Device || review.Device.Identity != device.Identity))
                return new(null, name, false, "The disk changed while its review was open. Press R on it again.", false);
            var use = (DeviceUseForTests ?? UnixDisks.LinuxUse)(device, all);
            if (use.Count > 0)
                return new(null, name, false, $"FileCat does not scan {named} while it is in use: " +
                    string.Join("; ", use.Select(TerminalText.Evidence)) + ". " +
                    "A disk is scanned only while FileCat can hold it exclusively, so that nothing can mount it and no FileCat, " +
                    "of this version or an older one, writes to it. Unmount it (udisksctl unmount -b and the partition), stop " +
                    "what else uses it, then press R on the disk again.", false);
            var shares = DeviceSharesDiskForTests ?? UnixDisks.SharesDisk;
            var known = new List<string>();
            var unknown = new List<string>();
            foreach (var group in _paths.WriteFolders.GroupBy(folder => folder.What))
            {
                var answers = group.Select(folder => shares(device.Device, folder.Folder)).ToList();
                string folder = $"{TerminalText.Evidence(group.Key)} ({TerminalText.PathEvidence(group.First().Folder)})";
                if (answers.Contains(true)) known.Add(folder);
                else if (answers.Contains(null)) unknown.Add(folder);
            }
            if (known.Count > 0 || unknown.Count > 0)
                return new(null, name, false, $"FileCat does not scan {named}: " +
                    (known.Count > 0 ? $"its own folders are on that disk, and it writes to them while it works: {string.Join("; ", known)}. " : "") +
                    (unknown.Count > 0 ? $"it cannot tell whether these folders of its own are on that disk: {string.Join("; ", unknown)}. " : "") +
                    "Start filecat-tui with --data on another disk, or make an image of the disk from another computer.", false);
            // The census before the disk is opened even to see whether reading it needs approval: another FileCat found
            // refuses before anything opens the disk.
            bool? running = LinuxRecoveryCensus.Ordinary(DeviceCensusForTests);
            if (running == true)
                return new(null, name, false, OtherFileCatRefusal(name), false);
            bool authorize = (DeviceNeedsApprovalForTests ?? NeedsDeviceApproval)(device.Device);
            return new(device, name, authorize, null, running is null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, path, false, shown + " could not be checked: " + TerminalText.Evidence(ex.Message), false);
        }
    }

    /// <summary>Another FileCat runs: as evidence, the disk's name escaped.</summary>
    private static string OtherFileCatRefusal(string name) =>
        $"FileCat does not scan {TerminalText.Evidence(name)}: another FileCat is running (an older version takes no machine " +
        "guard). Close every other FileCat window and session, wait for their helpers to end, then press R on the disk again.";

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
        _status = FitKeys(_width, "The panels changed while the disk was checked; nothing on it was read. Press R on the disk again.",
            "Panels changed; nothing read. Press R on the disk again.", "Panels changed; press R again.");

    /// <summary>After the first checks: refuse, ask root for the census, or take the exclusive scan and show the review.</summary>
    private void ContinueDeviceScan(DeviceCheck check, string path)
    {
        if (check.Refusal is not null || check.Device is not { } device)
        {
            _deviceScanBusy = false;
            StatusEvidence(check.Refusal ?? "The disk could not be checked.");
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
        string named = TerminalText.Evidence(name);
        string? entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        var root = (RootCensusCommandForTests ?? LinuxRecoveryCensus.RootCommand)(Environment.ProcessPath, entry, FileCat.Core.Platform.SystemPrograms.FindSetuid("pkexec") ?? "/usr/bin/pkexec");
#if FILECAT_TEST_HOOKS
        // Release-test-only (terminal gate 1's traces on a VM with no polkit agent): the same root census through sudo -n.
        if (root is { } asked && Environment.GetEnvironmentVariable("FILECAT_TRACE_ROOT_CENSUS") == "sudo")
            root = (FileCat.Core.Platform.SystemPrograms.FindSetuid("sudo") ?? "/usr/bin/sudo", ["-n", .. asked.Arguments], asked.Nonce);
#endif
        if (!CanHandOff(out string refusal) || root is not { } command)
        {
            StatusEvidence(refusal.Length > 0 ? TerminalText.Evidence(refusal) : $"FileCat does not scan {named} yet: this account " +
                "cannot see every process, and pkexec is not here to check them as root. Recover from a disk image instead.");
            then(false);
            return;
        }
        _handoff = new TerminalHandoff(command.Executable, command.Arguments, "/",
            "filecat-tui: this account cannot see every process, so pkexec asks an administrator to let FileCat check, as " +
            $"root, that no other FileCat runs before {named} is scanned. Nothing is written. FileCat returns when it is answered.",
            null, null)
        {
            CaptureOutput = true,
            Completed = (exit, output, failure) =>
            {
                bool? running = failure is null ? LinuxRecoveryCensus.ParseReply(output, command.Nonce, exit) : null;
                if (running == false) { then(true); return; }
                StatusEvidence(running == true ? OtherFileCatRefusal(name)
                    : $"FileCat does not scan {named} yet: it cannot tell whether another FileCat is running. The check as root " +
                      "was not approved or did not finish. Close other FileCat windows and sessions, then press R again.");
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
            string? refusal = null;
            if (Volatile.Read(ref _deviceScanHold) is null)
            {
                try { hold = enter?.Invoke(out refusal); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refusal = ex.Message; }
                if (hold is null) refusal ??= "This session has no machine launch guard.";
            }
            if (refusal is null) TraceCheckpoints.Pass("before-consent");
            // A hold this post never applies (the session stopped first) ends with it.
            if (!_owner.TryPost(() =>
            {
                if (_disposed) { hold?.Dispose(); return; }
                _deviceScanBusy = false;
                if (refusal is not null)
                {
                    _status = $"FileCat does not scan {name} yet. {refusal}";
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
    private string? AdmitWritesDuringDeviceScan(IReadOnlyList<string>? writes)
    {
        string[] devices;
        lock (_scanDevices) devices = [.. _scanDevices];
        return DeviceScanWrites.Admit(writes, devices, _recovery.SharesDisk ?? UnixDisks.SharesDisk, TerminalText.PathEvidence);
    }

    private void DeviceScanReviewKey(KeyChord key)
    {
        if (_deviceScanView is not { } view || key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape" when view.Opening:
                _status = FitKeys(_width, "The scan is opening: the disk is held for it, and its tab opens next.",
                    "The scan is opening; its tab opens next.");
                break;
            case "Escape":
                CloseDeviceScanReview();
                ClosePage(Page.DeviceScanReview);
                _status = "Scan not started; nothing on the disk was read.";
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
                held = (open ?? throw new NotSupportedException("This session cannot read disks."))(view.Device.Device, view.Name, CancellationToken.None);
                check = CheckDevice(view.Device.Device, view);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException)
            {
                check = new(null, view.Name, false, ex is OperationCanceledException
                    ? $"FileCat did not scan {TerminalText.Evidence(view.Name)}: reading it was not approved."
                    : ex is DeviceInUseException ? TerminalText.Evidence(ex.Message)
                    : $"FileCat did not scan {TerminalText.Evidence(view.Name)}: {TerminalText.Evidence(ex.Message)}", false);
            }
            if (check.Refusal is not null || check.Device is null) { held?.Dispose(); held = null; }
            // Nothing has the reader but this flow: until the loop takes it for the scan, closing it leaves the disk unread.
            if (!_owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_deviceScanView, view)) { held?.Dispose(); return; }
                if (check.Refusal is not null || check.Device is null)
                {
                    RefuseDeviceScan(check.Refusal ?? "The disk could not be checked.");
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
            RefuseDeviceScan($"FileCat did not scan {TerminalText.Evidence(view.Name)}: its reader is gone. Press R on the disk again.");
            return;
        }
        if (_tabs[_active].Count >= 8)
        {
            held.Dispose();
            RefuseDeviceScan(FitKeys(_width,
                "The scan did not open: this panel has eight tabs. Close one, then press R on the disk again; nothing on the disk was read.",
                "Eight tabs open: close one, press R on the disk again. Nothing was read.", "Eight tabs open; nothing was read."));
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

    private void RefuseDeviceScan(string refusal)
    {
        CloseDeviceScanReview();
        ClosePage(Page.DeviceScanReview);
        StatusEvidence(refusal);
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
            _status = FitKeys(_width, "The scan did not open: this panel has eight tabs. Close one, then press R on the disk again.",
                "Eight tabs open: close one, press R on the disk again.", "Eight tabs open.");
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
        _status = FitKeys(_width,
            "Reading the disk read-only; FileCat holds it, so nothing can mount it. On a volume: Enter opens it, F5 reviews recovery to TARGET.",
            "Disk held and read-only. Volume: Enter open, F5 recover.",
            "Disk held, read-only. Enter opens a volume.");
    }

    private void DrawDeviceScanReview(TerminalFrame frame)
    {
        if (_deviceScanView is not { } view) return;
        frame.Put(0, 0, "=^.^=  SCAN A LIVE DISK / HELD EXCLUSIVELY", true, tone: FrameTone.Accent);
        var lines = new List<(string Text, FrameTone Tone)>();
        void Add(string text, FrameTone tone) =>
            lines.AddRange(TerminalText.WordWrap(text, Math.Max(1, _width - 2)).Select(line => (line, tone)));
        var device = view.Device;
        Add("Source: " + TerminalText.Evidence(view.Name) + ", " + TerminalText.Bytes(device.Length) +
            (device.Bus.Length > 0 ? ", " + TerminalText.Evidence(device.Bus) : "") + ".", FrameTone.Default);
        Add("The scan lists the disk's partitions, and looks where partitions usually start for ones that were deleted or " +
            "whose table was lost.", FrameTone.Default);
        if (view.Authorize) Add("Linux may ask you to approve read-only access to this device.", FrameTone.Default);
        lines.Add(("", FrameTone.Default));
        Add("While FileCat reads the disk it holds it exclusively: no file system on it can be mounted, so no FileCat, of " +
            "this version or an older one, and no other program writes files to it.", FrameTone.Target);
        Add("No other FileCat window or terminal session runs now, and none can start until this session ends.", FrameTone.Default);
        Add("Recover files to another disk: F5 refuses a TARGET folder on this one.", FrameTone.Warning);
        if (view.Opening)
        {
            lines.Add(("", FrameTone.Default));
            Add("Every check passed with the disk held: its scan's tab opens.", FrameTone.Muted);
        }
        else if (view.Checking)
        {
            lines.Add(("", FrameTone.Default));
            Add("Checking again that nothing else uses the disk and no other FileCat runs…", FrameTone.Muted);
        }
        for (int i = 0; i < lines.Count && 2 + i < _height - 1; i++)
            frame.Put(2 + i, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        frame.Put(_height - 1, 0, view.Opening ? "Opening the scan..." : view.Checking ? "Checking..." :
            view.Authorize ? "Enter Authorize and scan  Esc Cancel" : "Enter Scan  Esc Cancel",
            tone: FrameTone.Accent);
    }
}
