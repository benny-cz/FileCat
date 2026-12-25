using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using TaskbarProgressState = FileCat.Platform.Windows.TaskbarProgressState;

namespace FileCat.App.ViewModels;

/// <summary>One job as shown in the operation center. Progress is polled at a bounded rate.</summary>
public sealed partial class JobViewModel : ObservableObject
{
    public JobViewModel(Job job, Func<Location, string>? display = null, SyncGroup? syncGroup = null)
    {
        Job = job;
        SyncGroup = syncGroup;
        Route = DescribeRoute(job, display ?? (l => l.IsFileSystem ? l.Path : l.ToString()));
    }

    public Job Job { get; }
    public SyncGroup? SyncGroup { get; }

    /// <summary>
    /// What a screen reader says for the job's row in Operations: the operation and where it stands ("Copy "d.bin" to
    /// C:\…, Waiting for other operations on C:"). A row takes its name from this, and was read out as its class name.
    /// </summary>
    public override string ToString() => TextDirection.StripIsolates(_spokenName);

    private LocalizedText _spokenName = LocalizedText.Empty;

    public bool IsStorage => Job.Kind == JobKind.StorageTransform;
    public string CancelLabel => IsStorage ? OperationCenterMsg.StopStorageJob : SyncGroup is null ? OperationCenterMsg.CancelJob : OperationCenterMsg.CancelStep;
    /// <summary>The plan's publication boundary (§11.5): no Cancel while an archive update is being saved and finished.</summary>
    public static string FinishingSafelyHelp => OperationCenterMsg.FinishingSafely;
    [ObservableProperty] private bool _canCancel = true;
    [ObservableProperty] private string _cancelTooltip = DefaultCancelTooltip(null);
    /// <summary>Spoken once per archive phase change (plan §11.5); never per member.</summary>
    [ObservableProperty] private string _phaseAnnouncement = string.Empty;
    private ArchiveJobPhase? _announcedPhase;
    private static string DefaultCancelTooltip(SyncGroup? group) => group is null ? OperationCenterMsg.CancelTooltip : OperationCenterMsg.CancelStepTooltip;
    internal static LocalizedText ArchivePhaseText(ArchiveJobPhase phase) => OperationCenterMsg.ArchivePhaseText(phase);

    /// <summary>The progress shown and the time left (release issue I26), on this view's own clock.</summary>
    private readonly ProgressEstimator _progress = new();
    private readonly long _clockStart = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>Where the items come from and where they go (plan §9: source and destination stay clear).</summary>
    public string Route { get; }

