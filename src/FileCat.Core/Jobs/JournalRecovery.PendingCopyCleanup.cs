using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>A private retirement whose recorded object remains present after an interrupted cleanup action.</summary>
public sealed record PendingDirectCopyCleanupReview(CopyArtifactReceipt Receipt, CopyCleanupPending Pending,
    long ObservedLength);

public static partial class JournalRecovery
{
    public static PendingDirectCopyCleanupReview? ReviewPendingDirectCopyCleanup(InterruptedJob job,
        CopyArtifactReceipt receipt)
        => ReviewPendingDirectCopyCleanup(job, receipt, null);

    private static PendingDirectCopyCleanupReview? ReviewPendingDirectCopyCleanup(InterruptedJob job,
        CopyArtifactReceipt receipt, IReadOnlyList<string>? verifiedSources, bool guardedBtrfs = false)
    {
        if (OperatingSystem.IsWindows())
        {
            if (job.Kind != nameof(JobKind.Copy) || !job.IsReviewedLocalCopy ||
                job.CopyArtifactsCut || job.CopyCleanupPendingCut || job.CopyReceiptsInvalid ||
                !job.CopyArtifacts.Contains(receipt) || receipt.BirthStamp is not { Length: 16 } ||
                !WindowsReceiptWithinJob(job, receipt, verifiedSources)) return null;
            var windowsPending = job.CopyCleanupPending.Where(pending => pending.Artifact == receipt.Artifact).ToArray();
            if (windowsPending.Length != 1 || windowsPending[0].Quarantine != receipt.Artifact ||
                windowsPending[0].Identity != receipt.Identity ||
                windowsPending[0].BirthStamp != receipt.BirthStamp) return null;
            return WindowsCopyArtifactObservation.ReviewIncomplete(receipt) is { } length
                ? new(receipt, windowsPending[0], length) : null;
        }
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            ProcessAuthority.IsElevatedOrRoot || job.Kind != nameof(JobKind.Copy) || !job.IsReviewedLocalCopy ||
            job.CopyArtifactsCut || job.CopyCleanupPendingCut || job.CopyReceiptsInvalid ||
            !job.CopyArtifacts.Contains(receipt) || receipt.BirthStamp is not { Length: 24 } ||
            receipt.ExpectedLength is not > 0 || receipt.Artifact != receipt.Destination ||
            !LinuxReceiptWithinJob(job, receipt, verifiedSources)) return null;
        var matches = job.CopyCleanupPending.Where(pending => pending.Artifact == receipt.Artifact).ToArray();
        if (matches.Length != 1) return null;
        var pending = matches[0];
        if (pending.Identity != receipt.Identity || pending.BirthStamp != receipt.BirthStamp ||
            !TryPendingLocation(receipt.Artifact, pending.Quarantine, out string parentPath,
                out string originalLeaf, out string quarantineLeaf)) return null;
        try
        {
            using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            if (!(guardedBtrfs ? LinuxGuardedStateVolume.Matches(parentPath, parent) :
                IsLocalExt4(parentPath, parent)) || !ParentStillNamed(parentPath, parent) ||
                UnixFiles.StatChild(parent, originalLeaf) is not null) return null;
            using var quarantine = OpenHeldLeaf(parent, quarantineLeaf, directory: true);
            if (!PrivateDirectoryStillNamed(parent, quarantine, quarantineLeaf)) return null;
            using var file = OpenHeldLeaf(quarantine, "artifact");
            if (!MatchesReceipt(quarantine, file, "artifact", receipt, out long length) ||
                length >= receipt.ExpectedLength) return null;
            return new(receipt, pending, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return null; }
    }

    /// <summary>Finish only the exact pending private retirement, after a fresh user approval and native recheck.</summary>
    public static DirectCopyCleanupResult FinishPendingDirectCopyCleanup(InterruptedJob job,
        PendingDirectCopyCleanupReview review)
        => FinishPendingDirectCopyCleanupCore(job, review, null);

