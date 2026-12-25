using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Jobs;

public enum UndoAttemptState { Available, Reviewing, Attempting, Consumed, Unavailable }
public enum UndoOutcomeKind { Restored, Removed, Kept, Failed, NotAttempted }
public sealed record UndoRemainder(string Path, LocalizedText Reason);
public sealed record UndoOutcome(UndoKind Kind, string From, string To, UndoOutcomeKind Outcome, LocalizedText Reason);

/// <summary>An immutable inverse snapshot. There is no automatic retry of a captured or completed effect.</summary>
public sealed class UndoPlan
{
    private readonly IReadOnlyList<UndoStep> _steps;
    private readonly bool _hasRegistry;
    private static UndoStep CopyStep(UndoStep step) => step.Registry is not { } change ? step : step with
    {
        Registry = change with
        {
            Expected = change.Expected is { } expected ? expected with { Data = (byte[])expected.Data.Clone() } : null,
            Desired = change.Desired is { } desired ? desired with { Data = (byte[])desired.Data.Clone() } : null,
        },
    };

    internal UndoPlan(Guid originalId, LocalizedText title, IReadOnlyList<UndoStep> steps, IReadOnlyList<UndoRemainder> remainder, long remainderCount)
    {
        OriginalId = originalId; OriginalTitle = title;
        _steps = Array.AsReadOnly(steps.Select(CopyStep).ToArray()); _hasRegistry = _steps.Any(s => s.Registry is not null);
        Remainder = Array.AsReadOnly(remainder.ToArray()); RemainderCount = remainderCount;
    }
    public Guid OriginalId { get; }
    public LocalizedText OriginalTitle { get; }
    // Registry's public model contains byte arrays. Defensive copies prevent callers from mutating the approval.
    public IReadOnlyList<UndoStep> Steps => _hasRegistry ? Array.AsReadOnly(_steps.Select(CopyStep).ToArray()) : _steps;
    public IReadOnlyList<UndoRemainder> Remainder { get; }
    public long RemainderCount { get; }
}

/// <summary>Owns the approval-to-admission boundary of exactly one original job.</summary>
public sealed class UndoReservation : IDisposable
{
    internal UndoReservation(Job original, UndoPlan plan) { Original = original; Plan = plan; }
    public Job Original { get; }
    public UndoPlan Plan { get; }
    internal bool TryAdmit(Job attempt, Action admission) => Original.AdmitUndo(this, attempt, admission);
    public void Dispose() => Original.ReleaseUndo(this);
}

/// <summary>One outcome for every captured step (at most Job.UndoLimit), retained with the inverse job.</summary>
public sealed class UndoReport
{
    public UndoReport(UndoPlan plan, IReadOnlyList<UndoOutcome> outcomes, bool needsRecovery = false, string? journalPath = null)
    {
        Plan = plan; Outcomes = Array.AsReadOnly(outcomes.ToArray()); NeedsRecovery = needsRecovery; JournalPath = journalPath;
    }
    public UndoPlan Plan { get; }
    public IReadOnlyList<UndoOutcome> Outcomes { get; }
    public bool NeedsRecovery { get; }
    public string? JournalPath { get; }
    public int Count(UndoOutcomeKind kind) => Outcomes.Count(o => o.Outcome == kind);
    /// <summary>What the undo did, naming only the outcomes that happened ("1 restored · 1 kept"), so it fits a status line.</summary>
    public LocalizedText Summary
    {
        get
        {
            var parts = new List<LocalizedText>();
            foreach (var kind in new[] { UndoOutcomeKind.Restored, UndoOutcomeKind.Removed, UndoOutcomeKind.Kept, UndoOutcomeKind.Failed, UndoOutcomeKind.NotAttempted })
                if (Count(kind) is var count and > 0) parts.Add(JobsMsg.UndoOutcomeCountText(kind, count));
            return parts.Count == 0 ? JobsMsg.NothingToUndoText : Fmt.Parts([.. parts]);
        }
    }

    [DisplayText]
    public string ToText()
    {
        var text = new StringBuilder().AppendLine(JobTitlesMsg.UndoOperation(Plan.OriginalTitle)).AppendLine(Summary);
        if (NeedsRecovery) text.AppendLine(JobsMsg.TemporaryRenameItemsUnresolvedText).AppendLine(Whole(JournalPath));
        foreach (var outcome in Outcomes.OrderBy(o => o.Outcome switch { UndoOutcomeKind.Failed => 0, UndoOutcomeKind.Kept => 1, UndoOutcomeKind.NotAttempted => 2, _ => 3 }))
            text.AppendLine(Describe(outcome));
        if (Plan.RemainderCount > 0)
        {
            text.AppendLine().AppendLine(JobsMsg.EffectsWithoutInverseText(Plan.RemainderCount));
            foreach (var remainder in Plan.Remainder) text.AppendLine(Fmt.LabelValue(Whole(remainder.Path), remainder.Reason));
            if (Plan.RemainderCount > Plan.Remainder.Count) text.AppendLine(JobsMsg.MoreIrreversibleEffectsText(Plan.RemainderCount - Plan.Remainder.Count));
        }
        return text.ToString();
    }