    private static LocalizedText DescribeRoute(Job job, Func<Location, string> display)
    {
        var r = job.Request;
        if (r.UndoPlan is { } inverse) return OperationCenterMsg.ReversingActionsText(inverse.Steps.Count, inverse.OriginalTitle);
        LocalizedText? from = null;
        try
        {
            // A captured listing answers without enumerating; more than three folders are summarized.
            var parents = ItemSources.Parents(r.Sources, 3);
            from = parents is null ? OperationCenterMsg.ManyFoldersText : parents.Count switch
            {
                0 => null,
                1 => LocalizedText.Of(MessageArg.Path(PathValue.Shown(display(parents.First())), ushort.MaxValue)),
                _ => OperationCenterMsg.SourceFoldersText(parents.Count),
            };
        }
        catch (ObjectDisposedException)
        {
            // Sources released already: the title still names the operation.
        }
        if (r.Destination is not { } destination) return from ?? LocalizedText.Empty;
        var to = PathValue.Shown(display(destination));
        return from is null ? OperationCenterMsg.ToDestinationText(to) : Fmt.Route(from, LocalizedText.Of(MessageArg.Path(to, ushort.MaxValue)));
    }

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _stateText = string.Empty;
    [ObservableProperty] private string _detailText = string.Empty;
    [ObservableProperty] private string _currentItem = string.Empty;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsHistoryProgress))] private bool _isActive;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsHistoryProgress))] private bool _showsOverallProgress = true;
    public bool ShowsHistoryProgress => IsActive && ShowsOverallProgress;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private bool _isQueued;
    [ObservableProperty] private bool _canMoveUpInQueue;
    [ObservableProperty] private bool _canLimitSpeed;
    [ObservableProperty] private string _moveUpReason = string.Empty;
    [ObservableProperty] private bool _canPause;
    [ObservableProperty] private bool _canResume;
    [ObservableProperty] private string _resumeLabel = OperationCenterMsg.Resume;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canShowUndoReport;
    [ObservableProperty] private bool _canReviewStorage;
    [ObservableProperty] private string _undoStatus = string.Empty;
    [ObservableProperty] private bool _canRetryElevated;
    /// <summary>A finished check of checksums and signatures whose results are still kept (D-57): they can be shown again.</summary>
    [ObservableProperty] private bool _canShowResults;
    /// <summary>Plan §11.2 step 7: opening a newly created archive is an explicit action after it finished.</summary>
    [ObservableProperty] private bool _canOpenArchive;
    [ObservableProperty] private bool _hasIssues;
    [ObservableProperty] private bool _needsDecision;
    [ObservableProperty, Technical] [property: Technical] private string _severity = "info";

    // What a running operation shows beyond one line (release issue I30): how far in words, what it does now, the file in
    // hand, how long it has run, and its pace over the last minute and a half.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsPercentText))] private string _percentText = string.Empty;
    /// <summary>A storage job has a percentage only once its scope is counted; until then the bar alone shows activity.</summary>
    public bool ShowsPercentText => !IsStorage || PercentText.Length > 0;
    [ObservableProperty] private string _phaseText = string.Empty;
    [ObservableProperty] private string _currentFileText = string.Empty;
    [ObservableProperty] private double _currentFilePercent;
    [ObservableProperty] private bool _showsFileProgress;
    [ObservableProperty] private string _timeLeftText = string.Empty;
    [ObservableProperty] private string _elapsedText = string.Empty;
    /// <summary>"Time left: about 25 s · running for 10 s" while it runs, "Took 15 s" once done.</summary>
    [ObservableProperty] private string _timingText = string.Empty;
    [ObservableProperty] private bool _hasSpeedHistory;
    [ObservableProperty] private string _itemsText = string.Empty;
    [ObservableProperty] private string _dataText = string.Empty;
    [ObservableProperty] private string _speedText = string.Empty;
    /// <summary>The last 90 seconds of actual data or completed items: X is elapsed seconds, Y units per second.</summary>
    [ObservableProperty] private Avalonia.Point[] _speedHistory = [];
    [ObservableProperty] private string _graphCaption = string.Empty;
    private readonly OperationSpeedHistory _speedHistorySamples = new();
    private bool MeasuresItems => Job.Kind is JobKind.Delete or JobKind.Recycle or JobKind.CreateDirectory or
        JobKind.CreateFile or JobKind.Rename or JobKind.Attributes or JobKind.Permissions or JobKind.Registry or JobKind.CreateLink or JobKind.ApplyCommand or JobKind.Undo;

    /// <summary>A large file gets a bar of its own; a small one is done before a bar would help.</summary>
    private const long OwnBarFrom = 16L << 20;

    public void Refresh()
    {
        var j = Job;
        // The worker can finish during this refresh. Keep the active flag and the 100% decision
        // on the same lifecycle snapshot so a still-active view never briefly shows 100%.
        JobState lifecycleState = j.State;
        Title = j.TitleText;
        IsFinished = lifecycleState.IsFinished();
        IsQueued = lifecycleState == JobState.Queued;
        IsActive = lifecycleState.IsActive();
        CanLimitSpeed = !IsFinished && JobExecutors.MayThrottle(j.Request);
        NeedsDecision = j.State == JobState.AwaitingDecision;
        CanPause = j.State is JobState.Running or JobState.Queued && !j.IsPaused;
        CanResume = j.IsPaused || j.State is JobState.Paused or JobState.Pausing;
        ResumeLabel = j.State == JobState.Pausing ? OperationCenterMsg.KeepRunning : OperationCenterMsg.Resume;
        CanUndo = j.CanUndo;
        CanShowUndoReport = IsFinished && j.UndoReport is not null;
        UndoStatus = j.UndoState switch
        {
            UndoAttemptState.Reviewing => OperationCenterMsg.UndoReviewing,
            UndoAttemptState.Attempting => OperationCenterMsg.UndoRunning,
            UndoAttemptState.Consumed => OperationCenterMsg.UndoConsumed,
            _ => string.Empty,
        };
        CanRetryElevated = !IsStorage && OperatingSystem.IsWindows() && !Core.State.WindowsTokenAuthority.IsHighIntegrity &&
            (Services.AdministratorFileRetry.IsSupportedKind(j.Kind) ? Services.AdministratorFileRetry.HasDeniedWork(j) :
            MainViewModel.OffersAdministratorWindowRetry(j) || Platform.Windows.Elevation.ElevationPlanBuilder.OffersRetry(j));
        CanShowResults = IsFinished && j.Kind is (JobKind.VerifyChecksums or JobKind.VerifyBeside) && j.VerificationReport is not null;
        // State only: whether the file is still there is checked when the action runs, never on this refresh path.
        CanOpenArchive = j.State is JobState.Completed or JobState.CompletedWithIssues && j.Kind == JobKind.ArchiveUpdate &&
            j.Request.Archive is { Baseline: null, NativeBaseline: null, MoveSources: false };
        int issues = j.IssueCount;
        HasIssues = issues > 0;
        Severity = j.State == JobState.Failed || j.ItemsFailed > 0 ? "error" : j.State == JobState.CompletedWithIssues ? "warning" : j.State == JobState.Completed ? "ok" : "info";

        if (IsStorage)
        {
            RefreshStorage(j.StorageResult);
            return;
        }
        ShowsOverallProgress = true;

        bool propagation = j.PermissionReviewScope == PermissionScope.NativePropagation;
        long bt = j.BytesTotal, bd = j.BytesDone, it = j.ItemsTotal, id = j.ItemsDone + j.ItemsSkipped + j.ItemsFailed;
        IsIndeterminate = IsActive && (propagation || !j.TotalsFinal && bt == 0 && it == 0);
        // The fraction tracks settled work, including skips, not physically copied bytes or a successful outcome.
        var estimate = _progress.Update(new ProgressSample(System.Diagnostics.Stopwatch.GetElapsedTime(_clockStart),
            j.WorkBytesDone, j.WorkBytesTotal, id, it, j.TotalsFinal, j.State == JobState.Running && !j.IsPaused, j.IsPacing));
        Percent = lifecycleState is JobState.Completed or JobState.CompletedWithIssues
            ? 100 : Math.Min(99, 100 * estimate.Fraction);
        ShowState(j.State switch
        {
            JobState.Queued when j.WaitReason is { } reason => reason,
            JobState.Pausing => OperationCenterMsg.PausingAtSafePointText,
            JobState.Stopping => OperationCenterMsg.StoppingAtSafePointText,
            var state => state.Describe(),
        });
        var parts = new List<LocalizedText>();
        if (bt > 0) parts.Add(j.TotalsFinal ? OperationCenterMsg.BytesOfTotalText(bd, bt) : OperationCenterMsg.BytesOfGrowingTotalText(bd, bt));
        else if (bd > 0) parts.Add(LocalizedText.Of(MessageArg.Size(bd)));
        if (it > 0) parts.Add(ItemsOfTotal(id, it, j.TotalsFinal));
        if (IsActive)
        {
            var speed = j.BytesPerSecond;
            if (speed > 1024) parts.Add(LocalizedText.Of(MessageArg.Rate(speed)));
            // Only a final total supports an estimate; growing totals never fabricate an ETA (plan §9.1). The time left is
            // a range while it is uncertain, one value once the likely and the pessimistic times agree (I26).
            if (j.State == JobState.Running && !j.IsPaused)
            {
                LocalizedText? left = estimate switch
                {
                    { Likely: { } likely, Pessimistic: { } pessimistic } => ServicesMsg.TimeLeftText(new(likely, pessimistic)),
                    { Note: ProgressNote.Measuring } => OperationCenterMsg.EstimatingTimeLeftText,
                    { Note: ProgressNote.Stalled } => OperationCenterMsg.NoProgressText,
                    { Note: ProgressNote.Finishing } => OperationCenterMsg.FinishingTimeLeftText,
                    _ => null,
                };
                if (left is not null) parts.Add(left);
            }
            if (j.RateLimit > 0) parts.Add(OperationCenterMsg.LimitedToRateText(j.RateLimit));
        }
        if (j.State is JobState.Canceled or JobState.Failed or JobState.Interrupted)
        {
            parts.Clear();
            parts.Add(Fmt.List([OperationCenterMsg.ItemsDoneText(j.ItemsDone), OperationCenterMsg.ItemsSkippedText(j.ItemsSkipped),
                OperationCenterMsg.ItemsFailedText(j.ItemsFailed)], ListKind.Plain));
            if (!j.TotalsFinal) parts.Add(OperationCenterMsg.ScopeNotCountedText);
            else if (it > id) parts.Add(OperationCenterMsg.ItemsNotProcessedText(it - id));
        }
        else if (IsFinished)
        {
            // Done as asked: how much, and nothing more (the title says what). Counts matter when some items were not.
            parts.Clear();
            if (bd > 0) parts.Add(PlannedBytesText(bd));
            if (j.Kind == JobKind.Undo || j.State != JobState.Completed || j.ItemsSkipped + j.ItemsFailed > 0) parts.Add(j.SummaryText);
        }
        DetailText = propagation ? PermissionOperationReport.DescribePropagation(j.PermissionResults.FirstOrDefault()) :
            Fmt.Parts([.. parts]);
        // The worker can advance from a verification label to the next file while this view refreshes.
        // Use one snapshot for both the visible name and its phase.
        var current = j.Current;
        var displayed = current is null ? LocalizedText.Empty : CurrentWords(current);
        CurrentItem = displayed;
        Describe(j, estimate, bd, bt, id, it, displayed, verifying: current?.Phase == JobItemPhase.Verifying);
    }

    /// <summary>The state in the row, and with the title before it for a screen reader.</summary>
    private void ShowState(LocalizedText state)
    {
        StateText = state;
        _spokenName = Fmt.List([Job.TitleText, state], ListKind.Plain);
    }

    private static LocalizedText ItemsOfTotal(long done, long total, bool totalsFinal) =>
        totalsFinal ? OperationCenterMsg.ItemsOfTotalText(done, total) : OperationCenterMsg.ItemsOfGrowingTotalText(done, total);

    /// <summary>
    /// "14 planned bytes accounted for" and "5 of 14 planned bytes…": below 1 KB the count needs no unit of its own,
    /// which read "14 bytes planned bytes" (RC rehearsal, 18 December 2026). Larger sizes keep theirs ("1.0 MB").
    /// </summary>
    internal static LocalizedText PlannedBytesText(long done, long? total = null, bool totalsFinal = true) => total switch
    {
        null => done < 1024 ? OperationCenterMsg.PlannedBytesText(done) : OperationCenterMsg.PlannedSizeText(done),
        < 1024 and long few when done < 1024 =>
            totalsFinal ? OperationCenterMsg.PlannedBytesOfTotalText(done, few) : OperationCenterMsg.PlannedBytesOfGrowingTotalText(done, few),
        long all => totalsFinal ? OperationCenterMsg.PlannedSizeOfTotalText(done, all) : OperationCenterMsg.PlannedSizeOfGrowingTotalText(done, all),
    };

    /// <summary>What a job has in hand: its step, or the item's own name. Reading a copy back is said by the phase and the percentage.</summary>
    private static LocalizedText CurrentWords(JobItem current)
    {
        if (current.Step is { } step) return step;
        string path = current.Path ?? string.Empty;
        string name = Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : path;
        return current.Phase is JobItemPhase.VerifyingMovedSource or JobItemPhase.CheckingDestination
            ? OperationCenterMsg.ItemInPhaseText(current.Phase, name) : DialogText.WholeName(name);
    }

    /// <summary>The richer view of a running operation (release issue I30).</summary>
    private void Describe(Job j, ProgressEstimate estimate, long bd, long bt, long id, long it, LocalizedText currentItem, bool verifying)
    {
        bool propagation = j.PermissionReviewScope == PermissionScope.NativePropagation;
        bool running = j.State == JobState.Running && !j.IsPaused;
        PercentText = propagation ? string.Empty : IsActive && !IsIndeterminate ? Fmt.Percent(Math.Floor(Percent) / 100)
            : IsFinished && j.State == JobState.Completed ? Fmt.Percent(1) : string.Empty;
        var archivePhase = j.Kind == JobKind.ArchiveUpdate ? j.ArchivePhase : null;
        bool deferred = j.CancellationDeferred && !j.State.IsFinished();
        CanCancel = !deferred;
        CancelTooltip = propagation ? OperationCenterMsg.CancelPropagationTooltip
            : deferred ? FinishingSafelyHelp : DefaultCancelTooltip(SyncGroup);
        if (archivePhase != _announcedPhase && j.State == JobState.Running)
        {
            _announcedPhase = archivePhase;
            if (archivePhase is { } announced) PhaseAnnouncement = Fmt.LabelValue(j.TitleText, ArchivePhaseText(announced));
        }
        PhaseText = j.State switch
        {
            JobState.Queued => j.WaitReason ?? OperationCenterMsg.WaitingForTurnText,
            JobState.Pausing => OperationCenterMsg.PausingAtSafePointText,
            JobState.Stopping => OperationCenterMsg.StoppingAtSafePointText,
            JobState.Running when j.IsPaused => JobState.Pausing.Describe(),
            JobState.Running when archivePhase is { } phase => ArchivePhaseText(phase),
            JobState.Running when verifying => OperationCenterMsg.VerifyingText,
            JobState.Running when propagation => OperationCenterMsg.ApplyingInheritanceText,
            JobState.Running when estimate.Note == ProgressNote.Finishing => OperationCenterMsg.FinishingText,
            JobState.Running when !j.TotalsFinal && bd == 0 && id == 0 => OperationCenterMsg.CountingWorkText,
            JobState.Running => j.Kind switch
            {
                JobKind.Copy or JobKind.Move or JobKind.Undo or JobKind.Delete or JobKind.Extract or JobKind.Checksum
                    or JobKind.ArchiveUpdate or JobKind.ArchiveTest => OperationCenterMsg.JobAtWorkText(j.Kind),
                JobKind.Recycle => OperationCenterMsg.MovingToBinText(RecycleText.Kind),
                _ => OperationCenterMsg.WorkingText,
            },
            _ => j.State.Describe(),
        };
        // The file in hand; a large one shows how far its current step is: its copying, then its reading back.
        var file = j.CurrentFileProgress;
        ShowsFileProgress = running && file is { Size: >= OwnBarFrom, WorkTotal: > 0 };
        CurrentFileText = IsActive ? currentItem : string.Empty;
        CurrentFilePercent = 0;
        if (ShowsFileProgress && file is { } big)
        {
            long copied = Math.Min(big.WorkDone, big.Size), read = Math.Max(0, big.WorkDone - big.Size);
            long toRead = big.WorkTotal - big.Size;
            // The 160-unit file bar needs a visible gap until the step itself ends.
            CurrentFilePercent = verifying && toRead > 0 ? Math.Min(98, 100.0 * read / toRead) : Math.Min(98, 100.0 * copied / Math.Max(1, big.Size));
            CurrentFileText = Fmt.Parts(currentItem, verifying
                ? OperationCenterMsg.FileVerifyingText(Math.Floor(CurrentFilePercent) / 100) : OperationCenterMsg.BytesOfTotalText(copied, big.Size));
        }
        var timeLeft = !IsActive || propagation ? LocalizedText.Empty : TimeLeft(estimate, running);
        TimeLeftText = timeLeft;
        var elapsed = j.ElapsedSinceStart;
        bool started = j.StartedUtc is not null;
        ElapsedText = started ? Fmt.Duration(elapsed) : string.Empty;
        TimingText = IsFinished ? started ? OperationCenterMsg.TookTime(elapsed) : string.Empty
            : Fmt.Parts(TimeLeftLine(timeLeft), started ? OperationCenterMsg.RunningForAfterTimeLeftText(elapsed) : null);
        ItemsText = propagation ? PermissionOperationReport.PropagationScope : it > 0 || id > 0
            ? Fmt.Parts(ItemsOfTotal(id, it, j.TotalsFinal), j.ItemsSkipped > 0 ? OperationCenterMsg.ItemsSkippedText(j.ItemsSkipped) : null,
                j.ItemsFailed > 0 ? OperationCenterMsg.ItemsFailedText(j.ItemsFailed) : null)
            : (j.State is JobState.Canceled or JobState.Failed or JobState.Interrupted) && !j.TotalsFinal
                ? OperationCenterMsg.ItemScopeNotCounted : string.Empty;
        DataText = bt > 0 || bd > 0
            ? Fmt.Parts(PlannedBytesText(bd, bt, j.TotalsFinal),
                j.DataBytesProcessed > 0 ? OperationCenterMsg.DataBytesProcessedText(j.DataBytesProcessed) : null,
                j.VerifyBytesTotal > 0 ? OperationCenterMsg.VerifiedBytesText(j.VerifyBytesDone / 2, j.VerifyBytesTotal / 2) : null)
            : string.Empty;
        if (propagation)
        {
            SpeedText = string.Empty;
            return;
        }
        // The pace, once a second and over the last 90 seconds. Logical byte credit for a same-volume rename or a
        // skipped copy is excluded; only actual copied data, verification reads or completed items move this graph.
        var now = System.Diagnostics.Stopwatch.GetElapsedTime(_clockStart);
        long units = MeasuresItems ? j.ItemsDone : j.DataBytesProcessed;
        if (_speedHistorySamples.Sample(now, units, running))
        {
            SpeedHistory = [.. _speedHistorySamples.Samples];
            HasSpeedHistory = _speedHistorySamples.HasTrend;
            GraphCaption = MeasuresItems
                ? OperationCenterMsg.GraphOfItems(_speedHistorySamples.Peak) : OperationCenterMsg.GraphOfData(_speedHistorySamples.Peak);
        }
        double average = elapsed.TotalSeconds > 0 ? units / elapsed.TotalSeconds : 0;
        SpeedText = IsFinished
            ? MeasuresItems && j.ItemsDone > 0 && average > 0
                ? OperationCenterMsg.AverageItemRate(average)
                : Formatters.AverageBytesPerSecond(j.DataBytesProcessed, elapsed) is { } finalRate
                    ? OperationCenterMsg.AverageTransferSpeed(finalRate)
                    : string.Empty
            : !running ? string.Empty
            : MeasuresItems
                ? OperationCenterMsg.ItemRateNow(_speedHistorySamples.Current, average)
                : _speedHistorySamples.Samples.Count > 0
                    ? OperationCenterMsg.SpeedNow(_speedHistorySamples.Current, average)
                    : average > 0 ? OperationCenterMsg.SpeedOnAverage(average) : string.Empty;
    }

    /// <summary>What stands after "Time left: ": the estimate, or why there is none.</summary>
    private static LocalizedText TimeLeft(ProgressEstimate estimate, bool running) => estimate switch
    {
        { Likely: { } likely, Pessimistic: { } pessimistic } => LocalizedText.Of(MessageArg.TimeLeft(new(likely, pessimistic))),
        { Note: ProgressNote.Measuring } => OperationCenterMsg.EstimatingText,
        { Note: ProgressNote.Counting } => OperationCenterMsg.KnownOnceCountedText,
        { Note: ProgressNote.Stalled } => OperationCenterMsg.NoProgressText,
        { Note: ProgressNote.Finishing } => OperationCenterMsg.FinishingTimeLeftText,
        _ => running ? LocalizedText.Empty : LocalizedText.Of(MessageArg.Code("—")),
    };

    private static LocalizedText? TimeLeftLine(LocalizedText timeLeft) =>
        timeLeft.IsEmpty ? null : Fmt.LabelValue(OperationCenterMsg.TimeLeftText, timeLeft);
}

