using FileCat.Core.FileSystem;
using System.Text.Json.Nodes;

namespace FileCat.Core.Jobs;

public static partial class JournalRecovery
{
    /// <summary>A receipt alone cannot authorize deleting an arbitrary same-byte file named in a journal.</summary>
    private static bool WindowsReceiptWithinJob(InterruptedJob job, CopyArtifactReceipt receipt,
        IReadOnlyList<string>? verifiedSources = null)
    {
        // A large selection needs the complete manifest held by the cleanup claim. Public read-only observation
        // cannot turn a pathname reopen into deletion authority.
        IReadOnlyList<string> sources = verifiedSources ?? job.Sources;
        if (job.JournalId is not { Length: 32 } id ||
            job.SourceCount is <= 0 or > JobJournal.ManifestLimit || sources.Count != job.SourceCount ||
            !sources.Take(job.Sources.Count).SequenceEqual(job.Sources, StringComparer.Ordinal) ||
            RecoverableTransferIntent.LocalDestination(job.Destination) is not { } destination ||
            !RecoverableTransferIntent.ValidPath(receipt.Source) ||
            !RecoverableTransferIntent.ValidPath(receipt.Destination) ||
            !RecoverableTransferIntent.ValidPath(receipt.Artifact)) return false;
        if (!sources.Any(root => PathUtil.SafetyComparer.Equals(root, receipt.Source) ||
            WindowsChildOf(root, receipt.Source) && Directory.Exists(root)) ||
            !(PathUtil.SafetyComparer.Equals(destination.Path, receipt.Destination) ||
              WindowsChildOf(destination.Path, receipt.Destination))) return false;
        if (PathUtil.SafetyComparer.Equals(receipt.Artifact, receipt.Destination)) return true;
        if (!PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(receipt.Artifact),
                Path.GetDirectoryName(receipt.Destination))) return false;
        string leaf = Path.GetFileName(receipt.Artifact);
        string prefix = StagedPrefix + id[..8] + "-";
        return leaf.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            leaf.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(leaf.AsSpan(prefix.Length, leaf.Length - prefix.Length - 4), out int number) && number > 0;
    }

    private static bool WindowsChildOf(string parent, string path)
    {
        try
        {
            string relative = Path.GetRelativePath(parent, path);
            return relative is not "." and not ".." && !relative.StartsWith("..\\", StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Retire one incomplete v3 output only while the account owner and exact journal are held.</summary>
    private static DirectCopyCleanupResult DeleteReviewedWindowsCopyCore(InterruptedJob job,
        DirectCopyCleanupReview review, FileStream? ownedJournal, IWindowsCopyArtifactRetirement? retirement,
        IReadOnlyList<string>? verifiedSources)
    {
        if (retirement is null || ownedJournal is null)
            return new(false, "Windows copy cleanup requires a native file adapter and claimed account journal.");
        if (ReviewDirectCopyCleanup(job, review.Receipt, verifiedSources) is not { } current || current != review)
            return new(false, "The artifact changed since cleanup review; nothing was removed.");
        string path = review.Receipt.Artifact;
        try
        {
            PathUtil.RequireOrdinaryWindowsPath(job.JournalPath, allowMissing: false);
            if (!VerifyOrdinaryClaim(job.JournalPath, ownedJournal))
                return new(false, "The interrupted journal cannot be claimed safely.");
            var records = JobJournal.ReadHeldRecords(ownedJournal, out bool damaged);
            var begin = records.FirstOrDefault(record => record.Type == "begin");
            if (damaged || job.JournalId is null || records.Count(record => record.Type == "begin") != 1 ||
                !ReviewedCopyBeginMatchesJob(begin, job) ||
                records.Any(record => record.Type == "end" ||
                    record.Type == "copy-cleanup-intent" && record.Get("path") == path) ||
                records.Count(record => WindowsReceiptMatches(record, review.Receipt)) != 1)
                return new(false, "The journal has a changed, damaged, completed, or pending cleanup record.");

            bool intentRecorded = false;
            var result = retirement.RetireIncomplete(review.Receipt, review.ObservedLength, () =>
            {
                Append(new JsonObject
                {
                    ["t"] = "copy-cleanup-intent", ["v"] = 3,
                    ["path"] = path, ["quarantine"] = path,
                    ["identity"] = review.Receipt.Identity, ["birth"] = review.Receipt.BirthStamp,
                }, ownedJournal);
                intentRecorded = true;
            }, CancellationToken.None);
            if (!result.Removed) return result;
            if (!intentRecorded)
                return new(false, "Native cleanup returned without a durable deletion intent; inspect the artifact and journal.", path);
            try
            {
                Append(new JsonObject
                {
                    ["t"] = "copy-cleanup-result", ["v"] = 1,
                    ["path"] = path, ["quarantine"] = path, ["outcome"] = "removed",
                }, ownedJournal);
                return new(true, "The exact incomplete Windows copy output was removed; the interrupted journal remains for review.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(true, "The artifact was removed, but the cleanup result could not be recorded: " + ex.Message,
                    path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException)
        { return new(false, "Cleanup was refused: " + ex.Message, path); }
    }

    private static bool WindowsReceiptMatches(JournalRecord record, CopyArtifactReceipt receipt)
        => record.Type == "copy-artifact" && record.Node["v"] is JsonValue version &&
            version.TryGetValue<int>(out int value) && value == 3 &&
            record.Get("src") == receipt.Source && record.Get("dst") == receipt.Destination &&
            record.Get("path") == receipt.Artifact && record.Get("identity") == receipt.Identity &&
            record.Get("birth") == receipt.BirthStamp && record.Node["length"] is JsonValue length &&
            length.TryGetValue<long>(out long expected) && expected == receipt.ExpectedLength;

    /// <summary>Retry a durable Windows cleanup intent only while its original artifact is still exactly claimed.</summary>
    private static DirectCopyCleanupResult FinishPendingWindowsCopyCore(InterruptedJob job,
        PendingDirectCopyCleanupReview review, FileStream? ownedJournal, IWindowsCopyArtifactRetirement? retirement,
        IReadOnlyList<string>? verifiedSources)
    {
        string path = review.Receipt.Artifact;
        if (retirement is null || ownedJournal is null)
            return new(false, "Windows pending cleanup requires a native file adapter and claimed account journal.");
        if (ReviewPendingDirectCopyCleanup(job, review.Receipt, verifiedSources) is not { } current || current != review)
            return new(false, "The pending artifact changed since review; nothing was removed.", path);
        try
        {
            PathUtil.RequireOrdinaryWindowsPath(job.JournalPath, allowMissing: false);
            if (!VerifyOrdinaryClaim(job.JournalPath, ownedJournal))
                return new(false, "The interrupted journal cannot be claimed safely.", path);
            var records = JobJournal.ReadHeldRecords(ownedJournal, out bool damaged);
            var begin = records.FirstOrDefault(record => record.Type == "begin");
            if (damaged || job.JournalId is null || records.Count(record => record.Type == "begin") != 1 ||
                !ReviewedCopyBeginMatchesJob(begin, job) ||
                records.Any(record => record.Type == "end" ||
                    record.Type == "copy-cleanup-result" && record.Get("path") == path) ||
                records.Count(record => WindowsReceiptMatches(record, review.Receipt)) != 1 ||
                records.Count(record => WindowsPendingIntentMatches(record, review.Pending)) != 1)
                return new(false, "The pending cleanup journal changed or was resolved.", path);
            var result = retirement.RetireIncomplete(review.Receipt, review.ObservedLength,
                static () => { }, CancellationToken.None);
            if (!result.Removed) return result;
            try
            {
                Append(new JsonObject
                {
                    ["t"] = "copy-cleanup-result", ["v"] = 1,
                    ["path"] = path, ["quarantine"] = path, ["outcome"] = "removed",
                }, ownedJournal);
                return new(true, "The pending incomplete Windows output was removed; the journal remains for review.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(true, "The pending output was removed, but its result was not recorded: " + ex.Message, path); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException)
        { return new(false, "Pending cleanup was refused: " + ex.Message, path); }
    }

    private static bool WindowsPendingIntentMatches(JournalRecord record, CopyCleanupPending pending)
        => record.Type == "copy-cleanup-intent" && record.Node["v"] is JsonValue version &&
            version.TryGetValue<int>(out int value) && value == 3 &&
            record.Get("path") == pending.Artifact && record.Get("quarantine") == pending.Quarantine &&
            record.Get("identity") == pending.Identity && record.Get("birth") == pending.BirthStamp;
}
