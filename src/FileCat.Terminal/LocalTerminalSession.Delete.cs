using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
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
                PathRefusal, stop.Token), generation, stop);
            return;
        }
        _deleteDraft = LocalDeleteDraft.Capture(source, _owner, _io, _jobs.FileOperations, PathRefusal, focusedOnly);
        if (_deleteDraft is null) { _status = OperationsMsg.FocusMarkItemToDeleteText; return; }
        _usageDeleteReturn = toUsage;
        EnterDeleteReview();
    }

    private async Task ReceiveCapturedDeleteDraftAsync(Task<LocalDeleteDraft?> pending, int generation,
        CancellationTokenSource stop)
    {
        LocalDeleteDraft? draft;
        LocalizedText? failure = null;
        try { draft = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { stop.Dispose(); return; }
        catch (Exception ex)
        {
            draft = null;
            failure = OperationsMsg.SelectionCaptureFailedDetailText(ErrorText.ForPeople(ex));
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
                        _status = failure ?? (_deletePermanent
                            ? OperationsMsg.SelectionChangedPressShiftF8ToReviewText()
                            : OperationsMsg.SelectionChangedPressF8ToReviewText());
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
                    _status = OperationsMsg.NothingDeletedText;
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
                    OpenFullNames(DeleteTitle,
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
    private bool PermanentConfirmed => Typed(FieldText, TypedWord.Delete);

    private void SubmitDelete()
    {
        if (!CanAccept)
        {
            _sizeBlockedApproval = true;
            return;
        }
        if (_deletePermanent && !PermanentConfirmed)
        {
            _status = SessionMsg.TypeWordThenPressEnterToDeletePermanentlyText(WordToType(TypedWord.Delete));
            return;
        }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost || _deleteDraft is not { } draft ||
                _deleteReview is not { IsPrepared: true } review) return;
            if (!draft.IsCurrent(review))
            {
                _status = DeleteReviewIsOld(review.Input.Permanent);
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
                _status = review.Input.Permanent ? OperationsMsg.DeletionAcceptedText(job.ShortId, review.RootCount)
                    : OperationsMsg.MoveToBinAcceptedText(RecycleText.Kind, job.ShortId, review.RootCount);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
            { _status = ErrorText.ForPeople(error); }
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
        if (toUsage) AppendStatus(OperationsMsg.AnalysisReadBeforeRReadsItText());
    }

    private int DeleteListHeight => Math.Max(1, _height - (_deletePermanent ? 13 : 10));

    private LocalizedText DeleteTitle => _deletePermanent ? OperationsMsg.DeletePermanentlyTitleText : OperationsMsg.MoveToBinTitleText(RecycleText.Kind);

    /// <summary>The panel changed since the review: which key makes a new one.</summary>
    private static LocalizedText DeleteReviewIsOld(bool permanent) => permanent
        ? OperationsMsg.FolderSelectionChangedSinceThisReviewText() : OperationsMsg.FolderSelectionChangedSinceThisReviewEscText();

    private void DrawDeleteReview(TerminalFrame frame)
    {
        var draft = _deleteDraft;
        var review = _deleteReview;
        bool permanent = _deletePermanent;
        frame.PutTitle(DeleteTitle, permanent ? FrameTone.Warning : FrameTone.Accent);
        if (draft is null) return;
        LocalizedText from = DisplayMsg.FromLabelText;
        PutPathFact(frame, 1, from, TerminalText.Width(from) + 1, draft.SourceLocation.Path, FrameTone.Target, spare: 0);
        int count = draft.EffectiveCount(_deleteHidden);
        LocalizedText? hidden = draft.HiddenRootCount == 0 ? null : _deleteHidden
            ? OperationsMsg.CountHiddenMarksIncludedF4LeavesText(draft.HiddenRootCount)
            : OperationsMsg.CountHiddenMarksLeftOutF4Text(draft.HiddenRootCount);
        frame.Put(2, 0, TerminalText.InRow(3, DisplayMsg.ItemCountText(count), hidden), limit: _width,
            tone: draft.HiddenRootCount > 0 && _deleteHidden ? FrameTone.Warning : FrameTone.Mark);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));

        int listTop = 4, listHeight = DeleteListHeight;
        if (review is null)
        {
            frame.Put(listTop, 0, OperationsMsg.CheckingEachItemsIdentityPreparedRootCountCountText(draft.PreparedRootCount, count), tone: FrameTone.Muted);
            // A permanent deletion counts what its folders hold: how far it is and where, so a large folder does not look
            // frozen (L-67).
            if (draft.ScanProgress is { Folder: { } folder } scan && listHeight > 2)
            {
                frame.Put(listTop + 1, 0, OperationsMsg.ItemsCountedInsideSoFarText(scan.Entries), tone: FrameTone.Muted);
                frame.Put(listTop + 2, 2, TerminalText.ReviewPath(folder, Math.Max(10, _width - 3)), limit: _width - 2,
                    tone: FrameTone.Muted, role: TerminalRole.Path);
            }
        }
        else if (review.Roots.Count == 0)
        {
            frame.Put(listTop, 0, review.Problem ?? OperationsMsg.NothingToReviewText, limit: _width, tone: FrameTone.Warning);
        }
        else
        {
            // Names keep their ends (H-12); rows that still read alike are marked, and the list's last row then says so.
            TerminalLine[] rows = [];
            LocalDeleteRoot[] shown = [];
            LocalizedText? note = null;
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
            frame.Put(summary, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (review is not null && permanent)
        {
            // The counts are of what the listed folders hold, the bytes of every file: "0 files ... inside, 23 B in files"
            // for one file contradicted itself (the twelfth review), so each part names its own scope.
            var total = !review.Roots.Any(root => root.Kind == LocalDeleteRootKind.Folder)
                ? OperationsMsg.OnlyListedItemsText(review.Bytes)
                : OperationsMsg.InsideListedFoldersText(review.Partial ? CountingEnd.StoppedEarly : CountingEnd.Complete,
                    InsideFolders(review.Files, review.Folders, review.Links, review.Other), review.Bytes);
            // Whole on two rows at most: a long count was cut at 60 columns.
            var wrapped = TerminalText.WordWrap(total, Math.Max(20, _width - 1), 2);
            for (int line = 0; line < wrapped.Length; line++) frame.Put(summary + line, 0, wrapped[line], limit: _width, tone: FrameTone.Target);
            summaryLines = Math.Max(1, wrapped.Length);
        }
        else if (review is not null)
        {
            int staying = review.RootCount - review.TrashableCount;
            var bin = RecycleText.Kind;
            frame.Put(summary, 0, FitKeys(_width, staying == 0
                ? review.RootCount == 1 ? OperationsMsg.GoesToBin(bin) : OperationsMsg.AllGoToBin(bin, review.RootCount)
                : [.. OperationsMsg.SomeStay(staying).Select(stay => Fmt.Clauses(OperationsMsg.SomeGoToBinText(bin, review.TrashableCount), stay))]),
                limit: _width, tone: staying == 0 ? FrameTone.Success : FrameTone.Warning);
        }
        if (review is not null && (review.Mounts > 0 || review.Unreadable > 0 || review.Unaddressable > 0))
        {
            var kept = Fmt.Sentences(
                review.Mounts > 0 ? OperationsMsg.CountMountedFileSystemsInsideWillText(review.Mounts) : null,
                review.Unreadable > 0 ? OperationsMsg.CountUnreadableFoldersMayKeptText(review.Unreadable) : null,
                review.Unaddressable > 0 ? OperationsMsg.CountNamesNotValidUtf8Text(review.Unaddressable) : null);
            var lines = TerminalText.WordWrap(kept, Math.Max(20, _width - 1), 2);
            for (int line = 0; line < lines.Length; line++) frame.Put(summary + summaryLines + line, 0, lines[line], tone: FrameTone.Warning);
        }
        if (permanent)
        {
            // The rule and the field in M-44's words, as every other review says them.
            frame.Put(_height - 5, 0, FitKeys(_width, OperationsMsg.DeletesExactlyWhatReviewedNoCopy()), limit: _width, tone: FrameTone.Warning);
            frame.Put(_height - 4, 0, TypeWordRule(TypedWord.Delete), limit: _width, tone: FrameTone.Muted);
            PutField(frame, _height - 3, TypeWordLabel(TypedWord.Delete), PermanentConfirmed ? FrameTone.Warning : FrameTone.Target);
        }
        else
        {
            frame.Put(_height - 3, 0, FitKeys(_width, OperationsMsg.BinKeepsItemsRestorable(RecycleText.Kind)), limit: _width, tone: FrameTone.Muted);
        }
        LocalizedText state = !CanAccept ? OperationsMsg.ApprovalPausedUntilTerminalAtLeastText :
            review is null ? OperationsMsg.StartUnavailableUntilCheckedText :
            !review.IsPrepared ? OperationsMsg.NothingCanBeDeletedText :
            _deleteDraft is { } currentDraft && !currentDraft.IsCurrent(review) ? DeleteReviewIsOld(permanent) :
            permanent && !PermanentConfirmed ? OperationsMsg.WaitingForTypedConfirmationText : OperationsMsg.ReadyText;
        frame.Put(_height - 2, 0, state, limit: _width, tone: review is { IsPrepared: true } ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, permanent
            ? FitKeys(_width,
                OperationsMsg.EnterDeletePermanentlyF4HiddenMarks())
            : FitKeys(_width,
                OperationsMsg.MoveToBinKeys(RecycleText.Kind)),
            limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>One reviewed root as a row: its kind, its name (which keeps its end), then its counts (H-12).</summary>
    private ReviewItem RootItem(LocalDeleteRoot root, bool permanent)
    {
        string name = LeafName(root.Path);
        string? looksLike = _deleteLookAlikes.GetValueOrDefault(root.Path);
        if (root.TrashProblem is { } problem) return new(RootKindCell(OperationsMsg.RootStaysText), name, Behind(problem), LooksLike: looksLike);
        var kind = RootKindCell(OperationsMsg.DeletedRootKindText(root.Kind));
        return root.Kind switch
        {
            LocalDeleteRootKind.Folder => new(kind, name, permanent ? TerminalText.InRow(3, "/", FolderHolds(root)) : "/", LooksLike: looksLike),
            LocalDeleteRootKind.Link => new(kind, name, Behind(OperationsMsg.LinkGoesTargetStaysText), LooksLike: looksLike),
            LocalDeleteRootKind.Special => new(kind, name, LooksLike: looksLike),
            _ => new(kind, name, Behind(LocalizedText.Of(MessageArg.Size(root.Bytes, SizeStyle.Binary))), LooksLike: looksLike),
        };
        static TerminalLine Behind(LocalizedText text) => ((TerminalLine)text).Indent(3);
    }

    /// <summary>What a root is, or that it stays, in a column before the names.</summary>
    private static TerminalLine RootKindCell(LocalizedText word)
    {
        int widest = Widest(OperationsMsg.RootStaysText, OperationsMsg.DeletedRootKindText(LocalDeleteRootKind.File),
            OperationsMsg.DeletedRootKindText(LocalDeleteRootKind.Folder), OperationsMsg.DeletedRootKindText(LocalDeleteRootKind.Link),
            OperationsMsg.DeletedRootKindText(LocalDeleteRootKind.Special));
        return TerminalText.Row(new TerminalCell(word, widest + 1)).Indent(2);
    }

    /// <summary>"3 files, 2 folders, 1 link", and what is neither where there is any.</summary>
    private static LocalizedText InsideFolders(long files, long folders, long links, long other) => Fmt.List([
        OperationsMsg.FilesInFoldersText(files), OperationsMsg.FoldersInFoldersText(folders), OperationsMsg.LinksInFoldersText(links),
        .. other > 0 ? [OperationsMsg.OthersInFoldersText(other)] : Array.Empty<LocalizedText>()], ListKind.Plain);

    /// <summary>What a folder of the review holds, behind its name.</summary>
    private static LocalizedText FolderHolds(LocalDeleteRoot root)
    {
        List<LocalizedText> held = [OperationsMsg.FilesInFoldersText(root.Files), OperationsMsg.FoldersInFoldersText(root.Folders)];
        if (root.Links > 0) held.Add(OperationsMsg.LinksInFoldersText(root.Links));
        held.Add(LocalizedText.Of(MessageArg.Size(root.Bytes, SizeStyle.Binary)));
        if (root.Mounts > 0) held.Add(OperationsMsg.MountsKeptText(root.Mounts));
        var facts = Fmt.List(held, ListKind.Plain);
        return root.Partial ? OperationsMsg.AtLeastText(facts) : facts;
    }
}
