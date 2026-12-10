using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.App.ViewModels;

/// <summary>I-02: a volume the start view offers to scan, with its size and free space.</summary>
public sealed record AnalysisStartVolume(string Root, string Name, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;
}

/// <summary>
/// I-02: the start view of a tab with no analysis yet: the active panel's folder to scan at once, the volumes the panels
/// list, and the folders the panels visited last. Recent folders come from the panels' own folder history; that history
/// is the user's navigation, already offered as places to go, so nothing new is stored for it.
/// </summary>
public sealed partial class DiskSpaceViewModel
{
    internal const int RecentFolderLimit = 8;
    private static readonly TimeSpan StartViewBudget = TimeSpan.FromMilliseconds(700);

    /// <summary>The active panel's folder when the tab opened, offered as "Scan ‹folder›"; null when it is none.</summary>
    public string? PanelFolder { get; init; }

    /// <summary>The panels' drive source; tests give their own.</summary>
    internal Func<CancellationToken, Task<IReadOnlyList<DriveTag>>>? DriveSource { get; set; }

    /// <summary>Whether a folder exists. It runs off the UI thread; tests watch where.</summary>
    internal Func<string, bool> FolderExists { get; set; } = Directory.Exists;

    /// <summary>
    /// The volumes the panels list (This PC, or the mount points on Linux and macOS, without pseudo filesystems), each as it
    /// describes itself within a moment. Only ready local volumes of known size are offered: a scan would refuse the rest.
    /// </summary>
    internal async Task<IReadOnlyList<AnalysisStartVolume>> StartVolumesAsync(CancellationToken cancellation)
    {
        var source = DriveSource;
        if (source is null && _services?.Providers.For(new Location(Schemes.Computer, string.Empty)) is ComputerProvider computer)
            source = token => computer.QueryDrivesAsync(StartViewBudget, token);
        if (source is null) return [];
        IReadOnlyList<DriveTag> drives;
        try { drives = await source(cancellation); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        return drives.Where(drive => drive.Ready && drive.TotalBytes > 0 && drive.FreeBytes >= 0 && drive.DriveType != nameof(DriveType.Network) &&
                Path.IsPathFullyQualified(drive.RootPath))
            .Select(drive => new AnalysisStartVolume(drive.RootPath, VolumeName(drive), drive.TotalBytes, Math.Min(drive.FreeBytes, drive.TotalBytes)))
            .ToArray();
    }

    /// <summary>A volume's root and label, escaped for display (review round 1, #10: a label or mount point may hold U+202E).</summary>
    private static string VolumeName(DriveTag drive)
    {
        string root = AnalysisNames.Display(WithoutLongPathPrefix(drive.RootPath), 160);
        string? name = !string.IsNullOrWhiteSpace(drive.Label) && drive.Label != drive.RootPath ? drive.Label : drive.Format;
        return string.IsNullOrWhiteSpace(name) ? root : root + " · " + AnalysisNames.Display(name, 80);
    }

    /// <summary>
    /// The folders the panels visited last, most recent first, each once, at most <see cref="RecentFolderLimit"/>. Only
    /// local filesystem folders: archives, remote and virtual places are left out, and so is the panel's folder, which the
    /// Scan button offers. Whether each still exists, and is not on a network drive or mount, is checked off the UI thread
    /// within a moment; folders that are gone are skipped.
    /// </summary>
    internal async Task<IReadOnlyList<string>> RecentFoldersAsync(CancellationToken cancellation)
    {
        if (_services is null) return [];
        // The history belongs to the UI thread: read it here, check the folders in the background.
        var candidates = new List<string>(); var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (PanelFolder is { } panel && LocalFolder(Location.FileSystem(panel)) is { } offered) seen.Add(offered);
        foreach (var entry in _services.History.Folders.Where(entry => entry?.Location is not null).OrderByDescending(entry => entry.LastUsedUtc))
        {
            if (LocalFolder(entry.Location!) is not { } path || !seen.Add(path)) continue;
            candidates.Add(path);
            if (candidates.Count == 4 * RecentFolderLimit) break;
        }
        var exists = FolderExists;
        return await Task.Run(async () =>
        {
            var checks = candidates.Select(path => Task.Run(() => !OnNetwork(path) && exists(path), cancellation)).ToArray();
            try { await Task.WhenAll(checks).WaitAsync(StartViewBudget, cancellation); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* A folder that does not answer in time is skipped. */ }
            cancellation.ThrowIfCancellationRequested();
            var shown = new List<string>(RecentFolderLimit);
            for (int i = 0; i < checks.Length && shown.Count < RecentFolderLimit; i++)
                if (checks[i].IsCompletedSuccessfully && checks[i].Result) shown.Add(candidates[i]);
            return (IReadOnlyList<string>)shown;
        }, cancellation);
    }

    /// <summary>A history location's folder when it is a plain local path; null for archives, remote and virtual places.</summary>
    internal static string? LocalFolder(Location location)
    {
        if (!location.IsFileSystem || location.Container is not null || string.IsNullOrWhiteSpace(location.Path)) return null;
        string path = WithoutLongPathPrefix(location.Path);
        // A UNC path names another computer's share.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static bool OnNetwork(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return Path.GetPathRoot(path) is not { Length: > 0 } root || new DriveInfo(root).DriveType == DriveType.Network;
            return UnixFiles.MountOf(path)?.DriveType == DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return true; }
    }
}
