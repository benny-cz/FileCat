using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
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
        private string _message = "Select a byte, then E to stage a change in memory.";
        private bool _messageShown;

        /// <summary>The page's message in FileCat's words, escaped once as it shows.</summary>
        internal string Message
        {
            get => _message;
            set { _message = value; _messageShown = false; }
        }

        /// <summary>A message already escaped where it was built: a path, or a refusal that names a link.</summary>
        internal void SetMessageEvidence(string escaped)
        {
            _message = escaped;
            _messageShown = true;
        }

        internal string MessageShown => _messageShown ? _message : TerminalText.Evidence(_message);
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
        internal string? RecoveryWord;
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
            string? problem = null;
            try
            {
                string parent = Path.GetDirectoryName(destination)
                    ?? throw new IOException("Choose a destination inside a folder.");
                review = DestinationPathReview.Capture(parent, _jobs.FileOperations, () => { });
                if (review.CreatesDirectory)
                    throw new IOException("Save As needs an existing destination folder.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { problem = TerminalText.Reason(ex); }
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_hex, run) || !IsLive(Page.HexSaveAsReview) ||
                    run.DestinationReviewGeneration != generation) return;
                if (problem is not null)
                {
                    run.Message = "Destination review failed: " + problem;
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
        { _status = "Focus an ordinary local file in a complete listing to edit its existing bytes."; return; }
        string path = Path.Join(location.Path, entry.Name);
        // The path's refusal stats it: read off the loop, and the editor opens when it passes (review round 3, pages #3).
        if (!pathChecked) { WhenPanelPathAllowed(path, () => OpenHexEditor(pathChecked: true)); return; }
        var item = Active.GetItemRef(Active.FocusedStoreIndex);
        var sourceListing = Active;
        int sourceIndex = Active.FocusedStoreIndex;
        long opening = ++_hexOpening;
        string openingStatus = "Opening a protected hex editor for " + TerminalText.PathEvidence(path) + "…";
        StatusEvidence(openingStatus);
        _ = Task.Run(() =>
        {
            TerminalHexEditor? editor = null;
            HexRecoveryRecord? interrupted = null;
            HexRecoveryInspection? inspection = null;
            string? problem = null;
            try
            {
                if (!SourcePathReview.MatchesSelectionMetadata(item, _jobs.FileOperations))
                    throw new IOException("The selected file changed since listing. Refresh the panel and select it again.");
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
            { problem = TerminalText.Reason(ex); editor?.Dispose(); editor = null; }
            if (!_owner.TryPost(() =>
            {
                // The open is over, done or given up: its message does not outlive it (L-37).
                if (!_disposed && _status == openingStatus) _status = "";
                if (_disposed || opening != _hexOpening || !IsLive(Page.Panels) ||
                    !ReferenceEquals(Active, sourceListing) || Active.Location != location ||
                    Active.FocusedStoreIndex != sourceIndex)
                {
                    editor?.Dispose();
                    if (!_disposed) Changed?.Invoke();
                    return;
                }
                if (editor is null) { _status = "Hex editor unavailable: " + problem; Changed?.Invoke(); return; }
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
                    run.Message = "An interrupted save for this exact path needs review before editing.";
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
                if (key == new KeyChord("Escape", KeyMods.None)) { run.RecoveryWord = null; run.Message = "Nothing was applied; the journal is kept."; return; }
                if (key != new KeyChord("Enter", KeyMods.None)) { Edit(key, text); return; }
                if (!Typed(FieldText, word))
                { run.Message = TypeWordRefusal(word, word == RollbackWord ? "roll the file back" : "finish the save"); return; }
                run.RecoveryWord = null;
                if (run.Interrupted is { } chosen && run.Inspection?.Blocker is null)
                {
                    bool rollback = word == RollbackWord;
                    BeginHexWork(run, () => { run.Editor.Recover(chosen, rollback); return rollback
                        ? "Original bytes restored and verified. Your staged edits remain in memory."
                        : "Save finished; all changed bytes were flushed and read back."; },
                        () => { run.Interrupted = null; run.Inspection = null; run.JournalPath = null; Become(IsHexPage, Page.HexEdit); });
                }
                return;
            }
            if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.HexExitReview; return; }
            // F or B chooses the outcome; its word, typed, then Enter, applies it: no bare letter changes the file.
            if (run.Interrupted is not null && run.Inspection?.Blocker is null &&
                key.Mods == KeyMods.None && key.Key is "F" or "B")
            {
                run.RecoveryWord = key.Key == "B" ? RollbackWord : FinishWord;
                _field.Set("", 16);
                run.Message = TypeWordRule(run.RecoveryWord);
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
                { run.Message = "Enter a hex byte offset from 0 to 0x" + (run.Editor.Length - 1).ToString("X") + "."; return; }
                run.Cursor = offset; run.Message = "At 0x" + offset.ToString("X") + "."; _page = Page.HexEdit;
                return;
            }
            string typed = FieldText, destination;
            if (!Path.IsPathFullyQualified(typed))
            { run.Message = "Enter an absolute local path for the new copy."; return; }
            try { destination = Path.GetFullPath(typed); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            { run.Message = "Invalid output path: " + TerminalText.Reason(ex); return; }
            // The path's refusal and whether its name exists stat it: read off the loop, and the review opens when they pass,
            // for this very path (review round 3, pages #3). A refusal names the link (pages #10).
            var paths = _paths;
            const string Exists = "That name exists. Save As creates a new file and never replaces an item.";
            string checking = "Checking " + TerminalText.PathEvidence(destination) + "…";
            run.SetMessageEvidence(checking);
            CheckOffLoop(destination, () => paths.RefusalShown(destination) ??
                    (File.Exists(destination) || Directory.Exists(destination) ? TerminalText.Evidence(Exists) : null),
                () => ReferenceEquals(_hex, run) && VisiblePage == Page.HexSaveAs && FieldText == typed,
                problem =>
                {
                    if (problem is not null) { run.SetMessageEvidence(problem); return; }
                    ReviewHexSaveAsDestination(run, destination);
                }, late: problem => run.SetMessageEvidence(problem.Shown),
                dropped: () => { if (run.MessageShown == checking) run.Message = "Save As was left; nothing was saved."; });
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
                    if (_paths.Refusal(destination) is { } refusal) throw new IOException(refusal);
                    HexSaveAsResult saved = run.Editor.SaveNew(destination, reviewedDestination);
                    return "Created and verified a new edited copy at " + destination + ". " +
                        (saved.OriginMark == HexOriginMark.Lost
                            ? "WARNING: The source download mark could not be kept on this copy. "
                            : "") + "The original still has staged edits.";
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
                    run.Message = $"Staged {Many(after.Length, "byte")} in memory at 0x{run.Cursor:X}; S reviews the save.";
                    run.Cursor = Math.Min(run.Editor.Length - 1, run.Cursor + after.Length);
                    run.Before = run.After = null;
                    _page = Page.HexEdit;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
                { run.Message = TerminalText.Reason(ex); _page = Page.HexEdit; }
            }
            return;
        }
        if (_page == Page.HexSaveReview)
        {
            if (ScrollHexReview(run, key)) return;
            if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.HexEdit; return; }
            if (key == new KeyChord("Enter", KeyMods.None))
                BeginHexWork(run, () => { run.Editor.SaveInPlace(_paths.HexRecoveryDirectory);
                    return "Saved, flushed and read back the reviewed bytes in the original file."; },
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
            case "U": run.Message = run.Editor.Undo() ? "Undid the last staged edit." : "No staged edit to undo."; break;
            case "Y": run.Message = run.Editor.Redo() ? "Redid the staged edit." : "No staged edit to redo."; break;
            case "S" when run.Editor.DirtyBytes > 0: run.ReviewOffset = 0; _page = Page.HexSaveReview; break;
            case "S": run.Message = "No changed bytes to save."; break;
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
        { run.PendingValue = null; run.Message = "The edit extends past the original end; this editor never changes file length."; return; }
        var before = new byte[replacement.Length];
        bool ready = run.Editor.TryRead(run.Cursor, before, out int read);
        if (!ready || read != before.Length)
        {
            run.PendingValue = run.Editor.ReadError is null ? replacement : null;
            run.Message = run.Editor.ReadError is { } error
                ? "Cannot review the selected bytes: " + error
                : "Loading the selected bytes; their review opens automatically.";
            return;
        }
        run.PendingValue = null;
        run.Before = before; run.After = replacement;
        run.Message = "Review the original and replacement bytes before staging this change.";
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

    private static bool TryParseHexBytes(string text, out byte[]? bytes, out string? problem)
    {
        bytes = null;
        string digits = new(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        problem = "Enter 1 to 8 bytes as two hex digits each, with optional spaces.";
        if (digits.Length is < 2 or > 16 || (digits.Length & 1) != 0) return false;
        try { bytes = Convert.FromHexString(digits); problem = null; return true; }
        catch (FormatException) { return false; }
    }

    private void BeginHexWork(HexRun run, Func<string> action, Action success)
    {
        if (run.Busy) return;
        run.Busy = true;
        _page = Page.HexSaving;
        run.Work = Task.Run(() =>
        {
            string? result = null, problem = null, journal = null;
            HexRecoveryRecord? interrupted = null;
            HexRecoveryInspection? inspection = null;
            HexRecoveryInspection? afterFailure = null;
            try { using var claim = _jobs.BeginDirectMutation(); result = action(); }
            catch (HexSaveInterruptedException ex)
            {
                journal = ex.JournalPath;
                problem = ex.Message;
                try { interrupted = HexSaveJournal.Read(journal); inspection = run.Editor.Inspect(interrupted); }
                catch (Exception read) when (read is IOException or InvalidDataException or UnauthorizedAccessException)
                { problem += " Journal cannot be read yet: " + read.Message; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or NotSupportedException or InvalidOperationException)
            { problem = TerminalText.Reason(ex); }
            if (problem is not null && run.Interrupted is { } prior)
            {
                try { afterFailure = run.Editor.Inspect(prior); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { problem += " Current journal state could not be read: " + ex.Message; }
            }
            _owner.TryPost(() =>
            {
                run.Busy = false;
                if (_disposed || !ReferenceEquals(_hex, run)) return;
                run.Message = problem ?? result ?? "Hex action ended.";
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
        frame.Put(0, 0, "=^.^=  HEX PATCH / LOCAL  " + (run.Busy ? "SAVING" : "FIXED LENGTH"), true, tone: FrameTone.Accent);
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.PathEvidence(editor.Path), _width), role: TerminalRole.Path);
        frame.Put(2, 0, $"Byte 0x{run.Cursor:X} / 0x{editor.Length - 1:X}   {UiCount(editor.DirtyBytes)} changed, {UiCount(editor.TouchedBytes)} touched, staging limit 8 MiB",
            limit: _width, tone: editor.DirtyBytes > 0 ? FrameTone.Mark : FrameTone.Muted);
        // "*" after a byte marks it staged, so NO_COLOR shows what colour alone had marked (the eighteenth review).
        frame.Put(3, 0, "OFFSET".PadRight(digits + 1) + new string(' ', perRow * 3 - 1) + "   ASCII" + (editor.DirtyBytes > 0 ? "   * staged" : ""),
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
            string line = $"{rowOffset.ToString("X" + digits, CultureInfo.InvariantCulture)} {bar} {hex.PadRight(perRow * 3 - 1)} {bar} {ascii}";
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
        if (!complete && !run.Busy && read == 0) frame.Put(4, 0, "Loading held file bytes…", tone: FrameTone.Muted);
        string message = editor.ReadError is { Length: > 0 } error ? TerminalText.Evidence("Read error: " + error) : run.MessageShown;
        // A message takes the spacer row above it when one row cannot hold it ("...before staging this change." was cut).
        var said = TerminalText.WordWrap(message, Math.Max(1, _width - 1)).ToList();
        if (said.Count > 2) said = [said[0], string.Join(" ", said.Skip(1))];
        for (int i = 0; i < said.Count; i++)
            frame.Put(_height - 4 - said.Count + i, 0, said[i], limit: _width,
                tone: editor.ReadError is null ? FrameTone.Muted : FrameTone.Warning);
        switch (_page)
        {
            case Page.HexValue:
                PutField(frame, _height - 3, "New hex bytes > ");
                frame.Put(_height - 1, 0, "Enter Review bytes  Esc Back", tone: FrameTone.Accent);
                break;
            case Page.HexValueReview:
                frame.Put(_height - 4, 0, $"At 0x{run.Cursor:X}: {Convert.ToHexString(run.Before ?? [])} {TerminalText.Arrow} {Convert.ToHexString(run.After ?? [])}",
                    limit: _width, tone: FrameTone.Target);
                frame.Put(_height - 2, 0, FitKeys(_width, "This stages bytes in memory; S separately reviews writing the original file.",
                "Stages bytes in memory; S reviews the write separately."),
                    limit: _width, tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, "Enter Stage these exact bytes  Esc Edit input", tone: FrameTone.Accent);
                break;
            case Page.HexGoTo:
                PutField(frame, _height - 3, "Hex offset > ");
                frame.Put(_height - 1, 0, "Enter Go  Esc Back", tone: FrameTone.Accent);
                break;
            case Page.HexSaveAs:
                PutField(frame, _height - 3, "New file > ");
                frame.Put(_height - 1, 0, "Enter Review new file  Esc Back", tone: FrameTone.Accent);
                break;
            case Page.HexSaving:
                frame.Put(_height - 2, 0, "Writing and checking; this step cannot be canceled midway.", tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, "Waiting for the journaled action to finish…", tone: FrameTone.Accent);
                break;
            case Page.HexInterrupted:
                frame.Put(_height - 4, 0, FitKeys(_width, "Interrupted in-place save; the original may hold a mix of old and new ranges.",
                "Interrupted in-place save: old and new ranges may mix."), tone: FrameTone.Warning);
                frame.Put(_height - 3, 0, run.Interrupted is { } record
                    ? "Journal " + TerminalText.TailCell(TerminalText.PathEvidence(record.JournalPath), Math.Max(12, _width - 9))
                    : FitKeys(_width, "The journal could not be read; keep it for a later recovery review.",
                "The journal could not be read; keep it for recovery."), limit: _width, tone: FrameTone.Target);
                if (run.Inspection is { } state)
                    frame.Put(_height - 2, 0, state.Blocker ??
                        $"Original {UiCount(state.OriginalRanges)}; replaced {UiCount(state.ReplacedRanges)}; mixed {UiCount(state.MixedRanges)} ranges.",
                        limit: _width, tone: state.Blocker is null ? FrameTone.Muted : FrameTone.Warning);
                if (run.RecoveryWord is { } asked)
                {
                    PutField(frame, _height - 2, TypeWordLabel(asked), FrameTone.Warning);
                    frame.Put(_height - 1, 0, $"Type {asked}, then Enter   Esc Keep the journal", tone: FrameTone.Warning);
                    break;
                }
                frame.Put(_height - 1, 0, run.Interrupted is null || run.Inspection?.Blocker is not null
                    ? "Esc Leave and retain journal" : FitKeys(_width,
                        "F Finish save  B Roll back bytes  Esc Leave and retain journal",
                        "F Finish  B Roll back  Esc Leave with journal"), tone: FrameTone.Accent);
                break;
            case Page.HexExitReview:
                frame.Put(_height - 3, 0, run.JournalPath is null
                    ? FitKeys(_width, $"Discard {Many(editor.DirtyBytes, "unsaved staged byte")}? The file stays as it is.",
                        $"Discard {Many(editor.DirtyBytes, "staged byte")}? The file stays as it is.")
                    : FitKeys(_width, "Leave this editor? The recovery journal stays for a later review.",
                "Leave this editor? Its recovery journal stays for review."), tone: FrameTone.Warning);
                frame.Put(_height - 1, 0, run.JournalPath is null ? "D Discard and leave  K or Esc Keep editing"
                    : "D Leave editor  K or Esc Keep editing", tone: FrameTone.Accent);
                break;
            default:
                frame.Put(_height - 2, 0, FitKeys(_width, "Arrows/HJKL Move  PgUp/PgDn Page  G Go to  E Edit  U Undo  Y Redo",
                    "Arrows Move  PgUp/PgDn Page  G Go to  E Edit  U Undo  Y Redo"), tone: FrameTone.Accent);
                frame.Put(_height - 1, 0, "S Review in-place save  A Save new copy  Esc Back", tone: FrameTone.Accent);
                break;
        }
    }

    private void DrawHexWriteReview(TerminalFrame frame, HexRun run)
    {
        bool newFile = _page == Page.HexSaveAsReview;
        frame.Put(0, 0, "=^.^=  HEX PATCH / " + (newFile ? "CREATE NEW COPY" : "SAVE ORIGINAL"), true, tone: FrameTone.Accent);
        var lines = new List<(string Text, FrameTone Tone)>
        {
            ($"{Many(run.Editor.DirtyBytes, "changed byte")}, fixed file length {UiCount(run.Editor.Length)} B", FrameTone.Mark),
            ("", FrameTone.Default),
            (newFile ? "SOURCE / unchanged" : "ORIGINAL / in-place target", FrameTone.Target),
        };
        lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(run.Editor.Path), Math.Max(1, _width - 1))
            .Select(line => (line, FrameTone.Default)));
        if (newFile)
        {
            lines.Add(("", FrameTone.Default));
            lines.Add(("NEW FILE / never replaces an existing name", FrameTone.Target));
            lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(run.Destination ?? ""), Math.Max(1, _width - 1))
                .Select(line => (line, FrameTone.Default)));
            lines.Add(("", FrameTone.Default));
            lines.Add((run.DestinationReview is null ? "Checking the destination directory…"
                : "The original and its staged edits stay open after the copy.", FrameTone.Warning));
        }
        else
        {
            lines.Add(("", FrameTone.Default));
            // The review's warnings wrap into its scrolled lines: both were cut, one even at 80 columns.
            lines.AddRange(TerminalText.WordWrap("A durable range journal precedes the non-atomic write; an interruption needs " +
                "Finish or Roll back.", Math.Max(1, _width - 1)).Select(line => (line, FrameTone.Warning)));
            if (!run.Editor.ExcludesWriters)
                lines.AddRange(TerminalText.WordWrap("Other programs can write meanwhile. FileCat checks original bytes before saving.",
                    Math.Max(1, _width - 1)).Select(line => (line, FrameTone.Warning)));
        }
        // Each staged run, after the target and warnings so they stay on the first screen: its offset and length, then as
        // many of its bytes as the width holds (the eighteenth review: only a count was named; the nineteenth: the length
        // was cut at 60 columns, and runs pushed the target down).
        var staged = run.Editor.StagedRanges();
        lines.Add(("", FrameTone.Default));
        lines.Add(("STAGED / " + Many(staged.Count, "run"), FrameTone.Target));
        foreach (var range in staged.Take(64)) lines.Add((HexRunLine(range), FrameTone.Mark));
        if (staged.Count > 64) lines.Add(($"{Many(staged.Count - 64, "more staged run")}.", FrameTone.Muted));
        int visible = Math.Max(1, _height - 5);
        run.ReviewOffset = Math.Clamp(run.ReviewOffset, 0, Math.Max(0, lines.Count - visible));
        for (int i = run.ReviewOffset; i < Math.Min(lines.Count, run.ReviewOffset + visible); i++)
            frame.Put(2 + i - run.ReviewOffset, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        if (lines.Count > visible)
            frame.Put(_height - 2, 0, $"Review line {UiCount(run.ReviewOffset + 1)} of {UiCount(lines.Count)}  Up/Down PgUp/PgDn scroll",
                tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, newFile ? run.DestinationReview is null
                ? "Checking destination…  Esc Change path" : "Enter Create exact new file  Esc Change path"
            : "Enter Save exact original  Esc Back", tone: FrameTone.Accent);
    }

    /// <summary>A staged run: its offset and length, then as many bytes on each side as the width holds.</summary>
    private string HexRunLine(HexPatchRange range)
    {
        string head = $"0x{range.Offset:X}  {Many(range.Original.Length, "byte")}  ";
        for (int shown = range.Original.Length; ; shown--)
        {
            string line = head + HexSample(range.Original, shown) + " " + TerminalText.Arrow + " " + HexSample(range.Replacement, shown);
            if (shown <= 1 || TerminalText.Width(line) <= _width - 1) return line;
        }
    }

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
