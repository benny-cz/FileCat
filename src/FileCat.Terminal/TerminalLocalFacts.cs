using FileCat.Core.FileSystem;

namespace FileCat.Terminal;

/// <summary>
/// The few path facts the session checks before acting (an ordinary folder, an ordinary file, whether a name exists, and
/// a stamp that changes when a folder changes), on Unix from lstat and on Windows from the attributes, without following
/// a link: a symbolic link or junction is never an ordinary folder or file here.
/// </summary>
internal static class TerminalLocalFacts
{
    /// <summary>
    /// The folders from the root down to <paramref name="full"/> (a full path), itself last: refusal walks look at them in
    /// this order, so no look resolves a link in a folder above it (review round 4, #4).
    /// </summary>
    internal static IReadOnlyList<string> AncestorsFromRoot(string full)
    {
        var parts = new List<string>();
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part)) parts.Add(part);
        parts.Reverse();
        return parts;
    }

    internal static bool IsOrdinaryDirectory(string path)
    {
        if (!OperatingSystem.IsWindows()) return UnixFiles.Stat(path) is { IsDirectory: true, IsLink: false };
        return Attributes(path) is { } attributes &&
            (attributes & FileAttributes.Directory) != 0 && (attributes & FileAttributes.ReparsePoint) == 0;
    }

    internal static bool IsOrdinaryFile(string path)
    {
        if (!OperatingSystem.IsWindows()) return UnixFiles.Stat(path) is { IsRegular: true, IsLink: false };
        return Attributes(path) is { } attributes &&
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;
    }

    internal static bool Exists(string path) =>
        OperatingSystem.IsWindows() ? Attributes(path) is not null : UnixFiles.Stat(path) is not null;

    /// <summary>Something that differs when the item at the path is replaced or changed; null when it is gone.</summary>
    internal static object? ChangeStamp(string path)
    {
        if (!OperatingSystem.IsWindows()) return UnixFiles.Stat(path);
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists ? (info.Attributes, info.CreationTimeUtc, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }
}
