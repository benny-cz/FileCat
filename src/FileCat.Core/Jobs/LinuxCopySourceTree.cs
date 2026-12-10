using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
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
            throw new IOException("The reviewed Linux source folder has no usable native identity.");
        _rootPath = path;
        _root = LinuxCopyArtifact.OpenAbsoluteDirectory(path);
        try
        {
            if (UnixFiles.Stat(_root) is not { IsDirectory: true } facts ||
                facts.Identity.ToString() != review.Identity || UnixFiles.LinuxMountId(_root) != review.MountId)
                throw new IOException("The opened source folder no longer matches the review.");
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
        if (!RootStillNamed()) throw new IOException("The reviewed source folder changed before traversal.");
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
                throw new IOException("A source child disappeared during the held-folder traversal.");
            if (UnixFiles.LinuxMountIdChild(parent, file.Name) != _mount)
                throw new IOException("The source folder crossed a Linux mount during traversal.");
            if (_children.TryGetValue(child, out var previous) && previous != facts.Identity)
                throw new IOException("A source child changed during traversal.");
            _children[child] = facts.Identity;
            result.Add(PortableFileOperations.FromInfo(file) with { Path = child });
        }
        if (!RootStillNamed()) throw new IOException("The reviewed source folder changed during traversal.");
        return result;
    }

    internal SafeFileHandle OpenFile(string path, FileSystemItemInfo expected)
    {
        if (expected.IsDirectory || expected.IsLink || !_children.TryGetValue(path, out var identity))
            throw new IOException("The source file was not observed as an ordinary child.");
        using var parent = PinDirectory(Path.GetDirectoryName(path)!);
        if (!RootStillNamed()) throw new IOException("The reviewed source folder changed before opening a child.");
        string leaf = Path.GetFileName(path);
        int fd = OpenAt(checked((int)parent.DangerousGetHandle()), leaf,
            LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.Current.NoFollow | 0x800 | 0x100, 0);
        if (fd < 0) throw new IOException("The observed source child cannot be opened without following a link.", Marshal.GetLastPInvokeError());
        var file = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            if (UnixFiles.Stat(file) is not { IsRegular: true } facts || facts.Identity != identity ||
                UnixFiles.LinuxMountId(file) != _mount || facts.Size != expected.Size ||
                File.GetLastWriteTimeUtc(file) != expected.ModifiedUtc || !RootStillNamed())
                throw new IOException("The opened source child changed after traversal.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private SafeFileHandle PinDirectory(string path)
    {
        string relative = Path.GetRelativePath(_rootPath, path);
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new IOException("A copied source child is outside its reviewed root.");
        var held = UnixArchiveNative.Duplicate(_root);
        try
        {
            if (relative != ".")
            {
                string current = _rootPath;
                foreach (string part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part is "." or "..") throw new IOException("The source directory has an ambiguous component.");
                    PathUtil.RefuseAmbiguousUnixName(part);
                    int fd = OpenAt(checked((int)held.DangerousGetHandle()), part,
                        0x200000 | LinuxOpenFlags.Current.Directory | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
                    if (fd < 0) throw new IOException("The source directory child cannot be opened without following a link.", Marshal.GetLastPInvokeError());
                    var child = new SafeFileHandle(fd, ownsHandle: true);
                    held.Dispose();
                    held = child;
                    current = Path.Join(current, part);
                    if (UnixFiles.LinuxMountId(held) != _mount ||
                        !_children.TryGetValue(current, out var observed) || UnixFiles.Stat(held)?.Identity != observed)
                        throw new IOException("The source directory child changed or crossed a Linux mount.");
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