public enum RecoveryActionPhase { Idle, Reviewing, AwaitingApproval, Applying, Submitted, Completed }

public sealed partial class InterruptedJobViewModel(InterruptedJob job, bool archiveCleanupAvailable = false) : ObservableObject
{
    internal void UpdateArchiveCleanupAvailability(bool available)
    {
        if (archiveCleanupAvailable == available) return;
        archiveCleanupAvailable = available;
        OnPropertyChanged(nameof(CanCleanup));
        OnPropertyChanged(nameof(CanReviewArchiveCleanup));
        OnPropertyChanged(nameof(Details));
    }
    internal long StorageOrder { get; init; }
    public InterruptedJob Job { get; } = job;
    public bool IsStorage => Job.IsStorageTransform;
    public string Title => IsStorage ? Fmt.Parts(Job.TitleText, OperationCenterMsg.NeedsReviewText)
        : OperationCenterMsg.InterruptedTitle(Job.TitleText, Job.CreatedUtc.ToLocalTime());
    public string Details => IsStorage ? OperationCenterMsg.StorageResultNotConfirmedText
        : Job.ContinuationReserved ? Job.ContinuationChildId is { } child
            ? OperationCenterMsg.ContinuationAssignedText(child) : OperationCenterMsg.ContinuationAssignedUncertainText
        : Job.JournalDamaged ? OperationCenterMsg.JournalDamagedText
        : Job.IsReviewedAnalysisCopy ? OperationCenterMsg.InspectRecordedOutputText
        : Job.IsReviewedLocalCopy ? OperationCenterMsg.InspectRecordedPathsText
        : Job.IsPermissions ? OperationCenterMsg.ReviewPermissionCallsText
        : Job.ArchiveTransactions.HasRecords ? ArchiveDetails
        : Job.HasLegacyZipRecovery ? InterruptedRecoveryReport.LegacyZipReviewWarning
        : Fmt.Sentences(
            Fmt.Parts(OperationCenterMsg.SourceItemsText(Job.SourceCount), Job.OpenIntents.Count == 0
                ? OperationCenterMsg.StepsFinishedNoneInProgressText(Job.CompletedSteps)
                : Fmt.Clauses(OperationCenterMsg.StepsFinishedText(Job.CompletedSteps), OperationCenterMsg.StepsInProgressText(Job.OpenIntents.Count))),
            Job.Kind is nameof(JobKind.Copy) or nameof(JobKind.Move) && !CanRunAgain
                ? Fmt.Sentences(Job.TransferIntentProblem ?? OperationCenterMsg.OriginalOptionsUnavailableText, RecoveryGuidance) : null,
            InterruptedRecoveryReport.HasUnreviewedRemoteUpload(Job) ? InterruptedRecoveryReport.RemoteUploadReviewWarning(Job) : null);

