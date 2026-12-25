using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal static partial class OperationReport
{
    private static void WriteStorage(Snapshot snapshot, Action<string> line, CancellationToken cancellationToken)
    {
        line(ReportTextMsg.FileCatStorageOperationReport);
        if (Fmt.LanguageLine() is { } language) line(language);
        line(ReportTextMsg.TitleLine(ReportQuotes.Text(snapshot.Job.TitleText)));
        line(ReportTextMsg.CapturedUtc(snapshot.CapturedUtc.ToString("O", CultureInfo.InvariantCulture)));
        line(ReportTextMsg.StateLine(snapshot.State.Describe()));
        line(ReportTextMsg.QuotedPathsAndReasonsUseJsonEscaping);
        line(""); line(ReportTextMsg.Summary);
        var result = snapshot.Storage;
        var request = snapshot.Job.Request.StorageTransform;
        if (request is not null)
        {
            line(Fmt.LabelValue(ReportTextMsg.RequestedActionText, StorageOperationText.Action(request.Action)));
            line(Fmt.LabelValue(ReportTextMsg.ScopeText, StorageOperationText.Scope(request.Scope)));
            line(ReportTextMsg.ReviewedRevision(request.ReviewRevision.ToString("D")));
        }
        if (result is null) line(ReportTextMsg.StorageObservationsNotYetAvailable);
        else
        {
            line(ReportTextMsg.LiveObservationsAt((result.ObservedUtc ?? snapshot.CapturedUtc).ToString("O", CultureInfo.InvariantCulture)));
            line(StorageOperationText.Details(result, snapshot.State.IsFinished()));
            line(result.ObservationCounts ? ReportTextMsg.CounterBasisObservations : ReportTextMsg.CounterBasisDisjointOutcomes);
            line(Fmt.LabelValue(ReportTextMsg.AmbiguousRepeatedIdentitiesText, ReportValues.Count(result.AmbiguousDuplicates)));
        }
        for (int i = 0; i < snapshot.StorageRootPaths.Length; i++)
        {
            line(Fmt.LabelValue(ReportTextMsg.SelectedRootNumberText(i + 1), ReportQuotes.Path(snapshot.StorageRootPaths[i])));
            var root = result?.Roots.FirstOrDefault(r => r.SourceIndex == i);
            var identity = root?.Identity ?? (request is not null && i < request.Roots.Length ? request.Roots[i].Observation.Identity : null);
            line("  " + Fmt.LabelValue(ReportTextMsg.IdentityText, identity is null ? ReportTextMsg.UnavailableText : StorageOperationText.Identity(identity)));
            line("  " + Fmt.LabelValue(ReportTextMsg.StatusText, Fmt.Clauses(
                root is null ? ReportTextMsg.NotYetEstablishedText : root.Completeness.DisplayName(),
                root?.Changed == true ? ReportTextMsg.ContainsObservedChangeText : null)));
        }
        line(ReportTextMsg.SelectedRootsMayOverlap);
        if (result is not null)
            foreach (var reason in result.Reasons)
                line(Fmt.LabelValue(ReportTextMsg.ReasonTotalText, Fmt.Parts(ReportValues.Count(reason.Count), reason.Problem.Kind.DisplayName(),
                    reason.Problem.IsError ? ReportTextMsg.ProblemIsErrorText : ReportTextMsg.ProblemIsWarningText,
                    ReportValues.Code(ReportQuotes.Code(reason.Problem.Code)), ReportValues.Code(ReportQuotes.Code(reason.Problem.Message)))));

        // What the job recorded outside the typed outcome: why execution was refused before the first storage call, or
        // an EFS setup artifact kept for review. The typed counts above never depend on these rows.
        if (snapshot.Issues.Total > 0)
        {
            line(""); line(ReportTextMsg.RecordedIssues);
            WriteIssueTotals(snapshot, line);
            WriteIssueDetails(snapshot, line, request is null ? snapshot.Job.Kind.DisplayName() : StorageOperationText.Action(request.Action), cancellationToken);
        }

        line(""); line(ReportTextMsg.CallDetails);
        if (result?.DurablePrefix is { } prefix)
        {
            line(Fmt.LabelValue(ReportTextMsg.RecordedThroughSequenceText, ReportValues.Count(prefix.Sequence)));
            line(Fmt.LabelValue(ReportTextMsg.DurableByteEndpointText, ReportValues.Count(prefix.ByteLength)));
            line(ReportTextMsg.DurableSnapshotSha256(prefix.Sha256));
            line(ReportTextMsg.ExactNativeRecordsRemain);
        }
        else line(ReportTextMsg.NoDurableCallRecordSnapshot);
        if (!snapshot.State.IsFinished()) line(ReportTextMsg.ActivePrefixEndsWithPendingIntent);

        line(""); line(ReportTextMsg.Examples);
        line(ReportTextMsg.BoundedExamplesReasonTotalsCoverAll);
        if (result is not null)
        {
            foreach (var example in result.Examples)
            {
                line(Fmt.LabelValue(example.Effect.DisplayName(), ReportQuotes.Path(example.Path)));
                if (example.Problem is { } problem)
                    line("  " + Fmt.LabelValue(ReportTextMsg.ReasonText,
                        Fmt.Parts(ReportValues.Code(ReportQuotes.Code(problem.Code)), ReportValues.Code(ReportQuotes.Code(problem.Message)))));
            }
            line(Fmt.LabelValue(ReportTextMsg.AdditionalExamplesOmittedText, ReportValues.Count(result.OmittedExamples)));
        }
    }
}
