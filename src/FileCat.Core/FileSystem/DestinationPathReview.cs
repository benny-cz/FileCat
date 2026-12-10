namespace FileCat.Core.FileSystem;

/// <summary>Path evidence for the nearest existing directory of a reviewed transfer destination.</summary>
public sealed class DestinationPathReview
{
    private DestinationPathReview(string directory, string ancestor, string? identity, string? finalPath, ulong? mountId)
    {
        Directory = directory;
        ExistingAncestor = ancestor;
        Identity = identity;
        FinalPath = finalPath;
        MountId = mountId;
    }

    public string Directory { get; }
    public string ExistingAncestor { get; }
    public string? Identity { get; }
    public string? FinalPath { get; }
    public ulong? MountId { get; }
    public bool CreatesDirectory => !string.Equals(Directory, ExistingAncestor, StringComparison.Ordinal);

    public static DestinationPathReview Capture(string directory, IFileSystemOperations files, Action check)
    {
        for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
        {
            check();
            if (files.TryGetInfo(path) is not { } info) continue;
            if (!info.IsDirectory) throw new IOException("An existing file blocks the destination folder.");
            var identity = files.GetFileIdentity(path);
            var finalPath = files.GetFinalPath(path);
            ulong? mountId = OperatingSystem.IsLinux() ? UnixFiles.LinuxMountId(path) ??
                throw new IOException("The destination's Linux mount identity is unavailable.") : null;
            check();
            if (files.TryGetInfo(path)?.IsDirectory != true ||
                files.GetFileIdentity(path) != identity || files.GetFinalPath(path) != finalPath ||
                OperatingSystem.IsLinux() && UnixFiles.LinuxMountId(path) != mountId)
                throw new IOException("The destination folder changed during review.");
            return new(directory, path, identity, finalPath, mountId);
        }
        throw new IOException("The destination has no accessible existing parent folder.");
    }

    /// <summary>Checks path evidence. This does not hold a native directory handle across a write.</summary>
    public bool Matches(IFileSystemOperations files, Action check)
    {
        var current = Capture(Directory, files, check);
        return current.ExistingAncestor == ExistingAncestor && current.Identity == Identity &&
            current.FinalPath == FinalPath && current.MountId == MountId;
    }
}
