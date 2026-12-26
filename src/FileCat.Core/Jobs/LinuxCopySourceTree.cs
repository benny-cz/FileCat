using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>One reviewed Linux folder and the children observed while traversing its held directory.</summary>
internal sealed partial class LinuxCopySourceTree : IDisposable
{
    private readonly string _rootPath;
    private readonly SafeFileHandle _root;
    private readonly FileIdentity _identity;
    private readonly ulong _mount;
    private readonly Dictionary<string, FileIdentity> _children = new(StringComparer.Ordinal);

    internal LinuxCopySourceTree(string path, SourcePathReview review)
    {
        if (review.Identity is null || review.MountId is null || !review.Info.IsDirectory || review.Info.IsLink)
            throw Fault.New<IOException>(JobsMsg.ReviewedLinuxSourceFolderHasNoText);
        _rootPath = path;
        _root = LinuxCopyArtifact.OpenAbsoluteDirectory(path);
        try
        {
            if (UnixFiles.Stat(_root) is not { IsDirectory: true } facts ||
                facts.Identity.ToString() != review.Identity || UnixFiles.LinuxMountId(_root) != review.MountId)
                throw Fault.New<IOException>(JobsMsg.OpenedSourceFolderNoLongerMatchesText);
            _identity = facts.Identity;
            _mount = review.MountId.Value;
        }
        catch { _root.Dispose(); throw; }
    }

    internal bool RootStillNamed()
    {
        try
        {
            using var fresh = LinuxCopyArtifact.OpenAbsoluteDirectory(_rootPath);
            return UnixFiles.Stat(fresh)?.Identity == _identity && UnixFiles.LinuxMountId(fresh) == _mount;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal bool MatchesDirectory(string path, FileIdentity identity)
    {
        try
        {
            using var held = PinDirectory(path);
            return UnixFiles.Stat(held)?.Identity == identity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <param name="unaddressable">Receives the names that are not valid UTF-8, left out instead of failing the folder.</param>
    internal List<FileSystemItemInfo> Children(string path, EnumerationOptions options, List<string>? unaddressable = null)
    {
        using var parent = PinDirectory(path);
        if (!RootStillNamed()) throw Fault.New<IOException>(JobsMsg.ReviewedSourceFolderChangedBeforeTraversalText);
        // l10n: technical (a held folder's path)
        string pinnedPath = "/proc/self/fd/" + checked((int)parent.DangerousGetHandle());
        var result = new List<FileSystemItemInfo>();
        foreach (var file in new DirectoryInfo(pinnedPath).EnumerateFileSystemInfos("*", options))
        {
            string child = Path.Join(path, file.Name);
            if (unaddressable is not null && PathUtil.HasAmbiguousUnixName(file.Name))
            {
                unaddressable.Add(file.Name);
                continue;
            }
            PathUtil.RefuseAmbiguousUnixName(file.Name);
            var facts = UnixFiles.StatChild(parent, file.Name) ??
                throw Fault.New<IOException>(JobsMsg.SourceChildDisappearedDuringHeldFolderText);
            if (UnixFiles.LinuxMountIdChild(parent, file.Name) != _mount)
                throw Fault.New<IOException>(JobsMsg.SourceFolderCrossedLinuxMountDuringText);
            if (_children.TryGetValue(child, out var previous) && previous != facts.Identity)
                throw Fault.New<IOException>(JobsMsg.SourceChildChangedDuringTraversalText);
            _children[child] = facts.Identity;
            result.Add(PortableFileOperations.FromInfo(file) with { Path = child });
        }
        if (!RootStillNamed()) throw Fault.New<IOException>(JobsMsg.ReviewedSourceFolderChangedDuringTraversalText);
        return result;
    }

    internal SafeFileHandle OpenFile(string path, FileSystemItemInfo expected)
    {
        if (expected.IsDirectory || expected.IsLink || !_children.TryGetValue(path, out var identity))
            throw Fault.New<IOException>(JobsMsg.SourceFileNotObservedAsOrdinaryText);
        using var parent = PinDirectory(Path.GetDirectoryName(path)!);
        if (!RootStillNamed()) throw Fault.New<IOException>(JobsMsg.ReviewedSourceFolderChangedBeforeOpeningText);
        string leaf = Path.GetFileName(path);
        int fd = OpenAt(checked((int)parent.DangerousGetHandle()), leaf,
            LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.Current.NoFollow | 0x800 | 0x100, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.ObservedSourceChildCannotOpenedWithout, Marshal.GetLastPInvokeError()), JobsMsg.ObservedSourceChildCannotOpenedWithoutText);
        var file = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            if (UnixFiles.Stat(file) is not { IsRegular: true } facts || facts.Identity != identity ||
                UnixFiles.LinuxMountId(file) != _mount || facts.Size != expected.Size ||
                File.GetLastWriteTimeUtc(file) != expected.ModifiedUtc || !RootStillNamed())
                throw Fault.New<IOException>(JobsMsg.OpenedSourceChildChangedAfterTraversalText);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private SafeFileHandle PinDirectory(string path)
    {
        string relative = Path.GetRelativePath(_rootPath, path);
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw Fault.New<IOException>(JobsMsg.CopiedSourceChildOutsideItsReviewedText);
        var held = UnixArchiveNative.Duplicate(_root);
        try
        {
            if (relative != ".")
            {
                string current = _rootPath;
                foreach (string part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part is "." or "..") throw Fault.New<IOException>(JobsMsg.SourceDirectoryHasAmbiguousComponentText);
                    PathUtil.RefuseAmbiguousUnixName(part);
                    int fd = OpenAt(checked((int)held.DangerousGetHandle()), part,
                        0x200000 | LinuxOpenFlags.Current.Directory | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
                    if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.SourceDirectoryChildCannotOpenedWithout, Marshal.GetLastPInvokeError()), JobsMsg.SourceDirectoryChildCannotOpenedWithoutText);
                    var child = new SafeFileHandle(fd, ownsHandle: true);
                    held.Dispose();
                    held = child;
                    current = Path.Join(current, part);
                    if (UnixFiles.LinuxMountId(held) != _mount ||
                        !_children.TryGetValue(current, out var observed) || UnixFiles.Stat(held)?.Identity != observed)
                        throw Fault.New<IOException>(JobsMsg.SourceDirectoryChildChangedCrossedLinuxText);
                }
            }
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    public void Dispose() => _root.Dispose();

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
}