    private LocalizedText ArchiveDetails => CanReviewArchiveCleanup
        ? OperationCenterMsg.ReviewRetainedFilesFirstText : InterruptedRecoveryReport.ArchiveSummary(Job);

    private LocalizedText? RecoveryGuidance => !CanReviewNewTransfer ? OperationCenterMsg.ScopeCannotBePrefilledText
        : Job.AdvisesNewTransfer ? null : OperationCenterMsg.ReviewNewTransferAgainText;

    public string CleanupLabel => Job.ArchiveTransactions.HasRecords ? OperationCenterMsg.ReviewRetainedFiles
        : Job.OpenIntents.Any(i => i.Operation == JobJournal.RenameViaOp) ? OperationCenterMsg.FinishRenaming
        : InterruptedRecoveryReport.HasUnreviewedRemoteUpload(Job) ? OperationCenterMsg.ReviewLocalCleanup
        : OperationCenterMsg.CleanUpPartialFiles;
    public string ReportButtonText => IsStorage ? OperationCenterMsg.ReviewStorageChanges
        : Job.IsPermissions ? OperationCenterMsg.ReviewPermissionChanges : OperationCenterMsg.ReviewReport;
    public string MarkReviewedButtonText => IsStorage ? OperationCenterMsg.AcknowledgeHistory : OperationCenterMsg.MarkReviewed;
    public string ReviewReportLabel => IsStorage ? OperationCenterMsg.ReviewStorageChangesFor(Job.TitleText) : OperationCenterMsg.ReviewReportFor(Job.TitleText);
    public string MarkReviewedLabel => IsStorage ? OperationCenterMsg.AcknowledgeHistoryFor(Job.TitleText) : OperationCenterMsg.MarkReviewedFor(Job.TitleText);
    public string HideLabel => OperationCenterMsg.HideNoticeFor(Job.TitleText);
    public bool CanCleanup => !Job.ContinuationReserved && !Job.JournalDamaged && !IsStorage && !Job.IsReviewedAnalysisCopy && !Job.IsReviewedLocalCopy && !Job.IsPermissions && !Job.HasLegacyZipRecovery &&
        (!Job.ArchiveTransactions.HasRecords || archiveCleanupAvailable);
    public bool CanReviewArchiveCleanup => Job.ArchiveTransactions.HasRecords && archiveCleanupAvailable;
    public bool CanMarkReviewed => !Job.ContinuationReserved && !Job.JournalDamaged && !IsStorage && !Job.IsPermissions && !Job.IsReviewedLocalCopy && !Job.ArchiveTransactions.RequiresReview;

