using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>A read-only content pin whose bytes come from a held descriptor, not a later path resolution.</summary>
public interface IHeldContentSource : IContentSource
{
    /// <summary>Whether the displayed path still names the held object through its original parent.</summary>
    bool IsStillNamed();
}

/// <summary>Opens the platform's held, no-follow content pin for a local file.</summary>
public static class HeldContentSource
{
    public static IHeldContentSource Open(string path) =>
        OperatingSystem.IsLinux() ? LinuxHeldContentSource.Open(path) :
        OperatingSystem.IsMacOS() ? MacHeldContentSource.Open(path) :
        OperatingSystem.IsWindows() ? WindowsHeldContentSource.Open(path) :
        throw Fault.New<PlatformNotSupportedException>(FileSystemMsg.HeldContentPinAvailableLinuxMacOSText);
}

/// <summary>
/// The macOS pin: the parent is walked without following links, the regular leaf is opened relative to it with
/// O_NOFOLLOW and O_NONBLOCK (so a swapped-in FIFO or device cannot block or be driven), and the opened descriptor must
/// be the regular file just observed under that name.
/// </summary>
public sealed partial class MacHeldContentSource : IHeldContentSource
{
    private readonly SafeFileHandle _parent;
    private readonly SafeFileHandle _file;
    private readonly string _parentPath;
    private readonly string _leaf;
    private readonly UnixStat _opened;

    private MacHeldContentSource(string path, string parentPath, string leaf, SafeFileHandle parent, SafeFileHandle file, UnixStat opened)
    {
        DisplayName = path;
        _parentPath = parentPath;
        _leaf = leaf;
        _parent = parent;
        _file = file;
        _opened = opened;
    }

    public static MacHeldContentSource Open(string path)
    {
        if (!OperatingSystem.IsMacOS()) throw Fault.New<PlatformNotSupportedException>(FileSystemMsg.ThisContentPinRequiresMacOSText);
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) is "" or "." or "..")
            throw Fault.New<IOException>(FileSystemMsg.SelectedContentPathNotAbsoluteOrdinaryText);
        PathUtil.RefuseAmbiguousUnixName(path);
        string parentPath = UnixFiles.RealPath(Path.GetDirectoryName(path)!) ??
            throw Fault.New<IOException>(FileSystemMsg.SelectedFilesFolderUnavailableText);
        string leaf = Path.GetFileName(path);
        SafeFileHandle? parent = null, file = null;
        try
        {
            parent = UnixArchiveNative.PinDirectory(parentPath);
            UnixStat before = UnixFiles.StatChild(parent, leaf) is { IsRegular: true, IsLink: false } regular ? regular
                : throw Fault.New<IOException>(FileSystemMsg.SelectedContentNotOrdinaryFileText);
            int fd = OpenAt(UnixArchiveNative.Fd(parent), leaf, 0x0 /* O_RDONLY */ | 0x100 /* O_NOFOLLOW */ |
                0x4 /* O_NONBLOCK */ | 0x1000000 /* O_CLOEXEC */);
            if (fd < 0) throw Fault.Attach(new IOException(FileSystemMsg.SelectedFileCannotOpenedWithoutFollowing,
                Marshal.GetLastPInvokeError()), FileSystemMsg.SelectedFileCannotOpenedWithoutFollowingText);
            file = new SafeFileHandle(fd, ownsHandle: true);
            UnixStat opened = UnixFiles.Stat(file) is { IsRegular: true } facts && facts.Identity == before.Identity ? facts
                : throw Fault.New<IOException>(FileSystemMsg.SelectedFileChangedWhileItsReadText);
            var result = new MacHeldContentSource(path, parentPath, leaf, parent, file, opened);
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
        string nativeRevision = facts.Identity + (facts.HasChangeTime ? $":{facts.ChangeSeconds}:{facts.ChangeNanoseconds}" : "");
        return new ContentRevision(facts.Size, File.GetLastWriteTimeUtc(_file).Ticks, nativeRevision);
    }

    public bool IsStillNamed()
    {
        try
        {
            using var currentParent = UnixArchiveNative.PinDirectory(_parentPath);
            return UnixFiles.Stat(currentParent)?.Identity == UnixFiles.Stat(_parent)?.Identity &&
                UnixFiles.StatChild(_parent, _leaf)?.Identity == _opened.Identity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or ArgumentException)
        { return false; }
    }

    public void Dispose() { _file.Dispose(); _parent.Dispose(); }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags);
}
