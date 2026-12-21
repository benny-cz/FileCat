using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// Linux machine-wide launch and scan admission. An installed, root-owned endpoint is opened without creation.
/// The admission lock excludes new launches while a live host changes its active lock from shared to exclusive.
/// This kernel-held lease does not establish mixed-version compatibility or qualify a live-device scan by itself: a scan
/// also needs the strict census and the device reader's exclusive claim (terminal gate 1).
/// </summary>
public sealed partial class MachineLaunchGuard : IDisposable, ILaunchPermit
{
    private const string AdmissionName = "filecat-launch-v1.admission";
    private const string ActiveName = "filecat-launch-v1.active";
    private const int LockShared = 1, LockExclusive = 2, LockNonBlocking = 4, LockRelease = 8;
    private const int LinuxNonBlocking = 0x800;
    private readonly string _root;
    private readonly uint _owner;
    private readonly bool _requireTmpfs;
    private readonly bool _singleHost;
    private readonly SafeFileHandle _directory;
    private readonly SafeFileHandle _admission;
    private readonly SafeFileHandle _active;
    private readonly object _stateGate = new();
    private bool _exclusive, _disposed, _invalid, _handlesClosed;
    private int _ordinaryHolds;

    private MachineLaunchGuard(string root, uint owner, bool requireTmpfs, bool singleHost, SafeFileHandle directory,
        SafeFileHandle admission, SafeFileHandle active)
    {
        _root = root;
        _owner = owner;
        _requireTmpfs = requireTmpfs;
        _singleHost = singleHost;
        _directory = directory;
        _admission = admission;
        _active = active;
    }

    /// <summary>Acquire the pre-provisioned Linux machine endpoint before FileCat-controlled startup writes.</summary>
    public static MachineLaunchGuard OpenInstalled() => Open("/run/lock", expectedOwner: 0, requireTmpfs: true);

    // The confined terminal cannot create the native account lock. Hold the same machine endpoint exclusively for its lifetime.
    internal static MachineLaunchGuard OpenInstalledSingleHost() =>
        Open("/run/lock", expectedOwner: 0, requireTmpfs: true, singleHost: true);

    /// <summary>Only test fixtures may use a private, pre-created endpoint with a different owner or filesystem.</summary>
    internal static MachineLaunchGuard OpenFixture(string root, uint expectedOwner, bool singleHost = false) =>
        Open(root, expectedOwner, requireTmpfs: false, singleHost: singleHost);

    internal bool IsSingleHost => _singleHost;

    public bool IsExclusive { get { lock (_stateGate) return _exclusive && !_disposed && !_invalid; } }

