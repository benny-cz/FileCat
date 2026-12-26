using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// Windows machine-wide launch and scan admission through named kernel objects in the Global namespace, which every
/// session and account shares and which no disk write creates. A host owns a marker named for its process ID for its whole
/// life. The kernel deletes the marker when the process ends, so a marker proves a live cooperating host. A brief
/// admission object, held by the process that created it, serializes startups, and a scan holds it for its whole run.
/// A local account that pre-creates either name can only make FileCat refuse (fail closed); a squatted marker for a
/// legacy process's ID would make the census count that process as cooperating, which needs a hostile local account.
/// This kernel lease does not establish mixed-version compatibility or qualify a live-device scan by itself.
/// </summary>
public sealed partial class WindowsLaunchGuard : IDisposable, ILaunchPermit
{
    [Technical]
    private const string InstalledPrefix = @"Global\FileCat.LaunchGuard.v1.";
    [Technical]
    private const string FixturePrefix = @"Local\FileCat.LaunchGuard.Fixture.";
    private const int ErrorFileNotFound = 2, ErrorAccessDenied = 5, ErrorInvalidHandle = 6, ErrorAlreadyExists = 183;
    private const uint Synchronize = 0x00100000;
    private readonly string _prefix;
    private readonly int _markerId;
    private readonly SafeWaitHandle _marker;
    private readonly object _stateGate = new();
    private SafeWaitHandle? _scanAdmission;
    private bool _exclusive, _disposed, _handlesClosed;
    private int _ordinaryHolds;

    private WindowsLaunchGuard(string prefix, int markerId, SafeWaitHandle marker)
    {
        _prefix = prefix;
        _markerId = markerId;
        _marker = marker;
    }

    /// <summary>Take this process's machine-wide launch marker before any FileCat-controlled startup write.</summary>
    public static WindowsLaunchGuard OpenInstalled() => Open(InstalledPrefix, Environment.ProcessId);

