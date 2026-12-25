using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public enum AnalysisDeferredSelectionState { None, WaitingForScan, Materializing, Ready, Unavailable }

/// <summary>Captured review data. It grants no source binding or filesystem authority.</summary>
internal sealed class AnalysisDeferredSelectionReview(Guid request, AnalysisSelection selection, AnalysisSavedView view,
    LocalizedText scopeLabel, AnalysisSnapshotLease owner) : IDisposable
{
    internal Guid Request { get; } = request;
    internal AnalysisSelection Selection { get; } = selection;
    internal AnalysisSavedView View { get; } = view;
    internal LocalizedText ScopeLabel { get; } = scopeLabel;
    internal AnalysisSnapshot Snapshot => owner.Snapshot;
    internal AnalysisNode Node(ulong id)
    {
        var nodes = Snapshot.Nodes; int first = 0, last = nodes.Length - 1;
        while (first <= last)
        {
            int at = first + (last - first) / 2; var node = nodes[at];
            if (node.Id == id) return node;
            if (node.Id < id) first = at + 1; else last = at - 1;
        }
        throw Fault.New<InvalidDataException>(DiskUsageMsg.ReviewedPathAbsentFromItsCapturedText);
    }
    internal AnalysisDeferredSelectionReview Retain() => new(Request, Selection, View, ScopeLabel, owner.Retain());
    public void Dispose() => owner.Dispose();
}

