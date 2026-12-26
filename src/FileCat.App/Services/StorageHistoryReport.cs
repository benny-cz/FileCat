using System.Globalization;
using System.Text;
using System.Text.Json;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal static class StorageHistoryReport
{
    internal static string Format(StorageReviewStatus status, IReadOnlyList<StorageCurrentObservation>? current = null, DateTime? observedUtc = null)
    {
        var reviewed = status.Current; var h = reviewed.History;
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        Line(ReportTextMsg.FileCatStorageHistoryReview);
        if (Fmt.LanguageLine() is { } language) Line(language);
        Line(ReportTextMsg.Summary);
        Line(status.ReviewPending ? ReportTextMsg.ResultNotConfirmedReviewPending
            : h.EffectUncertain || h.Damaged || h.LimitReached ? ReportTextMsg.ReviewedEffectRemainsUncertain : ReportTextMsg.HistoryNoLongerRequiresAcknowledgment);
        Line(ReportTextMsg.HistoryLine(ReportQuotes.Code(reviewed.JournalLeaf)));
        Line(ReportTextMsg.ExactEvidenceIdentity(ReportQuotes.Code(reviewed.Evidence.Identity)));
        Line(ReportTextMsg.ExactEvidence(reviewed.Evidence.ByteLength, reviewed.Evidence.Sha256));
        Line(Fmt.LabelValue(ReportTextMsg.RequestedActionText, h.Action is { } action ? StorageOperationText.Action(action) : ReportTextMsg.UnavailableText));
        Line(Fmt.LabelValue(ReportTextMsg.ScopeText, h.Scope is { } scope ? StorageOperationText.Scope(scope) : ReportTextMsg.UnavailableText));
        StorageCallEvidenceText.EfsConsent(h.EfsConsent, value => Line(value));
        Line(Fmt.LabelValue(ReportTextMsg.RecordedThroughSequenceText, ReportValues.Plain(h.Prefix.Sequence)));
        if (h.Damaged) Line(ReportTextMsg.EvidenceDamagedOrUnknownSchema);
        if (h.LimitReached) Line(ReportTextMsg.EvidenceInspectionReachedLimit);
        if (h.Result is { } result)
        {
            Line(StorageOperationText.Details(result));
            if (!h.Ended) Line(ReportTextMsg.CountersDurableLowerBound);
            foreach (var reason in result.Reasons)
                Line(Fmt.LabelValue(ReportTextMsg.ReasonTotalText, Fmt.Parts(ReportValues.Count(reason.Count), Recorded(reason.Problem))));
        }
        else Line(ReportTextMsg.SummaryCountersUnavailable);
        foreach (var root in h.Roots)
        {
            Line(Fmt.LabelValue(ReportTextMsg.SelectedRootNumberText(root.SourceIndex + 1), ReportQuotes.Path(root.Path)));
            Line(Fmt.LabelValue(ReportTextMsg.IdentityText, StorageOperationText.Identity(root.Observation.Identity)));
            var outcome = h.Result?.Roots.FirstOrDefault(r => r.SourceIndex == root.SourceIndex);
            Line(Fmt.LabelValue(ReportTextMsg.StatusText, outcome?.Completeness.DisplayName() ?? ReportTextMsg.UnavailableCompletionNotEstablishedText));
        }
        if (h.Roots.Length == 0) Line(ReportTextMsg.SelectedRootIdentitiesUnavailable);
        Line(ReportTextMsg.HistoricalPathsAreEvidence);
        if (current is not null) CurrentObservations(h, current, observedUtc, Line);
        Line(); Line(ReportTextMsg.CallDetails);
        if (h.LastCall is { } call)
        {
            Line(ReportTextMsg.LastRetainedCallFact);
            Line(JsonSerializer.Serialize(call));
            if (call.Disposition is null) Line(ReportTextMsg.IntentWithoutMatchingResult);
        }
        else Line(ReportTextMsg.NoNativeCallDetailReadable);
        Line(ReportTextMsg.SaveCallDetailsExportsEvidence);
        Line(); Line(ReportTextMsg.Examples);
        Line(ReportTextMsg.BoundedExamplesNotCompleteLog);
        if (h.Result is { } examples)
        {
            foreach (var example in examples.Examples) Line(JsonSerializer.Serialize(example));
            Line(Fmt.LabelValue(ReportTextMsg.AdditionalExamplesOmittedText, ReportValues.Count(examples.OmittedExamples)));
        }
        foreach (var issue in status.Issues) Line(ReportTextMsg.ReviewIssue(ReportQuotes.Text(issue)));
        Line(); Line(ReportTextMsg.ReviewedSummaryWillRemain);
        return text.ToString();
    }

    /// <summary>The objects as they are now, kept apart from the recorded intent, results and uncertainty.</summary>
    private static void CurrentObservations(StorageHistorySnapshot h, IReadOnlyList<StorageCurrentObservation> current, DateTime? observedUtc,
        Action<string> line)
    {
        line(""); line(ReportTextMsg.CurrentObservation);
        line(observedUtc is { } at ? ReportTextMsg.ReadNowWithoutChangingAt(at.ToString("O", CultureInfo.InvariantCulture)) : ReportTextMsg.ReadNowWithoutChanging);
        foreach (var observed in current)
        {
            var recorded = h.Roots.FirstOrDefault(r => r.Path == observed.Path)?.Observation ?? (h.LastCall?.Path == observed.Path ? h.LastCall.Before : null);
            LocalizedText role = h.Roots.FirstOrDefault(r => r.Path == observed.Path) is { } root
                ? ReportTextMsg.SelectedRootNumberText(root.SourceIndex + 1) : ReportTextMsg.LastCallObjectText;
            line(Fmt.LabelValue(role, Fmt.LabelValue(ReportQuotes.Path(observed.Path), State(observed, recorded))));
        }
    }

    private static LocalizedText State(StorageCurrentObservation observed, StorageObservation? recorded)
    {
        if (observed.Observation is not { } now)
            return ReportTextMsg.UnavailableNowText(observed.Problem is { } problem ? Recorded(problem) : ReportTextMsg.NoObservationText);
        LocalizedText compression = now.Compression switch
        {
            StorageObservationState.Enabled => now.IsDirectory ? ReportTextMsg.FolderDefaultCompressesNewItemsText : ReportTextMsg.MainDataCompressedText,
            StorageObservationState.Disabled => now.IsDirectory ? ReportTextMsg.FolderDefaultDoesNotCompressText : ReportTextMsg.MainDataNotCompressedText,
            StorageObservationState.Unsupported => ReportTextMsg.CompressionUnsupportedHereText,
            _ => ReportTextMsg.CompressionStateUnknownText,
        };
        LocalizedText efs = now.Efs == StorageObservationState.Enabled ? ReportTextMsg.EfsEncryptedText
            : now.Efs == StorageObservationState.Disabled ? ReportTextMsg.NotEfsEncryptedText : ReportTextMsg.EfsStateUnknownText;
        LocalizedText identity = recorded is null ? ReportTextMsg.NoRecordedIdentityToCompareText
            : recorded.Identity == now.Identity ? ReportTextMsg.SameVolumeAndObjectIdText : ReportTextMsg.DifferentObjectOrVolumeText;
        return Fmt.Clauses(compression, efs, identity,
            observed.Problem is { } exclusion ? ReportTextMsg.CurrentExclusionText(ReportQuotes.Code(exclusion.Code)) : null);
    }

    /// <summary>The code of a problem and its sentence as the journal recorded it, each exact between quotation marks.</summary>
    private static LocalizedText Recorded(StorageProblem problem) =>
        Fmt.Parts(ReportValues.Code(ReportQuotes.Code(problem.Code)), ReportValues.Code(ReportQuotes.Code(problem.Message)));
}
