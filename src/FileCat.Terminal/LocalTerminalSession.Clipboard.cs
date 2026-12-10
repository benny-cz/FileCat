using FileCat.Transfers;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>Session-private file clipboard. Terminal-emulator text paste never becomes a file action.</summary>
internal sealed partial class LocalTerminalSession
{
    private SelectionSnapshot? _clipboardRoots;
    private ListingModel? _clipboardSource;
    private ListingModel? _clipboardReviewOrigin;
    private Location? _clipboardLocation;
    private JobKind _clipboardKind;
    private int _clipboardVisibleRoots, _clipboardGeneration;
    private CancellationTokenSource? _clipboardCaptureStop;

    /// <summary>The copy or move review on screen was opened by B from the buffer.</summary>
    private bool _clipboardReview;

    /// <summary>
    /// The move a paste of cut items started, and the buffer it took them from (L-49): once that move completes, the buffer
    /// goes, so a second B cannot review a move of items that were already moved. While it runs, B says it is running.
    /// </summary>
    private Job? _clipboardMoveJob;
    private SelectionSnapshot? _clipboardMoveRoots;

    /// <summary>A move submitted from the buffer's review: the buffer is cleared once it completes (L-49).</summary>
    private void NoteClipboardMove(Job job)
    {
        if (!_clipboardReview || _transferKind != JobKind.Move || _clipboardKind != JobKind.Move || _clipboardRoots is null) return;
        _clipboardMoveJob = job;
        _clipboardMoveRoots = _clipboardRoots;
    }

    /// <summary>A finished job: a completed move of the cut items empties the buffer it took them from (L-49).</summary>
    private void ClipboardJobFinished(Job job)
    {
        if (!ReferenceEquals(job, _clipboardMoveJob)) return;
        var roots = _clipboardMoveRoots;
        _clipboardMoveJob = null;
        _clipboardMoveRoots = null;
        // A buffer cut again meanwhile is the person's new one; a move that did not complete keeps the buffer, whose next
        // review checks each item again.
        if (job.State == JobState.Completed && roots is not null && ReferenceEquals(_clipboardRoots, roots)) ClearClipboard();
    }

    private void CaptureClipboard(JobKind kind)
    {
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } location || InArchive(Active))
        {
            _status = "The internal file clipboard currently accepts ordinary local items only.";
            return;
        }
        if (Active.State != ListingState.Complete)
        {
            _status = "Wait for this folder to finish listing, then copy or cut its selection.";
            return;
        }
        var source = Active;
        int generation = ++_clipboardGeneration;
        CancelWork(_clipboardCaptureStop);
        if (source.MarkedCount <= 64)
        {
            if (source.CaptureTransferRoots() is not { } captured || captured.Roots.Count == 0)
            {
                _status = "Focus or mark a local item before copying or cutting.";
                return;
            }
            ReplaceClipboard(captured.Roots, captured.VisibleRoots, source, location, kind);
            return;
        }
        var stop = _clipboardCaptureStop = new CancellationTokenSource();
        _status = $"Capturing {UiCount(source.MarkedCount)} marked items for the internal clipboard{TerminalGlyphs.Ellipsis}";
        _ = ReceiveClipboardCaptureAsync(source.CaptureTransferRootsAsync(stop.Token), source, kind, generation, stop);
    }

    private async Task ReceiveClipboardCaptureAsync(Task<ListingModel.TransferRootCapture?> pending,
        ListingModel source, JobKind kind, int generation, CancellationTokenSource stop)
    {
        ListingModel.TransferRootCapture? capture = null;
        string? failure = null;
        try { capture = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.Message; }
        if (!_owner.TryPost(() =>
        {
            try
            {
                if (ReferenceEquals(_clipboardCaptureStop, stop)) _clipboardCaptureStop = null;
                if (_disposed || stop.IsCancellationRequested || generation != _clipboardGeneration) return;
                if (capture is null || !capture.IsCurrent || capture.Location is not { IsFileSystem: true })
                {
                    StatusEvidence(failure is null ? "The selection changed while capturing. Select it again." :
                        "Clipboard capture failed: " + TerminalText.Evidence(failure));
                    Changed?.Invoke();
                    return;
                }
                ReplaceClipboard(capture.TakeRoots(), capture.VisibleRoots, source, capture.Location, kind);
                Changed?.Invoke();
            }
            finally { capture?.Dispose(); stop.Dispose(); }
        }, () => { capture?.Dispose(); stop.Dispose(); }))
        { capture?.Dispose(); stop.Dispose(); }
    }

    private void ReplaceClipboard(SelectionSnapshot roots, int visibleRoots, ListingModel source, Location location, JobKind kind)
    {
        _clipboardRoots?.Release();
        _clipboardRoots = roots;
        _clipboardSource = source;
        _clipboardLocation = location;
        _clipboardVisibleRoots = visibleRoots;
        _clipboardKind = kind;
        _status = $"Internal clipboard: {Many(roots.Count, "item")} to {(kind == JobKind.Move ? "move" : "copy")}. " +
            "In a local target folder, B (or Ctrl+V) starts a fresh paste review.";
    }

    private void OpenClipboardPaste()
    {
        if (_clipboardRoots is not { } roots || _clipboardSource is not { } source ||
            _clipboardLocation is not { } sourceLocation)
        { _status = "The internal file clipboard is empty. Ctrl+C copies or Ctrl+X cuts local items."; return; }
        // The cut items are being moved: a second paste would review a move of items already on their way (L-49).
        if (_clipboardMoveJob is { } moving && ReferenceEquals(_clipboardMoveRoots, roots) && !moving.State.IsFinished())
        {
            _status = $"{moving.ShortId} is moving the cut items; once it completes the buffer is empty. F12 shows it.";
            return;
        }
        if (Active.Location is not { IsFileSystem: true } targetLocation || InArchive(Active))
        { _status = "Open an ordinary local target folder before pasting these items."; return; }
        if (_clipboardKind == JobKind.Move && SessionStateRefusal() is { } busy)
        { _status = busy; return; }
        var target = Active;
        Func<bool> suggestionCurrent = () => ReferenceEquals(target, Active) &&
            target.Location == targetLocation;
        try
        {
            _draft = LocalCopyDraft.CapturePinned(roots, source, sourceLocation, _clipboardVisibleRoots,
                targetLocation, suggestionCurrent, _owner, _io, _jobs.FileOperations, _paths.Refusal);
            _clipboardReviewOrigin = source.IsDisposed ? null : source;
            _clipboardReview = true;
            _duplicateReview = _renameReview = false;
            _transferKind = _clipboardKind;
            EnterReview(targetLocation);
        }
        catch (Exception ex) when (ex is ArgumentException or ObjectDisposedException or InvalidOperationException)
        {
            _draft?.Dispose();
            _draft = null;
            _clipboardReviewOrigin = null;
            _clipboardReview = false;
            StatusEvidence("The clipboard selection is unavailable: " + TerminalText.Evidence(ex.Message));
        }
    }

    private void ClearClipboard()
    {
        ++_clipboardGeneration;
        CancelWork(_clipboardCaptureStop);
        _clipboardCaptureStop = null;
        _clipboardRoots?.Release();
        _clipboardRoots = null;
        _clipboardSource = null;
        _clipboardLocation = null;
    }
}
