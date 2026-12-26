using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Fixed-length local hex edits. Every byte change is staged in memory before a separate journaled save.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class HexRun(TerminalHexEditor editor)
    {
        internal TerminalHexEditor Editor { get; } = editor;
        internal long Cursor;
        /// <summary>What the page says about the last key.</summary>
        internal LocalizedText Message = ViewersMsg.SelectByteThenEToStageText();
        internal byte[]? Before, After;
        internal byte[]? PendingValue;
        internal HexRecoveryRecord? Interrupted;
        internal HexRecoveryInspection? Inspection;
        internal string? JournalPath;
        internal string? Destination;
        internal DestinationPathReview? DestinationReview;
        internal long DestinationReviewGeneration;
        internal int ReviewOffset;
        internal bool Busy;
        internal Task? Work;

        /// <summary>F or B chose how to settle an interrupted save: its word is typed, then Enter applies it (M-44).</summary>
        internal TypedWord? RecoveryWord;
    }

    private HexRun? _hex;
    private bool _hexQuitAfterClose;
    private long _hexOpening;

    /// <summary>Save As's destination, checked: its folder is reviewed off the loop while the review page shows.</summary>
    private void ReviewHexSaveAsDestination(HexRun run, string destination)
    {
        run.Destination = destination;
        run.DestinationReview = null;
        run.ReviewOffset = 0;
        _page = Page.HexSaveAsReview;
        // Opened by Enter, whose held repeat would create the copy: the review asks first (C-01 condition 1; review round 4,
        // #8).
        AskFirst(_entries[^1]);
        long generation = ++run.DestinationReviewGeneration;
        _ = Task.Run(() =>
        {
            DestinationPathReview? review = null;
            LocalizedText? problem = null;
            try
            {
                string parent = Path.GetDirectoryName(destination)
                    ?? throw Fault.New<IOException>(ViewersMsg.ChooseDestinationInsideFolderText);
                review = DestinationPathReview.Capture(parent, _jobs.FileOperations, () => { });
                if (review.CreatesDirectory)
                    throw Fault.New<IOException>(ViewersMsg.SaveAsNeedsExistingDestinationFolderText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { problem = ErrorText.ForPeople(ex); }
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_hex, run) || !IsLive(Page.HexSaveAsReview) ||
                    run.DestinationReviewGeneration != generation) return;
                if (problem is not null)
                {
                    run.Message = ViewersMsg.DestinationReviewFailedDetailText(problem);
                    Become(IsHexPage, Page.HexSaveAs);
                }
                else run.DestinationReview = review;
                Changed?.Invoke();
            });
        });
    }

    private void OpenHexEditor() => OpenHexEditor(pathChecked: false);

    private void OpenHexEditor(bool pathChecked)
    {
        if (ExitPending()) return;
        if (_foregroundLost || Active.Location is not { IsFileSystem: true } location ||
            Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Offline | EntryFlags.Unavailable | EntryFlags.Protected))
        { _status = ViewersMsg.FocusOrdinaryLocalFileCompleteListingText; return; }
        string path = Path.Join(location.Path, entry.Name);
        // The path's refusal stats it: read off the loop, and the editor opens when it passes (review round 3, pages #3).
        if (!pathChecked) { WhenPanelPathAllowed(path, () => OpenHexEditor(pathChecked: true)); return; }
        var item = Active.GetItemRef(Active.FocusedStoreIndex);
        var sourceListing = Active;
        int sourceIndex = Active.FocusedStoreIndex;
        long opening = ++_hexOpening;
        var openingStatus = ViewersMsg.OpeningHexEditorText(PathValue.Local(path));
        _status = openingStatus;
        _ = Task.Run(() =>
        {
            TerminalHexEditor? editor = null;
            HexRecoveryRecord? interrupted = null;
            HexRecoveryInspection? inspection = null;
            LocalizedText? problem = null;
            try
            {
                if (!SourcePathReview.MatchesSelectionMetadata(item, _jobs.FileOperations))
                    throw Fault.New<IOException>(ViewersMsg.SelectedFileChangedSinceListingRefreshText);
                editor = new TerminalHexEditor(path, item.Size, item.Modified);
                foreach (string pending in HexSaveJournal.Pending(_paths.HexRecoveryDirectory))
                {
                    HexRecoveryRecord record = HexSaveJournal.Read(pending);
                    if (PathUtil.SafetyComparer.Equals(Path.GetFullPath(record.TargetPath), editor.Path))
                    { interrupted = record; inspection = editor.Inspect(record); break; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or
                InvalidDataException or ArgumentException)
            { problem = ErrorText.ForPeople(ex); editor?.Dispose(); editor = null; }
            if (!_owner.TryPost(() =>
            {
                // The open is over, done or given up: its message does not outlive it (L-37).
                if (!_disposed && _status == openingStatus) _status = null;
                if (_disposed || opening != _hexOpening || !IsLive(Page.Panels) ||
                    !ReferenceEquals(Active, sourceListing) || Active.Location != location ||
                    Active.FocusedStoreIndex != sourceIndex)
                {
                    editor?.Dispose();
                    if (!_disposed) Changed?.Invoke();
                    return;
                }
                if (editor is null) { _status = ViewersMsg.HexEditorUnavailableText(problem!); Changed?.Invoke(); return; }
                CloseHexEditor();
                var run = _hex = new HexRun(editor) { Interrupted = interrupted, Inspection = inspection };
                editor.PageLoaded += () => _owner.TryPost(() =>
                {
                    if (_disposed || !ReferenceEquals(_hex, run)) return;
                    if (_page == Page.HexValue && run.PendingValue is { } pending)
                        ReviewHexValue(run, pending);
                    Changed?.Invoke();
                });
                if (interrupted is not null)
                {
                    run.JournalPath = interrupted.JournalPath;
                    run.Message = ViewersMsg.InterruptedSaveThisExactPathNeedsText;
                    Become(Page.Panels, Page.HexInterrupted);
                }
                else Become(Page.Panels, Page.HexEdit);
                Changed?.Invoke();
            }, () => editor?.Dispose())) editor?.Dispose();
        });
    }

    private void HexKey(KeyChord key, string? text)
    {
        if (_hex is not { } run) { _page = Page.Panels; return; }
        if (_page == Page.HexSaving) return;
        if (_page == Page.HexExitReview)
        {
            if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("K", KeyMods.None))
            { _page = run.Interrupted is null && run.JournalPath is null ? Page.HexEdit : Page.HexInterrupted; _hexQuitAfterClose = false; }
            else if (key == new KeyChord("D", KeyMods.None))
            {
                bool quit = _hexQuitAfterClose;
                CloseHexEditor();
                _page = Page.Panels;
                if (quit) OpenQuit();
            }
            return;
        }
        if (_page == Page.HexInterrupted)
        {
            // While an outcome's word is asked for, the keys type it: Enter applies, Esc keeps the journal (M-44).
            if (run.RecoveryWord is { } word)
            {
                if (key == new KeyChord("Escape", KeyMods.None)) { run.RecoveryWord = null; run.Message = ViewersMsg.NothingAppliedJournalKeptText; return; }
                if (key != new KeyChord("Enter", KeyMods.None)) { Edit(key, text); return; }
                if (!Typed(FieldText, word))
                { run.Message = HexWordRefusal(word); return; }
                run.RecoveryWord = null;
                if (run.Interrupted is { } chosen && run.Inspection?.Blocker is null)
                {
                    bool rollback = word == TypedWord.Rollback;
                    BeginHexWork(run, () => { run.Editor.Recover(chosen, rollback); return rollback
                        ? ViewersMsg.OriginalBytesRestoredVerifiedYourStagedText
                        : ViewersMsg.SaveFinishedAllChangedBytesFlushedText; },
                        () => { run.Interrupted = null; run.Inspection = null; run.JournalPath = null; Become(IsHexPage, Page.HexEdit); });
                }
                return;
            }
            if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.HexExitReview; return; }
            // F or B chooses the outcome; its word, typed, then Enter, applies it: no bare letter changes the file.
            if (run.Interrupted is not null && run.Inspection?.Blocker is null &&
                key.Mods == KeyMods.None && key.Key is "F" or "B")
            {
                var chosen = key.Key == "B" ? TypedWord.Rollback : TypedWord.Finish;
                run.RecoveryWord = chosen;
                _field.Set("", 16);
                run.Message = TypeWordRule(chosen);
            }
            return;
        }
        if (_page is Page.HexValue or Page.HexGoTo or Page.HexSaveAs)
        {
            if (key == new KeyChord("Escape", KeyMods.None))
            { run.PendingValue = null; _page = Page.HexEdit; return; }
            if (key != new KeyChord("Enter", KeyMods.None))
            { run.PendingValue = null; Edit(key, text); return; }
            if (_page == Page.HexValue)
            {
                if (!TryParseHexBytes(FieldText, out var replacement, out var problem))
                { run.Message = problem!; return; }
                ReviewHexValue(run, replacement!);
                return;
            }
            if (_page == Page.HexGoTo)
            {
                string value = FieldText.Trim();
                if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
                if (!long.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long offset) ||
                    offset < 0 || offset >= run.Editor.Length)
                { run.Message = ViewersMsg.EnterHexByteOffsetFrom0Text((run.Editor.Length - 1)); return; }
                run.Cursor = offset; run.Message = ViewersMsg.AtOffsetText(offset); _page = Page.HexEdit;
                return;
            }
            string typed = FieldText, destination;
            if (!Path.IsPathFullyQualified(typed))
            { run.Message = ViewersMsg.EnterAbsoluteLocalPathNewCopyText; return; }
            try { destination = Path.GetFullPath(typed); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            { run.Message = ViewersMsg.InvalidOutputPathDetailText(ErrorText.ForPeople(ex)); return; }
            // The path's refusal and whether its name exists stat it: read off the loop, and the review opens when they pass,
            // for this very path (review round 3, pages #3). A refusal names the link (pages #10).
            var paths = _paths;
            var exists = ViewersMsg.ThatNameExistsSaveAsCreatesText;
            var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(destination));
            run.Message = checking;
            CheckOffLoop(destination, () => paths.RefusalShown(destination) ??
                    (File.Exists(destination) || Directory.Exists(destination) ? exists : null),
                () => ReferenceEquals(_hex, run) && VisiblePage == Page.HexSaveAs && FieldText == typed,
                problem =>
                {
                    if (problem is not null) { run.Message = problem; return; }
                    ReviewHexSaveAsDestination(run, destination);
                }, late: problem => run.Message = problem.Shown,
                dropped: () => { if (run.Message == checking) run.Message = ViewersMsg.SaveAsLeftNothingSavedText; });
            return;
        }
        if (_page == Page.HexSaveAsReview)
        {
            if (ScrollHexReview(run, key)) return;
            if (key == new KeyChord("Escape", KeyMods.None))
            { ++run.DestinationReviewGeneration; run.DestinationReview = null; _page = Page.HexSaveAs; return; }
            if (key == new KeyChord("Enter", KeyMods.None) && run.Destination is { } destination &&
                run.DestinationReview is { } reviewedDestination)
                BeginHexWork(run, () =>
                {
                    if (_paths.Refusal(destination) is { } refusal) throw Fault.New<IOException>(refusal);
                    HexSaveAsResult saved = run.Editor.SaveNew(destination, reviewedDestination);
                    return Fmt.Sentences(
                        ViewersMsg.CreatedVerifiedNewEditedCopyAtText(PathValue.Local(destination)),
                        saved.OriginMark == HexOriginMark.Lost ? ViewersMsg.WarningSourceDownloadMarkCouldNotText : null,
                        ViewersMsg.OriginalStillHasStagedEditsText);
                }, () => { run.Destination = null; run.DestinationReview = null; Become(IsHexPage, Page.HexEdit); });
            return;
        }
        if (_page == Page.HexValueReview)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.HexValue; return; }
            if (key == new KeyChord("Enter", KeyMods.None) && run.Before is { } before && run.After is { } after)
            {
                try
                {
                    run.Editor.Stage(run.Cursor, before, after);
                    run.Message = ViewersMsg.StagedBytesInMemoryText(after.Length, run.Cursor);
                    run.Cursor = Math.Min(run.Editor.Length - 1, run.Cursor + after.Length);
                    run.Before = run.After = null;
                    _page = Page.HexEdit;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
                { run.Message = ErrorText.ForPeople(ex); _page = Page.HexEdit; }
            }
            return;
        }
        if (_page == Page.HexSaveReview)
        {
            if (ScrollHexReview(run, key)) return;
            if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.HexEdit; return; }
            if (key == new KeyChord("Enter", KeyMods.None))
                BeginHexWork(run, () => { run.Editor.SaveInPlace(_paths.HexRecoveryDirectory);
                    return ViewersMsg.SavedFlushedReadBackReviewedBytesText; },
                    () => { Become(IsHexPage, Page.HexEdit); Active.Refresh(); });
            return;
        }
        if (key.Mods != KeyMods.None) return;
        int perRow = HexEditorPerRow(run.Editor.Length);
        int rows = Math.Max(1, _height - 10);
        switch (key.Key)
        {
            case "Escape":
                if (run.Editor.DirtyBytes == 0 && run.JournalPath is null)
                { CloseHexEditor(); _page = Page.Panels; }
                else { _hexQuitAfterClose = false; _page = Page.HexExitReview; }
                break;
            case "Left" or "H": run.Cursor = Math.Max(0, run.Cursor - 1); break;
            case "Right" or "L": run.Cursor = Math.Min(run.Editor.Length - 1, run.Cursor + 1); break;
            case "Up" or "K": run.Cursor = Math.Max(0, run.Cursor - perRow); break;
            case "Down" or "J": run.Cursor = Math.Min(run.Editor.Length - 1, run.Cursor + perRow); break;
            case "PageUp": run.Cursor = Math.Max(0, run.Cursor - rows * perRow); break;
            case "PageDown": run.Cursor = Math.Min(run.Editor.Length - 1, run.Cursor + rows * perRow); break;
            case "Home": run.Cursor = 0; break;
            case "End": run.Cursor = run.Editor.Length - 1; break;
            case "G": _field.Set("", 32); _page = Page.HexGoTo; break;
            case "E": _field.Set("", 23); _page = Page.HexValue; break;
            case "U": run.Message = run.Editor.Undo() ? ViewersMsg.UndidLastStagedEditText : ViewersMsg.NoStagedEditToUndoText; break;
            case "Y": run.Message = run.Editor.Redo() ? ViewersMsg.RedidStagedEditText : ViewersMsg.NoStagedEditToRedoText; break;
            case "S" when run.Editor.DirtyBytes > 0: run.ReviewOffset = 0; _page = Page.HexSaveReview; break;
            case "S": run.Message = ViewersMsg.NoChangedBytesToSaveText; break;
            case "A": _field.Set(SuggestHexCopyName(run.Editor.Path)); _page = Page.HexSaveAs; break;
        }
    }

    /// <summary>Bytes on a hex editor row: 16 where the offset, their hex and their text fit the screen, else 8.</summary>
    private int HexEditorPerRow(long length) => _width >= TerminalText.HexOffsetDigits(length) + 72 ? 16 : 8;

    private static string SuggestHexCopyName(string path) => Path.Combine(Path.GetDirectoryName(path)!,
        Path.GetFileNameWithoutExtension(path) + " (edited)" + Path.GetExtension(path));

    private void ReviewHexValue(HexRun run, byte[] replacement)
    {
        if (replacement.Length > run.Editor.Length - run.Cursor)
        { run.PendingValue = null; run.Message = ViewersMsg.EditExtendsPastOriginalEndThisText; return; }
        var before = new byte[replacement.Length];
        bool ready = run.Editor.TryRead(run.Cursor, before, out int read);
        if (!ready || read != before.Length)
        {
            run.PendingValue = run.Editor.ReadError is null ? replacement : null;
            run.Message = run.Editor.ReadError is { } error
                ? ViewersMsg.CannotReviewSelectedBytesDetailText(error)
                : ViewersMsg.LoadingSelectedBytesTheirReviewOpensText;
            return;
        }
        run.PendingValue = null;
        run.Before = before; run.After = replacement;
        run.Message = ViewersMsg.ReviewOriginalReplacementBytesBeforeStagingText;
        _page = Page.HexValueReview;
    }

    private bool ScrollHexReview(HexRun run, KeyChord key)
    {
        if (key.Mods != KeyMods.None) return false;
        int step = Math.Max(1, _height - 6);
        switch (key.Key)
        {
            case "Up": run.ReviewOffset = Math.Max(0, run.ReviewOffset - 1); return true;
            case "Down": run.ReviewOffset++; return true;
            case "PageUp": run.ReviewOffset = Math.Max(0, run.ReviewOffset - step); return true;
            case "PageDown": run.ReviewOffset += step; return true;
            case "Home": run.ReviewOffset = 0; return true;
            case "End": run.ReviewOffset = int.MaxValue; return true;
            default: return false;
        }
    }

    private static bool TryParseHexBytes(string text, out byte[]? bytes, out LocalizedText? problem)
    {
        bytes = null;
        string digits = new(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        problem = ViewersMsg.Enter1To8BytesAsText;
        if (digits.Length is < 2 or > 16 || (digits.Length & 1) != 0) return false;
        try { bytes = Convert.FromHexString(digits); problem = null; return true; }
        catch (FormatException) { return false; }
    }

    private void BeginHexWork(HexRun run, Func<LocalizedText> action, Action success)
    {
        if (run.Busy) return;
        run.Busy = true;
        _page = Page.HexSaving;
        run.Work = Task.Run(() =>
        {
            LocalizedText? result = null, problem = null;
            string? journal = null;
            HexRecoveryRecord? interrupted = null;
            HexRecoveryInspection? inspection = null;
            HexRecoveryInspection? afterFailure = null;
            try { using var claim = _jobs.BeginDirectMutation(); result = action(); }
            catch (HexSaveInterruptedException ex)
            {
                journal = ex.JournalPath;
                problem = ErrorText.ForPeople(ex);
                try { interrupted = HexSaveJournal.Read(journal); inspection = run.Editor.Inspect(interrupted); }
                catch (Exception read) when (read is IOException or InvalidDataException or UnauthorizedAccessException)
                { problem = Fmt.Sentences(problem, ViewersMsg.JournalCannotBeReadText(ErrorText.ForPeople(read))); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or NotSupportedException or InvalidOperationException)
            { problem = ErrorText.ForPeople(ex); }
            if (problem is not null && run.Interrupted is { } prior)
            {
                try { afterFailure = run.Editor.Inspect(prior); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { problem = Fmt.Sentences(problem, ViewersMsg.JournalStateNotReadText(ErrorText.ForPeople(ex))); }
            }
            _owner.TryPost(() =>
            {
                run.Busy = false;
                if (_disposed || !ReferenceEquals(_hex, run)) return;
                run.Message = problem ?? result ?? ViewersMsg.HexActionEndedText;
                if (afterFailure is not null) run.Inspection = afterFailure;
                if (journal is not null)
                {
                    run.Interrupted = interrupted;
                    run.Inspection = inspection;
                    run.JournalPath = journal;
                    Become(IsHexPage, Page.HexInterrupted);
                }
                else if (problem is null) success();
                else Become(IsHexPage, run.Interrupted is not null || run.JournalPath is not null ? Page.HexInterrupted : Page.HexEdit);
                Changed?.Invoke();
            });
        });
    }

    private void DrawHexEditor(TerminalFrame frame)
    {
        if (_hex is not { } run) return;
        if (_page is Page.HexSaveReview or Page.HexSaveAsReview)
        { DrawHexWriteReview(frame, run); return; }
        var editor = run.Editor;
        int perRow = HexEditorPerRow(editor.Length);
        // Every offset has the digits of the last one: past 4 GiB a ninth digit had moved the bytes one cell right of the
        // fixed columns the cursor and the staged marks were drawn at (M-52).
        int digits = TerminalText.HexOffsetDigits(editor.Length), hexColumn = digits + 3;
        int rows = Math.Max(1, _height - 10);
        // Where the bytes are only the background of a question they leave it rows.
        if (_page != Page.HexEdit) rows = ScrollRows(rows);
        frame.PutTitle(Fmt.Gap(ViewersMsg.HexPatchLocalTitleText, run.Busy ? ViewersMsg.HexSavingTitleText : ViewersMsg.HexFixedLengthTitleText));
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.PathEvidence(editor.Path), _width), role: TerminalRole.Path);
        frame.Put(2, 0, TerminalText.InRow(3, ViewersMsg.HexPositionText(run.Cursor, editor.Length - 1),
                PlainList(ViewersMsg.HexBytesChangedText(editor.DirtyBytes), ViewersMsg.HexBytesTouchedText(editor.TouchedBytes),
                    ViewersMsg.HexStagingLimitText(HexPatchOverlay.MaxTouchedBytes))),
            limit: _width, tone: editor.DirtyBytes > 0 ? FrameTone.Mark : FrameTone.Muted);
        // "*" after a byte marks it staged, so NO_COLOR shows what colour alone had marked (the eighteenth review).
        frame.Put(3, 0, TerminalText.Row(new(ViewersMsg.HexOffsetColumnText, digits + 1), new("", perRow * 3 + 2), new(TerminalText.Code("ASCII"), 8),
                new(editor.DirtyBytes > 0 ? ViewersMsg.HexStarStagedText : null, Math.Max(0, _width - digits - perRow * 3 - 11))),
            limit: _width, tone: FrameTone.Muted);
        long top = Math.Max(0, run.Cursor / perRow - rows / 2) * perRow;
        int count = (int)Math.Min((long)rows * perRow, editor.Length - top);
        var bytes = new byte[count];
        int read = 0;
        bool complete = !run.Busy && editor.TryRead(top, bytes, out read);
        for (int r = 0; r < rows && r * perRow < read; r++)
        {
            int amount = Math.Min(perRow, read - r * perRow);
            var slice = bytes.AsSpan(r * perRow, amount);
            string hex = string.Join(' ', slice.ToArray().Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
            string ascii = new(slice.ToArray().Select(value => value is >= 0x20 and <= 0x7e ? (char)value : '.').ToArray());
            long rowOffset = top + r * perRow;
            string bar = TerminalGlyphs.VerticalLine;
            string line = $"{TerminalText.HexOffset(rowOffset, digits)} {bar} {TerminalText.PadCell(hex, perRow * 3 - 1)} {bar} {ascii}";
            frame.Put(4 + r, 0, line, limit: _width, tone: (r & 1) == 0 ? FrameTone.Default : FrameTone.Muted);
            for (int i = 0; i < amount; i++)
            {
                long at = rowOffset + i;
                if (at == run.Cursor || editor.IsModified(at))
                {
                    // A staged byte off the cursor is a changed byte (M-37); its "*" stays the cue without color.
                    TerminalRole? changed = editor.IsModified(at) && at != run.Cursor ? TerminalRole.ChangedByte : null;
                    frame.Put(4 + r, hexColumn + i * 3, slice[i].ToString("X2", CultureInfo.InvariantCulture), at == run.Cursor,
                        tone: editor.IsModified(at) ? FrameTone.Success : FrameTone.Target, role: changed);
                    if (editor.IsModified(at)) frame.Put(4 + r, hexColumn + 2 + i * 3, "*", tone: FrameTone.Success);
                    frame.Put(4 + r, hexColumn + perRow * 3 + 2 + i, ascii[i].ToString(), at == run.Cursor,
                        tone: editor.IsModified(at) ? FrameTone.Success : FrameTone.Target, role: changed);
                }
            }
        }
        if (!complete && !run.Busy && read == 0) frame.Put(4, 0, ViewersMsg.LoadingHeldFileBytesText, tone: FrameTone.Muted);
        var message = editor.ReadError is { } error ? DisplayMsg.ViewerReadErrorText(error) : run.Message;
        // A message takes the spacer row above it when one row cannot hold it ("...before staging this change." was cut).
        var said = TerminalText.WordWrap(message.ToSegments(), Math.Max(1, _width - 1), rows: 2).ToList();
        for (int i = 0; i < said.Count; i++)
            frame.Put(_height - 4 - said.Count + i, 0, said[i], limit: _width,
                tone: editor.ReadError is null ? FrameTone.Muted : FrameTone.Warning);
        switch (_page)
        {
            case Page.HexValue:
                PutField(frame, _height - 3, ViewersMsg.NewHexBytesPromptText);
                frame.Put(_height - 1, 0, ViewersMsg.EnterReviewBytesEscBackText(), tone: FrameTone.Accent);
                break;
            case Page.HexValueReview:
                frame.Put(_height - 4, 0, ViewersMsg.HexChangeAtOffsetText(run.Cursor, Fmt.Route(
                        TerminalText.Code(Convert.ToHexString(run.Before ?? [])), TerminalText.Code(Convert.ToHexString(run.After ?? [])))),
                    limit: _width, tone: FrameTone.Target);
                frame.Put(_height - 2, 0, FitKeys(_width, ViewersMsg.ThisStagesBytesMemorySSeparately()),
                    limit: _width, tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, ViewersMsg.EnterStageTheseExactBytesEscText(), tone: FrameTone.Accent);
                break;
            case Page.HexGoTo:
                PutField(frame, _height - 3, ViewersMsg.HexOffsetPromptText);
                frame.Put(_height - 1, 0, ViewersMsg.EnterGoEscBackText(), tone: FrameTone.Accent);
                break;
            case Page.HexSaveAs:
                PutField(frame, _height - 3, ViewersMsg.NewFilePromptText);
                frame.Put(_height - 1, 0, ViewersMsg.EnterReviewNewFileEscBackText(), tone: FrameTone.Accent);
                break;
            case Page.HexSaving:
                frame.Put(_height - 2, 0, ViewersMsg.WritingCheckingThisStepCannotCanceledText, tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, ViewersMsg.WaitingJournaledActionToFinishText, tone: FrameTone.Accent);
                break;
            case Page.HexInterrupted:
                frame.Put(_height - 4, 0, FitKeys(_width, ViewersMsg.InterruptedPlaceSaveOriginalMayHold()), tone: FrameTone.Warning);
                var journal = DisplayMsg.JournalLabelText;
                if (run.Interrupted is { } record)
                    PutPathEnd(frame, _height - 3, journal, Widest(journal) + 1, TerminalText.PathEvidence(record.JournalPath), FrameTone.Target);
                else frame.Put(_height - 3, 0, FitKeys(_width, ViewersMsg.JournalUnreadableKeepIt()), limit: _width, tone: FrameTone.Target);
                if (run.Inspection is { } state)
                    frame.Put(_height - 2, 0, state.Blocker ??
                        ViewersMsg.HexRangesInFileText(state.OriginalRanges, state.ReplacedRanges, state.MixedRanges),
                        limit: _width, tone: state.Blocker is null ? FrameTone.Muted : FrameTone.Warning);
                if (run.RecoveryWord is { } asked)
                {
                    PutField(frame, _height - 2, TypeWordLabel(asked), FrameTone.Warning);
                    frame.Put(_height - 1, 0, SessionMsg.KeepTheJournalKeysText(WordText(asked)), tone: FrameTone.Warning);
                    break;
                }
                frame.Put(_height - 1, 0, run.Interrupted is null || run.Inspection?.Blocker is not null
                    ? ViewersMsg.EscLeaveRetainJournalText() : FitKeys(_width,
                        ViewersMsg.FFinishSaveBRollBack()), tone: FrameTone.Accent);
                break;
            case Page.HexExitReview:
                frame.Put(_height - 3, 0, run.JournalPath is null
                    ? FitKeys(_width, ViewersMsg.DiscardStagedBytes(editor.DirtyBytes))
                    : FitKeys(_width, ViewersMsg.LeaveHexEditor()), tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, run.JournalPath is null ? ViewersMsg.DDiscardLeaveKEscKeepText()
                    : ViewersMsg.DLeaveEditorKEscKeepText(), tone: FrameTone.Accent);
                break;
            default:
                frame.Put(_height - 2, 0, FitKeys(_width, ViewersMsg.ArrowsHjklMovePgUpPgDnPage()), tone: FrameTone.Accent);
                frame.Put(_height - 1, 0, ViewersMsg.SReviewPlaceSaveASaveText(), tone: FrameTone.Accent);
                break;
        }
    }

    private void DrawHexWriteReview(TerminalFrame frame, HexRun run)
    {
        bool newFile = _page == Page.HexSaveAsReview;
        frame.PutTitle(newFile ? ViewersMsg.HexCreateCopyTitleText : ViewersMsg.HexSaveOriginalTitleText);
        var lines = new List<(TerminalLine Text, FrameTone Tone)>
        {
            (PlainList(ViewersMsg.HexChangedBytesText(run.Editor.DirtyBytes), ViewersMsg.HexFixedFileLengthText(run.Editor.Length)), FrameTone.Mark),
            ("", FrameTone.Default),
            (newFile ? ViewersMsg.HexSourceUnchangedText : ViewersMsg.HexOriginalInPlaceText, FrameTone.Target),
        };
        lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(run.Editor.Path), Math.Max(1, _width - 1))
            .Select(line => ((TerminalLine)line, FrameTone.Default)));
        if (newFile)
        {
            lines.Add(("", FrameTone.Default));
            lines.Add((ViewersMsg.NewFileNeverReplacesExistingNameText, FrameTone.Target));
            lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(run.Destination ?? ""), Math.Max(1, _width - 1))
                .Select(line => ((TerminalLine)line, FrameTone.Default)));
            lines.Add(("", FrameTone.Default));
            lines.Add((run.DestinationReview is null ? ViewersMsg.CheckingDestinationDirectoryText
                : ViewersMsg.OriginalItsStagedEditsStayOpenText, FrameTone.Warning));
        }
        else
        {
            lines.Add(("", FrameTone.Default));
            // The review's warnings wrap into its scrolled lines: both were cut, one even at 80 columns.
            lines.AddRange(TerminalText.WordWrap(ViewersMsg.HexJournalPrecedesWriteText, Math.Max(1, _width - 1))
                .Select(line => (line, FrameTone.Warning)));
            if (!run.Editor.ExcludesWriters)
                lines.AddRange(TerminalText.WordWrap(ViewersMsg.HexOthersCanWriteText, Math.Max(1, _width - 1))
                    .Select(line => (line, FrameTone.Warning)));
        }
        // Each staged run, after the target and warnings so they stay on the first screen: its offset and length, then as
        // many of its bytes as the width holds (the eighteenth review: only a count was named; the nineteenth: the length
        // was cut at 60 columns, and runs pushed the target down).
        var staged = run.Editor.StagedRanges();
        lines.Add(("", FrameTone.Default));
        lines.Add((ViewersMsg.StagedRunsHeadingText(staged.Count), FrameTone.Target));
        foreach (var range in staged.Take(64)) lines.Add((HexRunLine(range), FrameTone.Mark));
        if (staged.Count > 64) lines.Add((ViewersMsg.MoreStagedRunsText(staged.Count - 64), FrameTone.Muted));
        int visible = Math.Max(1, _height - 5);
        run.ReviewOffset = Math.Clamp(run.ReviewOffset, 0, Math.Max(0, lines.Count - visible));
        for (int i = run.ReviewOffset; i < Math.Min(lines.Count, run.ReviewOffset + visible); i++)
            frame.Put(2 + i - run.ReviewOffset, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        if (lines.Count > visible)
            frame.Put(_height - 2, 0, ViewersMsg.ReviewLineReviewOffsetLinesUpDownText(run.ReviewOffset + 1, lines.Count),
                tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, newFile ? run.DestinationReview is null
                ? ViewersMsg.CheckingDestinationEscChangePathText() : ViewersMsg.EnterCreateExactNewFileEscText()
            : ViewersMsg.EnterSaveExactOriginalEscBackText(), tone: FrameTone.Accent);
    }

    /// <summary>A staged run: its offset and length, then as many bytes on each side as the width holds.</summary>
    private TerminalLine HexRunLine(HexPatchRange range)
    {
        TerminalLine head = LocalizedText.Of(MessageArg.Number(range.Offset, NumberStyle.Hex)), bytes = ViewersMsg.HexRunBytesText(range.Original.Length);
        for (int shown = range.Original.Length; ; shown--)
        {
            var line = TerminalText.InRow(2, head, bytes, Fmt.Route(TerminalText.Code(HexSample(range.Original, shown)),
                TerminalText.Code(HexSample(range.Replacement, shown))));
            if (shown <= 1 || TerminalText.Width(line.Text) <= _width - 1) return line;
        }
    }

    [return: Technical]
    private static string HexSample(byte[] value, int shown) =>
        string.Join(' ', value.Take(shown).Select(b => b.ToString("X2", CultureInfo.InvariantCulture))) + (shown < value.Length ? " ..." : "");

    private void CloseHexEditor()
    {
        ++_hexOpening;
        if (_hex is not { } run) return;
        if (run.Busy) return;
        _hex = null;
        run.Editor.Dispose();
    }

    private void DrainAndCloseHexEditor()
    {
        if (_hex?.Work is { } work)
        {
            try { work.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        if (_hex is { } run) { _hex = null; run.Editor.Dispose(); }
    }
}