    /// <summary>Continuation requires complete, supported original meaning as well as known source paths.</summary>
    public bool CanRunAgain => !Job.ArchiveTransactions.HasRecords && Job.CanContinueTransfer;
    public string ContinueLabel => Job.Kind == nameof(JobKind.Move) ? OperationCenterMsg.ContinueMove : OperationCenterMsg.ContinueCopy;
    public bool CanReviewNewTransfer => !Job.ContinuationReserved && !Job.JournalDamaged && !Job.IsReviewedLocalCopy && !Job.ArchiveTransactions.HasRecords &&
        !CanRunAgain && Job.Kind is nameof(JobKind.Copy) or nameof(JobKind.Move) && Job.SourcesKnown &&
        Job.Sources.All(RecoverableTransferIntent.ValidPath) && Job.SourceCount <= RecoverableTransferIntent.RootLimit &&
        RecoverableTransferIntent.LocalDestination(Job.Destination) is not null;

    private RecoveryActionPhase _actionPhase;
    private string _actionStatus = string.Empty;
    public RecoveryActionPhase ActionPhase => _actionPhase;
    public string ActionStatus => _actionStatus;
    public bool HasActionStatus => _actionStatus.Length > 0;
    public bool HasPassiveActionStatus => HasActionStatus && !CanStopReview;
    public bool IsActionBusy => _actionPhase != RecoveryActionPhase.Idle;
    public bool CanStopReview => _actionPhase is RecoveryActionPhase.Reviewing or RecoveryActionPhase.AwaitingApproval or RecoveryActionPhase.Applying;
    public string StopReviewLabel => _actionPhase == RecoveryActionPhase.Applying ? OperationCenterMsg.StopAfterStep : OperationCenterMsg.StopReview;

    internal void SetActionPhase(RecoveryActionPhase phase, string status)
    {
        _actionPhase = phase;
        _actionStatus = status;
        OnPropertyChanged(nameof(ActionPhase));
        OnPropertyChanged(nameof(ActionStatus));
        OnPropertyChanged(nameof(HasActionStatus));
        OnPropertyChanged(nameof(HasPassiveActionStatus));
        OnPropertyChanged(nameof(IsActionBusy));
        OnPropertyChanged(nameof(CanStopReview));
        OnPropertyChanged(nameof(StopReviewLabel));
    }
}

public sealed class SyncGroupViewModel(SyncGroup group) : ObservableObject
{
    public SyncGroup Group { get; } = group;
    public string Title => OperationCenterMsg.SynchronizeFolders(PathValue.Shown(Group.Source), PathValue.Shown(Group.Target));
    public string Reviewed => Fmt.Clauses(OperationCenterMsg.ReviewedPlanText(Group.ReviewRevision.ToString("N")[..8], Group.ReviewedPlan),
        OperationCenterMsg.PlanStepsText(Group.ChildIds.Count));
    public string Outcome => Group.Outcome;
    public bool CanStop => Group.CanStop;
    public bool PendingRemovalReview => Group.PendingRemovalReview;
    public void Refresh()
    {
        OnPropertyChanged(nameof(Outcome));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(PendingRemovalReview));
    }
}

/// <summary>User-facing operation history and control (plan §19.2): not a dump of technical logs.</summary>
public sealed partial class OperationCenterViewModel : ObservableObject
{
    private const int IssueBatchSize = 256;
    private readonly Dictionary<Job, JobViewModel> _map = new();
    private readonly Dictionary<SyncGroup, SyncGroupViewModel> _groupMap = new();
    private readonly DispatcherTimer _timer;
    private readonly object _changedLock = new();
    private readonly HashSet<Job> _pendingChanges = [];
    private Job? _selectedIssueJob;
    private bool _issueRefreshQueued;
    private int _lastAnnouncedIssueCount;
    private long _storageRowOrder;

    private readonly Func<Location, string>? _display;

