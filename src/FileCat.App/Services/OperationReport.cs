using System.Text;
using System.Text.Json;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;

namespace FileCat.App.Services;

/// <summary>Bounded ordinary-job report. Paths and reasons use JSON strings so hidden characters remain exact.</summary>
internal static partial class OperationReport
{
    internal const int ClipboardCharacterLimit = 4 * 1024 * 1024;
    internal const int ReadBatch = 256;

    internal sealed record Snapshot(Job Job, DateTime CapturedUtc, JobState State, JobIssueTotals Issues,
        JobCommandResultTotals CommandResults,
        long ItemsDone, long ItemsSkipped, long ItemsFailed, long ItemsTotal, bool TotalsFinal,
        long DataBytesProcessed, TimeSpan ElapsedSinceStart)
    {
        internal StorageResultSnapshot? Storage { get; init; }
        internal IReadOnlyList<PermissionResult> Permissions { get; init; } = [];
        internal string[] StorageRootPaths { get; init; } = [];
    }

    internal static Snapshot Capture(Job job) => new(job, DateTime.UtcNow, job.State, job.IssueTotals, job.CommandResultTotals,
        job.ItemsDone, job.ItemsSkipped, job.ItemsFailed, job.ItemsTotal, job.TotalsFinal,
        job.DataBytesProcessed, job.ElapsedSinceStart)
    {
        Storage = job.StorageResult,
        Permissions = job.PermissionResults,
        StorageRootPaths = job.Kind == JobKind.StorageTransform ? job.Request.Sources.Select(s => s.Parent.Path.TrimEnd('\\') + "\\" + s.Name).ToArray() : [],
    };

