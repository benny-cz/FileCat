using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// macOS machine-wide launch and scan admission through two pre-provisioned, root-owned files that FileCat only ever opens
/// for reading, so taking or refusing admission writes nothing to any disk. A brief exclusive flock on the admission file
/// serializes startups, and a scan holds it for its whole run. Each host keeps an fcntl read lock on the byte of the peers
/// file at its process ID for its whole life. The kernel drops that lock when the process ends; any account that can
/// read the file can ask which process holds a byte, and a scan asks whether any other process holds one. Another local
/// account can only add locks of its own, which makes FileCat refuse (fail closed). This kernel lease does not establish
/// mixed-version compatibility or qualify a live-device scan by itself.
/// </summary>
/// <remarks>
/// fcntl locks belong to the process and are dropped when it closes any descriptor of the file, so nothing else in the
/// process may open the peers file while a guard is held.
/// </remarks>
public sealed partial class MacLaunchGuard : IDisposable, ILaunchPermit
{
    /// <summary>Where the macOS installer provisions the endpoints (root:wheel, directory 0755, files 0644).</summary>
    public const string InstalledRoot = "/Library/Application Support/FileCat/launch-v1";
    internal const string AdmissionName = "filecat-launch-v1.admission";
    internal const string PeersName = "filecat-launch-v1.peers";
    private const int LockExclusive = 2, LockNonBlocking = 4, LockRelease = 8;
    private const int GetLock = 7, SetLock = 8;
    private const short ReadLock = 1, Unlocked = 2, WriteLock = 3;
    private const int Interrupted = 4, WouldBlock = 35, AccessDenied = 13;
    private readonly string _root;
    private readonly uint _owner;
    private readonly bool _fixture;
    private readonly long _markerId;
    private readonly SafeFileHandle _directory, _admission, _peers;
    private readonly object _stateGate = new();
    private bool _exclusive, _disposed, _handlesClosed;
    private int _ordinaryHolds;

    private MacLaunchGuard(string root, uint owner, bool fixture, long markerId, SafeFileHandle directory,
        SafeFileHandle admission, SafeFileHandle peers)
    {
        _root = root;
        _owner = owner;
        _fixture = fixture;
        _markerId = markerId;
        _directory = directory;
        _admission = admission;
        _peers = peers;
    }

    /// <summary>Take this process's marker on the installed, root-owned endpoints before any FileCat-controlled write.</summary>
    public static MacLaunchGuard OpenInstalled() => Open(InstalledRoot, 0, fixture: false, Environment.ProcessId);

    /// <summary>
    /// Test fixtures and the human-check build: private endpoints with another owner and an arbitrary marker number.
    /// A fixture's marker counts for its number whichever process holds it.
    /// </summary>
    internal static MacLaunchGuard OpenFixture(string root, uint expectedOwner, long markerId) =>
        Open(root, expectedOwner, fixture: true, markerId);

    /// <summary>How long a starting host retries admission held by another host's startup before it calls it a scan.</summary>
    internal static readonly TimeSpan AdmissionWait = MachineLaunchGuard.AdmissionWait;

    public bool IsExclusive { get { lock (_stateGate) return _exclusive && !_disposed; } }