    /// <summary>
    /// Test fixtures use a session-local scope and an arbitrary marker number, so several guards can live in one test
    /// process without touching the machine-wide names.
    /// </summary>
    internal static WindowsLaunchGuard OpenFixture(string scope, int markerId)
    {
        if (string.IsNullOrEmpty(scope) || scope.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw Fault.Attach(new ArgumentException(StateMsg.FixtureScopeShortAsciiLetterDigit, nameof(scope)), StateMsg.FixtureScopeShortAsciiLetterDigitText);
        return Open(FixturePrefix + scope + ".", markerId);
    }

    /// <summary>The name a host with this marker number owns while it runs.</summary>
    [return: Technical]
    internal static string MarkerName(string prefix, int markerId) =>
        prefix + "Peer." + markerId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The name that a start holds while it is admitted, and a scan for its whole run.</summary>
    [return: Technical]
    private static string AdmissionName(string prefix) => prefix + "Admission";

    internal static string FixtureMarkerName(string scope, int markerId) => MarkerName(FixturePrefix + scope + ".", markerId);

    public bool IsExclusive { get { lock (_stateGate) return _exclusive && !_disposed; } }

    /// <summary>True when the process with this ID (in this guard's scope) holds a launch marker now.</summary>
    public bool HasPeerMarker(int processId)
    {
        lock (_stateGate) ObjectDisposedException.ThrowIf(_disposed, this);
        return MarkerExists(MarkerName(_prefix, processId));
    }

    /// <summary>How long a starting host retries admission held by another host's startup before it calls it a scan.</summary>
    internal static readonly TimeSpan AdmissionWait = MachineLaunchGuard.AdmissionWait;

    private static WindowsLaunchGuard Open(string prefix, int markerId)
    {
        if (!OperatingSystem.IsWindows()) throw Fault.New<PlatformNotSupportedException>(StateMsg.WindowsLaunchGuardWindowsOnlyText);
        // Another host holds admission for the few calls of its own startup; a scan holds it for its whole run.
        using var admission = TryCreateWithin(AdmissionName(prefix), AdmissionWait) ??
            throw Fault.New<IOException>(StateMsg.FileCatScanOwnsMachineLaunchAdmissionText);
        var marker = TryCreate(MarkerName(prefix, markerId)) ??
            throw Fault.New<IOException>(StateMsg.ThisProcesssFileCatLaunchMarkerAlreadyExistsText);
        return new WindowsLaunchGuard(prefix, markerId, marker);
    }

    /// <summary>
    /// Keep a normal startup action under the shared permit. The same process cannot change it to an exclusive scan
    /// while the action creates or verifies its own coordination state.
    /// </summary>
    internal T WithOrdinaryStartupPermit<T>(Func<T> action)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_exclusive) throw Fault.New<IOException>(StateMsg.LaunchGuardDoesNotPermitOrdinaryText);
            VerifyMarker();
            T result = action();
            VerifyMarker();
            return result;
        }
    }

    T ILaunchPermit.WithOrdinaryStartupPermit<T>(Func<T> action) => WithOrdinaryStartupPermit(action);

    ILaunchWorkLease ILaunchPermit.HoldOrdinaryWork() => HoldOrdinaryWork();

    /// <summary>
    /// Retain the launch marker through a queued file change and its worker retirement. During this process's own scan the
    /// work is admitted too: no other cooperating host runs then, and the scan owner keeps its writes off the scanned disk.
    /// </summary>
    internal OrdinaryWorkLease HoldOrdinaryWork()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            VerifyMarker();
            _ordinaryHolds++;
            return new OrdinaryWorkLease(this);
        }
    }

    private void VerifyWork(OrdinaryWorkLease lease)
    {
        lock (_stateGate)
        {
            if (lease.IsReleased || _handlesClosed)
                throw Fault.New<IOException>(StateMsg.LaunchGuardsOrdinaryWorkLeaseNoText);
            VerifyMarker();
        }
    }

    private void ReleaseWork()
    {
        lock (_stateGate)
        {
            if (--_ordinaryHolds != 0 || !_disposed) return;
            CloseHandles();
        }
    }

    /// <summary>
    /// Try to exclude every cooperating host: take admission (so no host can register), then refuse if any other process
    /// in <paramref name="processIds"/> holds a marker. On success admission is held until <see cref="ExitScan"/> or
    /// disposal, so another cooperating launch refuses for the whole scan. The caller keeps its own marker either way.
    /// File changes this process admitted earlier refuse the scan; ones it admits during the scan are its own to place.
    /// </summary>
    public bool TryEnterScan(Func<IEnumerable<int>> processIds)
    {
        ArgumentNullException.ThrowIfNull(processIds);
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_exclusive) return true;
            if (_ordinaryHolds > 0) return false;
            var admission = TryCreate(AdmissionName(_prefix));
            if (admission is null) return false;
            try
            {
                VerifyMarker();
                // Admission is held, so a cooperating host cannot register between this inventory and the scan.
                foreach (int id in processIds())
                    if (id != _markerId && MarkerExists(MarkerName(_prefix, id))) return false;
                _scanAdmission = admission;
                admission = null;
                _exclusive = true;
                return true;
            }
            finally { admission?.Dispose(); }
        }
    }

    /// <summary>
    /// End the scan this guard entered: release admission, so cooperating hosts can start again, and allow ordinary work.
    /// The marker stays. Nothing happens when no scan is held.
    /// </summary>
    public void ExitScan()
    {
        lock (_stateGate)
        {
            if (!_exclusive || _disposed) return;
            _scanAdmission?.Dispose();
            _scanAdmission = null;
            _exclusive = false;
        }
    }

    private void VerifyMarker()
    {
        if (_handlesClosed || _marker.IsClosed || _marker.IsInvalid)
            throw Fault.New<IOException>(StateMsg.LaunchGuardNoLongerHoldsItsText);
    }

    /// <summary>
    /// Create and hold a named kernel object (the Windows account mutation owner): null while another process holds the
    /// name, or another account's object has it. Nothing is written to any disk; the kernel deletes it with its last handle.
    /// </summary>
    internal static SafeWaitHandle? TryCreateNamed(string name) => TryCreate(name);

    private static SafeWaitHandle? TryCreateWithin(string name, TimeSpan wait)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (TryCreate(name) is { } created) return created;
            if (clock.Elapsed >= wait) return null;
            Thread.Sleep(20);
        }
    }

    /// <summary>
    /// The object this call created, or null when the name already exists (held by another host, or another account's
    /// object this account may not open). A name taken by another object type also counts as existing.
    /// </summary>
    private static SafeWaitHandle? TryCreate(string name)
    {
        var handle = CreateMutexEx(0, name, 0, Synchronize);
        int error = Marshal.GetLastPInvokeError();
        if (!handle.IsInvalid && error != ErrorAlreadyExists) return handle;
        handle.Dispose();
        if (error is ErrorAlreadyExists or ErrorAccessDenied or ErrorInvalidHandle) return null;
        throw Fault.Attach(new IOException(StateMsg.FileCatLaunchGuardObjectCouldNot(error), error), StateMsg.FileCatLaunchGuardObjectCouldNotText(error));
    }

    /// <summary>True when an object with this name exists, whether or not this account may open it.</summary>
    internal static bool MarkerExists(string name)
    {
        using var handle = OpenMutex(Synchronize, false, name);
        if (!handle.IsInvalid) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error == ErrorFileNotFound) return false;
        if (error is ErrorAccessDenied or ErrorInvalidHandle) return true;
        throw Fault.Attach(new IOException(StateMsg.FileCatLaunchMarkerCouldNotChecked(error), error), StateMsg.FileCatLaunchMarkerCouldNotCheckedText(error));
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_ordinaryHolds == 0) CloseHandles();
        }
    }

    private void CloseHandles()
    {
        if (_handlesClosed) return;
        _handlesClosed = true;
        _scanAdmission?.Dispose();
        _marker.Dispose();
    }

    internal sealed class OrdinaryWorkLease(WindowsLaunchGuard owner) : ILaunchWorkLease
    {
        private int _released;
        internal bool IsReleased => Volatile.Read(ref _released) != 0;
        public void Verify() => owner.VerifyWork(this);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.ReleaseWork();
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateMutexExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeWaitHandle CreateMutexEx(nint attributes, string name, uint flags, uint desiredAccess);
    [LibraryImport("kernel32.dll", EntryPoint = "OpenMutexW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeWaitHandle OpenMutex(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);
}
