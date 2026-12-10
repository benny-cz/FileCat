using FileCat.Core.Commands;
using FileCat.Core.Jobs;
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
        { _status = "An Undo is still running. F12 shows it in Operations."; return; }
        var latest = jobs.Where(job => job.State.IsFinished()).MaxBy(job => job.FinishedUtc);
        var undoable = chosen ?? jobs.Where(job => job.CanUndo).MaxBy(job => job.FinishedUtc);
        if (chosen is null && latest is { UndoTruncated: true } && !ReferenceEquals(latest, undoable))
        {
            _status = $"The last operation changed over {UiCount(Job.UndoLimit)} items and recorded no Undo steps.";
            return;
        }
        if (undoable is not { CanUndo: true })
        {
            _status = chosen?.Kind == JobKind.Copy
                ? "Copies have no Undo. The copied target stays."
                : "Nothing here has a guarded Undo step.";
            return;
        }
        var reservation = undoable.TryReserveUndo();
        if (reservation is null) { _status = "This job's Undo is no longer available."; return; }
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
                _status = "Undo canceled; nothing changed.";
                break;
            case "Up": _undoOffset = Math.Max(0, _undoOffset - 1); break;
            case "Down": _undoOffset++; break;
            // Every step's paths in full (H-12).
            case "F3" when _undoReservation is { } shown:
                var twins = UndoTwins(shown.Plan);
                OpenFullNames("UNDO", shown.Plan.Steps.Reverse().Select(step => StepItem(step) is { Name: { } name } item
                    ? item.Prefix.Trim() + "  " + FullNameLine(name, isPath: true, twins.Contains(name), null) +
                      (item.Target is { } target ? item.Arrow + FullNameLine(target, isPath: true, twins.Contains(target), null) : "")
                    : StepItem(step).Prefix.Trim()));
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
                _status = $"{undo.ShortId} Undo accepted - F12 opens Operations";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
            { _status = "Undo could not start: " + ex.Message + " The recorded steps stay available."; }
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
        frame.Put(0, 0, "=^.^=  UNDO  " + TerminalText.Evidence(plan.OriginalTitle), true, limit: _width, tone: FrameTone.Accent);
        frame.Put(1, 0, (_undoMostRecent ? "Most recent undoable operation. " : "") +
            (_undoNewer ? "Newer finished operations are not covered." : ""), limit: _width,
            tone: _undoNewer ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(2, 0, $"{UiCount(plan.Steps.Count)} step{(plan.Steps.Count == 1 ? "" : "s")} to apply, newest first:", limit: _width, tone: FrameTone.Target);
        var steps = plan.Steps.Reverse().ToArray();
        // Paths keep their ends (H-12); steps that still read alike are marked, and the list's last row then says so.
        int listHeight = UndoListHeight;
        string[] rows = [];
        string? note = null;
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
            string first = plan.Remainder.Count > 0 ? " First: " + TerminalText.Evidence(plan.Remainder[0].Reason) : "";
            foreach (string line in TerminalText.WordWrap($"{UiCount(plan.RemainderCount)} effect{(plan.RemainderCount == 1 ? "" : "s")} " +
                "cannot be undone." + first, Math.Max(20, _width - 1)))
                if (below < _height - 3) frame.Put(below++, 0, line, tone: FrameTone.Warning);
        }
        frame.Put(_height - 3, 0, FitKeys(_width,
                "Each step runs only while the item is still what the operation left; anything changed stays.",
                "A step runs only on items as the operation left them; changed ones stay.",
                "A step runs only on an unchanged item; changed ones stay."),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, CanAccept ? "Ready." : "Approval paused until the terminal is at least 60 x 18.", limit: _width,
            tone: CanAccept ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Enter Undo   Up/Down PgUp/PgDn Scroll   Esc Cancel", limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>One undo step as a review row: what it does, then its path or its before and after paths (H-12).</summary>
    private static ReviewItem StepItem(UndoStep step) => step.Kind switch
    {
        UndoKind.RestoreRecycled => new("  restore from " + RecycleText.FromDestination + "  ", step.To, IsPath: true),
        UndoKind.MoveBack => new("  move back  ", step.From, IsPath: true, Target: step.To),
        UndoKind.RemoveEmptyDirectory => new("  remove empty folder  ", step.From, IsPath: true),
        UndoKind.RemoveCreatedFile => new("  remove created file  ", step.From, IsPath: true),
        UndoKind.RenameBatchBack => new("  rename back  ", step.From, IsPath: true, Target: step.To),
        UndoKind.RemoveCreatedLink or UndoKind.RemoveCreatedHardLink => new("  remove created link  ", step.From, IsPath: true),
        UndoKind.RegistryInverse when step.Registry is { } change => new("  " + RegistryStepText(change), null),
        // Words, never an enum's name (review round 2, #9).
        UndoKind.RegistryInverse => new("  undo a Registry change", null),
        _ => new("  undo a step", null),
    };

    /// <summary>
    /// A Registry step as a review row draws it, built from its parts as evidence (H-12, H-17; review round 2, #9): the key
    /// path as PathEvidence writes it, a value's or key's name as NameEvidence does (a '\' in it reads \\, U+3164 shows its
    /// code point), and words for the default value. The rows and F3 draw it as it is.
    /// </summary>
    internal static string RegistryStepText(RegistryChange c)
    {
        static string In(Location key) => " in " + TerminalText.PathEvidence(key.Path, TerminalText.PathStyle.Windows);
        static string Value(string name) => name.Length == 0 ? "the default value" : "value " + TerminalText.NameEvidence(name);
        static string Key(string? name) => "key " + TerminalText.NameEvidence(name ?? "");
        string view = c.Key.Session switch { "32" => " (32-bit)", "64" => " (64-bit)", _ => "" };
        return c.Action switch
        {
            RegistryAction.SetValue => (c.Expected is null ? "Create " : "Set ") + Value(c.Name) + In(c.Key),
            RegistryAction.DeleteValue => "Delete " + Value(c.Name) + In(c.Key),
            RegistryAction.CreateKey => "Create " + Key(c.Name) + In(c.Key),
            RegistryAction.RenameKey => "Rename " + Key(c.Name) + In(c.Key) + " to " + TerminalText.NameEvidence(c.TargetName ?? ""),
            RegistryAction.CopyValue => "Copy " + Value(c.Name) + In(c.Key) + " to " + Value(c.TargetName ?? c.Name) +
                (c.TargetKey is { } target ? In(target) : ""),
            RegistryAction.RenameValue => "Rename " + Value(c.Name) + In(c.Key) + " to " +
                (c.TargetName is { Length: > 0 } renamed ? TerminalText.NameEvidence(renamed) : "the default value"),
            RegistryAction.CopyKey => "Copy " + Key(c.Name) + In(c.Key) + " to " + Key(c.TargetName) +
                (c.TargetKey is { } targetKey ? In(targetKey) : ""),
            RegistryAction.DeleteKey => "Delete " + Key(c.Name) + In(c.Key) + " and its subtree",
            _ => "a Registry change",
        } + view;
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
