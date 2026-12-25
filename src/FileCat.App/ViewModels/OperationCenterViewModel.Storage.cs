using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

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
        ShowState(j.State switch
        {
            JobState.Queued when j.WaitReason is { } reason => reason,
            JobState.Pausing => OperationCenterMsg.PausingAfterCallText,
            JobState.Stopping => OperationCenterMsg.StoppingAfterCallText,
            var state => state.Describe(),
        });
        CanUndo = CanShowUndoReport = CanRetryElevated = CanLimitSpeed = false;
        CanReviewStorage = IsFinished && result is not null && (result.ReviewPending || result.PersistenceFault || result.Counts.Uncertain > 0);
        CanCancel = !IsFinished;
        CancelTooltip = OperationCenterMsg.CancelStorageTooltip;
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
        PercentText = determinate ? Fmt.Percent(Math.Floor(Percent) / 100) : string.Empty;
        CurrentFilePercent = 0;
        var timeLeft = !IsActive ? LocalizedText.Empty : progress.Count switch
        {
            StorageCountState.Counting => OperationCenterMsg.KnownOnceCountedText,
            StorageCountState.Counted => TimeLeft(estimate, running),
            _ => LocalizedText.Empty,
        };
        TimeLeftText = timeLeft;
        SpeedText = GraphCaption = string.Empty;
        ShowsFileProgress = HasSpeedHistory = false;
        SpeedHistory = [];
        HasIssues = result is not null && (result.HasIssues || result.PersistenceFault || result.ReviewPending ||
            result.ExecutionRefused || IsFinished && result.Discovery != StorageCompleteness.Complete);
        Severity = StorageOperationText.Severity(result, j.State);
        DetailText = result is null ? OperationCenterMsg.WaitingForStorage
            : Fmt.Parts(determinate && running && estimate is { Likely: { } soon, Pessimistic: { } late } ? ServicesMsg.TimeLeftText(new(soon, late)) : null,
                StorageOperationText.Details(result, IsFinished, j));
        bool discovering = result?.Scope == FileCat.Core.FileSystem.StorageScope.ExistingDescendants;
        ItemsText = result is null ? string.Empty
            : determinate ? OperationCenterMsg.ItemsCheckedText(progress.ItemsDone, Math.Max(progress.ItemsTotal, progress.ItemsDone))
            : Fmt.Clauses(OperationCenterMsg.CheckedText(result.Counts.Processed), !IsFinished && discovering ? OperationCenterMsg.ContentsBeingDiscoveredText : null);
        DataText = determinate && progress.BytesTotal > 0
            ? OperationCenterMsg.FileDataRewritten(Math.Min(progress.BytesDone, progress.BytesTotal), progress.BytesTotal) : string.Empty;
        PhaseText = IsFinished ? StateText : j.State == JobState.Running && j.Request.StorageTransform is { } request
            ? StorageOperationText.Action(request.Action) : StateText;
        string? path = result?.CurrentPath;
        CurrentFileText = path is null ? string.Empty : Formatters.SafeName(path);
        CurrentItem = path is null ? string.Empty : Formatters.SafeName(path.TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? path);
        var elapsed = j.ElapsedSinceStart;
        bool started = j.StartedUtc is not null;
        ElapsedText = started ? Fmt.Duration(elapsed) : string.Empty;
        TimingText = !started ? string.Empty : IsFinished ? OperationCenterMsg.TookTime(elapsed)
            : TimeLeftLine(timeLeft) is { } left ? Fmt.Parts(left, OperationCenterMsg.RunningForAfterTimeLeftText(elapsed)) : OperationCenterMsg.RunningFor(elapsed);
        PhaseAnnouncement = string.Empty;
    }
}
