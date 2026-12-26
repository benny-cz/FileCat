using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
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
            writer.WriteLine(TextDirection.StripIsolates(value));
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
        Line(ReportTextMsg.FileCatOperationReport);
        if (Fmt.LanguageLine() is { } language) Line(language);
        Line(ReportTextMsg.TitleLine(ReportQuotes.Text(snapshot.Job.TitleText)));
        Line(ReportTextMsg.CapturedUtc(snapshot.CapturedUtc.ToString("O", CultureInfo.InvariantCulture)));
        Line(ReportTextMsg.StateLine(snapshot.State.Describe()));
        Line(Fmt.LabelValue(ReportTextMsg.RequestedActionText, snapshot.Job.Kind.DisplayName()));
        Line(snapshot.Job.Request.Destination is { } destination ? ReportTextMsg.DestinationLine(PathValue.Local(destination.ToString())) : ReportTextMsg.DestinationNone);
        Line(Fmt.LabelValue(ReportTextMsg.ItemsText, Fmt.Clauses(ReportTextMsg.ItemsDoneText(snapshot.ItemsDone),
            ReportTextMsg.ItemsSkippedText(snapshot.ItemsSkipped), ReportTextMsg.ItemsFailedText(snapshot.ItemsFailed),
            snapshot.TotalsFinal ? ReportTextMsg.ItemsPlannedText(snapshot.ItemsTotal) : ReportTextMsg.TotalScopeStillBeingCountedText)));
        Line(ReportTextMsg.ActualDataProcessed(snapshot.DataBytesProcessed));
        LocalizedText speed = Formatters.AverageBytesPerSecond(snapshot.DataBytesProcessed, snapshot.ElapsedSinceStart) is { } average
            ? LocalizedText.Of(MessageArg.Rate(average, average: true))
            : snapshot.DataBytesProcessed == 0 ? ReportTextMsg.SpeedNotApplicableText : ReportTextMsg.SpeedUnavailableText;
        Line(snapshot.State.IsFinished() ? ReportTextMsg.AverageTransferSpeedLine(speed) : ReportTextMsg.AverageTransferSpeedSoFarLine(speed));
        WriteIssueTotals(snapshot, Line);
        Line(ReportTextMsg.QuotedPathsAndReasonsUseJsonEscaping);

        if (snapshot.Job.Kind == JobKind.ApplyCommand)
        {
            Line(Fmt.LabelValue(ReportTextMsg.CommandResultsText, Fmt.Clauses(ReportTextMsg.FirstRetainedText(snapshot.CommandResults.Retained),
                ReportTextMsg.OmittedAfterResultLimitText(snapshot.CommandResults.Omitted, Job.CommandResultLimit))));
            Line(ReportTextMsg.TextOutputBoundedTail(JobCommandResult.StreamTailCharacterLimit));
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
                    Line(result.ExitCode is { } code ? ReportTextMsg.CommandExitCode(commandWritten + 1, code) : ReportTextMsg.CommandWithoutExitCode(commandWritten + 1));
                    Line(ReportTextMsg.PathLine(PathValue.Local(result.Path)));
                    Line(Fmt.LabelValue(result.StandardOutputTruncated ? ReportTextMsg.StandardOutputEarlierTextOmittedText : ReportTextMsg.StandardOutputText,
                        Output(result.StandardOutputTail)));
                    Line(Fmt.LabelValue(result.StandardErrorTruncated ? ReportTextMsg.StandardErrorEarlierTextOmittedText : ReportTextMsg.StandardErrorText,
                        Output(result.StandardErrorTail)));
                    if (result.OutputIncomplete) Line(ReportTextMsg.OutputCollectionIncomplete);
                    commandWritten++;
                }
            }
            if (commandWritten != snapshot.CommandResults.Retained)
                Line(ReportTextMsg.OnlySomeCommandResultsReadable(commandWritten, snapshot.CommandResults.Retained));
        }

        WriteIssueDetails(snapshot, Line, snapshot.Job.Kind.DisplayName(), cancellationToken);
    }

    private static LocalizedText Output(string tail) => tail.Length == 0 ? ReportTextMsg.NoOutputText : LocalizedText.Of(MessageArg.Code(ReportQuotes.Code(tail)));

    private static void WriteIssueTotals(Snapshot snapshot, Action<string> line)
    {
        line(Fmt.LabelValue(ReportTextMsg.IssuesText, Fmt.Clauses(ReportTextMsg.IssuesTotalText(snapshot.Issues.Total), ReportTextMsg.IssuesInfoText(snapshot.Issues.Info),
            ReportTextMsg.IssuesWarningsText(snapshot.Issues.Warning), ReportTextMsg.IssuesErrorsText(snapshot.Issues.Error))));
        line(Fmt.LabelValue(ReportTextMsg.DetailsText, Fmt.Clauses(ReportTextMsg.FirstRetainedText(snapshot.Issues.Retained),
            ReportTextMsg.OmittedAfterRetentionLimitText(snapshot.Issues.Omitted))));
    }

    /// <summary>The captured count of retained issues, each read from the job in bounded batches.</summary>
    private static void WriteIssueDetails(Snapshot snapshot, Action<string> line, LocalizedText requestedAction, CancellationToken cancellationToken)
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
                line(ReportTextMsg.IssueHeading(written + 1, issue.Severity.DisplayName(), issue.Outcome.DisplayName()));
                line(ReportTextMsg.PathLine(PathValue.Local(issue.Path)));
                Fact(ReportTextMsg.SourceText, issue.SourcePath is { } source ? ReportQuotes.Path(source) : null);
                if (issue.SourcePath is not null) Fact(ReportTextMsg.SourceLocationText, LocationKind(issue.SourceIsLocal));
                Fact(ReportTextMsg.TargetText, issue.TargetPath is { } target ? ReportQuotes.Path(target) : null);
                if (issue.TargetPath is not null) Fact(ReportTextMsg.TargetLocationText, LocationKind(issue.TargetIsLocal));
                Fact(ReportTextMsg.RequestedActionText, issue.RequestedAction ?? requestedAction);
                Fact(ReportTextMsg.CommittedEffectText, issue.CommittedEffect);
                Fact(ReportTextMsg.SourceDispositionText, issue.SourceDisposition);
                Fact(ReportTextMsg.TargetDispositionText, issue.TargetDisposition);
                Fact(ReportTextMsg.CertaintyText, issue.Certainty ?? ReportTextMsg.SeeOutcomeAndReasonText);
                Fact(ReportTextMsg.ReasonText, ReportQuotes.Text(issue.Message));
                if (issue.Cause is { } cause) Fact(ReportTextMsg.CauseText, LocalizedText.Of(MessageArg.Code(ReportQuotes.Code(cause))));
                written++;
            }
        }
        if (written != snapshot.Issues.Retained)
            line(ReportTextMsg.OnlySomeDetailsReadable(written, snapshot.Issues.Retained));

        void Fact(LocalizedText label, LocalizedText? value) => line(Fmt.LabelValue(label, value ?? ReportTextMsg.NotEstablishedByThisIssueText));
    }

    internal static LocalizedText? SaveAtomic(string destination, Snapshot snapshot, CancellationToken cancellationToken)
        => SaveAtomicCore(destination, snapshot, cancellationToken, () => { });

    private static LocalizedText? SaveAtomicCore(string destination, Snapshot snapshot, CancellationToken cancellationToken,
        Action checkpoint)
    {
        if (!Path.IsPathFullyQualified(destination))
        {
            var problem = ReportTextMsg.LocalAbsoluteReportPathRequiredText;
            throw Fault.Attach(new ArgumentException(problem.ToString(), nameof(destination)), problem);
        }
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
    internal static LocalizedText? SaveAtomic(string destination, Snapshot snapshot, CancellationToken cancellationToken,
        JobManager jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        using var owner = jobs.BeginDirectMutation();
        owner?.Verify();
        var warning = SaveAtomicCore(destination, snapshot, cancellationToken, () => owner?.Verify());
        owner?.Verify();
        return warning;
    }

    private static LocalizedText? LocationKind(bool? local) => local switch
    {
        true => ReportTextMsg.LocalFilesystemText,
        false => ReportTextMsg.NonLocalProviderText,
        null => null,
    };

    private sealed class ReportTooLargeException : Exception { }
}
