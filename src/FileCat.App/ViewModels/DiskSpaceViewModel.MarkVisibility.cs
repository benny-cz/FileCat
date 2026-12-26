using System.Collections.Immutable;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class DiskSpaceViewModel
{
    private readonly CancellationTokenSource _selectionLifetime = new();
    private CancellationTokenSource? _markCountCancel, _matchingCaptureCancel;
    private AnalysisTree? _countTree;
    private ImmutableHashSet<ulong>? _countMarks;
    private string? _countScope;
    private ImmutableArray<AnalysisTreeItem> _countRows = [];
    private bool _countRunning, _countAgain;
    private int _countGeneration;
    public AnalysisSelectionVisibility? MarkVisibility { get; private set; }
    public int ListedMarks { get; private set; }
    public LocalizedText? MarkVisibilityError { get; private set; }
    public bool IsCapturingMatches { get; private set; }
    internal AnalysisSnapshotLease? RetainDisplayedOwner() => _lease?.Retain();
    private async Task CloseSelectionWorkAsync(Task actual)
    { try { await actual; } finally { _selectionLifetime.Dispose(); } }
    public void ClearMarks()
    {
        _matchingCaptureCancel?.Cancel(); Selection.ClearMarks();
        _rangeOrderOwner = null; _rangeBaseline = _rangePublishedMarks = null; Changed?.Invoke();
    }

    public void ScheduleMarkVisibility(bool retry = false)
    {
        if (_disposed) return;
        if (!retry && ReferenceEquals(_countTree, Tree) && ReferenceEquals(_countMarks, Selection.Marks) && _countScope == Selection.Scope && _countRows.Equals(Rows)) return;
        _countTree = Tree; _countMarks = Selection.Marks; _countScope = Selection.Scope; _countRows = Rows; _countGeneration++;
        MarkVisibility = null; ListedMarks = 0; MarkVisibilityError = null; _markCountCancel?.Cancel();
        if (_actualWork.HasUnconfirmedClose) { _countAgain = false; MarkVisibilityError = DiskUsageMsg.CapturedStorageCleanupUnconfirmedText; return; }
        _countAgain = Tree is not null && Selection.Marks.Count != 0;
        if (_countAgain && !_countRunning) _ = CountMarksAsync();
    }
    private async Task CountMarksAsync()
    {
        using var actual = _actualWork.Enter(); _countRunning = true;
        try
        {
            while (_countAgain && !_disposed)
            {
                _countAgain = false; var tree = _countTree!; var marks = _countMarks!; string scope = _countScope!; var rows = _countRows; int generation = _countGeneration;
                using var owner = _lease?.Retain();
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token); _markCountCancel = cancel;
                try
                {
                    var result = await Task.Run(() =>
                    {
                        var counts = tree.ClassifyMarks(marks, scope, cancel.Token);
                        // I-03: the table lists the rows of its open folders too.
                        int listed = rows.Where(item => item.NodeId is { } id && marks.Contains(id)).Select(item => item.NodeId).Distinct().Count();
                        return (counts, listed);
                    }, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested(); if (_disposed || generation != _countGeneration) continue;
                    MarkVisibility = result.counts; ListedMarks = result.listed; Changed?.Invoke();
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException or OverflowException)
                { if (!_disposed && generation == _countGeneration) { MarkVisibilityError = ErrorText.ForPeople(error); Changed?.Invoke(); } }
                finally { if (ReferenceEquals(_markCountCancel, cancel)) _markCountCancel = null; }
            }
        }
        finally { _countRunning = false; }
    }
    public async Task MarkMatchingFilesAsync()
    {
        if (_disposed || IsCapturingMatches || Tree is not { } tree) return;
        if (_actualWork.HasUnconfirmedClose) { SetStatus(DiskUsageMsg.CapturedStorageCleanupUnconfirmedMatchingFile); return; }
        using var actual = _actualWork.Enter(); using var owner = _lease?.Retain();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token); _matchingCaptureCancel = cancel;
        string scope = Selection.Scope; IsCapturingMatches = true;
        try
        {
            SetStatus(DiskUsageMsg.CapturingMatchingFilesThisDisplayedScope);
            var captured = await Task.Run(() => tree.CaptureMatchingFiles(scope, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (Tree is not { } current || current.Snapshot.Identity.SessionId != captured.SessionId || current.Snapshot.Identity.Epoch != captured.Epoch)
                throw Fault.New<InvalidOperationException>(DiskUsageMsg.CapturedMatchesBelongToAnotherSessionText);
            Selection.MarkCaptured(captured.NodeIds);
            SetStatus(DiskUsageMsg.MarkedMatchingPaths(captured.NodeIds.Length, captured.Revision));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { SetStatus(DiskUsageMsg.MatchingFileCaptureCanceledNoCaptured); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or OverflowException)
        { SetStatus(ErrorText.ForPeople(error)); }
        finally { if (ReferenceEquals(_matchingCaptureCancel, cancel)) _matchingCaptureCancel = null; IsCapturingMatches = false; if (!_disposed) Changed?.Invoke(); }
    }
}
