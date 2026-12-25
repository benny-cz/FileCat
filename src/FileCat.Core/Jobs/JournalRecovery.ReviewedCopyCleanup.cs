using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>One observed, incomplete direct artifact. Approval is only for this exact size and receipt.</summary>
public sealed record DirectCopyCleanupReview(CopyArtifactReceipt Receipt, long ObservedLength);

public sealed record DirectCopyCleanupResult(bool Removed, LocalizedText Message, string? RetainedPath = null);

public static partial class JournalRecovery
{
    /// <summary>The private folder in which a reviewed leftover is deleted (a number follows), and the leftover's name there.</summary>
    [Technical]
    private const string CleanupFolderPrefix = ".filecat-cleanup-", CleanupLeaf = "artifact";

    /// <summary>Preview an incomplete recorded artifact; deletion still needs a fresh native claim.</summary>
    public static DirectCopyCleanupReview? ReviewDirectCopyCleanup(InterruptedJob job, CopyArtifactReceipt receipt)
        => ReviewDirectCopyCleanup(job, receipt, null);

    private static DirectCopyCleanupReview? ReviewDirectCopyCleanup(InterruptedJob job,
        CopyArtifactReceipt receipt, IReadOnlyList<string>? verifiedSources, bool guardedBtrfs = false)
    {
        if (job.Kind != nameof(JobKind.Copy) || !job.IsReviewedLocalCopy ||
            job.CopyArtifactsCut || job.CopyReceiptsInvalid || !job.CopyArtifacts.Contains(receipt) ||
            job.CopyCleanupPending.Any(pending => pending.Artifact == receipt.Artifact)) return null;
        if (OperatingSystem.IsWindows())
            return WindowsReceiptWithinJob(job, receipt, verifiedSources) &&
                WindowsCopyArtifactObservation.ReviewIncomplete(receipt) is { } length
                ? new(receipt, length) : null;
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            ProcessAuthority.IsElevatedOrRoot ||
            receipt.BirthStamp is not { Length: 24 } || receipt.ExpectedLength is not > 0 ||
            receipt.Artifact != receipt.Destination || !Path.IsPathFullyQualified(receipt.Artifact) ||
            PathUtil.HasAmbiguousUnixName(receipt.Artifact) ||
            !LinuxReceiptWithinJob(job, receipt, verifiedSources)) return null;
        try
        {
            string parentPath = Path.GetDirectoryName(receipt.Artifact)!;
            string leaf = Path.GetFileName(receipt.Artifact);
            if (leaf.Length == 0 || leaf is "." or ".." || leaf.Contains('/')) return null;
            using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            if (!(guardedBtrfs ? LinuxGuardedStateVolume.Matches(parentPath, parent) :
                IsLocalExt4(parentPath, parent))) return null;
            using var file = OpenHeldLeaf(parent, leaf);
            if (!MatchesReceipt(parent, file, leaf, receipt, out long length) ||
                length >= receipt.ExpectedLength || !ParentStillNamed(parentPath, parent)) return null;
            return new(receipt, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return null; }
    }

    /// <summary>
    /// After explicit approval, claim the unfinished journal, bind the same inode again, then move its name into
    /// a freshly created mode-0700 directory before unlinking it. A substituted name is restored with NOREPLACE
    /// where possible and otherwise retained at the journaled quarantine path. The journal always remains open.
    /// </summary>
    public static DirectCopyCleanupResult DeleteReviewedDirectCopy(InterruptedJob job, DirectCopyCleanupReview review,
        Action? beforeRetireForTest = null, Action? afterRetireForTest = null)
        => DeleteReviewedDirectCopyCore(job, review, null, beforeRetireForTest, afterRetireForTest);