    private static DirectCopyCleanupResult FinishPendingDirectCopyCleanupCore(InterruptedJob job,
        PendingDirectCopyCleanupReview review, FileStream? ownedJournal,
        IWindowsCopyArtifactRetirement? windowsRetirement = null,
        IReadOnlyList<string>? verifiedSources = null, bool guardedBtrfs = false)
    {
        if (OperatingSystem.IsWindows())
            return FinishPendingWindowsCopyCore(job, review, ownedJournal, windowsRetirement,
                verifiedSources);
        if (ReviewPendingDirectCopyCleanup(job, review.Receipt, verifiedSources, guardedBtrfs) is not { } current ||
            current != review)
            return new(false, "The retained cleanup artifact changed since review; nothing was removed.",
                review.Pending.Quarantine);
        string path = review.Receipt.Artifact;
        string quarantinePath = review.Pending.Quarantine;
        if (!TryPendingLocation(path, quarantinePath, out string parentPath,
            out string originalLeaf, out string quarantineLeaf))
            return new(false, "The recorded cleanup path is invalid.");
        try
        {
            using var openedJournal = ownedJournal is null
                ? new FileStream(job.JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
            FileStream journal = ownedJournal ?? openedJournal!;
            if (FlockCleanup(checked((int)journal.SafeFileHandle.DangerousGetHandle()), 2 | 4) != 0 ||
                UnixFiles.Stat(job.JournalPath) is not { IsRegular: true } namedJournal ||
                UnixFiles.Stat(journal.SafeFileHandle)?.Identity != namedJournal.Identity ||
                !(guardedBtrfs ? LinuxGuardedStateVolume.Matches(job.JournalPath, journal.SafeFileHandle) :
                    IsLocalExt4(job.JournalPath, journal.SafeFileHandle)) ||
                journal.Length is <= 0 or > 64L * 1024 * 1024)
                return new(false, "The interrupted journal cannot be claimed safely.", quarantinePath);
            var records = JobJournal.ReadHeldRecords(journal, out bool damaged);
            if (damaged || records.Count(record => record.Type == "begin") != 1 ||
                !ReviewedCopyBeginMatchesJob(records.First(record => record.Type == "begin"), job) ||
                records.Any(record => record.Type == "end") ||
                records.Count(record => ReceiptMatches(record, review.Receipt)) != 1 ||
                records.Count(record => PendingIntentMatches(record, review.Pending)) != 1 ||
                records.Any(record => record.Type == "copy-cleanup-result" &&
                    record.Get("quarantine") == quarantinePath))
                return new(false, "The journal has a changed, damaged, completed, or resolved cleanup record.", quarantinePath);
            using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            if (!(guardedBtrfs ? LinuxGuardedStateVolume.Matches(parentPath, parent) :
                IsLocalExt4(parentPath, parent)) || !ParentStillNamed(parentPath, parent) ||
                UnixFiles.StatChild(parent, originalLeaf) is not null)
                return new(false, "The original destination name changed; retained cleanup needs review.", quarantinePath);
            using var quarantine = OpenHeldLeaf(parent, quarantineLeaf, directory: true);
            if (!PrivateDirectoryStillNamed(parent, quarantine, quarantineLeaf))
                return new(false, "The private cleanup directory changed.", quarantinePath);
            using var file = OpenHeldLeaf(quarantine, "artifact");
            if (!MatchesReceipt(quarantine, file, "artifact", review.Receipt, out long length) ||
                length != review.ObservedLength || length >= review.Receipt.ExpectedLength ||
                !PrivateDirectoryStillNamed(parent, quarantine, quarantineLeaf))
                return new(false, "The retained artifact changed before removal.", quarantinePath);
            if (UnlinkAtCleanup(checked((int)quarantine.DangerousGetHandle()), "artifact", 0) != 0)
                return new(false, "The retained artifact could not be removed.", quarantinePath);
            SyncDirectory(quarantine);
            if (UnlinkAtCleanup(checked((int)parent.DangerousGetHandle()), quarantineLeaf, 0x200) != 0)
                return new(false, "The artifact was removed, but the cleanup directory needs review.", quarantinePath);
            SyncDirectory(parent);
            Append(new JsonObject { ["t"] = "copy-cleanup-result", ["v"] = 1,
                ["path"] = path, ["quarantine"] = quarantinePath, ["outcome"] = "removed" }, journal);
            return new(true, "The retained incomplete artifact was removed; the interrupted journal remains for review.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return new(false, "Retained cleanup was refused: " + ex.Message, quarantinePath); }
    }

    private static bool PendingIntentMatches(JournalRecord record, CopyCleanupPending pending)
        => record.Type == "copy-cleanup-intent" && record.Node["v"] is JsonValue version &&
            version.TryGetValue<int>(out int value) && value == 1 &&
            record.Get("path") == pending.Artifact && record.Get("quarantine") == pending.Quarantine &&
            record.Get("identity") == pending.Identity && record.Get("birth") == pending.BirthStamp;

    private static bool TryPendingLocation(string artifact, string quarantine, out string parentPath,
        out string originalLeaf, out string quarantineLeaf)
    {
        parentPath = Path.GetDirectoryName(artifact) ?? string.Empty;
        originalLeaf = Path.GetFileName(artifact);
        quarantineLeaf = Path.GetFileName(Path.GetDirectoryName(quarantine)) ?? string.Empty;
        const string prefix = ".filecat-cleanup-";
        return Path.IsPathFullyQualified(artifact) && !PathUtil.HasAmbiguousUnixName(artifact) &&
            originalLeaf.Length > 0 && originalLeaf is not "." and not ".." &&
            Path.GetFileName(quarantine) == "artifact" &&
            Path.GetDirectoryName(Path.GetDirectoryName(quarantine)) == parentPath &&
            quarantineLeaf.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(quarantineLeaf[prefix.Length..], "N", out _);
    }

    private static bool PrivateDirectoryStillNamed(SafeFileHandle parent, SafeFileHandle quarantine, string leaf)
    {
        var facts = UnixFiles.Stat(quarantine);
        return facts is { IsDirectory: true, Mode: var mode } && (mode & 0x3f) == 0 &&
            UnixFiles.LinuxMountId(quarantine) == UnixFiles.LinuxMountId(parent) &&
            UnixFiles.StatChild(parent, leaf)?.Identity == facts.Value.Identity &&
            ChildOnSameBtrfsSubvolume(parent, quarantine, leaf);
    }
}
