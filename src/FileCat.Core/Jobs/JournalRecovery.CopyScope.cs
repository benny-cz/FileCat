using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Jobs;

public static partial class JournalRecovery
{
    /// <summary>The held begin record must still describe the job that the person inspected.</summary>
    private static bool ReviewedCopyBeginMatchesJob(JournalRecord? begin, InterruptedJob job)
    {
        // l10n: stored-form (both sides are the title in the journal)
        if (begin is null || begin.Get("id") != job.JournalId || begin.Get("kind") != nameof(JobKind.Copy) ||
            begin.Get("title") != job.Title || begin.Get("dest") != job.Destination ||
            begin.Node["sourceCount"] is not JsonValue count ||
            !count.TryGetValue<int>(out int sourceCount) || sourceCount != job.SourceCount ||
            begin.Node["sources"] is not JsonArray sources || sources.Count != job.Sources.Count)
            return false;
        for (int i = 0; i < sources.Count; i++)
            if (sources[i] is not JsonValue source || !source.TryGetValue<string>(out string? path) ||
                path != job.Sources[i]) return false;
        return true;
    }

    /// <summary>One v2 Linux receipt is usable only inside the recorded source and target mapping.</summary>
    private static bool LinuxReceiptWithinJob(InterruptedJob job, CopyArtifactReceipt receipt,
        IReadOnlyList<string>? verifiedSources = null)
    {
        IReadOnlyList<string> sources = verifiedSources ?? job.Sources;
        if (job.JournalId is not { Length: 32 } ||
            job.SourceCount is <= 0 or > JobJournal.ManifestLimit || sources.Count != job.SourceCount ||
            !sources.Take(job.Sources.Count).SequenceEqual(job.Sources, StringComparer.Ordinal) ||
            RecoverableTransferIntent.LocalDestination(job.Destination) is not { } destination ||
            !RecoverableTransferIntent.ValidPath(receipt.Source) ||
            !RecoverableTransferIntent.ValidPath(receipt.Destination) ||
            receipt.Artifact != receipt.Destination ||
            PathUtil.HasAmbiguousUnixName(receipt.Source) ||
            PathUtil.HasAmbiguousUnixName(receipt.Destination)) return false;
        try
        {
            if (Path.GetFullPath(receipt.Source) != receipt.Source ||
                Path.GetFullPath(receipt.Destination) != receipt.Destination ||
                Path.GetFullPath(destination.Path) != destination.Path) return false;
            return sources.Any(root => root == receipt.Source ||
                LinuxChildOf(root, receipt.Source) &&
                UnixFiles.Stat(root) is { IsDirectory: true, IsLink: false }) &&
                LinuxChildOf(destination.Path, receipt.Destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private static bool LinuxChildOf(string parent, string path)
    {
        string relative = Path.GetRelativePath(parent, path);
        return relative is not "." and not ".." &&
            !relative.StartsWith("../", StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }
}
