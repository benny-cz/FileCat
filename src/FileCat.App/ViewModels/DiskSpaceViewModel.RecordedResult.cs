using System.Collections.Immutable;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>Why a scan has no recorded result.</summary>
internal enum RecordedResultFailureCause { ScratchBudget, FreeSpaceReserve, Other }

public sealed partial class DiskSpaceViewModel
{
    private LocalizedText? _capturedPreviewNotice;
    private WeakReference<AnalysisIndexedAcquisition>? _transferredPanelRuntime;
    internal bool IsIndexedRuntimePreview => !_disposed && _acquisition?.IndexedStorage == true && _session is { UsesMemoryFallback: false };
    private bool FinishedWithoutRecordedResult => _session is { Completion.IsCompletedSuccessfully: true, DatasetDescriptor: null };
    private LocalizedText RecordedResultFailure => Fmt.Sentences(DiskUsageMsg.RecordedResultFailureText(_session?.ScratchLimitReached switch
    {
        AnalysisScratchLimit.Budget => RecordedResultFailureCause.ScratchBudget,
        AnalysisScratchLimit.FreeSpaceReserve => RecordedResultFailureCause.FreeSpaceReserve,
        _ => RecordedResultFailureCause.Other
    }), DiskUsageMsg.BoundedPreviewRemainsText);
    internal LocalizedText? RuntimePreviewNotice => _capturedPreviewNotice ?? (IsIndexedRuntimePreview
        ? FinishedWithoutRecordedResult
            ? Fmt.Sentences(RecordedResultFailure, DiskUsageMsg.TryNarrowerScanText)
            : DiskUsageMsg.LivePreviewBoundedSubsetMarksSelectionText
        : null);
    internal bool CanOpenRecordedResult => RecordedResultUnavailableReason is null;
    internal LocalizedText? RecordedResultUnavailableReason => RecordedResultUnavailableReasonFor(null);
    private LocalizedText? RecordedResultUnavailableReasonFor(Guid? reviewedRequest) => _disposed ? DiskUsageMsg.ThisAnalysisClosedText
        : !IsIndexedRuntimePreview || _acquisition is null ? DiskUsageMsg.ThisViewHasNoPendingFullText
        : reviewedRequest is not null && _deferredIndexedReady?.Request != reviewedRequest
            ? DiskUsageMsg.DeferredSelectionCanceledReplacedNoReviewedText
        : HasDeferredSelection && (reviewedRequest is null || _deferredIndexedReady?.Request != reviewedRequest)
            ? DiskUsageMsg.ReviewCancelPendingAfterScanSelectionText
        : _actualWork.HasUnconfirmedClose || _bindingCloseError is not null || _session!.SourceCloseFailures != 0
            ? DiskUsageMsg.SourceCleanupCouldNotConfirmedPreserveText
        : IsPreparing || IsRescanning || !_session!.Completion.IsCompletedSuccessfully
            ? DiskUsageMsg.WaitScanItsSourceHandlesToText
        : _session.DatasetDescriptor is null ? RecordedResultFailure
        : _building || _interaction != 0 && !(reviewedRequest is not null && _interaction == 1)
            ? DiskUsageMsg.FinishCurrentViewUpdateChartInteractionText
        : Tree is null || _publishedView is null ? DiskUsageMsg.WaitPreviewRevisionToDisplayedText
        : null;

    internal async Task<AnalysisDatasetLease> AcquireRecordedDatasetAsync(CancellationToken cancellation)
    {
        if (RecordedResultUnavailableReason is { } reason) throw Fault.New<InvalidOperationException>(reason);
        return await _session!.AcquireDatasetAsync(cancellation) ?? throw Fault.New<InvalidOperationException>(DiskUsageMsg.FullRecordedResultUnavailableText);
    }

    // Called only after the full view has finished its fallible native preparation. No source
    // factory is decoded from observations. The caller either publishes or rolls back this move.
    internal RecordedResultHandoff DetachRecordedResultOwner(Guid? reviewedRequest = null)
    {
        if (RecordedResultUnavailableReasonFor(reviewedRequest) is { } reason) throw Fault.New<InvalidOperationException>(reason);
        var preview = CaptureDisplayedRevision();
        try { return new(this, preview); }
        catch { preview.Dispose(); throw; }
    }

    internal void RecordedResultPublished() => SetStatus(DiskUsageMsg.RecordedResultOpenedAnotherTabThis);

    internal sealed class RecordedResultHandoff
    {
        private readonly DiskSpaceViewModel _model;
        private readonly AnalysisSession _session;
        private readonly AnalysisSnapshot? _observation;
        private readonly AnalysisSnapshotLease? _capturedOwner;
        private readonly LocalizedText? _notice;
        private readonly AnalysisPhase _phase;
        private readonly ImmutableDictionary<string, AnalysisVolumeCapacity> _capacities;
        private bool _settled;
        internal AnalysisIndexedAcquisition Acquisition { get; }

        internal RecordedResultHandoff(DiskSpaceViewModel model, AnalysisSnapshotLease preview)
        {
            _model = model; Acquisition = model._acquisition!; _session = model._session!;
            _observation = model._observation; _capturedOwner = model._capturedOwner; _notice = model._capturedPreviewNotice; _phase = model.Phase;
            _capacities = model._capturedVolumeCapacities;
            model._projectionCancel?.Cancel(); ++model._generation;
            model._pending?.Lease?.Dispose(); model._pending?.Order.Dispose(); model._pending = null;
            ObjectDisposedException.ThrowIf(model._disposed, model);
            model._capturedOwner = preview; model._observation = preview.Snapshot;
            model._capturedVolumeCapacities = _session.VolumeCapacities;
            model._transferredPanelRuntime = new(Acquisition);
            model._acquisition = null; model._session = null; model.Dirty = false;
            model.Phase = preview.Snapshot.Phase is AnalysisPhase.Scanning or AnalysisPhase.Refreshing or AnalysisPhase.Paused or AnalysisPhase.Pausing or AnalysisPhase.Ready
                ? AnalysisPhase.Stopped : preview.Snapshot.Phase;
            model._capturedPreviewNotice = DiskUsageMsg.CapturedPreviewItsDisplayedSubsetReviewText;
        }

        internal void Commit() { _settled = true; }

        internal bool TryRollback()
        {
            if (_settled) return false; _settled = true;
            if (_model._disposed) return false; // The prepared view must close the moved owner.
            _model._capturedOwner?.Dispose(); _model._capturedOwner = _capturedOwner; _model._observation = _observation;
            _model._acquisition = Acquisition; _model._session = _session; _model.Phase = _phase;
            _model._transferredPanelRuntime = null;
            _model._capturedPreviewNotice = _notice;
            _model._capturedVolumeCapacities = _capacities;
            return true;
        }
    }
}
