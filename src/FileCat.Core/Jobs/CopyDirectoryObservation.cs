using FileCat.Core.FileSystem;

namespace FileCat.Core.Jobs;

/// <summary>Read-only observation of a created-folder receipt. It never grants removal authority.</summary>
public enum CopyDirectoryPresence { Matching, Different, Unavailable }

public static class CopyDirectoryObservation
{
    public static CopyDirectoryPresence Observe(CopyDirectoryReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (OperatingSystem.IsWindows()) return WindowsCopyArtifactObservation.ObserveDirectory(receipt);
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(receipt.Path) ||
            receipt.Identity.Length == 0 || PathUtil.HasAmbiguousUnixName(receipt.Path))
            return CopyDirectoryPresence.Unavailable;
        try
        {
            using var held = LinuxCopyArtifact.OpenAbsoluteDirectory(receipt.Path);
            if (UnixFiles.Stat(held) is not { IsDirectory: true } facts ||
                UnixFiles.LinuxMountId(held) is not { } mount)
                return CopyDirectoryPresence.Unavailable;
            using var named = LinuxCopyArtifact.OpenAbsoluteDirectory(receipt.Path);
            if (UnixFiles.Stat(named)?.Identity != facts.Identity || UnixFiles.LinuxMountId(named) != mount)
                return CopyDirectoryPresence.Unavailable;
            return facts.Identity.ToString() == receipt.Identity
                ? CopyDirectoryPresence.Matching : CopyDirectoryPresence.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return CopyDirectoryPresence.Unavailable; }
    }
}
