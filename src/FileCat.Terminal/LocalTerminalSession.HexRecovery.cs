using FileCat.Core.Commands;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Account-owned interrupted hex journals remain discoverable even when their target is no longer listed.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class HexRecoveryRun
    {
        internal IReadOnlyList<string> Paths = [];
        internal int Index;
        internal int Scroll;
        internal string Message = "Reading the private hex recovery folder" + TerminalGlyphs.Ellipsis;
        internal string? Outcome;
        internal HexRecoveryRecord? Record;
        internal HexRecoveryInspection? Inspection;
        internal bool Busy;
        internal Task? Work;
        internal int Generation;

        /// <summary>F or B chose an outcome: its word, "finish" or "rollback", is typed, then Enter applies it (M-44).</summary>
        internal string? Word;
    }

    private HexRecoveryRun? _hexRecovery;

    private static bool IsHexRecoveryPage(Page page) => page is Page.HexRecoveryList or Page.HexRecoveryDetail or Page.HexRecoveryApplying;

    private void OpenHexRecovery()
    {
        if (_foregroundLost || ExitPending()) return;
        // Hex recovery already open under Operations is returned to as it was (H-07).
        if (UnwindTo(IsHexRecoveryPage)) return;
        CloseHexRecovery();
        var run = _hexRecovery = new HexRecoveryRun();
        ShowPage(Page.HexRecoveryList);
        ReadHexRecoveryPaths(run);
    }

    private void ReadHexRecoveryPaths(HexRecoveryRun run, string? outcome = null)
    {
        if (run.Busy) return;
        int generation = ++run.Generation;
        run.Busy = true;
        run.Outcome = outcome;
        run.Message = "Reading the private hex recovery folder" + TerminalGlyphs.Ellipsis;
        run.Work = Task.Run(() =>
        {
            IReadOnlyList<string> paths = [];
            string? problem = null;
            try { paths = HexSaveJournal.Pending(_paths.HexRecoveryDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { problem = TerminalText.Reason(ex); }
            _owner.TryPost(() =>
            {
                run.Busy = false;
                if (_disposed || !ReferenceEquals(_hexRecovery, run) || generation != run.Generation) return;
                run.Paths = paths;
                run.Index = Math.Clamp(run.Index, 0, Math.Max(0, paths.Count - 1));
                run.Record = null;
                run.Inspection = null;
                string listMessage = problem ?? (paths.Count == 0 ? "No interrupted hex saves in this account." :
                    $"{Many(paths.Count, "journal")} kept for review. Enter inspects {(paths.Count == 1 ? "it" : "one")} without changing it.");
                run.Message = listMessage;
                Become(IsHexRecoveryPage, Page.HexRecoveryList);
                Changed?.Invoke();
            });
        });
    }

    private void ReadHexRecoveryDetail(HexRecoveryRun run)
    {
        if (run.Busy || run.Paths.Count == 0) return;
        string path = run.Paths[run.Index];
        int generation = ++run.Generation;
        run.Busy = true;
        run.Record = null;
        run.Inspection = null;
        run.Outcome = null;
        run.Scroll = 0;
        run.Message = "Reading and inspecting this exact journal" + TerminalGlyphs.Ellipsis;
        _page = Page.HexRecoveryDetail;
        run.Work = Task.Run(() =>
        {
            HexRecoveryRecord? record = null;
            HexRecoveryInspection? inspection = null;
            string? problem = null;
            try
            {
                record = HexSaveJournal.Read(path);
                inspection = HexSaveJournal.Inspect(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            { problem = TerminalText.Reason(ex); }
            _owner.TryPost(() =>
            {
                run.Busy = false;
                if (_disposed || !ReferenceEquals(_hexRecovery, run)) return;
                if (generation != run.Generation)
                {
                    // The read the person left has stopped: its waiting message goes (L-52).
                    if (run.Message == LeavingInspection) run.Message = ChooseJournal;
                    Changed?.Invoke();
                    return;
                }
                run.Record = record;
                run.Inspection = inspection;
                run.Message = problem ?? (inspection?.Blocker ?? "Journal and target can be reviewed for Finish or Roll back.");
                Changed?.Invoke();
            });
        });
    }

    private const string LeavingInspection = "Leaving this inspection; waiting for its read to stop.";
    private const string ChooseJournal = "Choose a journal to inspect. No bytes were changed.";

    private void HexRecoveryKey(KeyChord key, string? text)
    {
        if (_hexRecovery is not { } run) return;
        if (_page == Page.HexRecoveryApplying) return;
        // While an outcome's word is asked for, the keys type it: Enter applies, Esc keeps the journal (M-44).
        if (_page == Page.HexRecoveryDetail && run.Word is { } word)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { run.Word = null; run.Message = "Nothing was applied; the journal is kept."; return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!Typed(FieldText, word))
                { run.Message = TypeWordRefusal(word, word == RollbackWord ? "roll the file back" : "finish the save"); return; }
                run.Word = null;
                if (!run.Busy && run.Record is { } chosen && run.Inspection?.Blocker is null)
                    ApplyHexRecovery(run, chosen, rollback: word == RollbackWord);
                return;
            }
            Edit(key, text);
            return;
        }
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape")
        {
            if (_page == Page.HexRecoveryDetail)
            {
                ++run.Generation;
                run.Record = null;
                run.Inspection = null;
                run.Message = run.Busy ? LeavingInspection : ChooseJournal;
                _page = Page.HexRecoveryList;
            }
            // Esc returns to where Y opened it: Operations or the panels (L-44).
            else { CloseHexRecovery(); ClosePage(Page.HexRecoveryList); }
            return;
        }
        if (run.Busy) return;
        if (_page == Page.HexRecoveryList)
        {
            if (key.Key == "R") { ReadHexRecoveryPaths(run); return; }
            if (run.Paths.Count == 0) return;
            switch (key.Key)
            {
                case "Down": run.Index = Math.Min(run.Paths.Count - 1, run.Index + 1); return;
                case "Up": run.Index = Math.Max(0, run.Index - 1); return;
                case "PageDown": run.Index = Math.Min(run.Paths.Count - 1, run.Index + Math.Max(1, _height - 7)); return;
                case "PageUp": run.Index = Math.Max(0, run.Index - Math.Max(1, _height - 7)); return;
                case "Home": run.Index = 0; return;
                case "End": run.Index = run.Paths.Count - 1; return;
                case "Enter": ReadHexRecoveryDetail(run); return;
            }
            return;
        }
        if (_page != Page.HexRecoveryDetail) return;
        switch (key.Key)
        {
            case "Up": run.Scroll = Math.Max(0, run.Scroll - 1); return;
            case "Down": run.Scroll++; return;
            case "PageUp": run.Scroll = Math.Max(0, run.Scroll - Math.Max(1, _height - 6)); return;
            case "PageDown": run.Scroll += Math.Max(1, _height - 6); return;
            case "Home": run.Scroll = 0; return;
            case "End": run.Scroll = int.MaxValue; return;
            case "R": ReadHexRecoveryDetail(run); return;
        }
        // F or B chooses the outcome; its word, typed, then Enter, applies it (M-44): no bare letter changes the file.
        if (run.Record is not null && run.Inspection?.Blocker is null && key.Key is "F" or "B")
        {
            run.Word = key.Key == "B" ? RollbackWord : FinishWord;
            _field.Set("", 16);
            run.Message = TypeWordRule(run.Word);
        }
    }

    private void ApplyHexRecovery(HexRecoveryRun run, HexRecoveryRecord record, bool rollback)
    {
        if (run.Busy) return;
        run.Busy = true;
        run.Message = (rollback ? "Restoring journaled original bytes" : "Finishing journaled replacement bytes") + TerminalGlyphs.Ellipsis;
        _page = Page.HexRecoveryApplying;
        run.Work = Task.Run(() =>
        {
            string? problem = null;
            HexRecoveryInspection? afterFailure = null;
            try { using var claim = _jobs.BeginDirectMutation(); HexSaveJournal.Recover(record, rollback); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or NotSupportedException)
            {
                problem = TerminalText.Reason(ex);
                try { afterFailure = HexSaveJournal.Inspect(record); }
                catch (Exception read) when (read is IOException or UnauthorizedAccessException or InvalidDataException)
                { problem += " Current journal state could not be read: " + read.Message; }
            }
            _owner.TryPost(() =>
            {
                run.Busy = false;
                if (_disposed || !ReferenceEquals(_hexRecovery, run)) return;
                if (problem is null)
                {
                    run.Message = rollback ? "Original bytes restored and verified; the journal was retired."
                        : "Replacement bytes finished and verified; the journal was retired.";
                    _status = run.Message;
                    Active.Refresh();
                    ReadHexRecoveryPaths(run, run.Message);
                }
                else
                {
                    run.Message = problem;
                    run.Inspection = afterFailure;
                    Become(IsHexRecoveryPage, Page.HexRecoveryDetail);
                    // Enter applied the outcome F or B chose (M-44), and Enter submits this page again: it asks first (C-01).
                    AskFirst(Page.HexRecoveryDetail);
                }
                Changed?.Invoke();
            });
        });
    }

    private void DrawHexRecovery(TerminalFrame frame)
    {
        if (_hexRecovery is not { } run) return;
        frame.Put(0, 0, "=^.^=  HEX RECOVERY / PRIVATE JOURNALS", true, tone: FrameTone.Accent);
        if (_page == Page.HexRecoveryList && run.Outcome is { } outcome)
            frame.Put(1, 0, TerminalText.Evidence(outcome), limit: _width, tone: FrameTone.Success);
        frame.Put(_page == Page.HexRecoveryList && run.Outcome is not null ? 2 : 1, 0,
            TerminalText.Evidence(run.Message), limit: _width,
            tone: run.Inspection?.Blocker is null ? FrameTone.Muted : FrameTone.Warning);
        if (_page == Page.HexRecoveryApplying)
        {
            frame.Put(3, 0, FitKeys(_width, "Recovery rechecks the journal and original file before changing any byte.",
                "Recovery rechecks journal and file before any byte changes."), tone: FrameTone.Target);
            frame.Put(_height - 1, 0, "Waiting for the guarded recovery to finish…", tone: FrameTone.Accent);
            return;
        }
        if (_page == Page.HexRecoveryList)
        {
            int visible = Math.Max(1, _height - 6);
            int first = Math.Clamp(run.Index - visible / 2, 0, Math.Max(0, run.Paths.Count - visible));
            for (int i = first; i < Math.Min(run.Paths.Count, first + visible); i++)
                frame.Put(3 + i - first, 0, (i == run.Index ? "> " : "  ") +
                    TerminalText.Evidence(Path.GetFileName(run.Paths[i])), i == run.Index, limit: _width,
                    tone: i == run.Index ? FrameTone.Target : FrameTone.Default);
            if (run.Paths.Count > 0)
                frame.Put(_height - 2, 0, FitKeys(_width, "A missing or changed target is kept for review; recovery never guesses its replacement.",
                    "Missing or changed target: kept for review, never guessed."),
                    limit: _width, tone: FrameTone.Warning);
            frame.Put(_height - 1, 0, run.Paths.Count == 0 ? "R Rescan  Esc Panels"
                : FitKeys(_width, "Up/Down PgUp/PgDn Choose  Enter Inspect  R Rescan  Esc Panels",
                    "Up/Down Choose  Enter Inspect  R Rescan  Esc Panels"), tone: FrameTone.Accent);
            return;
        }
        if (run.Paths.Count == 0) return;
        var lines = new List<(string Text, FrameTone Tone)>
        {
            ("JOURNAL / retained evidence", FrameTone.Target),
        };
        lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(run.Paths[run.Index]), Math.Max(1, _width - 1))
            .Select(line => (line, FrameTone.Default)));
        if (run.Record is { } record)
        {
            lines.Add(("", FrameTone.Default));
            lines.Add(("TARGET / exact original path", FrameTone.Target));
            lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(record.TargetPath), Math.Max(1, _width - 1))
                .Select(line => (line, FrameTone.Default)));
            lines.Add(("", FrameTone.Default));
            lines.Add(($"Length {UiCount(record.Length)} B; {Many(record.Ranges.Count, "changed range")}; " +
                $"journal recorded {Many(record.WrittenRanges, "flushed range")}.", FrameTone.Mark));
        }
        if (run.Inspection is { } state)
        {
            lines.Add(("", FrameTone.Default));
            string description = state.Blocker ?? $"Journal ranges now: {UiCount(state.OriginalRanges)} original, " +
                $"{UiCount(state.ReplacedRanges)} replaced, {UiCount(state.MixedRanges)} mixed.";
            lines.AddRange(TerminalText.Wrap(TerminalText.Evidence(description), Math.Max(1, _width - 1))
                .Select(line => (line, state.Blocker is null ? FrameTone.Success : FrameTone.Warning)));
        }
        int visibleLines = Math.Max(1, _height - 6);
        run.Scroll = Math.Clamp(run.Scroll, 0, Math.Max(0, lines.Count - visibleLines));
        for (int i = run.Scroll; i < Math.Min(lines.Count, run.Scroll + visibleLines); i++)
            frame.Put(3 + i - run.Scroll, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        frame.Put(_height - 2, 0, $"Review line {UiCount(run.Scroll + 1)} of {UiCount(lines.Count)}; a new inspection precedes every recovery.",
            limit: _width, tone: FrameTone.Muted);
        if (run.Word is { } asked && _page == Page.HexRecoveryDetail)
        {
            PutField(frame, _height - 2, TypeWordLabel(asked), FrameTone.Warning);
            frame.Put(_height - 1, 0, $"Type {asked}, then Enter   Esc Keep the journal", tone: FrameTone.Warning);
            return;
        }
        frame.Put(_height - 1, 0, run.Record is not null && run.Inspection?.Blocker is null
            ? "F Finish save  B Roll back bytes  R Inspect again  Esc List"
            : "R Inspect again  Esc List; journal retained", tone: FrameTone.Accent);
    }

    private void CloseHexRecovery()
    {
        if (_hexRecovery is { } run && !IsLive(Page.HexRecoveryApplying))
        { ++run.Generation; _hexRecovery = null; }
    }

    private void DrainAndCloseHexRecovery()
    {
        if (_hexRecovery?.Work is { } work)
        {
            try { work.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        _hexRecovery = null;
    }
}