    /// <summary>The device and inode of the active endpoint, which cooperating hosts hold a lock on.</summary>
    internal (ulong Device, ulong Inode) ActiveEndpoint
    {
        get
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var facts = UnixFiles.Stat(_active) ?? throw new IOException("The machine guard endpoint is unavailable.");
                return (facts.Device, facts.Inode);
            }
        }
    }

    /// <summary>
    /// Keep a normal startup action under the shared machine lease. The same process cannot change this
    /// lease to exclusive scan while the action creates or verifies its own coordination state.
    /// </summary>
    internal T WithOrdinaryStartupPermit<T>(Func<T> action)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_invalid || _exclusive) throw new IOException("The machine guard does not permit ordinary startup writes.");
            VerifyEndpoint();
            T result = action();
            VerifyEndpoint();
            return result;
        }
    }

    T ILaunchPermit.WithOrdinaryStartupPermit<T>(Func<T> action) => WithOrdinaryStartupPermit(action);

    ILaunchWorkLease ILaunchPermit.HoldOrdinaryWork() => HoldOrdinaryWork();

    /// <summary>
    /// Retain the kernel lease through a queued mutation and its worker retirement. During this process's own scan the work
    /// is admitted too: no other cooperating host runs then, and the scan owner keeps its writes off the scanned disk.
    /// </summary>
    internal OrdinaryWorkLease HoldOrdinaryWork()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_invalid) throw new IOException("The machine guard does not permit ordinary file changes.");
            VerifyEndpoint();
            _ordinaryHolds++;
            return new OrdinaryWorkLease(this);
        }
    }

    private void VerifyWork(OrdinaryWorkLease lease)
    {
        lock (_stateGate)
        {
            if (lease.IsReleased || _invalid || _handlesClosed)
                throw new IOException("The machine guard's ordinary work lease is no longer valid.");
            VerifyEndpoint();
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
    /// Try to exclude every cooperating host. Existing peers cause a refusal; the caller retains its shared lease.
    /// On success the exclusive lease lasts until <see cref="ExitScan"/> or disposal, including scan readers and child
    /// drain. File changes this process admitted earlier refuse the scan; ones it admits during the scan are its own to place.
    /// </summary>
    public bool TryEnterScan() { lock (_stateGate) return TryEnterScanCore(); }

    private bool TryEnterScanCore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_invalid) throw new IOException("The machine launch guard lost its shared lease.");
        if (_exclusive) return true;
        if (_ordinaryHolds > 0) return false;
        if (_singleHost)
        {
            VerifyEndpoint();
            _exclusive = true;
            return true;
        }
        if (!TryLock(_admission, LockExclusive | LockNonBlocking)) return false;
        try
        {
            VerifyEndpoint();
            _invalid = true;
            LockOrThrow(_active, LockRelease);
            if (!TryLock(_active, LockExclusive | LockNonBlocking))
            {
                // Admission is still held, so another cooperating host cannot start between these steps.
                if (!TryLock(_active, LockShared | LockNonBlocking))
                {
                    _invalid = true;
                    throw new IOException("The machine launch guard could not restore its shared lease.");
                }
                _invalid = false;
                return false;
            }
            _exclusive = true;
            VerifyEndpoint();
            _invalid = false;
            return true;
        }
        catch
        {
            if (_exclusive) _invalid = true;
            throw;
        }
        finally
        {
            if (!_exclusive && !_invalid) LockOrThrow(_admission, LockRelease);
        }
    }

    /// <summary>
    /// End the scan this guard entered: the active lease returns to shared while admission is still held (so no host can
    /// start in between), then admission is released. Nothing happens when no scan is held.
    /// </summary>
    public void ExitScan()
    {
        lock (_stateGate)
        {
            if (!_exclusive || _disposed || _invalid) return;
            if (_singleHost)
            {
                VerifyEndpoint();
                _exclusive = false;
                return;
            }
            _invalid = true;
            if (!TryLock(_active, LockShared | LockNonBlocking))
                throw new IOException("The machine launch guard could not return to its shared lease.");
            _exclusive = false;
            _invalid = false;
            LockOrThrow(_admission, LockRelease);
        }
    }

    private static MachineLaunchGuard Open(string root, uint expectedOwner, bool requireTmpfs, bool singleHost = false)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The Linux machine launch guard is not a guard for this OS.");
        SafeFileHandle? directory = null, admission = null, active = null;
        try
        {
            try { directory = LinuxCopyArtifact.OpenAbsoluteDirectory(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw LaunchRefusal.Error(LaunchRefusalCause.MissingOrInaccessibleEndpoint,
                    "The machine launch guard directory could not be opened.", ex);
            }
            VerifyDirectory(root, directory, expectedOwner, requireTmpfs);
            admission = OpenEndpoint(directory, AdmissionName, expectedOwner);
            active = OpenEndpoint(directory, ActiveName, expectedOwner);
            // Another host holds admission for the few system calls of its own startup; a scan holds it for its whole run.
            if (!TryLockWithin(admission, LockExclusive | LockNonBlocking, AdmissionWait))
                throw LaunchRefusal.Error(LaunchRefusalCause.ScanBusy, "A FileCat scan owns machine launch admission; startup was refused.");
            try
            {
                int mode = singleHost ? LockExclusive : LockShared;
                // Ordinary sessions share the active lock, so only a single-host session refuses an ordinary start; a
                // single-host start is refused by any other session.
                if (!TryLock(active, mode | LockNonBlocking))
                    throw singleHost
                        ? LaunchRefusal.Error(LaunchRefusalCause.OtherSessionsRunning,
                            "Other FileCat sessions hold the machine guard, which this session must hold alone; startup was refused.")
                        : LaunchRefusal.Error(LaunchRefusalCause.SoleSessionRunning,
                            "A FileCat session holds the machine guard alone; startup was refused.");
                VerifyDirectory(root, directory, expectedOwner, requireTmpfs);
                VerifyFile(directory, admission, AdmissionName, expectedOwner);
                VerifyFile(directory, active, ActiveName, expectedOwner);
            }
            finally { LockOrThrow(admission, LockRelease); }
            var guard = new MachineLaunchGuard(root, expectedOwner, requireTmpfs, singleHost, directory, admission, active);
            directory = admission = active = null;
            return guard;
        }
        finally
        {
            ReleaseAndClose(active);
            ReleaseAndClose(admission);
            directory?.Dispose();
        }
    }

    private void VerifyEndpoint()
    {
        VerifyDirectory(_root, _directory, _owner, _requireTmpfs);
        VerifyFile(_directory, _admission, AdmissionName, _owner);
        VerifyFile(_directory, _active, ActiveName, _owner);
    }

    private static void VerifyDirectory(string root, SafeFileHandle held, uint owner, bool requireTmpfs)
    {
        var facts = UnixFiles.Stat(held);
        var named = UnixFiles.Stat(root);
        ulong? namedMount = UnixFiles.LinuxMountId(root), heldMount = UnixFiles.LinuxMountId(held);
        if (facts is not { IsDirectory: true } || named?.Identity != facts.Value.Identity ||
            facts.Value.Owner != owner || ((facts.Value.Mode & 0x12) != 0 && (facts.Value.Mode & 0x200) == 0) ||
            namedMount is null || namedMount != heldMount)
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, "The machine guard directory is not a stable, trusted directory.");
        if (requireTmpfs && !IsTmpfs(held))
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, "The installed machine guard must be on local /run tmpfs.");
    }

    private static SafeFileHandle OpenEndpoint(SafeFileHandle directory, string leaf, uint owner)
    {
        int flags = LinuxNonBlocking | LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.Current.NoFollow;
        int fd = OpenAt(checked((int)directory.DangerousGetHandle()), leaf, flags, 0);
        if (fd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            throw LaunchRefusal.Record(new IOException("The pre-provisioned machine guard endpoint is missing or inaccessible.", errno),
                errno == 2 ? LaunchRefusalCause.MissingEndpoint : LaunchRefusalCause.MissingOrInaccessibleEndpoint);
        }
        var file = new SafeFileHandle(fd, ownsHandle: true);
        try { VerifyFile(directory, file, leaf, owner); return file; }
        catch { file.Dispose(); throw; }
    }

    private static void VerifyFile(SafeFileHandle directory, SafeFileHandle held, string leaf, uint owner)
    {
        var facts = UnixFiles.Stat(held);
        ulong? namedMount = UnixFiles.LinuxMountIdChild(directory, leaf), heldMount = UnixFiles.LinuxMountId(held);
        if (facts is not { IsRegular: true, LinkCount: 1 } || facts.Value.Owner != owner ||
            (facts.Value.Mode & 0x12) != 0 || UnixFiles.StatChild(directory, leaf)?.Identity != facts.Value.Identity ||
            namedMount is null || namedMount != heldMount)
            throw LaunchRefusal.Error(LaunchRefusalCause.UnverifiableEndpoint, "The machine guard endpoint changed or has unsafe ownership or permissions.");
    }

    /// <summary>How long a starting host retries admission held by another host's startup before it calls it a scan.</summary>
    internal static readonly TimeSpan AdmissionWait = TimeSpan.FromSeconds(2);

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
        int fd = checked((int)file.DangerousGetHandle());
        while (true)
        {
            if (Flock(fd, operation) == 0) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == 4) continue; // EINTR
            if (error == 11) return false; // EWOULDBLOCK
            throw new IOException($"The machine guard kernel lock failed (errno {error}).", error);
        }
    }

    private static void LockOrThrow(SafeFileHandle file, int operation)
    {
        if (!TryLock(file, operation)) throw new IOException("The machine guard lock operation was refused.");
    }

    internal static unsafe bool IsTmpfs(SafeFileHandle file)
    {
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        return FStatFs(file, buffer) == 0 && *(nint*)buffer == 0x01021994;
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
        ReleaseAndClose(_active);
        ReleaseAndClose(_admission);
        _directory.Dispose();
    }

    /// <summary>
    /// Release a lease before closing its descriptor. A flock lease belongs to the open file description, which a child
    /// that another thread forks shares until it execs: closing this descriptor alone could leave the lease held for that
    /// moment and refuse the next host's start.
    /// </summary>
    private static void ReleaseAndClose(SafeFileHandle? file)
    {
        if (file is null) return;
        try { if (!file.IsClosed) _ = TryLock(file, LockRelease); }
        catch (IOException) { } // closing releases it as well, once every copy is closed
        file.Dispose();
    }

    internal sealed class OrdinaryWorkLease(MachineLaunchGuard owner) : ILaunchWorkLease, IAccountOwnerHold
    {
        private int _released;
        internal bool IsReleased => Volatile.Read(ref _released) != 0;
        public void Verify() => owner.VerifyWork(this);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.ReleaseWork();
        }
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int fd, int operation);
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static unsafe partial int FStatFs(SafeFileHandle file, byte* buffer);
}
