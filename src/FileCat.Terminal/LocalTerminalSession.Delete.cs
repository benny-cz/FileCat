using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Transfers;

namespace FileCat.Terminal;

/// <summary>
/// Reviewed deletion: F8/Delete moves the frozen effective selection to the Trash and Shift+F8/Shift+Delete deletes it
/// permanently. Hidden marks stay out unless F4 includes them. Trash accepts with Enter; a permanent deletion needs the
/// typed word "delete" first, so a held or repeated key cannot approve it. The accepted review binds every root's
/// identity, and the job refuses anything that changed since.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const string PermanentConfirmation = "delete";
    private LocalDeleteDraft? _deleteDraft;
    private LocalDeleteReview? _deleteReview;
    private bool _deletePermanent, _deleteHidden, _deleteCapture;

    /// <summary>The reviewed paths whose names look like another name in their folder (H-12), found off the loop.</summary>
    private Dictionary<string, string> _deleteLookAlikes = new(StringComparer.Ordinal);

    /// <summary>The reviewed names that differ from another only in normalization (M-66).</summary>
    private IReadOnlySet<string> _deleteTwins = new HashSet<string>();
    private int _deleteGeneration, _deleteOffset;

    /// <summary>The item rows the list drew last: one fewer than its height while the note shows. PgUp/PgDn move by it.</summary>
    private int _deletePage = 1;

    /// <summary>
    /// The deletion review of the marked items, or of the focused one. <paramref name="focusedOnly"/> reviews the focused
    /// item alone whatever is marked: disk usage's D names one row (I-04). <paramref name="toUsage"/>: the review returns to
    /// disk usage when it closes, set only once the review opens, so a refused or replaced one leaves nothing behind.
    /// </summary>
    private void OpenDeleteReview(bool permanent, bool focusedOnly = false, bool toUsage = false)
    {
        if (RefuseInArchive()) return;
        if (_foregroundLost || ExitPending()) return;
        if (SessionStateRefusal() is { } busy) { _status = busy; return; }
        if (WaitForListing(() => OpenDeleteReview(permanent, focusedOnly, toUsage))) return;
        CancelPanelFind();
        _deletePermanent = permanent;
        var source = Active;
        if (source.MarkedCount > 64 && !focusedOnly)
        {
            int generation = ++_captureGeneration;
            var stop = _captureStop = new CancellationTokenSource();
            _captureCount = source.MarkedCount;
            _deleteCapture = true;
            _usageDeleteReturn = toUsage;
            _page = Page.Capturing;
            _ = ReceiveCapturedDeleteDraftAsync(LocalDeleteDraft.CaptureAsync(source, _owner, _io, _jobs.FileOperations,
                _paths.Refusal, stop.Token), generation, stop);
            return;
        }
        _deleteDraft = LocalDeleteDraft.Capture(source, _owner, _io, _jobs.FileOperations, _paths.Refusal, focusedOnly);
        if (_deleteDraft is null) { _status = "Focus or mark an item to delete."; return; }
        _usageDeleteReturn = toUsage;
        EnterDeleteReview();
    }

    private async Task ReceiveCapturedDeleteDraftAsync(Task<LocalDeleteDraft?> pending, int generation,
        CancellationTokenSource stop)
    {
        LocalDeleteDraft? draft;
        string? failure = null;
        try { draft = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { stop.Dispose(); return; }
        catch (Exception ex)
        {
            draft = null;
            failure = "Selection capture failed: " + ex.Message;
        }
        try
        {
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (_disposed || generation != _captureGeneration || !IsLive(Page.Capturing))
                    { draft?.Dispose(); return; }
                    _captureStop = null;
                    _deleteCapture = false;
                    if (draft is null)
                    {
                        _usageDeleteReturn = false;
                        ClosePage(Page.Capturing);
                        _status = failure ?? $"The selection changed; press {(_deletePermanent ? "Shift+F8" : "F8")} to review it again.";
                    }
                    else { _deleteDraft = draft; EnterDeleteReview(); }
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, () => { draft?.Dispose(); stop.Dispose(); }))
            { draft?.Dispose(); stop.Dispose(); }
        }
        catch { draft?.Dispose(); stop.Dispose(); }
    }

    private void EnterDeleteReview()
    {
        _deleteDraft!.PreparationChanged += () => Changed?.Invoke();
        _deleteHidden = false;
        _deleteOffset = 0;
        // A capture that finished under Help or Operations becomes the review in its own place on the stack (H-07).
        if (!Become(Page.Capturing, Page.DeleteReview)) _page = Page.DeleteReview;
        FieldOf(Page.DeleteReview)!.Set("", 32);
        PrepareDelete();
    }

    private void PrepareDelete()
    {
        var draft = _deleteDraft!;
        int generation = ++_deleteGeneration;
        _deleteReview = null;
        _ = ReceiveDeleteReviewAsync(draft.PrepareAsync(new LocalDeleteInput(_deletePermanent, _deleteHidden)), generation);
    }

    private async Task ReceiveDeleteReviewAsync(Task<LocalDeleteReview> pending, int generation)
    {
        LocalDeleteReview review;
        try { review = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _owner.Post(() =>
        {
            if (_disposed || generation != _deleteGeneration || !IsLive(Page.DeleteReview)) return;
            _deleteReview = review;
            _deleteTwins = TerminalText.NormalizationTwins(review.Roots.Select(root => LeafName(root.Path)));
            _deleteLookAlikes = new(StringComparer.Ordinal);
            FindLocalLookAlikes(review.Roots.Select(root => root.Path).ToArray(), flagged =>
            {
                if (_disposed || generation != _deleteGeneration || !ReferenceEquals(_deleteReview, review)) return;
                _deleteLookAlikes = flagged;
                Changed?.Invoke();
            });
            Changed?.Invoke();
        });
    }

    private void DeleteReviewKey(KeyChord key, string? text)
    {
        if (key.Mods == KeyMods.None)
        {
            switch (key.Key)
            {
                case "Escape":
                    CloseDeleteReview();
                    _status = "Nothing was deleted.";
                    return;
                case "F4":
                    _deleteHidden = !_deleteHidden;
                    _deleteOffset = 0;
                    PrepareDelete();
                    return;
                case "Up": _deleteOffset = Math.Max(0, _deleteOffset - 1); return;
                case "Down": _deleteOffset++; return;
                // Every reviewed name in full, with any look-alike (H-12).
                case "F3" when _deleteReview is { Roots.Count: > 0 } shownReview:
                    OpenFullNames(_deletePermanent ? "DELETE PERMANENTLY" : "MOVE TO " + RecycleText.BareDestination.ToUpperInvariant(),
                        shownReview.Roots.Select(root => FullNameLine(root.Path, isPath: true,
                            _deleteTwins.Contains(LeafName(root.Path)), _deleteLookAlikes.GetValueOrDefault(root.Path))));
                    return;
                case "PageUp": _deleteOffset = Math.Max(0, _deleteOffset - _deletePage); return;
                case "PageDown": _deleteOffset += _deletePage; return;
                case "Enter": SubmitDelete(); return;
            }
        }
        if (!_deletePermanent) return;
        Edit(key, text);
    }

    /// <summary>Exactly the word asked for, in any case (M-44): a deliberate act, not a near miss.</summary>
    private bool PermanentConfirmed => Typed(FieldText, PermanentConfirmation);

    private void SubmitDelete()
    {
        if (!CanAccept)
        {
            _sizeBlockedApproval = true;
            return;
        }
        if (_deletePermanent && !PermanentConfirmed)
        {
            _status = TypeWordRefusal(PermanentConfirmation, "delete permanently");
            return;
        }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost || _deleteDraft is not { } draft ||
                _deleteReview is not { IsPrepared: true } review) return;
            if (!draft.IsCurrent(review))
            {
                _status = $"The folder or selection changed since this review: Esc, then {(review.Input.Permanent ? "Shift+F8" : "F8")} reviews it again.";
                return;
            }
            var origin = Active;
            try
            {
                var job = draft.Submit(review, _jobs, job =>
                {
                    _origins.TryAdd(job, (origin, draft.SourceLocation, draft.MarkRevision));
                    origin.RememberOperation(job.Request.Sources);
                });
                _status = $"{job.ShortId} accepted: {(review.Input.Permanent ? "deleting" : "moving to " + RecycleText.Destination)} " +
                    $"{UiCount(review.RootCount)} item{(review.RootCount == 1 ? "" : "s")} - F12 opens Operations";
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
            { _status = error.Message; }
            finally { CloseDeleteReview(); }
        }
    }

    private void CloseDeleteReview()
    {
        _deleteGeneration++;
        _deleteDraft?.Dispose();
        _deleteDraft = null;
        _deleteReview = null;
        _deleteCapture = false;
        _sizeBlockedApproval = false;
        // A review that D opened in the disk usage table returns there (I-04); the analysis was read before the removal.
        bool toUsage = _usageDeleteReturn && _usage is not null;
        _usageDeleteReturn = false;
        ClosePage(Page.DeleteReview, toUsage ? Page.DiskUsage : Page.Panels);
        if (toUsage) AppendStatus("The analysis was read before; R reads it again for new totals.");
    }

    private int DeleteListHeight => Math.Max(1, _height - (_deletePermanent ? 13 : 10));

    private void DrawDeleteReview(TerminalFrame frame)
    {
        var draft = _deleteDraft;
        var review = _deleteReview;
        bool permanent = _deletePermanent;
        frame.Put(0, 0, permanent ? "=^.^=  DELETE PERMANENTLY" : "=^.^=  MOVE TO " + RecycleText.BareDestination.ToUpperInvariant(), true,
            tone: permanent ? FrameTone.Warning : FrameTone.Accent);
        if (draft is null) return;
        frame.Put(1, 0, "From " + TerminalText.ReviewPath(draft.SourceLocation.Path, Math.Max(10, _width - 5)), limit: _width,
            tone: FrameTone.Target);
        int count = draft.EffectiveCount(_deleteHidden);
        string hidden = draft.HiddenRootCount == 0 ? "" : _deleteHidden
            ? $"   {UiCount(draft.HiddenRootCount)} hidden mark{Plural(draft.HiddenRootCount)} included (F4 leaves them out)"
            : $"   {UiCount(draft.HiddenRootCount)} hidden mark{Plural(draft.HiddenRootCount)} left out (F4 includes them)";
        frame.Put(2, 0, $"{UiCount(count)} item{Plural(count)}" + hidden, limit: _width,
            tone: draft.HiddenRootCount > 0 && _deleteHidden ? FrameTone.Warning : FrameTone.Mark);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));

        int listTop = 4, listHeight = DeleteListHeight;
        if (review is null)
        {
            frame.Put(listTop, 0, $"Checking each item's identity… {UiCount(draft.PreparedRootCount)}/{UiCount(count)}", tone: FrameTone.Muted);
            // A permanent deletion counts what its folders hold: how far it is and where, so a large folder does not look
            // frozen (L-67).
            if (draft.ScanProgress is { Folder: { } folder } scan && listHeight > 2)
            {
                frame.Put(listTop + 1, 0, $"Counted {Many(scan.Entries, "item")} inside so far; reading", tone: FrameTone.Muted);
                frame.Put(listTop + 2, 2, TerminalText.ReviewPath(folder, Math.Max(10, _width - 3)), limit: _width - 2,
                    tone: FrameTone.Muted, role: TerminalRole.Path);
            }
        }
        else if (review.Roots.Count == 0)
        {
            frame.Put(listTop, 0, TerminalText.Evidence(review.Problem ?? "Nothing to review."), limit: _width, tone: FrameTone.Warning);
        }
        else
        {
            // Names keep their ends (H-12); rows that still read alike are marked, and the list's last row then says so.
            string[] rows = [];
            LocalDeleteRoot[] shown = [];
            string? note = null;
            (_deleteOffset, _deletePage) = ScrollReviewList(review.Roots.Count, listHeight, _deleteOffset, (start, height) =>
            {
                shown = review.Roots.Skip(start).Take(height).ToArray();
                rows = ReviewRows(shown.Select(root => RootItem(root, permanent)).ToArray(), _width, _deleteTwins,
                    out bool alike, out bool cut);
                note = ListNote(alike, cut);
                return note is not null;
            });
            for (int row = 0; row < rows.Length; row++)
                frame.Put(listTop + row, 0, rows[row], limit: _width,
                    tone: shown[row].TrashProblem is not null || _deleteLookAlikes.ContainsKey(shown[row].Path)
                        ? FrameTone.Warning : FrameTone.Default);
            if (note is not null && listHeight > 1)
                frame.Put(listTop + listHeight - 1, 0, note, limit: _width, tone: FrameTone.Muted);
        }

        int summary = listTop + listHeight, summaryLines = 1;
        if (review is { Problem: { } problem } && review.Roots.Count > 0)
            frame.Put(summary, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (review is not null && permanent)
        {
            // The counts are of what the listed folders hold, the bytes of every file: "0 files ... inside, 23 B in files"
            // for one file contradicted itself (the twelfth review), so each part names its own scope.
            string atLeast = review.Partial ? "at least " : "";
            string total = !review.Roots.Any(root => root.Kind == LocalDeleteRootKind.Folder)
                ? $"Only the listed items; {TerminalText.Bytes(review.Bytes)} in files."
                : $"In folders: {atLeast}{UiCount(review.Files)} file{Plural(review.Files)}, " +
                $"{UiCount(review.Folders)} folder{Plural(review.Folders)}, {UiCount(review.Links)} link{Plural(review.Links)}" +
                (review.Other > 0 ? $", {UiCount(review.Other)} other" : "") + $"; {atLeast}{TerminalText.Bytes(review.Bytes)} in all files" +
                (review.Partial ? " (counting stopped early)" : "") + ".";
            // Whole on two rows at most: a long count was cut at 60 columns.
            var wrapped = TerminalText.WordWrap(total, Math.Max(20, _width - 1)).Take(2).ToArray();
            for (int line = 0; line < wrapped.Length; line++) frame.Put(summary + line, 0, wrapped[line], limit: _width, tone: FrameTone.Target);
            summaryLines = Math.Max(1, wrapped.Length);
        }
        else if (review is not null)
        {
            int staying = review.RootCount - review.TrashableCount;
            string goes = review.TrashableCount == 1 ? "goes" : "go";
            frame.Put(summary, 0, staying == 0
                ? review.RootCount == 1
                    ? FitKeys(_width, $"It goes to {TerminalText.TheBin} on its own file system. Nothing is deleted.",
                        $"It goes to {TerminalText.TheBin}; nothing is deleted.")
                    : FitKeys(_width, $"All {UiCount(review.RootCount)} go to {TerminalText.TheBin} on their own file system. Nothing is deleted.",
                        $"All {UiCount(review.RootCount)} go to {TerminalText.TheBin}; nothing is deleted.")
                : FitKeys(_width, $"{UiCount(review.TrashableCount)} {goes} to {TerminalText.TheBin}; {UiCount(staying)} cannot and will " +
                        (staying == 1 ? "stay where it is." : "stay where they are."),
                    $"{UiCount(review.TrashableCount)} {goes} to {TerminalText.TheBin}; {UiCount(staying)} " +
                        (staying == 1 ? "stays where it is." : "stay where they are.")),
                limit: _width, tone: staying == 0 ? FrameTone.Success : FrameTone.Warning);
        }
        if (review is not null && (review.Mounts > 0 || review.Unreadable > 0 || review.Unaddressable > 0))
        {
            string kept = (review.Mounts > 0 ? $"{UiCount(review.Mounts)} mounted file system{Plural(review.Mounts)} inside will be kept. " : "") +
                (review.Unreadable > 0 ? $"{UiCount(review.Unreadable)} unreadable folder{Plural(review.Unreadable)} may be kept. " : "") +
                (review.Unaddressable > 0 ? $"{UiCount(review.Unaddressable)} name{Plural(review.Unaddressable)} not valid UTF-8 (not counted) " +
                    "cannot be deleted here: they and the folders that hold them stay." : "");
            var lines = TerminalText.WordWrap(kept.TrimEnd(), Math.Max(20, _width - 1)).Take(2).ToArray();
            for (int line = 0; line < lines.Length; line++) frame.Put(summary + summaryLines + line, 0, lines[line], tone: FrameTone.Warning);
        }
        if (permanent)
        {
            // The rule and the field in M-44's words, as every other review says them.
            frame.Put(_height - 5, 0, FitKeys(_width, "Deletes exactly what was reviewed; no copy is kept. Links go as links, never followed.",
                "No copy is kept. Links go as links, never followed."), limit: _width, tone: FrameTone.Warning);
            frame.Put(_height - 4, 0, TypeWordRule(PermanentConfirmation), limit: _width, tone: FrameTone.Muted);
            PutField(frame, _height - 3, TypeWordLabel(PermanentConfirmation), PermanentConfirmed ? FrameTone.Warning : FrameTone.Target);
        }
        else
        {
            string bin = OperatingSystem.IsWindows() ? "The Recycle Bin" : "Trash";
            frame.Put(_height - 3, 0, FitKeys(_width, bin + " keeps items restorable. Items changed since this review stay put.",
                bin + " keeps items restorable; items changed since stay put.",
                "Restorable from " + TerminalText.TheBin + "; changed items stay put."), limit: _width, tone: FrameTone.Muted);
        }
        string state = !CanAccept ? "Approval paused until the terminal is at least 60 x 18." :
            review is null ? "Start unavailable until every item is checked." :
            !review.IsPrepared ? "Nothing can be deleted from this review." :
            _deleteDraft is { } currentDraft && !currentDraft.IsCurrent(review)
                ? $"The folder or selection changed since this review: Esc, then {(permanent ? "Shift+F8" : "F8")} reviews it again." :
            permanent && !PermanentConfirmed ? "Waiting for the typed confirmation." : "Ready.";
        frame.Put(_height - 2, 0, state, limit: _width, tone: review is { IsPrepared: true } ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, permanent
            ? FitKeys(_width,
                "Enter Delete permanently   F4 Hidden marks   Up/Down PgUp/PgDn Scroll   Esc Cancel",
                "Enter Delete permanently  F4 Hidden marks  Up/Down PgUp/PgDn Scroll  Esc Cancel",
                "Enter Delete permanently  F4 Hidden  Up/Down PgUp/PgDn Scroll  Esc Cancel",
                "Enter Delete  F4 Hidden  Up/Down Scroll  Esc Cancel")
            : FitKeys(_width,
                "Enter Move to " + RecycleText.BareDestination + "   F4 Hidden marks   Up/Down PgUp/PgDn Scroll   Esc Cancel",
                "Enter Move to " + RecycleText.BareDestination + "  F4 Hidden  Up/Down PgUp/PgDn Scroll  Esc Cancel",
                "Enter " + RecycleText.BareDestination + "  F4 Hidden  Up/Down PgUp/PgDn Scroll  Esc Cancel",
                "Enter " + RecycleText.BareDestination + "  F4 Hidden  Up/Down Scroll  Esc Cancel"),
            limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>One reviewed root as a row: its kind, its name (which keeps its end), then its counts (H-12).</summary>
    private ReviewItem RootItem(LocalDeleteRoot root, bool permanent)
    {
        string name = LeafName(root.Path);
        string? looksLike = _deleteLookAlikes.GetValueOrDefault(root.Path);
        if (root.TrashProblem is { } problem) return new("  stays   ", name, "   " + problem, LooksLike: looksLike);
        return root.Kind switch
        {
            LocalDeleteRootKind.Folder => new("  folder  ", name, "/" + (permanent
                ? $"   {(root.Partial ? "at least " : "")}{UiCount(root.Files)} file{Plural(root.Files)}, {UiCount(root.Folders)} folder{Plural(root.Folders)}" +
                  (root.Links > 0 ? $", {UiCount(root.Links)} link{Plural(root.Links)}" : "") + $", {TerminalText.Bytes(root.Bytes)}" +
                  (root.Mounts > 0 ? $", {UiCount(root.Mounts)} mount kept" : "")
                : ""), LooksLike: looksLike),
            LocalDeleteRootKind.Link => new("  link    ", name, "   removed as a link; its target stays", LooksLike: looksLike),
            LocalDeleteRootKind.Special => new("  special ", name, LooksLike: looksLike),
            _ => new("  file    ", name, "   " + TerminalText.Bytes(root.Bytes), LooksLike: looksLike),
        };
    }

    private static string Plural(long count) => count == 1 ? "" : "s";
}
