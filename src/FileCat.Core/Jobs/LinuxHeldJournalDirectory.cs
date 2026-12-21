using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>
/// Holds the installed terminal's private journal directory while keeping durable journal names in the
/// ordinary visible namespace for recovery after this process exits.
/// </summary>
public sealed partial class LinuxHeldJournalDirectory : IDisposable
{
    private readonly string _name;
    private readonly SafeFileHandle _directory;
    private readonly FileIdentity _identity;
    private readonly ulong _mount;
    private readonly LinuxBtrfsBinding? _btrfsBinding;
    private bool _disposed;

    private LinuxHeldJournalDirectory(string name, SafeFileHandle directory, FileIdentity identity, ulong mount,
        LinuxBtrfsBinding? btrfsBinding)
    {
        _name = name;
        _directory = directory;
        _identity = identity;
        _mount = mount;
        _btrfsBinding = btrfsBinding;
    }

    public string VisiblePath => _name;

    public static LinuxHeldJournalDirectory Open(string directory)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(directory) || directory != Path.GetFullPath(directory))
            throw new IOException("The journal directory must be absolute and normalized.");
        PathUtil.RefuseAmbiguousUnixName(directory);
        var held = UnixArchiveNative.PinDirectory(directory);
        try
        {
            var facts = UnixFiles.Stat(held);
            ulong? mount = UnixFiles.LinuxMountId(held);
            if (facts is not { IsDirectory: true, IsLink: false, Mode: 0x1c0 } current ||
                current.Owner != UnixPermissions.CurrentUserId || mount is null ||
                UnixFiles.Stat(directory)?.Identity != current.Identity ||
                !LinuxGuardedStateVolume.Matches(directory, held))
                throw new IOException("The journal directory is not a stable private Linux ext4 or Btrfs folder.");
            var btrfs = UnixFiles.BtrfsBinding(held);
            if (btrfs is null && !JournalRecovery.IsLocalExt4(directory, held))
                throw new IOException("The journal directory lost its verified Btrfs binding.");
            return new LinuxHeldJournalDirectory(directory, held, current.Identity, mount.Value, btrfs);
        }
        catch { held.Dispose(); throw; }
    }

    public void VerifyNamed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (UnixFiles.Stat(_directory) is not { IsDirectory: true, Mode: 0x1c0 } held ||
            held.Identity != _identity || held.Owner != UnixPermissions.CurrentUserId ||
            UnixFiles.LinuxMountId(_directory) != _mount)
            throw new IOException("The held journal directory changed.");
        using var named = UnixArchiveNative.PinDirectory(_name);
        if (UnixFiles.Stat(named)?.Identity != _identity || UnixFiles.LinuxMountId(named) != _mount ||
            _btrfsBinding is { } binding &&
            (UnixFiles.BtrfsBinding(_directory) != binding || UnixFiles.BtrfsBinding(named) != binding))
            throw new IOException("The journal directory name no longer binds the held directory.");
    }

    /// <summary>Create one new journal or source manifest beneath the held directory.</summary>
    public FileStream CreateNew(string leaf, int bufferSize, out string identity)
    {
        VerifyNamed();
        UnixArchiveNative.Leaf(leaf);
        string heldPath = "/proc/self/fd/" + checked((int)_directory.DangerousGetHandle()).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        var file = new FileStream(Path.Join(heldPath, leaf), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, bufferSize, FileOptions.None);
        try
        {
            if (FChmod(checked((int)file.SafeFileHandle.DangerousGetHandle()), 0x180) != 0)
                throw new IOException("The new journal file could not be made private.", Marshal.GetLastPInvokeError());
            var facts = UnixFiles.Stat(file.SafeFileHandle);
            if (facts is not { IsRegular: true, LinkCount: 1, Mode: 0x180 } actual ||
                actual.Owner != UnixPermissions.CurrentUserId ||
                UnixFiles.StatChild(_directory, leaf)?.Identity != actual.Identity ||
                UnixFiles.Stat(Path.Join(_name, leaf))?.Identity != actual.Identity ||
                UnixFiles.LinuxMountId(file.SafeFileHandle) != _mount ||
                !BtrfsFileStillNamed(Path.Join(_name, leaf), file.SafeFileHandle))
                throw new IOException("The new journal file does not have one stable private name.");
            VerifyNamed();
            UnixArchiveNative.SyncDirectory(_directory);
            identity = actual.Identity.ToString();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>Refuse a write when the visible durable journal no longer binds its held file.</summary>
    public void VerifyFile(string leaf, SafeFileHandle heldFile, string identity)
    {
        VerifyNamed();
        if (UnixFiles.Stat(heldFile) is not { IsRegular: true, LinkCount: 1, Mode: 0x180 } held ||
            held.Identity.ToString() != identity || held.Owner != UnixPermissions.CurrentUserId ||
            UnixFiles.StatChild(_directory, leaf)?.Identity != held.Identity ||
            UnixFiles.Stat(Path.Join(_name, leaf))?.Identity != held.Identity ||
            UnixFiles.LinuxMountId(heldFile) != _mount ||
            !BtrfsFileStillNamed(Path.Join(_name, leaf), heldFile))
            throw new IOException("The durable journal name no longer binds its held file.");
    }

    private bool BtrfsFileStillNamed(string name, SafeFileHandle held)
    {
        if (_btrfsBinding is not { } directory) return true;
        var file = UnixFiles.BtrfsBinding(held);
        return file is { } bound && bound.MountId == directory.MountId &&
            bound.SubvolumeId == directory.SubvolumeId && bound.Device == directory.Device &&
            UnixFiles.BtrfsBindingChild(_directory, Path.GetFileName(name)) == bound &&
            UnixFiles.BtrfsBinding(name) == bound;
    }

    /// <summary>Open an existing recovery journal relative to the held directory without following its leaf.</summary>
    public FileStream OpenExisting(string leaf, out string identity)
    {
        VerifyNamed();
        UnixArchiveNative.Leaf(leaf);
        int descriptor = OpenAt(checked((int)_directory.DangerousGetHandle()), leaf,
            2 /* O_RDWR */ | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
        if (descriptor < 0)
            throw new IOException("The recovery journal could not be opened without following a link.",
                Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        FileStream file;
        try { file = new FileStream(handle, FileAccess.ReadWrite); }
        catch { handle.Dispose(); throw; }
        try
        {
            identity = (UnixFiles.Stat(file.SafeFileHandle) ??
                throw new IOException("The recovery journal identity is unavailable.")).Identity.ToString();
            VerifyFile(leaf, file.SafeFileHandle, identity);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>Remove only the captured sidecar; a changed or in-use name is retained for review.</summary>
    public bool DeleteIfExact(string leaf, string identity)
    {
        VerifyNamed();
        UnixArchiveNative.Leaf(leaf);
        using var held = UnixArchiveNative.Child(_directory, leaf, write: true);
        if (UnixFiles.Stat(held) is not { IsRegular: true } facts || facts.Identity.ToString() != identity)
            return false;
        if (UnixExactRemoval.TakeLease(held, "the journal source manifest") is not null) return false;
        try
        {
            return UnixExactRemoval.Unlink(_directory, leaf, held, identity,
                "the journal source manifest", CancellationToken.None) is null;
        }
        finally { UnixExactRemoval.ReleaseLease(held); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _directory.Dispose();
    }

    [LibraryImport("libc", EntryPoint = "fchmod", SetLastError = true)]
    private static partial int FChmod(int descriptor, uint mode);

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
}