    public OperationCenterViewModel(JobManager manager, Func<Location, string>? display = null)
    {
        Manager = manager;
        StorageHistoryAvailable = manager.SupportsStorageHistory;
        _display = display;
        Interrupted.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(NeedsReviewHeading));
            OnPropertyChanged(nameof(HasInterrupted));
            if (SelectedInterrupted is null || !Interrupted.Contains(SelectedInterrupted))
                SelectedInterrupted = Interrupted.FirstOrDefault();
            // ListBox clears its old SelectedItem after a removed row's collection event. Let
            // that binding settle, then restore the first remaining review item if needed.
            Dispatcher.UIThread.Post(() =>
            {
                if (SelectedInterrupted is null && Interrupted.Count > 0)
                    SelectedInterrupted = Interrupted[0];
            }, DispatcherPriority.Loaded);
        };
        ReviewedRecovery.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasReviewedRecovery));
        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HistoryHelp));
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick());
        manager.JobAdded += job => Dispatcher.UIThread.Post(() => Add(job));
        manager.StorageReviewRequired += candidate => Dispatcher.UIThread.Post(() => AddInterrupted(candidate));
        manager.SyncGroupAdded += group => Dispatcher.UIThread.Post(() => Add(group));
        manager.SyncGroupRemoved += group => Dispatcher.UIThread.Post(() => Remove(group));
        manager.JobRemoved += job => Dispatcher.UIThread.Post(() =>
        {
            RetireRow(job);
            UpdateSummary();
        });
        manager.JobChanged += job =>
        {
            lock (_changedLock)
                if (!_pendingChanges.Add(job)) return;
            Dispatcher.UIThread.Post(() =>
            {
                lock (_changedLock) _pendingChanges.Remove(job);
                if (_map.TryGetValue(job, out var vm)) vm.Refresh();
                if (ReferenceEquals(Selected?.Job, job))
                {
                    QueueIssueRefresh();
                    UpdateIssueSummary();
                }
                UpdateSummary();
            });
        };
    }

    public JobManager Manager { get; }
    public ObservableCollection<JobViewModel> Jobs { get; } = [];

    /// <summary>What the empty history shows, and what a screen reader hears on the list then.</summary>
    public static string EmptyHistoryText => OperationCenterMsg.EmptyHistory;

    /// <summary>
    /// The history list's description: the empty-state text while there are no operations. Ctrl+J then lands on the list,
    /// and Orca said only the drawer grip's resize instructions (RC test, 18 December 2026).
    /// </summary>
    public string HistoryHelp => Jobs.Count == 0 ? EmptyHistoryText : string.Empty;
    public ObservableCollection<SyncGroupViewModel> SyncGroups { get; } = [];
    public ObservableCollection<InterruptedJobViewModel> Interrupted { get; } = [];

    /// <summary>The heading of the interrupted operations: "Needs review (2)".</summary>
    [DisplayText]
    public string NeedsReviewHeading => OperationCenterMsg.NeedsReviewCount(Interrupted.Count);
    public bool HasInterrupted => Interrupted.Count > 0;
    [ObservableProperty] private bool _storageHistoryAvailable;
    [ObservableProperty] private bool _hasMoreStorageHistory;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsStorageHistory)), NotifyPropertyChangedFor(nameof(CanStopStorageHistory))] private bool _isStorageHistoryLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsStorageHistory))] private string _storageHistoryStatus = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsStorageHistory)), NotifyPropertyChangedFor(nameof(CanStopStorageHistory))] private bool _isStorageHistoryAccounting;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsStorageHistory))] private string _storageAccountingStatus = string.Empty;
    [ObservableProperty] private StorageHistoryAccounting? _storageAccounting;
    public bool ShowsStorageHistory => IsStorageHistoryLoading || IsStorageHistoryAccounting || StorageHistoryStatus.Length > 0 || StorageAccountingStatus.Length > 0;
    public bool CanStopStorageHistory => IsStorageHistoryLoading || IsStorageHistoryAccounting;
    public bool StorageRowsOmitted { get; private set; }
    internal void ResetStorageRowsOmitted() => StorageRowsOmitted = false;
    [ObservableProperty] private string _recoveryAnnouncement = OperationCenterMsg.RecoveryStatusAvailable;
    [ObservableProperty] private bool _hasRecoveryAnnouncement;

    internal void AnnounceRecovery(string status)
    {
        // Keep this announcement on the drawer, not on a selected journal row. A
        // completed recovery removes that row while macOS may still deliver its
        // queued live-region notification, which otherwise has no accessible name.
        RecoveryAnnouncement = string.IsNullOrWhiteSpace(status)
            ? OperationCenterMsg.RecoveryStatusUnavailable
            : status;
        HasRecoveryAnnouncement = true;
    }
    public ObservableCollection<RecoveryReviewRecord> ReviewedRecovery { get; } = [];
    public bool HasReviewedRecovery => ReviewedRecovery.Count > 0;

    [ObservableProperty] private bool _isOpen;
    internal bool HoldHistorySelection { get; set; }
    [ObservableProperty] private JobViewModel? _selected;
    [ObservableProperty] private InterruptedJobViewModel? _selectedInterrupted;
    [ObservableProperty] private RecoveryReviewRecord? _selectedReviewedRecovery;
    [ObservableProperty] private JobIssue? _selectedIssue;
    [ObservableProperty] private string _issueSummary = string.Empty;
    [ObservableProperty] private string _issueAnnouncement = string.Empty;
    [ObservableProperty] private JobViewModel? _primary;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private bool _hasVisibleWork;
    [ObservableProperty] private int _activeCount;
    /// <summary>Whether "Clear finished" would remove anything.</summary>
    [ObservableProperty] private bool _hasFinished;
    /// <summary>What the window's taskbar button shows (Windows).</summary>
    [ObservableProperty] private TaskbarProgressState _taskbarState;
    [ObservableProperty] private double _taskbarFraction;

    /// <summary>Stable item source: new issues append without resetting issue selection or scroll.</summary>
    public ObservableCollection<JobIssue> SelectedIssues { get; } = [];

    partial void OnSelectedChanged(JobViewModel? value)
    {
        SelectedIssue = null;
        _selectedIssueJob = value?.Job;
        _lastAnnouncedIssueCount = value?.Job.IssueCount ?? 0;
        IssueAnnouncement = string.Empty;
        SelectedIssues.Clear();
        ReconcileSelectedIssues();
    }

    /// <summary>Opening Details follows active work; selection inside an open drawer remains the user's choice.</summary>
    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            HoldHistorySelection = false;
            IssueAnnouncement = string.Empty;
            return;
        }
        _lastAnnouncedIssueCount = Selected?.Job.IssueCount ?? 0;
        UpdateSummary();
        var latest = Primary is { } primary && !primary.Job.State.IsFinished()
            ? primary : Jobs.FirstOrDefault();
        if (!ReferenceEquals(Selected, latest))
            Selected = latest;
        else
            ReconcileSelectedIssues();
    }

    private void QueueIssueRefresh()
    {
        if (Selected is not { } selected || _issueRefreshQueued || selected.Job.IssueCount == SelectedIssues.Count) return;
        _issueRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _issueRefreshQueued = false;
            ReconcileSelectedIssues();
        }, DispatcherPriority.Background);
    }

    private void ReconcileSelectedIssues()
    {
        var job = Selected?.Job;
        if (!ReferenceEquals(job, _selectedIssueJob))
        {
            _selectedIssueJob = job;
            SelectedIssues.Clear();
        }
        if (job is null)
        {
            UpdateIssueSummary();
            return;
        }
        var next = job.ReadIssues(SelectedIssues.Count, IssueBatchSize);
        foreach (var issue in next) SelectedIssues.Add(issue);
        UpdateIssueSummary();
        if (job.IssueCount > _lastAnnouncedIssueCount)
        {
            int added = job.IssueCount - _lastAnnouncedIssueCount;
            _lastAnnouncedIssueCount = job.IssueCount;
            if (IsOpen)
            {
                var totals = job.IssueTotals;
                var detail = totals.Omitted > 0 ? OperationCenterMsg.IssueDetailsNotRetainedText
                    : job.ReadIssues(job.IssueCount - 1, 1).FirstOrDefault()?.AccessibleSummaryText ?? OperationCenterMsg.IssueDetailsUnavailableText;
                IssueAnnouncement = Fmt.Sentences(
                    Fmt.Clauses(added == 1 ? OperationCenterMsg.OneNewIssueText : OperationCenterMsg.NewIssuesText(added), OperationCenterMsg.IssuesInTotalText(totals.Total)),
                    OperationCenterMsg.LatestIssueText(detail));
            }
        }
        if (SelectedIssues.Count < job.IssueCount) QueueIssueRefresh();
    }

    private void UpdateIssueSummary()
    {
        if (Selected?.Job is not { } job)
        {
            IssueSummary = string.Empty;
            return;
        }
        if (job.Kind == JobKind.StorageTransform)
        {
            IssueSummary = job.StorageResult is { } storage ? StorageOperationText.Details(storage, job.State.IsFinished(), job)
                : OperationCenterMsg.StorageNotObservedYet;
            return;
        }
        var totals = job.IssueTotals;
        IssueSummary = totals.Total == 0 ? OperationCenterMsg.NoIssues
            : Fmt.Parts(OperationCenterMsg.ShowingIssuesText(SelectedIssues.Count, totals.Total), OperationCenterMsg.IssueDetailsRetainedText(totals.Retained),
                Fmt.List([OperationCenterMsg.IssuesOfKindInfoText(totals.Info), OperationCenterMsg.IssueWarningsText(totals.Warning),
                    OperationCenterMsg.IssueErrorsText(totals.Error)], ListKind.Plain),
                totals.Omitted > 0 ? OperationCenterMsg.IssueDetailsOmittedText(totals.Omitted) : null);
    }

    /// <summary>Shows a job's row as the job is now (a finished verification let go of its results: its Results button goes).</summary>
    public void Refresh(Job job)
    {
        if (_map.TryGetValue(job, out var vm)) vm.Refresh();
        if (ReferenceEquals(Selected?.Job, job)) { QueueIssueRefresh(); UpdateIssueSummary(); }
    }

    private void Add(JobViewModel vm)
    {
        // JobAdded callbacks run outside the manager lock and can reach the UI out of
        // admission order. Use the manager's retained order, not callback arrival,
        // so the newest operation is always at the top of history.
        var previousNewest = Jobs.FirstOrDefault();
        var admitted = Manager.Jobs;
        int position = 0;
        int jobIndex = IndexOf(admitted, vm.Job);
        while (position < Jobs.Count && IndexOf(admitted, Jobs[position].Job) > jobIndex)
            position++;
        Jobs.Insert(position, vm);
        vm.Refresh();
        if (IsOpen && (Selected is null || !HoldHistorySelection && ReferenceEquals(Selected, previousNewest)))
            Selected = Jobs.FirstOrDefault();
        if (!_timer.IsEnabled) _timer.Start();
        UpdateSummary();
    }

    private static int IndexOf(IReadOnlyList<Job> jobs, Job job)
    {
        for (int i = 0; i < jobs.Count; i++)
            if (ReferenceEquals(jobs[i], job)) return i;
        return -1;
    }

    private void Add(Job job)
    {
        // Removal can reach the dispatcher before an earlier JobAdded observer has posted this add.
        if (_map.ContainsKey(job) || job.State.IsFinished() && !Manager.Jobs.Contains(job)) return;
        var vm = new JobViewModel(job, _display, Manager.SyncGroupFor(job));
        _map[job] = vm;
        Add(vm);
    }

    private void Add(SyncGroup group)
    {
        if (_groupMap.ContainsKey(group) || !Manager.SyncGroups.Contains(group)) return;
        var vm = new SyncGroupViewModel(group);
        _groupMap.Add(group, vm);
        SyncGroups.Insert(0, vm);
        group.Changed += OnSyncGroupChanged;
        vm.Refresh();
    }

    private void OnSyncGroupChanged(SyncGroup group) =>
        Dispatcher.UIThread.Post(() => { if (_groupMap.TryGetValue(group, out var vm)) vm.Refresh(); });

    private void Remove(SyncGroup group)
    {
        group.Changed -= OnSyncGroupChanged;
        if (_groupMap.Remove(group, out var vm)) SyncGroups.Remove(vm);
    }

    private void Tick()
    {
        bool any = false;
        foreach (var vm in Jobs)
        {
            if (!vm.IsFinished || vm.Job.State.IsFinished() != vm.IsFinished)
            {
                vm.Refresh();
                any |= !vm.IsFinished;
            }
        }
        foreach (var group in SyncGroups) group.Refresh();
        if (Selected is not null) { QueueIssueRefresh(); UpdateIssueSummary(); }
        UpdateSummary();
        if (!any) _timer.Stop();
    }

    public void UpdateSummary()
    {
        // A job ends on its own thread and its row learns of it from a refresh queued here; rows that lag catch up first,
        // so what is counted below and what the rows show are the same.
        var movable = Manager.MovableQueuedJobs();
        foreach (var vm in Jobs)
        {
            if (vm.IsFinished != vm.Job.State.IsFinished()) vm.Refresh();
            vm.CanMoveUpInQueue = movable.Contains(vm.Job);
            vm.MoveUpReason = vm.Job.State != JobState.Queued ? string.Empty
                : vm.SyncGroup is not null ? OperationCenterMsg.StepsKeepOrder
                : vm.CanMoveUpInQueue ? OperationCenterMsg.MoveUpInQueue
                : OperationCenterMsg.FirstInQueue;
        }
        var active = Jobs.Where(j => !j.Job.State.IsFinished()).ToList();
        ActiveCount = active.Count;
        Primary = active.FirstOrDefault(j => j.NeedsDecision) ?? active.FirstOrDefault(j => j.IsActive) ?? active.FirstOrDefault()
                  ?? Jobs.FirstOrDefault(j => j.IsFinished && j.Job.FinishedTimestamp != 0 &&
                      System.Diagnostics.Stopwatch.GetElapsedTime(j.Job.FinishedTimestamp) < TimeSpan.FromSeconds(20));
        HasVisibleWork = Primary is not null || Interrupted.Count > 0;
        HasFinished = active.Count < Jobs.Count;
        // The taskbar button (Windows): the running operation's bar; yellow while it is paused or waits for an answer,
        // red for a moment after one failed (release issue I30).
        var shown = active.FirstOrDefault(j => j.NeedsDecision) ?? active.FirstOrDefault(j => j.IsActive);
        (TaskbarState, TaskbarFraction) = TaskbarFor(shown, Primary);
        Summary = active.Count switch
        {
            0 => Interrupted.Count > 0 ? OperationCenterMsg.OperationsNeedReview(Interrupted.Count) : string.Empty,
            1 => string.Empty,
            _ => OperationCenterMsg.MoreOperations(active.Count - 1),
        };
    }

    internal static (TaskbarProgressState State, double Fraction) TaskbarFor(JobViewModel? shown, JobViewModel? primary) =>
        shown switch
        {
            // A storage job's fraction exists only once its scope is counted (Percent stays 0 until then).
            { IsStorage: true, NeedsDecision: true } or { IsStorage: true, Job: { State: JobState.Paused or JobState.Pausing } } => (TaskbarProgressState.Paused, shown.Percent / 100),
            { IsStorage: true, IsIndeterminate: true } => (TaskbarProgressState.Indeterminate, 0),
            { IsStorage: true, IsActive: true, ShowsOverallProgress: true } => (TaskbarProgressState.Normal, shown.Percent / 100),
            { IsStorage: true } => (TaskbarProgressState.None, 0),
            null when primary is { IsStorage: true, IsFinished: true, Severity: "error" } => (TaskbarProgressState.Error, 0),
            null when primary is { IsStorage: true } => (TaskbarProgressState.None, 0),
            { NeedsDecision: true } or { Job: { State: JobState.Paused } } => (TaskbarProgressState.Paused, shown.Percent / 100),
            { IsIndeterminate: true } => (TaskbarProgressState.Indeterminate, 0),
            not null => (TaskbarProgressState.Normal, shown.Percent / 100),
            null when primary is { IsFinished: true, Severity: "error" } => (TaskbarProgressState.Error, Math.Min(0.999, primary.Percent / 100)),
            _ => (TaskbarProgressState.None, 0),
        };

    public void LoadInterrupted(IEnumerable<InterruptedJob> jobs)
    {
        // Startup discovery can finish after a current-session job retires. Never replace that pending collection.
        foreach (var j in jobs) AddInterrupted(j);
        UpdateSummary();
    }
    public void AddInterrupted(InterruptedJob job)
    {
        if (job.IsStorageTransform)
        {
            string leaf = job.StorageJournalLeaf ?? Path.GetFileName(job.JournalPath);
            var title = ShortStorageTitle(job.TitleText);
            job = new(leaf, nameof(JobKind.StorageTransform), title.ToEnglish(), job.CreatedUtc, [], null, [], [], 0, Math.Clamp(job.SourceCount, 0, 64))
                { TitleText = title, StorageJournalLeaf = leaf };
            if (StorageHistoryStatus.Length == 0) StorageHistoryStatus = OperationCenterMsg.StorageHistoryInProgress;
        }
        if (Interrupted.FirstOrDefault(row => PathUtil.SafetyComparer.Equals(row.Job.JournalPath, job.JournalPath)) is { } existing)
        {
            existing.UpdateArchiveCleanupAvailability(CanReviewArchiveCleanup?.Invoke(job) == true);
            return;
        }
        if (job.IsStorageTransform) MakeStorageRowSpace();
        Interrupted.Add(new InterruptedJobViewModel(job, CanReviewArchiveCleanup?.Invoke(job) == true) { StorageOrder = ++_storageRowOrder });
        UpdateSummary();
    }
    internal Func<InterruptedJob, bool>? CanReviewArchiveCleanup { get; set; }

    public void LoadReviewedRecovery(IEnumerable<RecoveryReviewRecord> records)
    {
        // A current-session storage acknowledgment may finish while the legacy startup read is still running.
        var selected = SelectedReviewedRecovery;
        var storage = ReviewedRecovery.Where(r => r.IsStorage).ToArray();
        ReviewedRecovery.Clear();
        foreach (var record in records.Take(RecoveryReviewStore.KeepRecords)) ReviewedRecovery.Add(record);
        foreach (var record in storage.Reverse()) AddReviewedRecovery(record);
        RestoreReviewedSelection(selected);
        OnPropertyChanged(nameof(HasReviewedRecovery));
    }

    public void AddReviewedRecovery(RecoveryReviewRecord record)
    {
        var selected = SelectedReviewedRecovery;
        if (record.IsStorage)
        {
            var ack = record.StorageAcknowledgment;
            var title = ShortStorageTitle(record.ShownTitle);
            record = record with
            {
                JournalPath = Path.GetFileName(record.JournalPath), Title = title.ToEnglish(), TitleText = title.ToStored(), Report = string.Empty, Action = "Storage history",
                StorageRetainedLeaf = record.StorageRetainedLeaf ?? ack?.FileName, StorageAcknowledgment = null,
                StorageVerified = record.StorageVerified || ack is not null,
                StorageEffectUncertain = record.StorageEffectUncertain || ack is not null && (ack.Reviewed.EffectUncertain || ack.Reviewed.Damaged || ack.Reviewed.LimitReached),
                StorageOrder = ++_storageRowOrder,
            };
        }
        var previous = ReviewedRecovery.FirstOrDefault(r => SameReview(r, record));
        if (previous is not null) ReviewedRecovery.Remove(previous);
        if (record.IsStorage) MakeStorageRowSpace();
        ReviewedRecovery.Insert(0, record);
        while (ReviewedRecovery.Count > RecoveryReviewStore.KeepRecords) ReviewedRecovery.RemoveAt(ReviewedRecovery.Count - 1);
        if (selected is not null && !ReviewedRecovery.Contains(selected)) RestoreReviewedSelection(selected);
        OnPropertyChanged(nameof(HasReviewedRecovery));
    }

    internal static bool SameReview(RecoveryReviewRecord left, RecoveryReviewRecord right) => left.JournalPath == right.JournalPath ||
        right.StorageRetainedLeaf is not null && left.StorageRetainedLeaf == right.StorageRetainedLeaf;

    private void RestoreReviewedSelection(RecoveryReviewRecord? selected)
    {
        if (selected is null || ReviewedRecovery.FirstOrDefault(record => SameReview(record, selected)) is not { } found) return;
        SelectedReviewedRecovery = found;
        Dispatcher.UIThread.Post(() =>
        {
            if (SelectedReviewedRecovery is null && ReviewedRecovery.Contains(found)) SelectedReviewedRecovery = found;
        }, DispatcherPriority.Loaded);
    }

    public int StorageDescriptorCount => Interrupted.Count(r => r.IsStorage) + ReviewedRecovery.Count(r => r.IsStorage);
    /// <summary>A row holds no more than a bounded title, whatever a journal says.</summary>
    private static LocalizedText ShortStorageTitle(LocalizedText title) =>
        title.ToEnglish() is { Length: > 256 } text ? LocalizedText.Of(MessageArg.Text(text)) : title;
    private void MakeStorageRowSpace()
    {
        while (StorageDescriptorCount >= 64)
        {
            var reviewed = ReviewedRecovery.Where(r => r.IsStorage).MinBy(r => r.StorageOrder);
            var pending = Interrupted.Where(r => r.IsStorage && !ReferenceEquals(r, SelectedInterrupted)).MinBy(r => r.StorageOrder);
            if (pending is not null && (reviewed is null || pending.StorageOrder < reviewed.StorageOrder)) Interrupted.Remove(pending);
            else if (reviewed is not null) ReviewedRecovery.Remove(reviewed);
            else throw Fault.New<InvalidOperationException>(OperationCenterMsg.StorageHistoryAllowanceExhaustedText);
            HasMoreStorageHistory = true;
            StorageRowsOmitted = true;
        }
    }

    public void RemoveFinished()
    {
        // By the job's own state, as HasFinished counts them: a row whose refresh is still queued is finished too.
        foreach (var vm in Jobs.Where(j => j.Job.State.IsFinished()).ToList())
            RetireFinishedRow(vm);
        foreach (var group in SyncGroups.Where(g => g.Group.IsFinished).ToList()) Manager.RemoveSyncGroup(group.Group);
        UpdateSummary();
    }

    /// <summary>Retires only the finished rows the user reviewed, not jobs that finish while a dialog is open.</summary>
    public void RemoveFinished(IReadOnlyCollection<Job> reviewed)
    {
        foreach (var job in reviewed)
            if (job.State.IsFinished() && _map.TryGetValue(job, out var row)) RetireFinishedRow(row);
        foreach (var group in SyncGroups.Where(g => g.Group.IsFinished && g.Group.Steps.All(reviewed.Contains)).ToList())
            Manager.RemoveSyncGroup(group.Group);
        UpdateSummary();
    }

    public void RemoveFinished(JobViewModel vm)
    {
        if (!vm.Job.State.IsFinished()) return;
        RetireFinishedRow(vm);
        UpdateSummary();
    }

    private void RetireFinishedRow(JobViewModel vm)
    {
        RetireRow(vm.Job);
        Manager.Remove(vm.Job);
    }

    private void RetireRow(Job job)
    {
        if (!_map.Remove(job, out var vm)) return;
        bool wasSelected = ReferenceEquals(Selected, vm);
        int index = Jobs.IndexOf(vm);
        Jobs.Remove(vm);
        if (!wasSelected) return;
        JobViewModel? Next() => IsOpen && Jobs.Count > 0 ? Jobs[Math.Clamp(index, 0, Jobs.Count - 1)] : null;
        Selected = Next();
        // ListBox may clear its removed SelectedItem after the collection event.
        // Restore a fallback only if neither binding nor user chose another row.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen && Selected is null && Jobs.Count > 0)
                Selected = Next();
        }, DispatcherPriority.Loaded);
    }
}
