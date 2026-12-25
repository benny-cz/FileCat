using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>
/// Common host admission on Linux, Windows and macOS. A machine permit precedes the legacy census and the first account
/// coordination write. The startup claim remains held until the host has finished its own startup writes.
/// A live-device reader also needs <see cref="TryEnterScan"/>, which is exclusive across cooperating hosts and repeats the
/// legacy census. Neither excludes a dormant older FileCat started later; on Linux the device reader's own exclusive claim
/// does (terminal gate 1): no file system on the device can be mounted while it is read, so nothing can write files to it.
/// </summary>
public sealed class LaunchAdmission : IDisposable
{
    private readonly IDisposable _machine;
    private readonly Func<bool?> _legacyPeers;
    private readonly AccountMutationCoordinator _owner;
    private readonly object _scanGate = new();
    private AccountMutationCoordinator.Lease? _startup;
    private int _scanHolds;

    private LaunchAdmission(IDisposable machine, Func<bool?> legacyPeers, AccountMutationCoordinator owner,
        AccountMutationCoordinator.Lease startup)
    {
        _machine = machine;
        _legacyPeers = legacyPeers;
        _owner = owner;
        _startup = startup;
    }

    /// <summary>
    /// Exclusive scan admission for a live-device reader. No other cooperating host may run when it begins, and none can
    /// start until every returned hold is disposed. Under it the paired census must also find no FileCat that does not
    /// take the guard; each new hold repeats that census. Null (with the reason) when another host runs, this host holds
    /// file changes it admitted before the scan, or the census does not come back clear.
    /// </summary>
    public IDisposable? TryEnterScan(out LocalizedText? refusal)
    {
        lock (_scanGate)
        {
            refusal = null;
            if (_machine is FlatpakBridgeGuard)
            {
                refusal = StateMsg.LiveDeviceScanUnavailableInsideThisText;
                return null;
            }
            bool entered = false;
            if (_scanHolds == 0)
            {
                entered = _machine switch
                {
                    WindowsLaunchGuard windows => windows.TryEnterScan(ScanInventory),
                    MachineLaunchGuard linux => linux.TryEnterScan(),
                    MacLaunchGuard mac => mac.TryEnterScan(),
                    _ => false,
                };
                if (!entered)
                {
                    refusal = StateMsg.AnotherFileCatWindowTerminalSessionRunningText;
                    return null;
                }
            }
            bool? legacy;
            try { legacy = _legacyPeers(); }
            catch
            {
                if (entered) ExitMachineScan();
                throw;
            }
            if (legacy != false)
            {
                if (entered) ExitMachineScan();
                refusal = legacy == true
                    ? StateMsg.FileCatThatDoesNotTakePartText
                    : StateMsg.FileCatCannotTellWhetherFileCatThatText;
                return null;
            }
            _scanHolds++;
            return new ScanHold(this);
        }
    }

    /// <summary>The processes whose markers a Windows scan checks; tests give the fixture markers' numbers.</summary>
    internal Func<IEnumerable<int>> ScanInventory { get; set; } = ProcessIds;

    /// <summary>True while at least one scan hold is open.</summary>
    public bool IsScanning { get { lock (_scanGate) return _scanHolds > 0; } }

