using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// One desktop session's autosave destination. A kernel-held local lock elects the ordinary workspace
/// writer; another live session saves to its own named, recoverable workspace instead of replacing it.
/// This does not coordinate settings, history or old FileCat binaries.
/// </summary>
public sealed partial class WorkspaceAutosaveSlot : IDisposable, IAccountOwnerHold
{
    private readonly string _root;
    private readonly string _lockPath;
    private readonly SafeFileHandle _lock;
    private readonly FileIdentity? _rootIdentity;
    private readonly FileIdentity? _workspaceDirectoryIdentity;
    private readonly FileIdentity? _lockIdentity;
    private readonly ulong? _mount;
    private readonly LinuxEcryptfsStateBinding? _ecryptfs;
    private bool _disposed;

    private WorkspaceAutosaveSlot(string root, string lockPath, string workspacePath, SafeFileHandle held,
        bool permitEcryptfs = false)
    {
        _root = root;
        _lockPath = lockPath;
        _lock = held;
        WorkspacePath = workspacePath;
        if (!OperatingSystem.IsWindows())
        {
            _rootIdentity = UnixFiles.Stat(root)?.Identity;
            _workspaceDirectoryIdentity = UnixFiles.Stat(Path.GetDirectoryName(workspacePath)!)?.Identity;
            _lockIdentity = UnixFiles.Stat(held)?.Identity;
            _mount = OperatingSystem.IsLinux() ? UnixFiles.LinuxMountId(held) : null;
        }
        _ecryptfs = permitEcryptfs && EcryptfsQualificationEnabled ? LinuxEcryptfsStateBinding.TryOpen(root) : null;
        try { Verify(); }
        catch { _ecryptfs?.Dispose(); throw; }
    }

    public string WorkspacePath { get; }
    public bool IsPrimary { get; private init; }

    /// <summary>Hold a short, owner-bound local claim while a shared state file is read and replaced.</summary>
    public static void WithShortWriterLock(string statePath, Action<Action> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        string root = Path.GetDirectoryName(statePath) ?? throw new IOException("A shared state path needs a parent.");
        VerifyLocalPrivateDirectory(root, permitEcryptfs: true);
        string lockPath = statePath + ".writer.lock";
        SafeFileHandle? held = TryOpenLockBriefly(lockPath);
        if (held is null) throw new IOException("Another FileCat session is saving this state. Try again.");
        WorkspaceAutosaveSlot claim;
        try { claim = new WorkspaceAutosaveSlot(root, lockPath, statePath, held, permitEcryptfs: true); }
        catch { held.Dispose(); throw; }
        using (claim)
        {
            work(claim.Verify);
            claim.Verify();
        }
    }

    /// <summary>Claim a pre-existing private local coordination root for a long-lived mutation owner.</summary>
    internal static WorkspaceAutosaveSlot? TryOpenMutationOwner(string root)
    {
        VerifyLocalPrivateDirectory(root);
        string lockPath = Path.Combine(root, ".filecat-mutation-owner-v1.lock");
        SafeFileHandle? held = TryOpenLockBriefly(lockPath);
        if (held is null) return null;
        try { return new WorkspaceAutosaveSlot(root, lockPath, lockPath, held); }
        catch { held.Dispose(); throw; }
    }

    /// <summary>Acquire the canonical slot or a fresh named workspace for this session.</summary>
    public static WorkspaceAutosaveSlot Open(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string root = paths.SettingsDirectory;
        VerifyLocalPrivateDirectory(root, permitEcryptfs: true);
        VerifyLocalPrivateDirectory(paths.WorkspacesDirectory, permitEcryptfs: true);
        string primaryLock = Path.Combine(root, ".workspace-autosave.lock");
        if (TryOpenLock(primaryLock) is { } primary)
        {
            try { return new WorkspaceAutosaveSlot(root, primaryLock, paths.WorkspaceFile, primary, permitEcryptfs: true) { IsPrimary = true }; }
            catch { primary.Dispose(); throw; }
        }
        for (int attempt = 0; attempt < 4; attempt++)
        {
            string id = Guid.NewGuid().ToString("N");
            string lockPath = Path.Combine(root, ".workspace-session-" + id + ".lock");
            if (TryOpenLock(lockPath) is not { } held) continue;
            try
            {
                string name = $"Session {DateTime.UtcNow:yyyyMMdd-HHmmss} {id[..8]}";
                return new WorkspaceAutosaveSlot(root, lockPath,
                    Path.Combine(paths.WorkspacesDirectory, name + ".json"), held, permitEcryptfs: true);
            }
            catch { held.Dispose(); throw; }
        }
        throw new IOException("No private desktop workspace autosave slot could be claimed.");
    }