    private static LocalizedText Whole(string? path) => LocalizedText.Of(MessageArg.Path(PathValue.Local(path ?? ""), ushort.MaxValue));

    public static LocalizedText Describe(UndoOutcome outcome)
    {
        PathValue from = PathValue.Local(outcome.From), to = PathValue.Local(outcome.To);
        bool isBack = outcome.Kind is UndoKind.MoveBack or UndoKind.RenameBatchBack;
        if (outcome.Outcome == UndoOutcomeKind.Restored)
            return outcome.Kind == UndoKind.RenameBatchBack ? JobsMsg.UndoRenamedBackText(from, to)
                : outcome.Kind == UndoKind.RestoreRecycled ? JobsMsg.UndoRestoredFromBinText(RecycleText.Kind, to) : JobsMsg.UndoMovedBackText(from, to);
        if (outcome.Outcome == UndoOutcomeKind.Removed)
            return outcome.Kind switch
            {
                UndoKind.RemoveEmptyDirectory => JobsMsg.UndoRemovedFolderText(from),
                UndoKind.RemoveCreatedLink => JobsMsg.UndoRemovedLinkText(from, to),
                UndoKind.RemoveCreatedHardLink => JobsMsg.UndoRemovedHardLinkText(from, to),
                _ => JobsMsg.UndoRemovedFileText(from),
            };
        var result = outcome.Outcome == UndoOutcomeKind.NotAttempted ? UndoLineKind.NotAttempted : outcome.Outcome == UndoOutcomeKind.Failed ? UndoLineKind.Failed
            : isBack ? UndoLineKind.NotUndone : UndoLineKind.Kept;
        return isBack && outcome.From != outcome.To ? JobsMsg.UndoLineWithTargetText(result, from, to, outcome.Reason)
            : JobsMsg.UndoLineText(result, outcome.Kind == UndoKind.RestoreRecycled ? to : from, outcome.Reason);
    }

    internal static UndoReport NotStarted(UndoPlan plan, LocalizedText reason, string? journalPath = null) => new(plan,
        plan.Steps.Select(s => new UndoOutcome(s.Kind, s.From, s.To, UndoOutcomeKind.NotAttempted, reason)).ToArray(), journalPath: journalPath);
}

public sealed partial class Job
{
    private UndoReservation? _undoReservation;
    private Job? _undoAttempt;
    private bool _undoConsumed;
    private readonly List<UndoRemainder> _undoRemainder = [];
    private long _undoRemainderCount;
    private UndoReport? _undoReport;
    public UndoReport? UndoReport => Volatile.Read(ref _undoReport);
    public UndoAttemptState UndoState
    {
        get
        {
            lock (_lock)
            {
                if (_undoReservation is not null) return UndoAttemptState.Reviewing;
                if (_undoAttempt is { } attempt && !attempt.State.IsFinished()) return UndoAttemptState.Attempting;
                if (_undoConsumed) return UndoAttemptState.Consumed;
                return State is JobState.Completed or JobState.CompletedWithIssues && _undo.Count > 0 ? UndoAttemptState.Available : UndoAttemptState.Unavailable;
            }
        }
    }

    public UndoReservation? TryReserveUndo()
    {
        UndoReservation? reservation;
        lock (_lock)
        {
            if (UndoState != UndoAttemptState.Available) return null;
            reservation = new UndoReservation(this, new UndoPlan(Id, TitleText, _undo, _undoRemainder, _undoRemainderCount));
            _undoReservation = reservation;
        }
        NotifyChanged();
        return reservation;
    }

    internal bool AdmitUndo(UndoReservation reservation, Job attempt, Action admission)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_undoReservation, reservation) || _undoConsumed || State is not (JobState.Completed or JobState.CompletedWithIssues)) return false;
            // The manager establishes independent active ownership before the original steps are consumed.
            // If admission throws, the reservation and the original steps remain intact.
            admission();
            _undo.Clear(); _undoConsumed = true; _undoAttempt = attempt; _undoReservation = null;
            return true;
        }
    }

    internal void UndoAdmissionChanged() => NotifyChanged();
    internal void ReleaseUndo(UndoReservation reservation)
    {
        bool changed;
        lock (_lock) { changed = ReferenceEquals(_undoReservation, reservation); if (changed) _undoReservation = null; }
        if (changed) NotifyChanged();
    }
    internal void RecordUndoRemainder(string path, LocalizedText reason)
    {
        lock (_lock) { _undoRemainderCount++; if (_undoRemainder.Count < 1000) _undoRemainder.Add(new(path, reason)); }
    }
    internal UndoPlan SnapshotUndo() { lock (_lock) return new(Id, TitleText, _undo, _undoRemainder, _undoRemainderCount); }
    internal void SetUndoReport(UndoReport report) { Volatile.Write(ref _undoReport, report); SetSummary(report.Summary); NotifyChanged(); }
}