    internal static string? ForClipboard(Snapshot snapshot, int maximumCharacters = ClipboardCharacterLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCharacters);
        var text = new StringBuilder();
        using var writer = new StringWriter(text);
        try
        {
            Write(writer, snapshot, CancellationToken.None, maximumCharacters);
            return text.ToString();
        }
        catch (ReportTooLargeException) { return null; }
    }

    internal static void Write(TextWriter writer, Snapshot snapshot, CancellationToken cancellationToken,
        int maximumCharacters = int.MaxValue)
    {
        void Line(string value = "")
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteLine(value);
            if (writer is StringWriter s && s.GetStringBuilder().Length > maximumCharacters)
                throw new ReportTooLargeException();
        }

        if (snapshot.Job.Kind == JobKind.StorageTransform)
        {
            WriteStorage(snapshot, Line, cancellationToken);
            return;
        }
        if (snapshot.Job.Kind == JobKind.Permissions)
        {
            PermissionOperationReport.Write(snapshot.State, snapshot.Job.PermissionReviewScope, snapshot.Job.Request.Sources.Count,
                snapshot.Permissions, Line, snapshot.Job.ReviewedTreeSummary, snapshot.Job.PermissionTreeTemplate, snapshot.Job.PermissionUsesServerPath);
            return;
        }
        Line("FileCat operation report");
        Line("Title: " + Quoted(snapshot.Job.Title));
        Line("Captured (UTC): " + snapshot.CapturedUtc.ToString("O"));
        Line("State: " + snapshot.State.Describe());
        Line("Requested action: " + snapshot.Job.Kind);
        Line("Destination: " + (snapshot.Job.Request.Destination is { } destination ? Quoted(destination.ToString()) : "none"));
        Line($"Items: {Count(snapshot.ItemsDone)} done; {Count(snapshot.ItemsSkipped)} skipped; {Count(snapshot.ItemsFailed)} failed; " +
             (snapshot.TotalsFinal ? $"{Count(snapshot.ItemsTotal)} planned" : "total scope was still being counted"));
        Line($"Actual data processed: {Count(snapshot.DataBytesProcessed)} bytes (copy/write and verification reads; excludes skipped bytes and same-volume rename credit)");
        string? average = Formatters.AverageDataRate(snapshot.DataBytesProcessed, snapshot.ElapsedSinceStart);
        Line("Average transfer speed" + (snapshot.State.IsFinished() ? "" : " so far") + ": " +
             (average ?? (snapshot.DataBytesProcessed == 0 ? "not applicable (no actual data processed)" : "unavailable (no elapsed run time)")) +
             " (actual data processed over elapsed run time, including pauses, decisions and verification)");
        WriteIssueTotals(snapshot, Line);
        Line("Quoted paths and reasons use JSON escaping; decoding the quoted value recovers the exact text.");

        if (snapshot.Job.Kind == JobKind.ApplyCommand)
        {
            Line($"Command results: first {Count(snapshot.CommandResults.Retained)} retained; " +
                 $"{Count(snapshot.CommandResults.Omitted)} omitted after the {Job.CommandResultLimit}-result limit");
            Line($"Text output is a bounded tail of at most {Count(JobCommandResult.StreamTailCharacterLimit)} characters per stream and item; it is not a complete log.");
            int commandWritten = 0;
            while (commandWritten < snapshot.CommandResults.Retained)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = snapshot.Job.ReadCommandResults(commandWritten,
                    Math.Min(ReadBatch, snapshot.CommandResults.Retained - commandWritten));
                if (batch.Count == 0) break;
                foreach (var result in batch)
                {
                    Line();
                    Line($"Command [{Count(commandWritten + 1)}]: " +
                         (result.ExitCode is { } code ? $"exit code {code}" : "not started or no exit code"));
                    Line("Path: " + Quoted(result.Path));
                    Line("Standard output" + (result.StandardOutputTruncated ? " (earlier text omitted)" : "") +
                         ": " + (result.StandardOutputTail.Length == 0 ? "none" : Quoted(result.StandardOutputTail)));
                    Line("Standard error" + (result.StandardErrorTruncated ? " (earlier text omitted)" : "") +
                         ": " + (result.StandardErrorTail.Length == 0 ? "none" : Quoted(result.StandardErrorTail)));
                    if (result.OutputIncomplete) Line("Output collection: incomplete after the process exited; a descendant kept a pipe open.");
                    commandWritten++;
                }
            }
            if (commandWritten != snapshot.CommandResults.Retained)
                Line($"Report warning: only {Count(commandWritten)} of {Count(snapshot.CommandResults.Retained)} retained command results were readable at export time.");
        }

        WriteIssueDetails(snapshot, Line, snapshot.Job.Kind.ToString(), cancellationToken);
    }

    private static void WriteIssueTotals(Snapshot snapshot, Action<string> line)
    {
        line($"Issues: {Count(snapshot.Issues.Total)} total; {Count(snapshot.Issues.Info)} info; {Count(snapshot.Issues.Warning)} warnings; {Count(snapshot.Issues.Error)} errors");
        line($"Details: first {Count(snapshot.Issues.Retained)} retained; {Count(snapshot.Issues.Omitted)} omitted after the retention limit");
    }

    /// <summary>The captured count of retained issues, each read from the job in bounded batches.</summary>
    private static void WriteIssueDetails(Snapshot snapshot, Action<string> line, string requestedAction, CancellationToken cancellationToken)
    {
        int written = 0;
        while (written < snapshot.Issues.Retained)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = snapshot.Job.ReadIssues(written, Math.Min(ReadBatch, snapshot.Issues.Retained - written));
            if (batch.Count == 0) break;
            foreach (var issue in batch)
            {
                line("");
                line($"[{Count(written + 1)}] {issue.Severity} · {issue.Outcome}");
                line("Path: " + Quoted(issue.Path));
                line("Source: " + (issue.SourcePath is { } source ? Quoted(source) : "not established by this issue"));
                if (issue.SourcePath is not null) line("Source location: " + LocationKind(issue.SourceIsLocal));
                line("Target: " + (issue.TargetPath is { } target ? Quoted(target) : "not established by this issue"));
                if (issue.TargetPath is not null) line("Target location: " + LocationKind(issue.TargetIsLocal));
                line("Requested action: " + (issue.RequestedAction ?? requestedAction));
                line("Committed effect: " + (issue.CommittedEffect ?? "not established by this issue"));
                line("Source disposition: " + (issue.SourceDisposition ?? "not established by this issue"));
                line("Target disposition: " + (issue.TargetDisposition ?? "not established by this issue"));
                line("Certainty: " + (issue.Certainty ?? "see outcome and reason; no further claim"));
                line("Reason: " + Quoted(issue.Message));
                if (issue.Cause is { } cause) line("Cause: " + Quoted(cause));
                written++;
            }
        }
        if (written != snapshot.Issues.Retained)
            line($"Report warning: only {Count(written)} of {Count(snapshot.Issues.Retained)} retained details were readable at export time.");
    }

    internal static string? SaveAtomic(string destination, Snapshot snapshot, CancellationToken cancellationToken)
        => SaveAtomicCore(destination, snapshot, cancellationToken, () => { });

    private static string? SaveAtomicCore(string destination, Snapshot snapshot, CancellationToken cancellationToken,
        Action checkpoint)
    {
        if (!Path.IsPathFullyQualified(destination)) throw new ArgumentException("A local absolute report path is required.", nameof(destination));
        if (OperatingSystem.IsLinux())
        {
            LinuxReviewedTextOutput.SaveNewLines(destination, writer => Write(writer, snapshot, cancellationToken),
                checkpoint, () => { }, cancellationToken);
            return null;
        }
        string directory = Path.GetDirectoryName(destination)!;
        string temp = Path.Combine(directory, ".filecat-report-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                Write(writer, snapshot, cancellationToken);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows())
                return FileCat.Platform.Windows.WindowsMetadataReportOutput.PublishStaged(destination, temp, cancellationToken);
            File.Move(temp, destination, overwrite: true);
            return null;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Keep account mutation authority through the staged report, publication and stage cleanup.</summary>
    internal static string? SaveAtomic(string destination, Snapshot snapshot, CancellationToken cancellationToken,
        JobManager jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        using var owner = jobs.BeginDirectMutation();
        owner?.Verify();
        string? warning = SaveAtomicCore(destination, snapshot, cancellationToken, () => owner?.Verify());
        owner?.Verify();
        return warning;
    }

    private static string Quoted(string value) => JsonSerializer.Serialize(value);
    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string LocationKind(bool? local) => local switch
    {
        true => "local filesystem",
        false => "non-local provider",
        null => "not established by this issue",
    };

    private sealed class ReportTooLargeException : Exception { }
}