    /// <summary>
    /// True when the process with this ID holds its launch marker now (for a fixture: when any process holds the marker of
    /// this number). This process's own marker is not reported: the kernel answers only about other processes.
    /// </summary>
    public bool HasPeerMarker(long processId)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Holder(processId, 1) is { } holder && (_fixture || holder == processId);
        }
    }

    private static MacLaunchGuard Open(string root, uint expectedOwner, bool fixture, long markerId)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("The macOS launch guard is macOS-only.");
        if (markerId <= 0) throw new ArgumentOutOfRangeException(nameof(markerId), "A launch marker number is positive.");
        SafeFileHandle? directory = null, admission = null, peers = null;
        try
        {
            try { directory = UnixArchiveNative.PinDirectory(root); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                throw LaunchRefusal.Error(LaunchRefusalCause.MissingOrInaccessibleEndpoint, "The machine launch guard is not installed at " + root + ": run FileCat's " +
                    "install-launch-guard.sh with sudo first.", ex);
            }
            VerifyDirectory(directory, expectedOwner);
            admission = OpenEndpoint(directory, AdmissionName, expectedOwner);
            peers = OpenEndpoint(directory, PeersName, expectedOwner);
            // Another host holds admission for the few calls of its own startup; a scan holds it for its whole run.
            if (!TryLockWithin(admission, LockExclusive | LockNonBlocking, AdmissionWait))
                throw LaunchRefusal.Error(LaunchRefusalCause.ScanBusy, "A FileCat scan owns machine launch admission; startup was refused.");
            try
            {
                VerifyDirectory(directory, expectedOwner);
                VerifyFile(directory, admission, AdmissionName, expectedOwner);
                VerifyFile(directory, peers, PeersName, expectedOwner);
                if (Holder(peers, markerId, 1) is not null)
                    throw new IOException("This process's FileCat launch marker is already held; startup was refused.");
                if (!TrySetLock(peers, ReadLock, markerId, 1))
                    throw new IOException("This process's FileCat launch marker could not be taken; startup was refused.");
            }
            finally { LockOrThrow(admission, LockRelease); }
            var guard = new MacLaunchGuard(root, expectedOwner, fixture, markerId, directory, admission, peers);
            directory = admission = peers = null;
            return guard;
        }
        finally
        {
            peers?.Dispose();
            admission?.Dispose();
            directory?.Dispose();
        }
    }

    /// <summary>Keep a normal startup action under the shared permit; it fails while this process holds a scan.</summary>
    internal T WithOrdinaryStartupPermit<T>(Func<T> action)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_exclusive) throw new IOException("The launch guard does not permit ordinary startup writes.");
            VerifyEndpoints();
            T result = action();
            VerifyEndpoints();
            return result;
        }
    }

    T ILaunchPermit.WithOrdinaryStartupPermit<T>(Func<T> action) => WithOrdinaryStartupPermit(action);

    ILaunchWorkLease ILaunchPermit.HoldOrdinaryWork() => HoldOrdinaryWork();

    /// <summary>
    /// Retain the marker through a queued file change and its worker retirement. During this process's own scan the work
    /// is admitted too: no other cooperating host runs then, and the scan owner keeps its writes off the scanned disk.
    /// </summary>
    internal OrdinaryWorkLease HoldOrdinaryWork()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            VerifyEndpoints();
            _ordinaryHolds++;
            return new OrdinaryWorkLease(this);
        }
    }

    private void VerifyWork(OrdinaryWorkLease lease)
    {
        lock (_stateGate)
        {
            if (lease.IsReleased || _handlesClosed)
                throw new IOException("The launch guard's ordinary work lease is no longer valid.");
            VerifyEndpoints();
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
    /// holds a marker. On success admission is held until <see cref="ExitScan"/> or disposal. File changes this process
    /// admitted earlier refuse the scan; ones it admits during the scan are its own to place.
    /// </summary>
    public bool TryEnterScan()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_exclusive) return true;
            if (_ordinaryHolds > 0) return false;
            if (!TryLock(_admission, LockExclusive | LockNonBlocking)) return false;
            bool entered = false;
            try
            {
                VerifyEndpoints();
                // Admission is held, so a cooperating host cannot register between this question and the scan.
                if (Holder(_peers, 0, 0) is not null) return false;
                entered = _exclusive = true;
                return true;
            }
            finally { if (!entered) LockOrThrow(_admission, LockRelease); }
        }
    }

    /// <summary>Where account owners' bytes start in the peers file: far above any process ID.</summary>
    private const long AccountOwnerBase = 1L << 40;

    /// <summary>
    /// The account mutation owner of <paramref name="user"/>: a read lock on that account's byte of the peers file, taken
    /// under admission so that no two processes take it at once; nothing is written to any disk. Null while another
    /// process holds it (or a hostile account has squatted it, which makes FileCat wait and refuse).
    /// </summary>
    internal IAccountOwnerHold? TryHoldAccountOwner(uint user)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            VerifyEndpoints();
            long offset = AccountOwnerBase + user;
            // A scan owner already holds admission; any other host waits out another host's brief startup.
            bool admitted = _exclusive;
            if (!admitted && !TryLockWithin(_admission, LockExclusive | LockNonBlocking, AdmissionWait)) return null;
            try
            {
                if (Holder(_peers, offset, 1) is not null) return null;
                return TrySetLock(_peers, ReadLock, offset, 1) ? new AccountOwnerHold(this, offset) : null;
            }
            finally { if (!admitted) LockOrThrow(_admission, LockRelease); }
        }
    }

    private sealed class AccountOwnerHold(MacLaunchGuard guard, long offset) : IAccountOwnerHold
    {
        private int _released;

        public void Verify()
        {
            lock (guard._stateGate)
            {
                if (Volatile.Read(ref _released) != 0 || guard._handlesClosed)
                    throw new IOException("The account mutation owner is no longer held.");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (guard._stateGate)
            {
                if (!guard._handlesClosed) TrySetLock(guard._peers, Unlocked, offset, 1);
            }
        }
    }

    /// <summary>End the scan this guard entered: release admission. The marker stays; nothing happens without a scan.</summary>
    public void ExitScan()
    {
        lock (_stateGate)
        {
            if (!_exclusive || _disposed) return;
            _exclusive = false;
            LockOrThrow(_admission, LockRelease);
        }
    }

    private long? Holder(long start, long length) => Holder(_peers, start, length);

    /// <summary>The process that holds a lock another process could not take a write lock over; null when none does.</summary>
    private static unsafe long? Holder(SafeFileHandle file, long start, long length)
    {
        var request = new FcntlLock { Start = start, Length = length, Type = WriteLock, Whence = 0 };
        if (Fcntl(file, GetLock, &request) != 0)
            throw new IOException($"The machine guard lock could not be queried (errno {Marshal.GetLastPInvokeError()}).");
        return request.Type == Unlocked ? null : request.Pid;
    }

    private static unsafe bool TrySetLock(SafeFileHandle file, short type, long start, long length)
    {
        var request = new FcntlLock { Start = start, Length = length, Type = type, Whence = 0 };
        while (true)
        {
            if (Fcntl(file, SetLock, &request) == 0) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == Interrupted) continue;
            if (error is WouldBlock or AccessDenied) return false;
            throw new IOException($"The machine guard marker lock failed (errno {error}).", error);
        }
    }

    private void VerifyEndpoints()
    {
        if (_handlesClosed) throw new IOException("The launch guard no longer holds its marker.");
        VerifyDirectory(_directory, _owner);
        VerifyFile(_directory, _admission, AdmissionName, _owner);
        VerifyFile(_directory, _peers, PeersName, _owner);
    }

    private static void VerifyDirectory(SafeFileHandle held, uint owner)
    {
        if (UnixFiles.Stat(held) is not { IsDirectory: true, IsLink: false } facts || facts.Owner != owner ||
            ((facts.Mode & 0x12) != 0 && (facts.Mode & 0x200) == 0))
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, "The machine guard directory is not a trusted directory (owner, or writable by others).");
    }

    private static SafeFileHandle OpenEndpoint(SafeFileHandle directory, string leaf, uint owner)
    {
        SafeFileHandle file;
        try { file = UnixArchiveNative.Child(directory, leaf); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw LaunchRefusal.Error(LaunchRefusalCause.MissingOrInaccessibleEndpoint,
                "The pre-provisioned machine guard endpoint " + leaf + " is missing or inaccessible.", ex);
        }
        try { VerifyFile(directory, file, leaf, owner); return file; }
        catch { file.Dispose(); throw; }
    }

    private static void VerifyFile(SafeFileHandle directory, SafeFileHandle held, string leaf, uint owner)
    {
        if (UnixFiles.Stat(held) is not { IsRegular: true, LinkCount: 1 } facts || facts.Owner != owner ||
            (facts.Mode & 0x12) != 0 || UnixFiles.StatChild(directory, leaf)?.Identity != facts.Identity)
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, "The machine guard endpoint changed or has unsafe ownership or permissions.");
    }

    private static bool TryLockWithin(SafeFileHandle file, int operation, TimeSpan wait)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (TryLock(file, operation)) return true;
            if (clock.Elapsed >= wait) return false;
            Thread.Sleep(20);
        }
    }

    private static bool TryLock(SafeFileHandle file, int operation)
    {
        while (true)
        {
            if (Flock(file, operation) == 0) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == Interrupted) continue;
            if (error == WouldBlock) return false;
            throw new IOException($"The machine guard kernel lock failed (errno {error}).", error);
        }
    }

    private static void LockOrThrow(SafeFileHandle file, int operation)
    {
        if (!TryLock(file, operation)) throw new IOException("The machine guard lock operation was refused.");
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
        _peers.Dispose();
        _admission.Dispose();
        _directory.Dispose();
    }

    internal sealed class OrdinaryWorkLease(MacLaunchGuard owner) : ILaunchWorkLease
    {
        private int _released;
        internal bool IsReleased => Volatile.Read(ref _released) != 0;
        public void Verify() => owner.VerifyWork(this);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.ReleaseWork();
        }
    }

    /// <summary>Darwin's struct flock: l_start, l_len, l_pid, l_type, l_whence (24 bytes).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FcntlLock
    {
        [FieldOffset(0)] public long Start;
        [FieldOffset(8)] public long Length;
        [FieldOffset(16)] public int Pid;
        [FieldOffset(20)] public short Type;
        [FieldOffset(22)] public short Whence;
    }

    private static unsafe int Fcntl(SafeFileHandle file, int command, FcntlLock* request)
    {
        bool added = false;
        try
        {
            file.DangerousAddRef(ref added);
            int fd = checked((int)file.DangerousGetHandle());
            // fcntl is variadic: Darwin arm64 passes the argument on the stack, after registers x2-x7.
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? FcntlDarwinArm64(fd, command, 0, 0, 0, 0, 0, 0, (nint)request)
                : FcntlPointer(fd, command, (nint)request);
        }
        finally { if (added) file.DangerousRelease(); }
    }

    private static int Flock(SafeFileHandle file, int operation)
    {
        bool added = false;
        try
        {
            file.DangerousAddRef(ref added);
            return FlockNative(checked((int)file.DangerousGetHandle()), operation);
        }
        finally { if (added) file.DangerousRelease(); }
    }

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlPointer(int fd, int command, nint argument);
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlDarwinArm64(int fd, int command, int unused2, int unused3, int unused4, int unused5,
        int unused6, int unused7, nint argument);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FlockNative(int fd, int operation);
}