    /// <summary>Check that the held lock still names the same local private file before each save.</summary>
    public void Verify()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        VerifyLocalPrivateDirectory(_root, permitEcryptfs: _ecryptfs is not null);
        string destinationDirectory = Path.GetDirectoryName(WorkspacePath)!;
        VerifyLocalPrivateDirectory(destinationDirectory, permitEcryptfs: _ecryptfs is not null);
        _ecryptfs?.Verify(_root, destinationDirectory);
        if (OperatingSystem.IsWindows())
        {
            if ((File.GetAttributes(_lockPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The workspace slot became a link.");
            return; // Windows sharing without FILE_SHARE_DELETE pins this named file until disposal.
        }
        var root = UnixFiles.Stat(_root);
        var destination = UnixFiles.Stat(destinationDirectory);
        var named = UnixFiles.Stat(_lockPath);
        var held = UnixFiles.Stat(_lock);
        if (root is not { IsDirectory: true, IsLink: false } || root.Value.Identity != _rootIdentity ||
            destination is not { IsDirectory: true, IsLink: false } ||
            destination.Value.Identity != _workspaceDirectoryIdentity ||
            named is not { IsRegular: true, LinkCount: 1 } || held is not { IsRegular: true, LinkCount: 1 } ||
            named.Value.Identity != _lockIdentity || held.Value.Identity != _lockIdentity ||
            named.Value.Owner != root.Value.Owner || (named.Value.Mode & 0x12) != 0 ||
            OperatingSystem.IsLinux() && (_mount is null ||
                UnixFiles.LinuxMountId(_root) != _mount || UnixFiles.LinuxMountId(destinationDirectory) != _mount ||
                UnixFiles.LinuxMountId(_lockPath) != _mount || UnixFiles.LinuxMountId(_lock) != _mount))
            throw new IOException("The workspace autosave lock changed or lost its private local binding.");
    }

    private static void VerifyLocalPrivateDirectory(string root, bool permitEcryptfs = false)
    {
        if (!Path.IsPathFullyQualified(root)) throw new IOException("The workspace state directory is not absolute.");
        if (OperatingSystem.IsWindows())
        {
            string? drive = Path.GetPathRoot(root);
            if (PathUtil.IsUncPath(root) || drive is null || new DriveInfo(drive).DriveType != DriveType.Fixed ||
                (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Workspace autosave needs a local, ordinary state directory.");
            return;
        }
        var facts = UnixFiles.Stat(root);
        if (facts is not { IsDirectory: true, IsLink: false } || facts.Value.Owner != GetEffectiveUserId() ||
            (facts.Value.Mode & 0x3f) != 0)
            throw new IOException("Workspace autosave needs a private, owned state directory.");
        if (OperatingSystem.IsMacOS() && !SystemPrompts.IsLocalMacVolume(root) ||
            OperatingSystem.IsLinux() && !IsLocalLinuxVolume(root) &&
                !(permitEcryptfs && EcryptfsQualificationEnabled && LinuxEcryptfsStateBinding.IsEcryptfs(root)))
            throw new IOException("Workspace autosave needs a verified local state volume.");
    }

    /// <summary>
    /// A cheap type-only hint for retrying a state write after the Linux volume check refused it. True is not
    /// admission: the writer still opens and verifies its private directory and held lock before publication.
    /// </summary>
    public static bool LinuxStateVolumeTypeMayPermitRetry(string path) =>
        OperatingSystem.IsLinux() && (IsLocalLinuxVolume(path) ||
            EcryptfsQualificationEnabled && LinuxEcryptfsStateBinding.IsEcryptfs(path));

    private static bool EcryptfsQualificationEnabled =>
#if FILECAT_ECRYPTFS_STATE_QUALIFICATION
        Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_ECRYPTFS_STATE") == "1";
#else
        false;
#endif

    private static unsafe bool IsLocalLinuxVolume(string path)
    {
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        if (StatFs(path, buffer) != 0) return false;
        ulong magic = *(ulong*)buffer;
        return magic is 0xef53 /* ext4 */ or 0x58465342 /* XFS */ or
            0x9123683e /* Btrfs */ or 0x01021994 /* tmpfs */;
    }

    internal static unsafe bool IsLocalLinuxVolume(SafeFileHandle handle)
    {
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        if (FStatFs(handle, buffer) != 0) return false;
        ulong magic = *(ulong*)buffer;
        return magic is 0xef53 /* ext4 */ or 0x58465342 /* XFS */ or
            0x9123683e /* Btrfs */ or 0x01021994 /* tmpfs */;
    }

    /// <summary>How long a writer or mutation owner waits for its lock before it reports another session.</summary>
    internal const int LockWaitMilliseconds = 500;

    /// <summary>
    /// On Unix a process that another thread starts holds these locks for a moment: fork copies the lock's open file, and
    /// only the child's exec closes that copy. A save or job that refused at once was refused for no other session (8% of
    /// attempts on Linux while another thread started processes). Wait out a hold that short; a writer holds its lock
    /// only while it reads and replaces one file, so another session's save is waited out too.
    /// </summary>
    private static SafeFileHandle? TryOpenLockBriefly(string path)
    {
        long deadline = Environment.TickCount64 + LockWaitMilliseconds;
        for (int pause = 1; ; pause = Math.Min(pause * 2, 25))
        {
            if (TryOpenLock(path) is { } held) return held;
            if (Environment.TickCount64 >= deadline) return null;
            Thread.Sleep(pause);
        }
    }

    private static SafeFileHandle? TryOpenLock(string path)
    {
        SafeFileHandle held;
        if (OperatingSystem.IsWindows())
        {
            held = CreateFile(path, 0xc0000000, 0, 0, 4 /* OPEN_ALWAYS */, 0x00200000 /* OPEN_REPARSE_POINT */, 0);
            if (held.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                held.Dispose();
                if (error is 32 or 33) return null;
                throw new IOException($"The workspace slot could not be opened (Windows error {error}).");
            }
        }
        else
        {
            int flags = OperatingSystem.IsLinux()
                ? 2 | 0x40 | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec
                : 2 | 0x200 | 0x100 | 0x1000000;
            // open(2) is variadic: Apple arm64 passes the creation mode on the stack, after registers x2-x7.
            int fd = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? OpenUnixDarwinArm64(path, flags, 0, 0, 0, 0, 0, 0, 0x180 /* 0600 */)
                : OpenUnix(path, flags, 0x180 /* 0600 */);
            if (fd < 0) throw new IOException("The workspace slot could not be opened safely.", Marshal.GetLastPInvokeError());
            held = new SafeFileHandle(fd, ownsHandle: true);
            if (Flock(fd, 2 | 4 /* LOCK_EX | LOCK_NB */) != 0)
            {
                int error = Marshal.GetLastPInvokeError();
                held.Dispose();
                if (error == (OperatingSystem.IsMacOS() ? 35 : 11)) return null; // EWOULDBLOCK
                throw new IOException($"The workspace slot lock failed (errno {error}).");
            }
        }
        return held;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
        _ecryptfs?.Dispose();
    }

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();
    [LibraryImport("libc", EntryPoint = "statfs", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int StatFs(string path, byte* buffer);
    [LibraryImport("libc", EntryPoint = "fstatfs")]
    private static unsafe partial int FStatFs(SafeFileHandle handle, byte* buffer);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnix(string path, int flags, uint mode);
    // https://developer.apple.com/documentation/xcode/writing-arm64-code-for-apple-platforms
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnixDarwinArm64(string path, int flags, int unused2, int unused3, int unused4, int unused5,
        int unused6, int unused7, ulong mode);
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int fd, int operation);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
}
