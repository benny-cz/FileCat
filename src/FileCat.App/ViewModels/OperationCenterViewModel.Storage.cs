using FileCat.App.Services;
using FileCat.Core.Jobs;

namespace FileCat.App.ViewModels;

public sealed partial class JobViewModel
{
    // A storage job's estimate rests on its own progress (Job.StorageProgress), never on the transfer counters: the items
    // the engine settled and the file bytes its calls rewrote, against the advisory count of the approved scope. Until that
    // count has ended there is no denominator, so the bar stays indeterminate and no time is claimed; there is no speed
    // or speed graph (plan §6.4.1, amended 2026-12-08).
    private void RefreshStorage(StorageResultSnapshot? result)
    {
        var j = Job;
        StateText = j.State switch
        {
            JobState.Queued => j.WaitReason ?? "Queued",
            JobState.Pausing => "Pausing — waiting for the current call to finish",
            JobState.Paused => "Paused",
            JobState.Stopping => "Stopping — waiting for the current call to finish",
            JobState.AwaitingDecision => "Waiting for your decision",
            _ => j.State.Describe(),
        };
        CanUndo = CanShowUndoReport = CanRetryElevated = CanLimitSpeed = false;
        CanReviewStorage = IsFinished && result is not null && (result.ReviewPending || result.PersistenceFault || result.Counts.Uncertain > 0);
        CanCancel = !IsFinished;
        CancelTooltip = "Stops before the next call. An admitted call finishes; completed changes remain.";
        UndoStatus = string.Empty;
        bool running = j.State == JobState.Running && !j.IsPaused;
        var progress = j.StorageProgress?.Snapshot() ?? default;
        var estimate = _progress.Update(new ProgressSample(System.Diagnostics.Stopwatch.GetElapsedTime(_clockStart),
            progress.BytesDone, progress.BytesTotal, progress.ItemsDone, progress.ItemsTotal, progress.TotalsFinal, running));
        // Finished work shows its outcome, never a fraction (a 100% would claim coverage the outcome may not have).
        bool determinate = IsActive && result is not null && progress.TotalsFinal;
        IsIndeterminate = running && !determinate;
        ShowsOverallProgress = IsIndeterminate || determinate;
        Percent = determinate ? Math.Min(99, 100 * estimate.Fraction) : 0;
        PercentText = determinate ? $"{Math.Floor(Percent):0}%" : string.Empty;
        CurrentFilePercent = 0;
        TimeLeftText = !IsActive ? string.Empty : progress.Count switch
        {
            StorageCountState.Counting => "known once everything is counted",
            StorageCountState.Counted => estimate switch
            {
                { Likely: { } likely, Pessimistic: { } pessimistic } => Formatters.TimeSpanRange(likely, pessimistic),
                { Note: ProgressNote.Measuring } => "estimating…",
                { Note: ProgressNote.Stalled } => "no progress for a while",
                { Note: ProgressNote.Finishing } => "finishing…",
                _ => running ? string.Empty : "—",
            },
            _ => string.Empty,
        };
        SpeedText = GraphCaption = string.Empty;
        ShowsFileProgress = HasSpeedHistory = false;
        SpeedHistory = [];
        HasIssues = result is not null && (result.HasIssues || result.PersistenceFault || result.ReviewPending ||
            result.ExecutionRefused || IsFinished && result.Discovery != StorageCompleteness.Complete);
        Severity = StorageOperationText.Severity(result, j.State);
        string? timeLeft = determinate && running && estimate is { Likely: { } soon, Pessimistic: { } late } ? Formatters.TimeLeft(soon, late) : null;
        DetailText = result is null ? "Waiting for storage observations."
            : (timeLeft is null ? "" : timeLeft + " · ") + StorageOperationText.Details(result, IsFinished, j);
        bool discovering = result?.Scope == FileCat.Core.FileSystem.StorageScope.ExistingDescendants;
        ItemsText = result is null ? string.Empty
            : determinate ? $"{progress.ItemsDone:N0} of {Math.Max(progress.ItemsTotal, progress.ItemsDone):N0} items checked"
            : $"{result.Counts.Processed:N0} checked" + (!IsFinished && discovering ? "; folder contents are still being discovered" : "");
        DataText = determinate && progress.BytesTotal > 0
            ? $"{Formatters.SizeWithUnit(Math.Min(progress.BytesDone, progress.BytesTotal))} of {Formatters.SizeWithUnit(progress.BytesTotal)} of file data rewritten"
            : string.Empty;
        PhaseText = IsFinished ? StateText : j.State == JobState.Running && j.Request.StorageTransform is { } request
            ? StorageOperationText.Action(request.Action) : StateText;
        string? path = result?.CurrentPath;
        CurrentFileText = path is null ? string.Empty : Formatters.SafeName(path);
        CurrentItem = path is null ? string.Empty : Formatters.SafeName(path.TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? path);
        var elapsed = j.ElapsedSinceStart;
        ElapsedText = j.StartedUtc is null ? string.Empty : elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours} h {elapsed.Minutes} min"
            : elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes} min {elapsed.Seconds} s" : $"{Math.Max(0, elapsed.Seconds)} s";
        TimingText = ElapsedText.Length == 0 ? string.Empty : IsFinished ? "Took " + ElapsedText
            : TimeLeftText.Length > 0 ? $"Time left: {TimeLeftText} · running for {ElapsedText}" : "Running for " + ElapsedText;
        PhaseAnnouncement = string.Empty;
    }
}
