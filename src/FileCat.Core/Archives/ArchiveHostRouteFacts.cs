using System.Runtime.InteropServices;
using FileCat.Core.Localization;

namespace FileCat.Core.Archives;

/// <summary>Facts shared by desktop and terminal when composing the release archive routes.</summary>
internal static class ArchiveHostRouteFacts
{
    /// <summary>An emulated process has no qualified archive route, even when its RID resembles one.</summary>
    [return: Technical]
    internal static string RuntimeIdentifier() =>
        RuntimeInformation.OSArchitecture == RuntimeInformation.ProcessArchitecture
            ? RuntimeInformation.RuntimeIdentifier
            : RuntimeInformation.RuntimeIdentifier + "-emulated";

    /// <summary>The filesystem of the mount that contains a folder, or null when it cannot be established.</summary>
    internal static string? FileSystemOf(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var drive = DriveInfo.GetDrives().Where(candidate =>
            {
                string mount = Path.TrimEndingDirectorySeparator(candidate.Name);
                return string.Equals(full, mount, comparison) || full.StartsWith(mount + Path.DirectorySeparatorChar, comparison) ||
                    Path.EndsInDirectorySeparator(candidate.Name) && full.StartsWith(candidate.Name, comparison);
            }).MaxBy(candidate => candidate.Name.Length);
            if (drive is null || OperatingSystem.IsWindows() && drive.DriveType == DriveType.Network) return null;
            return drive.IsReady ? LocalFileSystem(drive.DriveType, drive.DriveFormat) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>A mapped network drive can report NTFS, but has no qualified local archive route.</summary>
    internal static string? LocalFileSystem(DriveType type, string format) => type == DriveType.Network ? null : format;
}