public sealed partial class DiskSpaceViewModel
{
    private sealed class DeferredRequest(AnalysisSession session, SessionIdentity identity, AnalysisSavedView view, LocalizedText label) : IDisposable
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly AnalysisSession Session = session;
        internal readonly SessionIdentity Identity = identity;
        internal readonly AnalysisSavedView View = view;
        internal readonly LocalizedText Label = label;
        internal readonly CancellationTokenSource Cancellation = new();
        private bool _closed;
        internal void Cancel() { if (!_closed) Cancellation.Cancel(); }
        public void Dispose() { if (_closed) return; _closed = true; Cancellation.Dispose(); }
    }
    private DeferredRequest? _deferredRequest, _deferredActive;
    private AnalysisDeferredSelectionReview? _deferredReady;
    private AnalysisDeferredIndexedReview? _deferredIndexedReady;
    private bool _deferredWorkerRunning;
    public AnalysisDeferredSelectionState DeferredSelectionState { get; private set; }
    public LocalizedText? DeferredSelectionText { get; private set; }
    public bool HasDeferredSelection => _deferredRequest is not null;
    public bool CanReviewDeferredSelection => !_disposed && (_deferredReady is not null || _deferredIndexedReady is not null);
    public int DeferredSelectionCount => _deferredIndexedReady?.Selection.NodeIds.Length ?? _deferredReady?.Selection.NodeIds.Length ?? 0;
    internal bool HasIndexedDeferredReview => !_disposed && _deferredIndexedReady is not null;
    public bool CanRequestDeferredSelection => DeferredSelectionUnavailableReason is null;
    public LocalizedText? DeferredSelectionUnavailableReason => _disposed ? DiskUsageMsg.ThisAnalysisClosedText
        : _actualWork.HasUnconfirmedClose ? DiskUsageMsg.CapturedStorageCleanupUnconfirmedText
        : _session is null || !Running || _session.Completion.IsCompleted ? DiskUsageMsg.AvailableWhileThisAnalysisScanningPausedText
        : Tree is null || _publishedView is null ? DiskUsageMsg.WaitDisplayedObservationRevisionText
        : null;

    public bool RequestSelectionAfterScan()
    {
        if (DeferredSelectionUnavailableReason is { } reason) { SetStatus(reason); return false; }
        var tree = Tree!; var view = _publishedView! with { Scope = Selection.Scope };
        var label = view.Scope.StartsWith("other:", StringComparison.Ordinal)
            ? DiskUsageMsg.SmallItemsWithinText(tree.NameOf(view.Scope), tree.NameOf(tree.ParentOf(view.Scope))) : LocalizedText.Of(MessageArg.Name(tree.NameOf(view.Scope), 120));
        var request = new DeferredRequest(_session!, tree.Snapshot.Identity, view, label);
        RetireDeferredRequest(); _deferredRequest = request;
        DeferredSelectionState = AnalysisDeferredSelectionState.WaitingForScan;
        DeferredSelectionText = DiskUsageMsg.AfterScanCompletesText(request.Label);
        Changed?.Invoke();
        if (!_deferredWorkerRunning && !_disposed) _ = MaterializeDeferredSelectionAsync();
        return true;
    }
    public void CancelDeferredSelection()
    {
        if (_disposed) return;
        RetireDeferredRequest(); DeferredSelectionState = AnalysisDeferredSelectionState.None;
        DeferredSelectionText = DiskUsageMsg.DeferredSelectionCanceledCurrentMarksReviewText;
        Changed?.Invoke();
    }
    private void RetireDeferredRequest()
    {
        var previous = _deferredRequest; _deferredRequest = null; previous?.Cancel();
        if (!ReferenceEquals(previous, _deferredActive)) previous?.Dispose();
        _deferredReady?.Dispose(); _deferredReady = null;
        _deferredIndexedReady?.Dispose(); _deferredIndexedReady = null;
    }
    private async Task MaterializeDeferredSelectionAsync()
    {
        using var actual = _actualWork.Enter(); _deferredWorkerRunning = true;
        try
        {
            while (!_disposed && _deferredRequest is { } request)
            {
                _deferredActive = request; AnalysisSnapshotLease? owner = null;
                var token = request.Cancellation.Token;
                try
                {
                    await request.Session.Completion.WaitAsync(token);
                    token.ThrowIfCancellationRequested(); if (!ReferenceEquals(request, _deferredRequest) || _disposed) continue;
                    if (request.Session.DatasetDescriptor is not null)
                    {
                        await MaterializeIndexedDeferredSelectionAsync(request, token);
                        if (ReferenceEquals(request, _deferredRequest)) break;
                        continue;
                    }
                    owner = request.Session.AcquireSnapshot(); var snapshot = owner.Snapshot;
                    if (snapshot.Identity.SessionId != request.Identity.SessionId || snapshot.Identity.Epoch != request.Identity.Epoch)
                        throw Fault.New<InvalidOperationException>(DiskUsageMsg.ScanSessionEpochChangedRequestNewText);
                    if (snapshot.Phase != AnalysisPhase.Finished)
                        throw Fault.New<InvalidOperationException>(DiskUsageMsg.ScanDidNotCompleteNoDeferredText);
                    DeferredSelectionState = AnalysisDeferredSelectionState.Materializing;
                    DeferredSelectionText = DiskUsageMsg.PreparingCapturedMatchesText;
                    Changed?.Invoke();
                    var selection = await Task.Run(() =>
                    {
                        ulong previous = 0;
                        foreach (var node in snapshot.Nodes)
                        {
                            token.ThrowIfCancellationRequested();
                            if (node.Id <= previous) throw Fault.New<InvalidDataException>(DiskUsageMsg.CompletedLiveObservationHasInvalidPathText);
                            previous = node.Id;
                        }
                        var tree = BuildCapturedTree(snapshot, request.View, _zone, token);
                        if (!tree.CanExplore(request.View.Scope))
                            throw Fault.New<InvalidOperationException>(DiskUsageMsg.RequestedCapturedScopeAbsentFromFinalText);
                        return tree.CaptureMatchingFiles(request.View.Scope, token) with
                        {
                            FilterSummary = QuerySummary(request.View)
                        };
                    }, token);
                    token.ThrowIfCancellationRequested(); if (!ReferenceEquals(request, _deferredRequest) || _disposed) continue;
                    _deferredReady = new(request.Id, selection, request.View, request.Label, owner); owner = null;
                    DeferredSelectionState = AnalysisDeferredSelectionState.Ready;
                    DeferredSelectionText = snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy
                        ? DiskUsageMsg.CapturedMatchesReadyText(selection.NodeIds.Length, request.Label, selection.Revision)
                        : DiskUsageMsg.CapturedMatchesReadyPartialText(selection.NodeIds.Length, request.Label, selection.Revision);
                    Changed?.Invoke();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error) ||
                    error is InvalidOperationException or InvalidDataException or IOException or FormatException or OverflowException or ArgumentException or NotSupportedException or KeyNotFoundException)
                {
                    if (AnalysisCloseUnconfirmedException.IsPresent(error)) _actualWork.RecordUnconfirmedClose(error);
                    if (!_disposed && ReferenceEquals(request, _deferredRequest))
                    {
                        _deferredReady?.Dispose(); _deferredReady = null;
                        _deferredIndexedReady?.Dispose(); _deferredIndexedReady = null;
                        DeferredSelectionState = AnalysisDeferredSelectionState.Unavailable;
                        DeferredSelectionText = DiskUsageMsg.DeferredSelectionUnavailableText(ErrorText.ForPeople(error));
                        Changed?.Invoke();
                    }
                }
                finally
                {
                    owner?.Dispose(); if (ReferenceEquals(_deferredActive, request)) _deferredActive = null; request.Dispose();
                }
                if (ReferenceEquals(request, _deferredRequest)) break;
            }
        }
        finally { _deferredWorkerRunning = false; }
    }
    /// <summary>What a selection was filtered by, in one line.</summary>
    internal static LocalizedText QuerySummary(AnalysisSavedView view) => Fmt.Parts(LocalizedText.Of(MessageArg.Text(view.Query, ushort.MaxValue)),
        view.PanelFilter is not null ? DiskUsageMsg.QueryPanelFilterText : null,
        view.Root is { } root ? DiskUsageMsg.QueryLocationText(root) : null,
        view.CaseSensitive ? DiskUsageMsg.QueryCaseSensitiveText : null,
        view.ShowUnknown ? DiskUsageMsg.QueryUncertainResultsText : null);

    private async Task MaterializeIndexedDeferredSelectionAsync(DeferredRequest request, CancellationToken token)
    {
        AnalysisDatasetLease? owner = null;
        try
        {
            DeferredSelectionState = AnalysisDeferredSelectionState.Materializing;
            DeferredSelectionText = DiskUsageMsg.PreparingAllRecordedMatchesReviewPreviewsText;
            Changed?.Invoke(); token.ThrowIfCancellationRequested();
            owner = await request.Session.AcquireDatasetAsync(token) ?? throw Fault.New<InvalidOperationException>(DiskUsageMsg.CompletedRecordedResultUnavailableText);
            var selection = await AnalysisDeferredIndexedMatches.CaptureAsync(owner, request.Identity, request.View, token);
            token.ThrowIfCancellationRequested(); if (!ReferenceEquals(request, _deferredRequest) || _disposed) return;
            _deferredIndexedReady = new(request.Id, selection, request.View, request.Label, owner, _actualWork); owner = null;
            DeferredSelectionState = AnalysisDeferredSelectionState.Ready;
            DeferredSelectionText = DiskUsageMsg.RecordedMatchesReadyText(selection.NodeIds.Length, request.Label);
            Changed?.Invoke();
        }
        finally
        {
            if (owner is not null)
            {
                try { await owner.DisposeAsync(); }
                catch (Exception error)
                {
                    var close = error as AnalysisCloseUnconfirmedException ?? new AnalysisCloseUnconfirmedException(error);
                    _actualWork.RecordUnconfirmedClose(close); throw close;
                }
            }
        }
    }
    internal AnalysisDeferredIndexedReview CaptureIndexedDeferredSelectionReview()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _deferredIndexedReady?.Retain() ?? throw Fault.New<InvalidOperationException>(DiskUsageMsg.NoCompletedRecordedMatchesReadyReviewText);
    }
    private bool CurrentIndexedDeferredReview(AnalysisDeferredIndexedReview review) => !_disposed && !_actualWork.HasUnconfirmedClose &&
        _deferredRequest?.Id == review.Request && _deferredIndexedReady is { } ready && ready.Request == review.Request && ReferenceEquals(ready.Selection, review.Selection);
    internal bool CanApplyIndexedDeferredSelection(AnalysisDeferredIndexedReview review) => CurrentIndexedDeferredReview(review) && IsIndexedRuntimePreview &&
        !IsPreparing && !IsRescanning && !_building && _session is { Completion.IsCompletedSuccessfully: true, SourceCloseFailures: 0 };
    internal void AcceptIndexedDeferredPublication(AnalysisDeferredIndexedReview review)
    {
        if (!CurrentIndexedDeferredReview(review)) throw Fault.New<InvalidOperationException>(DiskUsageMsg.ThisDeferredReviewCanceledReplacedText);
        int count = review.Selection.NodeIds.Length; RetireDeferredRequest(); DeferredSelectionState = AnalysisDeferredSelectionState.None;
        DeferredSelectionText = DiskUsageMsg.OpenedReviewedMatchesText(count);
        Changed?.Invoke();
    }
    internal AnalysisDeferredSelectionReview CaptureDeferredSelectionReview()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _deferredReady?.Retain() ?? throw Fault.New<InvalidOperationException>(DiskUsageMsg.NoCompletedDeferredSelectionReadyReviewText);
    }
    internal bool CanApplyDeferredSelection(AnalysisDeferredSelectionReview review) => !_disposed && _deferredReady is { } ready &&
        ready.Request == review.Request && ReferenceEquals(ready.Selection, review.Selection);
    internal void ApplyReviewedDeferredSelection(AnalysisDeferredSelectionReview review)
    {
        if (!CanApplyDeferredSelection(review)) throw Fault.New<InvalidOperationException>(DiskUsageMsg.ThisDeferredReviewCanceledReplacedAlreadyText);
        var selection = _deferredReady!.Selection;
        if (Tree is not { } current || current.Snapshot.Identity.SessionId != selection.SessionId || current.Snapshot.Identity.Epoch != selection.Epoch)
            throw Fault.New<InvalidOperationException>(DiskUsageMsg.CurrentObservationDomainChangedNoDeferredText);
        Selection.MarkCaptured(selection.NodeIds); RetireDeferredRequest(); DeferredSelectionState = AnalysisDeferredSelectionState.None;
        DeferredSelectionText = DiskUsageMsg.AddedReviewedMatchesText(selection.NodeIds.Length, selection.Revision);
        Changed?.Invoke();
    }
}
