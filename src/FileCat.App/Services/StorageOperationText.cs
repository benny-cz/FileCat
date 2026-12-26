using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>Pure projection of complete typed storage facts; sampled JobIssue rows never determine the outcome.</summary>
internal static class StorageOperationText
{
    internal static LocalizedText Action(StorageAction action) =>
        Enum.IsDefined(action) ? ReportTextMsg.StorageActionNameText(action) : ReportTextMsg.UnknownStorageActionText;

    internal static LocalizedText Scope(StorageScope scope) =>
        Enum.IsDefined(scope) ? ReportTextMsg.StorageScopeNameText(scope) : ReportTextMsg.UnknownScopeText;

    /// <summary>The numbers by which the file system knows a file. A volume without a verified binding says so.</summary>
    internal static LocalizedText Identity(StorageObjectIdentity identity) => identity.VolumeBinding is { } binding
        ? ReportTextMsg.StorageIdentityFactsText(identity.Volume.ToString("X16", CultureInfo.InvariantCulture), ReportQuotes.Code(binding), ReportQuotes.Code(identity.ObjectId))
        : ReportTextMsg.StorageIdentityFactsWithoutBindingText(identity.Volume.ToString("X16", CultureInfo.InvariantCulture), ReportQuotes.Code(identity.ObjectId));

    internal static LocalizedText Completeness(StorageCompleteness completeness) => completeness switch
    {
        StorageCompleteness.Complete => ReportTextMsg.RequestedScopeFullyCheckedText,
        StorageCompleteness.Incomplete => ReportTextMsg.RequestedScopeNotFullyCompletedText,
        _ => ReportTextMsg.AdditionalItemsMayNotHaveBeenDiscoveredText,
    };

    /// <summary>
    /// Coverage in words. While the job runs its folders are not finished yet, so the snapshot's completeness is no verdict:
    /// it only says whether a folder could not be listed so far (2026-12-08: a running job read "not fully completed").
    /// </summary>
    internal static LocalizedText Completeness(StorageCompleteness completeness, bool finished) => finished ? Completeness(completeness)
        : completeness == StorageCompleteness.UnknownRemainder
            ? ReportTextMsg.SomeFolderContentsCouldNotBeListedText
            : ReportTextMsg.RestOfScopeStillBeingCheckedText;

    /// <summary>
    /// The typed outcome in words; <paramref name="finished"/> false for a job still at work. With its
    /// <paramref name="job"/>, a refusal also names the reason the job recorded: it stopped before the first storage call,
    /// so that reason exists only as a job issue, never as a typed storage reason.
    /// </summary>
    internal static LocalizedText Details(StorageResultSnapshot snapshot, bool finished = true, Job? job = null) => Fmt.Sentences(
        ReportTextMsg.StorageCountsText(snapshot.Counts.Describe()),
        Completeness(snapshot.Discovery, finished),
        snapshot.PersistenceFault ? ReportTextMsg.ResultNotConfirmedEvidenceNotSavedText
            : snapshot.Counts.Uncertain > 0 ? ReportTextMsg.ResultNotConfirmedNativeCallUncertainText
            : snapshot.ReviewPending ? ReportTextMsg.ResultNotConfirmedNeedsReviewText : null,
        snapshot.Canceled ? ReportTextMsg.StoppedCompletedChangesRemainText : null,
        !snapshot.ExecutionRefused ? null
            : job is not null && JobIssue.Summarize(job.Issues) is { } reason ? ReportTextMsg.ExecutionRefusedBecauseText(reason)
            : ReportTextMsg.ExecutionRefusedReviewReasonText,
        snapshot.ObservationCounts ? ReportTextMsg.CountsDescribeObservationsText : null);

    [return: Technical]
    internal static string Severity(StorageResultSnapshot? result, JobState state)
    {
        if (state == JobState.Failed || result is { PersistenceFault: true } or { ReviewPending: true } ||
            result is not null && (result.Counts.Failed > 0 || result.Counts.Uncertain > 0 || result.Reasons.Any(r => r.Count > 0 && r.Problem.IsError))) return "error";
        if (result is not null && (result.HasIssues || result.ExecutionRefused || state.IsFinished() && result.Discovery != StorageCompleteness.Complete)) return "warning";
        return state == JobState.Completed ? "ok" : "info";
    }
}
