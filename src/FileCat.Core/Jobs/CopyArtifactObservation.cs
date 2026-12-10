using FileCat.Core.FileSystem;

namespace FileCat.Core.Jobs;

/// <summary>A read-only observation of a durable direct-copy receipt. It never grants cleanup authority.</summary>
public enum CopyArtifactPresence { Matching, Different, Unavailable }

public static class CopyArtifactObservation
{
    public static CopyArtifactPresence Observe(CopyArtifactReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (OperatingSystem.IsWindows()) return WindowsCopyArtifactObservation.Observe(receipt);
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(receipt.Artifact) ||
            receipt.Identity.Length == 0 || PathUtil.HasAmbiguousUnixName(receipt.Artifact))
            return CopyArtifactPresence.Unavailable;
        return LinuxCopyArtifact.ObserveRecorded(receipt.Artifact, receipt.Identity, receipt.BirthStamp);
    }
}
