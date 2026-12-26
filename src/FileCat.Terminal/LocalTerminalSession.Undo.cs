using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>
/// Guarded Undo: Ctrl+Z on panels reviews the most recent undoable job and U in Operations reviews the selected one.
/// The review shows each recorded inverse step and what cannot be undone; Enter admits exactly that reserved plan,
/// and the Undo job applies a step only while the item is still what the original operation left.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private UndoReservation? _undoReservation;
    private bool _undoMostRecent, _undoNewer;
    private int _undoOffset;

    /// <summary>The step rows the list drew last: one fewer than its height while the note shows. PgUp/PgDn move by it.</summary>
    private int _undoPage = 1;
    private Page _undoReturn = Page.Panels;

    private void OpenUndo(Job? chosen)
    {
        if (_foregroundLost || ExitPending()) return;
        // An Undo review already open under Operations is returned to as it was (H-07).
        if (UnwindTo(page => page == Page.UndoReview)) return;
        var jobs = _jobs.Jobs;
        if (jobs.Any(job => job.Request.UndoPlan is not null && !job.State.IsFinished()))
        { _status = OperationsMsg.UndoStillRunningF12ShowsItText(); return; }
        var latest = jobs.Where(job => job.State.IsFinished()).MaxBy(job => job.FinishedUtc);
        var undoable = chosen ?? jobs.Where(job => job.CanUndo).MaxBy(job => job.FinishedUtc);
        if (chosen is null && latest is { UndoTruncated: true } && !ReferenceEquals(latest, undoable))
        {
            _status = OperationsMsg.LastOperationChangedOverCountItemsText(Job.UndoLimit);
            return;
        }
        if (undoable is not { CanUndo: true })
        {
            _status = chosen?.Kind == JobKind.Copy
                ? OperationsMsg.CopiesHaveNoUndoCopiedTargetText
                : OperationsMsg.NothingHereHasGuardedUndoStepText;
            return;
        }
        var reservation = undoable.TryReserveUndo();
        if (reservation is null) { _status = OperationsMsg.ThisJobsUndoNoLongerAvailableText; return; }
        _undoReservation = reservation;
        _undoMostRecent = chosen is null;
        _undoNewer = latest is not null && !ReferenceEquals(latest, undoable);
        _undoOffset = 0;
        _undoReturn = IsOverlay(VisiblePage) ? Page.Panels : _page;
        ShowPage(Page.UndoReview);
    }

    private void UndoReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape":
                CloseUndo();
                _status = OperationsMsg.UndoCanceledNothingChangedText;
                break;
            case "Up": _undoOffset = Math.Max(0, _undoOffset - 1); break;
            case "Down": _undoOffset++; break;
            // Every step's paths in full (H-12).
            case "F3" when _undoReservation is { } shown:
                var twins = UndoTwins(shown.Plan);
                OpenFullNames(OperationsMsg.UndoTitleText, shown.Plan.Steps.Reverse().Select(step => StepWords(step) is var (words, path, target) && path is null
                    ? words : Fmt.Gap(words, target is null ? FullPath(path) : Fmt.Route(FullPath(path), FullPath(target)))));
                LocalizedText FullPath(string path) => FullNameLine(path, isPath: true, twins.Contains(path), null);
                break;
            case "PageUp": _undoOffset = Math.Max(0, _undoOffset - _undoPage); break;
            case "PageDown": _undoOffset += _undoPage; break;
            case "Enter": SubmitUndo(); break;
        }
    }

    private void SubmitUndo()
    {
        if (!CanAccept)
        {
            _sizeBlockedApproval = true;
            return;
        }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost || _undoReservation is not { } reservation) return;
            try
            {
                var undo = _jobs.SubmitUndo(reservation);
                _status = OperationsMsg.IdUndoAcceptedF12OpensOperationsText(undo.ShortId);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
            { _status = OperationsMsg.UndoCouldNotStartDetailRecordedText(ErrorText.ForPeople(ex)); }
            finally { CloseUndo(); }
        }
    }

    private void CloseUndo()
    {
        CloseUndoModel();
        ClosePage(Page.UndoReview, _undoReturn);
    }

    private void CloseUndoModel()
    {
        _undoReservation?.Dispose();
        _undoReservation = null;
    }

    private int UndoListHeight => Math.Max(1, _height - 9);

    private void DrawUndoReview(TerminalFrame frame)
    {
        if (_undoReservation is not { } reservation) return;
        var plan = reservation.Plan;
        frame.PutTitle(Fmt.Gap(OperationsMsg.UndoTitleText, plan.OriginalTitle));
        frame.Put(1, 0, Fmt.Sentences(_undoMostRecent ? OperationsMsg.MostRecentUndoableText : null,
            _undoNewer ? OperationsMsg.NewerOperationsNotCoveredText : null), limit: _width,
            tone: _undoNewer ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(2, 0, OperationsMsg.CountStepsToApplyNewestFirstText(plan.Steps.Count), limit: _width, tone: FrameTone.Target);
        var steps = plan.Steps.Reverse().ToArray();
        // Paths keep their ends (H-12); steps that still read alike are marked, and the list's last row then says so.
        int listHeight = UndoListHeight;
        TerminalLine[] rows = [];
        LocalizedText? note = null;
        var twins = UndoTwins(plan);
        (_undoOffset, _undoPage) = ScrollReviewList(steps.Length, listHeight, _undoOffset, (start, height) =>
        {
            rows = ReviewRows(steps.Skip(start).Take(height).Select(StepItem).ToArray(), _width, twins, out bool alike, out bool cut);
            note = ListNote(alike, cut);
            return note is not null;
        });
        for (int row = 0; row < rows.Length; row++) frame.Put(3 + row, 0, rows[row], limit: _width);
        if (note is not null && listHeight > 1) frame.Put(3 + listHeight - 1, 0, note, limit: _width, tone: FrameTone.Muted);
        int below = 3 + listHeight;
        if (plan.RemainderCount > 0)
        {
            var remainder = Fmt.Sentences(OperationsMsg.EffectsCannotBeUndoneText(plan.RemainderCount),
                plan.Remainder.Count > 0 ? OperationsMsg.FirstUndoRemainderText(plan.Remainder[0].Reason) : null);
            foreach (var line in TerminalText.WordWrap(remainder, Math.Max(20, _width - 1)))
                if (below < _height - 3) frame.Put(below++, 0, line, tone: FrameTone.Warning);
        }
        frame.Put(_height - 3, 0, FitKeys(_width,
                OperationsMsg.EachStepRunsOnlyWhileItem()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, CanAccept ? OperationsMsg.ReadyText : OperationsMsg.ApprovalPausedUntilTerminalAtLeastText, limit: _width,
            tone: CanAccept ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, OperationsMsg.EnterUndoUpDownPgUpPgDnText(), limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>One undo step as a review row: what it does, then its path or its before and after paths (H-12).</summary>
    private static ReviewItem StepItem(UndoStep step)
    {
        var (words, path, target) = StepWords(step);
        return new(path is null ? ((TerminalLine)words).Indent(2) : TerminalText.InRow(0, ((TerminalLine)words).Indent(2), "  "), path,
            IsPath: path is not null, Target: target);
    }

    private static (LocalizedText Words, string? Path, string? Target) StepWords(UndoStep step) => step.Kind switch
    {
        UndoKind.RestoreRecycled => (OperationsMsg.UndoRestoreFromBinText(RecycleText.Kind), step.To, null),
        UndoKind.MoveBack => (OperationsMsg.UndoStepWordsText(UndoStepWord.MoveBack), step.From, step.To),
        UndoKind.RemoveEmptyDirectory => (OperationsMsg.UndoStepWordsText(UndoStepWord.RemoveEmptyFolder), step.From, null),
        UndoKind.RemoveCreatedFile => (OperationsMsg.UndoStepWordsText(UndoStepWord.RemoveCreatedFile), step.From, null),
        UndoKind.RenameBatchBack => (OperationsMsg.UndoStepWordsText(UndoStepWord.RenameBack), step.From, step.To),
        UndoKind.RemoveCreatedLink or UndoKind.RemoveCreatedHardLink => (OperationsMsg.UndoStepWordsText(UndoStepWord.RemoveCreatedLink), step.From, null),
        UndoKind.RegistryInverse when step.Registry is { } change => (RegistryStepText(change), null, null),
        // Words, never an enum's name (review round 2, #9).
        UndoKind.RegistryInverse => (OperationsMsg.UndoStepWordsText(UndoStepWord.ChangeRegistry), null, null),
        _ => (OperationsMsg.UndoStepWordsText(UndoStepWord.Other), null, null),
    };

    /// <summary>
    /// A Registry step as a review row draws it: the key path as evidence, a value's or key's name as evidence of a name (a '\'
    /// in it reads \\, U+3164 shows its code point), and words for the default value (H-12, H-17; review round 2, #9). The rows and
    /// F3 draw it as it is.
    /// </summary>
    internal static LocalizedText RegistryStepText(RegistryChange c)
    {
        static LocalizedText In(Location key) => TerminalEvidence.Path(key.Path, TerminalText.PathStyle.Windows);
        var name = TerminalEvidence.Name(c.Name ?? "");
        var key = In(c.Key);
        bool isDefault = string.IsNullOrEmpty(c.Name);
        // A copy keeps the name of the value unless it gets another one, and stays in the same key unless it names one.
        string? newName = c.Action == RegistryAction.CopyValue ? c.TargetName ?? c.Name : c.TargetName;
        var newKey = In(c.TargetKey ?? c.Key);
        var names = isDefault ? string.IsNullOrEmpty(newName) ? RegistryValueNames.DefaultToDefault : RegistryValueNames.DefaultToNamed
            : string.IsNullOrEmpty(newName) ? RegistryValueNames.NamedToDefault : RegistryValueNames.NamedToNamed;
        var becomes = TerminalEvidence.Name(newName ?? "");
        LocalizedText step = c.Action switch
        {
            RegistryAction.SetValue => OperationsMsg.RegistryValueStepWordsText(c.Expected is null
                ? isDefault ? RegistryValueStep.CreateDefault : RegistryValueStep.CreateNamed
                : isDefault ? RegistryValueStep.SetDefault : RegistryValueStep.SetNamed, name, key),
            RegistryAction.DeleteValue => OperationsMsg.RegistryValueStepWordsText(
                isDefault ? RegistryValueStep.DeleteDefault : RegistryValueStep.DeleteNamed, name, key),
            RegistryAction.CreateKey => OperationsMsg.RegistryKeyStepWordsText(RegistryKeyStep.Create, name, key),
            RegistryAction.RenameKey => OperationsMsg.RegistryRenameKeyStepText(name, key, becomes),
            RegistryAction.CopyValue => OperationsMsg.RegistryCopyValueStepText(names, name, key, becomes, newKey),
            RegistryAction.RenameValue => OperationsMsg.RegistryRenameValueStepText(names, name, key, becomes),
            RegistryAction.CopyKey => OperationsMsg.RegistryCopyKeyStepText(name, key, becomes, newKey),
            RegistryAction.DeleteKey => OperationsMsg.RegistryKeyStepWordsText(RegistryKeyStep.Delete, name, key),
            _ => OperationsMsg.UndoStepWordsText(UndoStepWord.ChangeRegistry),
        };
        return c.Key.Session switch
        {
            "32" => OperationsMsg.RegistryStepInViewText(RegistryBits.Bits32, step),
            "64" => OperationsMsg.RegistryStepInViewText(RegistryBits.Bits64, step),
            _ => step,
        };
    }

    private UndoPlan? _undoTwinsPlan;
    private IReadOnlySet<string> _undoTwins = new HashSet<string>();

    /// <summary>The plan's paths that differ from another of its paths only in normalization (M-66), once per plan.</summary>
    private IReadOnlySet<string> UndoTwins(UndoPlan plan)
    {
        if (ReferenceEquals(_undoTwinsPlan, plan)) return _undoTwins;
        _undoTwinsPlan = plan;
        return _undoTwins = TerminalText.NormalizationTwins(plan.Steps.SelectMany(step => new[] { step.From, step.To })
            .Where(path => !string.IsNullOrEmpty(path)));
    }
}