    private static DirectCopyCleanupResult DeleteReviewedDirectCopyCore(InterruptedJob job, DirectCopyCleanupReview review,
        FileStream? ownedJournal, Action? beforeRetireForTest = null, Action? afterRetireForTest = null,
        IWindowsCopyArtifactRetirement? windowsRetirement = null,
        IReadOnlyList<string>? verifiedSources = null, bool guardedBtrfs = false)
    {
        if (OperatingSystem.IsWindows())
            return DeleteReviewedWindowsCopyCore(job, review, ownedJournal, windowsRetirement,
                verifiedSources);
        if (ReviewDirectCopyCleanup(job, review.Receipt, verifiedSources, guardedBtrfs) is not { } current ||
            current.ObservedLength != review.ObservedLength)
            return new(false, JobsMsg.ArtifactChangedSinceCleanupReviewNothingText);
        string path = review.Receipt.Artifact;
        string parentPath = Path.GetDirectoryName(path)!;
        string leaf = Path.GetFileName(path);
        string quarantineLeaf = CleanupFolderPrefix + Guid.NewGuid().ToString("N");
        string quarantinePath = Path.Join(parentPath, quarantineLeaf, CleanupLeaf);
        try
        {
            // FileShare.None and flock both matter: the first excludes a .NET job writer, the second is checked
            // by recovery scanners and other Unix processes. This action never reopens a pathname for appending.
            using var openedJournal = ownedJournal is null
                ? new FileStream(job.JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
            FileStream journal = ownedJournal ?? openedJournal!;
            if (FlockCleanup(checked((int)journal.SafeFileHandle.DangerousGetHandle()), 2 | 4) != 0 ||
                UnixFiles.Stat(job.JournalPath) is not { IsRegular: true } namedJournal ||
                UnixFiles.Stat(journal.SafeFileHandle)?.Identity != namedJournal.Identity ||
                !(guardedBtrfs ? LinuxGuardedStateVolume.Matches(job.JournalPath, journal.SafeFileHandle) :
                    IsLocalExt4(job.JournalPath, journal.SafeFileHandle)) ||
                journal.Length is <= 0 or > 64L * 1024 * 1024)
                return new(false, JobsMsg.InterruptedJournalCannotClaimedSafelyText);
            var records = JobJournal.ReadHeldRecords(journal, out bool damaged);
            if (damaged || records.Count(record => record.Type == "begin") != 1 ||
                !ReviewedCopyBeginMatchesJob(records.First(record => record.Type == "begin"), job) ||
                records.Any(record => record.Type == "end" ||
                    record.Type == "copy-cleanup-intent" && record.Get("path") == path) ||
                records.Count(record => ReceiptMatches(record, review.Receipt)) != 1)
                return new(false, JobsMsg.JournalHasChangedDamagedCompletedPendingText);

            using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
            if (!(guardedBtrfs ? LinuxGuardedStateVolume.Matches(parentPath, parent) :
                IsLocalExt4(parentPath, parent)) || !ParentStillNamed(parentPath, parent))
                return new(false, JobsMsg.ArtifactsLocalParentChangedText);
            using var held = OpenHeldLeaf(parent, leaf);
            if (!MatchesReceipt(parent, held, leaf, review.Receipt, out long length) ||
                length != review.ObservedLength || length >= review.Receipt.ExpectedLength)
                return new(false, JobsMsg.ArtifactChangedBeforeCleanupNothingRemovedText);
            int parentFd = checked((int)parent.DangerousGetHandle());
            Append(new JsonObject { ["t"] = "copy-cleanup-intent", ["v"] = 1,
                ["path"] = path, ["quarantine"] = quarantinePath,
                ["identity"] = review.Receipt.Identity, ["birth"] = review.Receipt.BirthStamp }, journal);
            if (MkdirAtCleanup(parentFd, quarantineLeaf, 0x1c0) != 0)
                return new(false, JobsMsg.PrivateCleanupDirectoryCouldNotCreatedText);
            using var quarantine = OpenHeldLeaf(parent, quarantineLeaf, directory: true);
            if (UnixFiles.Stat(quarantine) is not { IsDirectory: true, Mode: var mode } ||
                (mode & 0x3f) != 0 || UnixFiles.LinuxMountId(quarantine) != UnixFiles.LinuxMountId(parent) ||
                !ChildOnSameBtrfsSubvolume(parent, quarantine, quarantineLeaf))
                return new(false, JobsMsg.PrivateCleanupDirectoryCouldNotBoundText, quarantinePath);
            SyncDirectory(parent);
            if (!MatchesReceipt(parent, held, leaf, review.Receipt, out length) ||
                length != review.ObservedLength || !ParentStillNamed(parentPath, parent))
                return new(false, JobsMsg.ArtifactChangedBeforeRetirementReviewJournalText, quarantinePath);
            beforeRetireForTest?.Invoke();
            if (RenameAt2Cleanup(parentFd, leaf, checked((int)quarantine.DangerousGetHandle()), CleanupLeaf, 1) != 0)
            {
                if (UnlinkAtCleanup(parentFd, quarantineLeaf, 0x200) == 0)
                {
                    SyncDirectory(parent);
                    Append(new JsonObject { ["t"] = "copy-cleanup-result", ["v"] = 1,
                        ["path"] = path, ["quarantine"] = quarantinePath, ["outcome"] = "refused" }, journal);
                }
                return new(false, JobsMsg.ArtifactCouldNotRetiredWithoutReplacementText);
            }
            try
            {
                afterRetireForTest?.Invoke();
#if FILECAT_TEST_HOOKS
                // Private Release-test-only crash boundary. The retirement intent is durable and the original
                // name has been moved, but the private inode has not been unlinked.
                if (Environment.GetEnvironmentVariable("FILECAT_COPY_CLEANUP_AFTER_RETIRE_BARRIER") is { Length: > 0 } release)
                {
                    File.WriteAllText(release + ".ready", string.Empty);
                    while (!File.Exists(release)) Thread.Sleep(10);
                }
#endif
                if (!MatchesReceipt(quarantine, held, CleanupLeaf, review.Receipt, out length) ||
                    length != review.ObservedLength || UnixFiles.StatChild(parent, leaf) is not null ||
                    !ParentStillNamed(parentPath, parent))
                {
                    bool restored = RenameAt2Cleanup(checked((int)quarantine.DangerousGetHandle()), CleanupLeaf,
                        parentFd, leaf, 1) == 0;
                    if (restored && UnlinkAtCleanup(parentFd, quarantineLeaf, 0x200) == 0)
                    {
                        SyncDirectory(parent);
                        Append(new JsonObject { ["t"] = "copy-cleanup-result", ["v"] = 1,
                            ["path"] = path, ["quarantine"] = quarantinePath, ["outcome"] = "restored" }, journal);
                        return new(false, JobsMsg.NameChangedAtRetirementCapturedObjectText);
                    }
                    SyncDirectory(parent);
                    return new(false, JobsMsg.NameChangedAtRetirementInspectRetainedText,
                        quarantinePath);
                }
                // The private directory was created by this claimant, is owner-only and is held by descriptor.
                // No lookup in the user-visible destination occurs after this point.
                if (UnlinkAtCleanup(checked((int)quarantine.DangerousGetHandle()), CleanupLeaf, 0) != 0)
                    return new(false, JobsMsg.RecordedArtifactRetainedPrivateCleanupDirectoryText, quarantinePath);
                SyncDirectory(quarantine);
                if (UnlinkAtCleanup(parentFd, quarantineLeaf, 0x200) != 0)
                    return new(false, JobsMsg.ArtifactRemovedButCleanupDirectoryNeedsText, quarantinePath);
                SyncDirectory(parent);
                Append(new JsonObject { ["t"] = "copy-cleanup-result", ["v"] = 1,
                    ["path"] = path, ["quarantine"] = quarantinePath, ["outcome"] = "removed" }, journal);
                return new(true, JobsMsg.ReviewedIncompleteArtifactRemovedInterruptedText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, JobsMsg.RetirementUncertainDetailText(ErrorText.ForPeople(ex)), quarantinePath); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return new(false, JobsMsg.CleanupRefusedDetailText(ErrorText.ForPeople(ex))); }
    }

    private static bool ReceiptMatches(JournalRecord record, CopyArtifactReceipt receipt)
        => record.Type == "copy-artifact" && record.Node["v"] is JsonValue version &&
            version.TryGetValue<int>(out int value) && value == 2 &&
            record.Get("src") == receipt.Source && record.Get("dst") == receipt.Destination &&
            record.Get("path") == receipt.Artifact && record.Get("identity") == receipt.Identity &&
            record.Get("birth") == receipt.BirthStamp && record.Node["length"] is JsonValue length &&
            length.TryGetValue<long>(out long expected) && expected == receipt.ExpectedLength;

    private static bool MatchesReceipt(SafeFileHandle parent, SafeFileHandle file, string leaf,
        CopyArtifactReceipt receipt, out long length)
    {
        length = -1;
        var facts = UnixFiles.Stat(file);
        if (facts is not { IsRegular: true, LinkCount: 1 } actual ||
            actual.Identity.ToString() != receipt.Identity ||
            UnixFiles.LinuxBirthStamp(file) != receipt.BirthStamp ||
            UnixFiles.LinuxMountId(file) != UnixFiles.LinuxMountId(parent) ||
            UnixFiles.StatChild(parent, leaf)?.Identity != actual.Identity ||
            !ChildOnSameBtrfsSubvolume(parent, file, leaf))
            return false;
        length = actual.Size;
        return true;
    }

    private static bool ParentStillNamed(string path, SafeFileHandle held)
    {
        using var fresh = LinuxCopyArtifact.OpenAbsoluteDirectory(path);
        return UnixFiles.Stat(fresh)?.Identity == UnixFiles.Stat(held)?.Identity &&
            UnixFiles.LinuxMountId(fresh) == UnixFiles.LinuxMountId(held) &&
            (UnixFiles.BtrfsBinding(held) is not { } binding ||
             UnixFiles.BtrfsBinding(fresh) == binding && UnixFiles.BtrfsBinding(path) == binding);
    }

    private static bool ChildOnSameBtrfsSubvolume(SafeFileHandle parent, SafeFileHandle child, string leaf)
    {
        if (UnixFiles.BtrfsBinding(parent) is not { } parentBinding) return true;
        return UnixFiles.BtrfsBinding(child) is { } childBinding &&
            childBinding.MountId == parentBinding.MountId &&
            childBinding.SubvolumeId == parentBinding.SubvolumeId &&
            childBinding.Device == parentBinding.Device &&
            UnixFiles.BtrfsBindingChild(parent, leaf) == childBinding;
    }

    private static SafeFileHandle OpenHeldLeaf(SafeFileHandle parent, string leaf, bool directory = false)
    {
        int flags = 0x200000 | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec;
        if (directory) flags |= LinuxOpenFlags.Current.Directory;
        int fd = OpenAtCleanup(checked((int)parent.DangerousGetHandle()), leaf, flags, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.CopyArtifactCouldNotOpenedWithout, Marshal.GetLastPInvokeError()), JobsMsg.CopyArtifactCouldNotOpenedWithoutText);
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private static unsafe bool IsExt4(SafeFileHandle directory)
    {
        byte* filesystem = stackalloc byte[256];
        new Span<byte>(filesystem, 256).Clear();
        return FStatFsCleanup(directory, filesystem) == 0 && *(nint*)filesystem == 0xef53;
    }

    private static void SyncDirectory(SafeFileHandle held)
    {
        int fd = OpenAtCleanup(checked((int)held.DangerousGetHandle()), ".",
            LinuxOpenFlags.Current.Directory | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.CleanupDirectoryCouldNotOpenedSync, Marshal.GetLastPInvokeError()), JobsMsg.CleanupDirectoryCouldNotOpenedSyncText);
        using var sync = new SafeFileHandle(fd, ownsHandle: true);
        if (UnixFiles.Stat(sync)?.Identity != UnixFiles.Stat(held)?.Identity ||
            UnixFiles.BtrfsBinding(held) is { } binding && UnixFiles.BtrfsBinding(sync) != binding)
            throw Fault.New<IOException>(JobsMsg.CleanupDirectoryChangedBeforeSyncText);
        UnixArchiveNative.SyncDirectory(sync);
    }

    private static void Append(JsonObject record, FileStream held)
    {
        held.Position = held.Length;
        held.Write(Encoding.UTF8.GetBytes(Line(record)));
        held.Flush(flushToDisk: true);
    }

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FlockCleanup(int fd, int operation);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtCleanup(int directory, string leaf, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAtCleanup(int directory, string leaf, uint mode);
    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAt2Cleanup(int oldDirectory, string oldName, int newDirectory, string newName, uint flags);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAtCleanup(int directory, string leaf, int flags);
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static unsafe partial int FStatFsCleanup(SafeFileHandle handle, byte* buffer);
}