    private static IEnumerable<int> ProcessIds()
    {
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process) yield return process.Id;
        }
    }

    private void ExitMachineScan()
    {
        switch (_machine)
        {
            case WindowsLaunchGuard windows: windows.ExitScan(); break;
            case MachineLaunchGuard linux: linux.ExitScan(); break;
            case MacLaunchGuard mac: mac.ExitScan(); break;
        }
    }

    private void ReleaseScanHold()
    {
        lock (_scanGate)
        {
            if (--_scanHolds == 0) ExitMachineScan();
        }
    }

    private sealed class ScanHold(LaunchAdmission owner) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0) owner.ReleaseScanHold();
        }
    }

    public AccountMutationCoordinator MutationOwner => _owner;

    /// <summary>
    /// The installed Linux machine permit, then the paired-deployment census: a FileCat process that does not hold this
    /// guard (and is not a cooperating host's worker) refuses startup before any account coordination write.
    /// </summary>
    /// <param name="ownerWait">How long startup waits while another session of this account holds the mutation owner
    /// (its own startup, or a job); a simultaneous start then proceeds instead of refusing.</param>
    /// <param name="waiting">Called once if startup has to wait, so a host can say why it pauses.</param>
    public static LaunchAdmission OpenInstalledLinux(TimeSpan ownerWait, Action? waiting = null) =>
        OpenInstalledLinux(LinuxLegacyProcessCensus.LegacyFileCatRunning, ownerWait, waiting);

    /// <summary>
    /// FileCat's Flatpak: the host service does the host census and verifies both kernel locks before this returns, and
    /// file changes use the account lock it handed over. A worker process does not inherit the locks.
    /// </summary>
    internal static LaunchAdmission OpenInstalledFlatpak(Action? waiting = null) =>
        OpenFlatpak(FlatpakBridgeGuard.OpenInstalled(waiting));

    internal static LaunchAdmission OpenFlatpak(FlatpakBridgeGuard machine) =>
        Open(machine, () => false /* The host service has looked for one already. */,
            () => AccountMutationCoordinator.OpenFlatpakAfterPermit(machine), TimeSpan.Zero, TimeSpan.Zero, null);

    /// <summary>Use the shared machine guard exclusively when a confined host cannot access the per-user endpoint.</summary>
    public static LaunchAdmission OpenInstalledLinuxSingleHost(TimeSpan ownerWait, Action? waiting = null) =>
        OpenInstalledLinux(LinuxLegacyProcessCensus.LegacyFileCatRunning, ownerWait, waiting, singleHost: true);

    internal static LaunchAdmission OpenInstalledLinux(Func<MachineLaunchGuard, CensusDiagnostic?, bool?> legacyPeers,
        TimeSpan ownerWait, Action? waiting = null, bool singleHost = false)
    {
        var machine = singleHost ? MachineLaunchGuard.OpenInstalledSingleHost() : MachineLaunchGuard.OpenInstalled();
        return Open(machine, () => legacyPeers(machine, null),
            () => singleHost ? AccountMutationCoordinator.OpenLinuxSingleHost(machine)
                : AccountMutationCoordinator.OpenInstalledLinux(machine),
            InstalledCensusGrace, ownerWait, waiting);
    }

    /// <summary>
    /// The Windows machine marker, then the same paired-deployment census (supplied by the Windows platform layer, which
    /// can read process images and command lines), then this account's mutation owner, a named kernel object: admission
    /// writes nothing to any disk.
    /// </summary>
    public static LaunchAdmission OpenInstalledWindows(Func<WindowsLaunchGuard, CensusDiagnostic?, bool?> legacyPeers,
        TimeSpan ownerWait, Action? waiting = null)
    {
        ArgumentNullException.ThrowIfNull(legacyPeers);
        var machine = WindowsLaunchGuard.OpenInstalled();
        return Open(machine, () => legacyPeers(machine, null), () => AccountMutationCoordinator.OpenInstalledWindows(machine),
            InstalledCensusGrace, ownerWait, waiting);
    }

    /// <summary>
    /// The macOS machine marker on the installed, root-owned endpoints, then the paired-deployment census, then this
    /// account's mutation owner on the same endpoints: admission writes nothing to any disk.
    /// </summary>
    public static LaunchAdmission OpenInstalledMac(TimeSpan ownerWait, Action? waiting = null)
    {
        var machine = MacLaunchGuard.OpenInstalled();
        return Open(machine, () => MacLegacyProcessCensus.LegacyFileCatRunning(machine),
            () => AccountMutationCoordinator.OpenMacAfterPermit(machine), InstalledCensusGrace, ownerWait, waiting);
    }

    /// <summary>Private macOS fixtures and the human-check build: private endpoints and the census given.</summary>
    internal static LaunchAdmission OpenMacFixture(MacLaunchGuard machine, Func<bool?> legacyPeers, TimeSpan ownerWait = default,
        Action? waiting = null, TimeSpan censusGrace = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return Open(machine, legacyPeers, () => AccountMutationCoordinator.OpenMacAfterPermit(machine), censusGrace, ownerWait, waiting);
    }

    /// <summary>
    /// How long a census that finds an uncoordinated FileCat keeps looking before it refuses. A peer that started at the
    /// same moment runs as a FileCat process for a moment before it opens the machine guard (its first act), and its own
    /// census already sees this process holding the guard.
    /// </summary>
    internal static readonly TimeSpan InstalledCensusGrace = TimeSpan.FromSeconds(3);

    /// <summary>Private Linux fixtures can verify ordering without touching installed endpoints.</summary>
    internal static LaunchAdmission OpenFixture(MachineLaunchGuard machine, Func<bool?> legacyPeers,
        string accountRoot, TimeSpan ownerWait = default, Action? waiting = null, TimeSpan censusGrace = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return Open(machine, legacyPeers, () => AccountMutationCoordinator.OpenAfterPermit(machine, accountRoot, requireTmpfs: false),
            censusGrace, ownerWait, waiting);
    }

    /// <summary>Private Windows fixtures: a session-local guard scope and a session-local owner name.</summary>
    internal static LaunchAdmission OpenWindowsFixture(WindowsLaunchGuard machine, Func<bool?> legacyPeers,
        string ownerName, TimeSpan ownerWait = default, Action? waiting = null, TimeSpan censusGrace = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return Open(machine, legacyPeers, () => AccountMutationCoordinator.OpenWindowsAfterPermit(machine, ownerName),
            censusGrace, ownerWait, waiting);
    }

    private static LaunchAdmission Open(IDisposable machine, Func<bool?> legacyPeers, Func<AccountMutationCoordinator> openOwner,
        TimeSpan censusGrace, TimeSpan ownerWait, Action? waiting)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(legacyPeers);
        AccountMutationCoordinator? owner = null;
        AccountMutationCoordinator.Lease? startup = null;
        try
        {
            bool? census = RetryCensus(legacyPeers, censusGrace);
            if (census != false)
                throw LaunchRefusal.Error(census == true ? LaunchRefusalCause.LegacyPeer : LaunchRefusalCause.CensusIncomplete,
                    StateMsg.AnotherFileCatProcessRunningLegacyProcessText);
            owner = openOwner();
            startup = AcquireStartup(owner, ownerWait, waiting) ?? throw LaunchRefusal.Error(LaunchRefusalCause.SessionBusy,
                StateMsg.AnotherFileCatSessionStillChangingFilesThisText);
            startup.Verify();
            return new LaunchAdmission(machine, legacyPeers, owner, startup);
        }
        catch
        {
            startup?.Dispose();
            owner?.Dispose();
            machine.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The final census is conclusive only when it could inspect its peers. Retries write nothing. A peer that starts at the
    /// same moment has the grace to itself: it counts from the end of the first census, which may take long, and the census
    /// that refuses begins after it.
    /// </summary>
    private static bool? RetryCensus(Func<bool?> legacyPeers, TimeSpan grace)
    {
        bool? result = legacyPeers();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (bool last = grace <= TimeSpan.Zero; result != false && !last;)
        {
            Thread.Sleep(100);
            last = clock.Elapsed >= grace;
            result = legacyPeers();
        }
        return result;
    }

    /// <summary>
    /// The account's mutation owner for startup writes. Another session holds it only during its own startup or a job,
    /// so this polls (writing nothing) until it is free or <paramref name="wait"/> has passed.
    /// </summary>
    private static AccountMutationCoordinator.Lease? AcquireStartup(AccountMutationCoordinator owner, TimeSpan wait, Action? waiting)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int delay = 10;
        bool announced = false;
        while (true)
        {
            if (owner.TryAcquire() is { } lease) return lease;
            if (clock.Elapsed >= wait) return null;
            if (!announced && clock.ElapsedMilliseconds >= 250)
            {
                announced = true;
                waiting?.Invoke();
            }
            Thread.Sleep(delay);
            delay = Math.Min(delay * 2, 200);
        }
    }

    public void VerifyStartupClaim() =>
        (_startup ?? throw Fault.New<IOException>(StateMsg.HostStartupOwnerReleasedBeforeStartupText)).Verify();

    public void ReleaseStartupClaim() => Interlocked.Exchange(ref _startup, null)?.Dispose();

    public void Dispose()
    {
        ReleaseStartupClaim();
        _owner.Dispose();
        _machine.Dispose();
    }
}
