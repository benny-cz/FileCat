using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// One account-wide, kernel-held mutation owner for cooperating processes. A process may hold several
/// operation leases at once; a different process, profile or host must wait or refuse. The root must be
/// pre-existing, private, owned and verified local when opened directly. The installed Linux opener creates
/// its root only under machine admission (on /run tmpfs). The installed Windows owner is a named kernel object, not a
/// file. A closing coordinator keeps its OS claim until its last operation drains.
/// </summary>
public sealed partial class AccountMutationCoordinator(string root) : IDisposable
{
    private const int Exists = 17;
    private const int PathFlag = 0x200000, DirectoryFlag = 0x10000;
    private readonly object _gate = new();
    private readonly string _root = Path.GetFullPath(root);
    private IAccountOwnerHold? _held;
    private int _leases;
    private bool _disposed, _invalid;
    private FileIdentity? _installedRootIdentity;
    private ulong? _installedRootMount;
    private ILaunchPermit? _installedPermit;
    private Func<IAccountOwnerHold?>? _kernelOwner;

    /// <summary>A profile- and data-root-independent owner path for this Linux account.</summary>
    public static string InstalledLinuxRoot
    {
        get
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The installed Linux owner path is Linux-only.");
            return Path.Join("/run/user", UnixPermissions.CurrentUserId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "filecat-mutation-v1");
        }
    }

    /// <summary>
    /// Open the installed account owner only after machine launch admission. A headless session without a
    /// private /run/user account directory refuses; it cannot silently coordinate through a profile or --data.
    /// </summary>
    public static AccountMutationCoordinator OpenInstalledLinux(MachineLaunchGuard permit) =>
        OpenAfterPermit(permit, InstalledLinuxRoot, requireTmpfs: true);

    /// <summary>The host broker already opened and checked this account's native lock inode before profile writes.</summary>
    internal static AccountMutationCoordinator OpenFlatpakAfterPermit(FlatpakBridgeGuard permit)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The Flatpak account owner is Linux-only.");
        ArgumentNullException.ThrowIfNull(permit);
        return ((ILaunchPermit)permit).WithOrdinaryStartupPermit(() => new AccountMutationCoordinator(AppContext.BaseDirectory)
        {
            _installedPermit = permit,
            _kernelOwner = permit.TryHoldAccountOwner,
        });
    }

    internal static AccountMutationCoordinator OpenLinuxSingleHost(MachineLaunchGuard permit)
    {
        if (!permit.IsSingleHost)
            throw new IOException("A machine-wide exclusive lease is required for single-host operation.");
        return permit.WithOrdinaryStartupPermit(() => new AccountMutationCoordinator(AppContext.BaseDirectory)
        {
            _installedPermit = permit,
            _kernelOwner = permit.HoldOrdinaryWork,
        });
    }

    internal static AccountMutationCoordinator OpenAfterPermit(MachineLaunchGuard permit, string candidateRoot,
        bool requireTmpfs = false)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This account owner admission is Linux-only.");
        ArgumentNullException.ThrowIfNull(permit);
        return permit.WithOrdinaryStartupPermit(() => OpenAfterPermitCore(candidateRoot, permit, requireTmpfs));
    }

    private const string InstalledWindowsOwnerPrefix = @"Global\FileCat.AccountOwner.v1.";
    private const string FixtureWindowsOwnerPrefix = @"Local\FileCat.AccountOwner.Fixture.";

    /// <summary>
    /// The installed Windows account owner: a named kernel object in the Global namespace for this account's security
    /// identifier, so every session, profile and --data root of the account shares it. Taking it writes nothing to any
    /// disk (a FileCat started with --data on another disk can scan the one that holds the profile), and the kernel
    /// releases it when its holder ends. Another account that pre-creates the name can only make this account's FileCat
    /// wait and refuse (fail closed); an administrator window of this account holds it like any other session.
    /// </summary>
    public static string InstalledWindowsOwnerName
    {
        get
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The installed Windows owner is Windows-only.");
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            string sid = identity.User?.Value ?? throw new IOException("This account's security identifier is unavailable.");
            return InstalledWindowsOwnerPrefix + sid;
        }
    }

    /// <summary>A session-local owner name for tests and the human-check build (letters and digits only).</summary>
    internal static string FixtureWindowsOwnerName(string scope)
    {
        if (string.IsNullOrEmpty(scope) || scope.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("A fixture scope is a short ASCII letter-and-digit name.", nameof(scope));
        return FixtureWindowsOwnerPrefix + scope;
    }

    /// <summary>Open the installed Windows account owner only after machine launch admission.</summary>
    public static AccountMutationCoordinator OpenInstalledWindows(WindowsLaunchGuard permit) =>
        OpenWindowsAfterPermit(permit, InstalledWindowsOwnerName);

    internal static AccountMutationCoordinator OpenWindowsAfterPermit(WindowsLaunchGuard permit, string ownerName)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This account owner admission is Windows-only.");
        ArgumentNullException.ThrowIfNull(permit);
        ArgumentNullException.ThrowIfNull(ownerName);
        if (!ownerName.StartsWith(InstalledWindowsOwnerPrefix, StringComparison.Ordinal) &&
            !ownerName.StartsWith(FixtureWindowsOwnerPrefix, StringComparison.Ordinal))
            throw new ArgumentException("Not a FileCat account owner name.", nameof(ownerName));
        // The root of a kernel-object owner is never used; nothing is created on disk.
        return ((ILaunchPermit)permit).WithOrdinaryStartupPermit(() =>
            new AccountMutationCoordinator(AppContext.BaseDirectory)
            {
                _installedPermit = permit,
                _kernelOwner = () => WindowsLaunchGuard.TryCreateNamed(ownerName) is { } handle ? new KernelOwnerHold(handle) : null,
            });
    }

    /// <summary>
    /// The macOS account owner: this account's byte of the machine guard's peers file, read-locked under admission
    /// (<see cref="MacLaunchGuard"/>). Every session, profile and --data root of the account shares it, and nothing is
    /// written to any disk.
    /// </summary>
    public static AccountMutationCoordinator OpenMacAfterPermit(MacLaunchGuard permit)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This account owner admission is macOS-only.");
        ArgumentNullException.ThrowIfNull(permit);
        uint user = UnixPermissions.CurrentUserId;
        return ((ILaunchPermit)permit).WithOrdinaryStartupPermit(() =>
            new AccountMutationCoordinator(AppContext.BaseDirectory)
            {
                _installedPermit = permit,
                _kernelOwner = () => permit.TryHoldAccountOwner(user),
            });
    }

    /// <summary>The Windows owner's hold: the named object this process created, released when its handle closes.</summary>
    private sealed class KernelOwnerHold(SafeWaitHandle handle) : IAccountOwnerHold
    {
        public void Verify()
        {
            if (handle.IsClosed || handle.IsInvalid) throw new IOException("The account mutation owner is no longer held.");
        }

        public void Dispose() => handle.Dispose();
    }

    private static AccountMutationCoordinator OpenAfterPermitCore(string candidateRoot, MachineLaunchGuard permit,
        bool requireTmpfs)
    {
        uint uid = UnixPermissions.CurrentUserId;
        if (uid != UnixArchiveNative.GetEuid())
            throw new IOException("The account mutation owner needs one ordinary Linux process identity.");
        if (!Path.IsPathFullyQualified(candidateRoot))
            throw new IOException("The account mutation root must be an absolute path.");
        string full = Path.GetFullPath(candidateRoot);
        string parentPath = Path.GetDirectoryName(full) ?? throw new IOException("The account mutation root has no parent.");
        string leaf = Path.GetFileName(full);
        if (leaf.Length == 0 || leaf is "." or ".." || PathUtil.HasAmbiguousUnixName(full))
            throw new IOException("The account mutation root has an ambiguous name.");
        using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
        UnixStat parentFacts = UnixFiles.Stat(parent) is { IsDirectory: true, IsLink: false } facts &&
            facts.Owner == uid && (facts.Mode & 0x3f) == 0 ? facts :
            throw new IOException("The account mutation parent is not private and owned by this user.");
        ulong? mount = UnixFiles.LinuxMountId(parent);
        if (mount is null || UnixFiles.RealPath(parentPath) != parentPath ||
            UnixFiles.Stat(parentPath)?.Identity != parentFacts.Identity || UnixFiles.LinuxMountId(parentPath) != mount)
            throw new IOException("The account mutation parent has an unstable local binding.");
        if (!WorkspaceAutosaveSlot.IsLocalLinuxVolume(parent) || (requireTmpfs && !MachineLaunchGuard.IsTmpfs(parent)))
            throw new IOException("The account mutation parent is not on qualified local Linux storage.");
        int parentFd = checked((int)parent.DangerousGetHandle());
        if (MkdirAt(parentFd, leaf, 0x1c0) != 0 && Marshal.GetLastPInvokeError() != Exists)
            throw new IOException("The account mutation root could not be created.", Marshal.GetLastPInvokeError());
        int fd = OpenAt(parentFd, leaf, PathFlag | DirectoryFlag | LinuxOpenFlags.Current.NoFollow |
            LinuxOpenFlags.CloseOnExec, 0);
        if (fd < 0) throw new IOException("The account mutation root is not an ordinary directory.", Marshal.GetLastPInvokeError());
        using var held = new SafeFileHandle(fd, ownsHandle: true);
        UnixStat child = UnixFiles.Stat(held) is { IsDirectory: true, IsLink: false } opened &&
            opened.Owner == uid && opened.Mode == 0x1c0 ? opened :
            throw new IOException("The account mutation root is not private and owned by this user.");
        if (UnixFiles.StatChild(parent, leaf)?.Identity != child.Identity ||
            UnixFiles.Stat(full)?.Identity != child.Identity ||
            UnixFiles.LinuxMountId(held) != mount || UnixFiles.LinuxMountIdChild(parent, leaf) != mount ||
            UnixFiles.Stat(parentPath)?.Identity != parentFacts.Identity || UnixFiles.LinuxMountId(parentPath) != mount)
            throw new IOException("The account mutation root changed during admission.");
        return new AccountMutationCoordinator(full)
        {
            _installedRootIdentity = child.Identity,
            _installedRootMount = mount,
            _installedPermit = permit,
        };
    }

    private void VerifyInstalledRoot()
    {
        if (_installedRootIdentity is null) return;
        if (UnixFiles.Stat(_root) is not { IsDirectory: true, IsLink: false } root ||
            root.Identity != _installedRootIdentity || root.Mode != 0x1c0 ||
            UnixFiles.LinuxMountId(_root) != _installedRootMount)
            throw new IOException("The installed account mutation root changed after machine admission.");
    }

    /// <summary>Returns null when another cooperating process holds the account's mutation owner.</summary>
    public Lease? TryAcquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_invalid) throw new IOException("The account mutation owner lost its local binding.");
            ILaunchWorkLease? machineLease = _installedPermit?.HoldOrdinaryWork();
            try
            {
                try { VerifyInstalledRoot(); }
                catch { _invalid = true; throw; }
                if (_held is null)
                {
                    _held = _kernelOwner is { } kernel ? kernel() : WorkspaceAutosaveSlot.TryOpenMutationOwner(_root);
                    if (_held is null) return null;
                }
                try { _held.Verify(); VerifyInstalledRoot(); }
                catch { _invalid = true; throw; } // retain the held kernel claim until every operation drains
                _leases++;
                var lease = new Lease(this, machineLease);
                machineLease = null;
                return lease;
            }
            finally { machineLease?.Dispose(); }
        }
    }

    private void Verify(Lease lease)
    {
        lock (_gate)
        {
            if (lease.IsReleased || _held is null || _invalid)
                throw new IOException("The account mutation lease is no longer valid.");
            try { lease.VerifyMachine(); _held.Verify(); VerifyInstalledRoot(); }
            catch { _invalid = true; throw; }
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_leases != 0) return;
            _held?.Dispose();
            _held = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_leases != 0) return;
            _held?.Dispose();
            _held = null;
        }
    }

    public sealed class Lease : IDisposable
    {
        private readonly AccountMutationCoordinator _owner;
        private readonly ILaunchWorkLease? _machineLease;
        private int _released;

        internal Lease(AccountMutationCoordinator owner, ILaunchWorkLease? machineLease)
        { _owner = owner; _machineLease = machineLease; }
        internal bool IsReleased => Volatile.Read(ref _released) != 0;
        internal void VerifyMachine() => _machineLease?.Verify();

        /// <summary>Recheck the named endpoint and held identity before entering a user-file mutation.</summary>
        public void Verify() => _owner.Verify(this);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            try { _owner.Release(); }
            finally { _machineLease?.Dispose(); }
        }
    }

    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAt(int directory, string leaf, uint mode);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
}
