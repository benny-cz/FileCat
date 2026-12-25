using System.Runtime.InteropServices;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>
/// A read-only local file opened through no-follow directory components. The descriptor, rather than a later
/// resolution of the displayed path, supplies all viewer bytes and revision evidence.
/// </summary>
public sealed partial class LinuxHeldContentSource : IHeldContentSource
{
    private readonly SafeFileHandle _parent;
    private readonly SafeFileHandle _file;
    private readonly string _parentPath;
    private readonly string _leaf;
    private readonly UnixStat _opened;
    private readonly ulong _mount;

    private LinuxHeldContentSource(string path, SafeFileHandle parent, SafeFileHandle file,
        UnixStat opened, ulong mount)
    {
        DisplayName = path;
        _parentPath = Path.GetDirectoryName(path)!;
        _leaf = Path.GetFileName(path);
        _parent = parent;
        _file = file;
        _opened = opened;
        _mount = mount;
    }

    public static LinuxHeldContentSource Open(string path)
    {
        if (!OperatingSystem.IsLinux()) throw Fault.New<PlatformNotSupportedException>(FileSystemMsg.ThisContentPinRequiresLinuxText);
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) is "" or "." or "..")
            throw Fault.New<IOException>(FileSystemMsg.SelectedContentPathNotAbsoluteOrdinaryText);
        PathUtil.RefuseAmbiguousUnixName(path);
        string parentPath = Path.GetDirectoryName(path)!;
        string leaf = Path.GetFileName(path);
        SafeFileHandle? parent = null, file = null;
        try
        {
            parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            UnixStat parentBefore = UnixFiles.Stat(parent) is { IsDirectory: true } facts ? facts
                : throw Fault.New<IOException>(FileSystemMsg.SelectedFilesParentCannotPinnedText);
            ulong parentMount = UnixFiles.LinuxMountId(parent) ??
                throw Fault.New<IOException>(FileSystemMsg.SelectedFilesParentMountUnavailableText);
            // O_PATH observes the inode without invoking a device, pipe or other special file's open handler.
            int fd = OpenAt(checked((int)parent.DangerousGetHandle()), leaf,
                0x200000 /* O_PATH */ | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec);
            if (fd < 0) throw Fault.Attach(new IOException(FileSystemMsg.SelectedFileCannotOpenedWithoutFollowing,
                Marshal.GetLastPInvokeError()), FileSystemMsg.SelectedFileCannotOpenedWithoutFollowingText);
            using var pin = new SafeFileHandle(fd, ownsHandle: true);
            UnixStat opened = UnixFiles.Stat(pin) is { IsRegular: true } regular ? regular
                : throw Fault.New<IOException>(FileSystemMsg.SelectedContentNotOrdinaryFileText);
            ulong mount = UnixFiles.LinuxMountId(pin) ??
                throw Fault.New<IOException>(FileSystemMsg.SelectedFilesMountUnavailableText);
            var (proc, procError) = LinuxPinnedDescriptors.OpenDirectory(CancellationToken.None);
            if (proc is null) throw Fault.Attach(new IOException(FileSystemMsg.HeldFileCannotReopenedThroughVerified, procError), FileSystemMsg.HeldFileCannotReopenedThroughVerifiedText);
            using (proc)
            {
                var (reopened, reopenError) = LinuxPinnedDescriptors.ReopenReadOnly(proc,
                    checked((int)pin.DangerousGetHandle()).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    CancellationToken.None);
                if (reopened is null) throw Fault.Attach(new IOException(FileSystemMsg.SelectedFileCannotRead, reopenError), FileSystemMsg.SelectedFileCannotReadText);
                file = reopened;
            }
            if (UnixFiles.Stat(file)?.Identity != opened.Identity || UnixFiles.LinuxMountId(file) != mount)
                throw Fault.New<IOException>(FileSystemMsg.SelectedFileChangedWhileItsReadText);
            using var currentParent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            if (UnixFiles.Stat(currentParent)?.Identity != parentBefore.Identity ||
                UnixFiles.LinuxMountId(currentParent) != parentMount ||
                UnixFiles.StatChild(parent, leaf)?.Identity != opened.Identity ||
                UnixFiles.LinuxMountIdChild(parent, leaf) != mount)
                throw Fault.New<IOException>(FileSystemMsg.SelectedPathChangedWhileItsContentText);
            var result = new LinuxHeldContentSource(path, parent, file, opened, mount);
            parent = file = null;
            return result;
        }
        finally { file?.Dispose(); parent?.Dispose(); }
    }

    public string DisplayName { get; }
    public string? LocalPath => null; // No path-based edit authority follows from this read-only pin.
    public bool CanSeek => true;
    public long Length => RandomAccess.GetLength(_file);
    public int Read(long offset, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        return RandomAccess.Read(_file, buffer, offset);
    }

    public ContentRevision? GetRevision()
    {
        UnixStat facts = UnixFiles.Stat(_file) ?? throw Fault.New<IOException>(FileSystemMsg.HeldFilesRevisionUnavailableText);
        string nativeRevision = facts.Identity + (facts.HasChangeTime ?
            $":{facts.ChangeSeconds}:{facts.ChangeNanoseconds}" : "");
        return new ContentRevision(facts.Size, File.GetLastWriteTimeUtc(_file).Ticks, nativeRevision);
    }

    /// <summary>Whether the displayed path still names this held object, including its original parent and mount.</summary>
    public bool IsStillNamed()
    {
        try
        {
            using var currentParent = LinuxCopyArtifact.OpenAbsoluteDirectory(_parentPath);
            return UnixFiles.Stat(currentParent)?.Identity == UnixFiles.Stat(_parent)?.Identity &&
                UnixFiles.LinuxMountId(currentParent) == UnixFiles.LinuxMountId(_parent) &&
                UnixFiles.StatChild(_parent, _leaf)?.Identity == _opened.Identity &&
                UnixFiles.LinuxMountIdChild(_parent, _leaf) == _mount;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { return false; }
    }

    public void Dispose() { _file.Dispose(); _parent.Dispose(); }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags);
}
