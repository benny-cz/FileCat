using System.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Jobs;

/// <summary>A bounded text-output receipt for one Apply Command invocation.</summary>
public sealed record JobCommandResult(string Path, int? ExitCode, string StandardOutputTail,
    string StandardErrorTail, bool StandardOutputTruncated, bool StandardErrorTruncated, bool OutputIncomplete)
{
    public const int StreamTailCharacterLimit = 2000;
}

public readonly record struct JobCommandResultTotals(long Total, int Retained, long Omitted);

/// <summary>
/// A running or finished operation. Counters are updated by the job thread with interlocked writes and
/// read by the UI at a bounded rate; the UI never receives one notification per byte (PI-01).
/// A job captures its sources and destination at creation; later UI changes cannot retarget it (AI-07).
/// </summary>
public sealed partial class Job
{
    private int _admissionSealed, _terminalPublished;
    internal void SealAdmission() => Volatile.Write(ref _admissionSealed, 1);
    internal bool TryPublishTerminal() => Interlocked.Exchange(ref _terminalPublished, 1) == 0;
    private void NotifyChanged()
    {
        if (Volatile.Read(ref _admissionSealed) == 0) { Changed?.Invoke(this); return; }
        if (Changed is not { } handlers) return;
        foreach (Action<Job> observer in handlers.GetInvocationList())
            try { observer(this); }
            catch (Exception error) { Diagnostics.AppLog.Warn("Job observer failed after admission", error); }
    }
    private FileCat.Core.Edit.ArchiveEditPublication? _archiveEditPublication;
    internal FileCat.Core.Edit.ArchiveEditPublication? ArchiveEditPublication => Volatile.Read(ref _archiveEditPublication);
    internal void RecordArchiveEditPublication(FileCat.Core.Edit.ArchiveEditPublication publication) =>
        Interlocked.Exchange(ref _archiveEditPublication, publication);
    private ReviewedAnalysisCopyOperation? _reviewedAnalysisCopy;
    internal ReviewedAnalysisCopyOperation? ReviewedAnalysisCopy
    {
        get => Volatile.Read(ref _reviewedAnalysisCopy);
        init => _reviewedAnalysisCopy = value;
    }
    internal ReviewedAnalysisCopyOperation? TakeReviewedAnalysisCopy() => Interlocked.Exchange(ref _reviewedAnalysisCopy, null);
    private readonly object _lock = new();
    private readonly List<JobIssue> _issues = [];
    private readonly List<JobCommandResult> _commandResults = [];
    private long _commandResultTotal;
    public const int CommandResultLimit = 64;
    private long _issueTotal, _issueInfo, _issueWarnings, _issueErrors;
    private ulong[] _completedRoots = [];
    private ulong[] _failedRoots = [];
    private string[] _sourceSample = [];
    private int _completedRootCount, _failedRootCount;
    private readonly HashSet<int> _accessDeniedRoots = [];
    private bool _accessDeniedBeforeTransfer;
    private long _accessIssueCount, _changedIssueCount;
    private readonly List<UndoStep> _undo = [];
    private readonly ManualResetEventSlim _runGate = new(true);
    private readonly object _startLock = new();
    private readonly CancellationTokenSource _cts = new();
    private int _cancelRequested;
    private readonly Dictionary<string, Decision> _applyToAll = new(StringComparer.Ordinal);
    private long _bytesTotal, _bytesDone, _itemsTotal, _itemsDone, _itemsFailed, _itemsSkipped;
    private long _verifyTotal, _verifyDone, _settled, _dataBytesProcessed;
    // The file being worked on: what it was planned to cost, and the counts when it began (a job works on one at a time).
    private long _itemPlanned = -1, _itemStartBytes, _itemStartVerify;
    private long _itemPlannedBytes;
    private volatile JobState _state = JobState.Planning;
    private volatile JobItem? _current;
    private PendingDecision? _decision;
    private long _rateLimit;
    private readonly Stopwatch _clock = new();
    private long _speedMarkBytes;
    private TimeSpan _speedMarkTime;
    private double _speed;

    internal Job(JobRequest request, LocalizedText title, string deviceKey, IReadOnlyList<string> readSet, IReadOnlyList<string> writeSet)
    {
        Request = request;
        TitleText = title;
        DeviceKey = deviceKey;
        ReadSet = readSet;
        WriteSet = writeSet;
        _rateLimit = request.Options.RateLimit;
    }

    public Guid Id { get; } = Guid.NewGuid();
    internal string? ContinuationParentId { get; set; }
    internal string? ContinuationParentJournal { get; set; }
    public string ShortId => Id.ToString("N")[..8];
    public JobRequest Request { get; }
    public JobKind Kind => Request.Kind;
    /// <summary>What the operation does, as a title: "Copy 3 items to D:\Backup".</summary>
    public LocalizedText TitleText { get; }
    [DisplayText]
    public string Title => TitleText.ToString();
    public string DeviceKey { get; }
    public IReadOnlyList<string> ReadSet { get; }
    public IReadOnlyList<string> WriteSet { get; }
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;
    /// <summary>When the job was made, on the monotonic clock (<see cref="Stopwatch.GetTimestamp"/>), for intervals.</summary>
    public long CreatedTimestamp { get; } = Stopwatch.GetTimestamp();
    public DateTime? StartedUtc { get; private set; }
    public DateTime? FinishedUtc { get; private set; }
    /// <summary>When the job finished, on the monotonic clock; 0 until then.</summary>
    public long FinishedTimestamp { get; private set; }
    /// <summary>Monotonic time since this job first ran; includes pauses, decisions and verification, but not queue time.</summary>
    public TimeSpan ElapsedSinceStart => _clock.Elapsed;
    public Job? WaitingFor { get; internal set; }
    /// <summary>Why a queued job is not running yet.</summary>
    public LocalizedText? WaitReason { get; internal set; }
    public int QueueOrder { get; internal set; }

    /// <summary>Raised (on any thread) when state, decision, or issues change. Progress is polled.</summary>
    public event Action<Job>? Changed;

    private int _archivePhase = -1, _cancellationDeferred;
    /// <summary>The current step of an archive write (plan §11.5), polled like progress; null outside one.</summary>
    public ArchiveJobPhase? ArchivePhase { get { int value = Volatile.Read(ref _archivePhase); return value < 0 ? null : (ArchiveJobPhase)value; } }
    /// <summary>
    /// True during an archive's short publication boundary. The interface then offers no Cancel ("Finishing this archive
    /// update safely."); a cancellation that still arrives (for example at exit) is reported with the actual outcome.
    /// </summary>
    public bool CancellationDeferred => Volatile.Read(ref _cancellationDeferred) != 0;
    internal void SetArchivePhase(ArchiveJobPhase? phase) => Volatile.Write(ref _archivePhase, phase is { } value ? (int)value : -1);
    internal void DeferCancellation(bool deferred) => Volatile.Write(ref _cancellationDeferred, deferred ? 1 : 0);

    public JobState State => _state;
    /// <summary>What the job has in hand now. The item and its phase belong together: read them from one value.</summary>
    public JobItem? Current => _current;
    public long BytesTotal => Interlocked.Read(ref _bytesTotal);
    public long BytesDone => Interlocked.Read(ref _bytesDone);
    /// <summary>Actual copy/write and verification-read progress, including failed attempts; never logical skip/rename credit.</summary>
    public long DataBytesProcessed => Interlocked.Read(ref _dataBytesProcessed);
    public long ItemsTotal => Interlocked.Read(ref _itemsTotal);
    public long ItemsDone => Interlocked.Read(ref _itemsDone);
    public long ItemsFailed => Interlocked.Read(ref _itemsFailed);
    public long ItemsSkipped => Interlocked.Read(ref _itemsSkipped);
    /// <summary>Discovery finished; before that totals may still grow and no ETA is claimed.</summary>
    public bool TotalsFinal { get; internal set; }

    /// <summary>Bytes read back to verify copies: both the source and the copy, for every file (zero without verification).</summary>
    public long VerifyBytesTotal => Interlocked.Read(ref _verifyTotal);
    public long VerifyBytesDone => Interlocked.Read(ref _verifyDone);

    /// <summary>Planned work that ended without being done: the rest of a file skipped, failed, or smaller than planned.</summary>
    public long SettledBytes => Interlocked.Read(ref _settled);

    /// <summary>
    /// Everything the job reads and writes, in bytes: copying, reading back to verify, and what settled (release issue
    /// I26: progress counted only the copying, so a verified copy showed 100% while it was still reading its copies).
    /// </summary>
    public long WorkBytesTotal => BytesTotal + VerifyBytesTotal;
    public long WorkBytesDone => BytesDone + VerifyBytesDone + SettledBytes;

    /// <summary>
    /// The file being worked on (release issue I30): its size, and its work done of its work planned — copying and, with
    /// verification, reading both files back — or null between files.
    /// </summary>
    public (long Size, long WorkDone, long WorkTotal)? CurrentFileProgress
    {
        get
        {
            lock (_lock)
            {
                if (_itemPlanned < 0) return null;
                long done = BytesDone - _itemStartBytes + VerifyBytesDone - _itemStartVerify;
                return (_itemPlannedBytes, Math.Clamp(done, 0, _itemPlanned), _itemPlanned);
            }
        }
    }
    public PendingDecision? Decision => Volatile.Read(ref _decision);
    public CancellationToken Token => _cts.Token;
    public bool IsCancellationRequested => Volatile.Read(ref _cancelRequested) != 0 || _cts.IsCancellationRequested;
    public bool IsPaused => !_runGate.IsSet;

    public long RateLimit
    {
        get => Interlocked.Read(ref _rateLimit);
        set => Interlocked.Exchange(ref _rateLimit, Math.Max(0, value));
    }

    public double BytesPerSecond
    {
        get
        {
            lock (_lock)
            {
                var now = _clock.Elapsed;
                var dt = (now - _speedMarkTime).TotalSeconds;
                if (dt >= 1)
                {
                    long b = DataBytesProcessed;
                    double instant = (b - _speedMarkBytes) / dt;
                    _speed = _speed <= 0 ? instant : _speed * 0.6 + instant * 0.4;
                    _speedMarkBytes = b;
                    _speedMarkTime = now;
                }
                return _speed;
            }
        }
    }

    public IReadOnlyList<JobIssue> Issues
    {
        get
        {
            lock (_lock) return _issues.ToList();
        }
    }

    public int IssueCount
    {
        get
        {
            lock (_lock) return _issues.Count;
        }
    }

    public JobIssueTotals IssueTotals
    {
        get
        {
            lock (_lock) return new JobIssueTotals(_issueTotal, _issues.Count, _issueInfo, _issueWarnings, _issueErrors);
        }
    }

    /// <summary>A bounded, thread-safe slice for a live report; progress ticks never copy the whole retained list.</summary>
    public IReadOnlyList<JobIssue> ReadIssues(int start, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        lock (_lock)
        {
            if (start >= _issues.Count) return [];
            return _issues.GetRange(start, Math.Min(maximum, _issues.Count - start));
        }
    }

    public JobCommandResultTotals CommandResultTotals
    {
        get
        {
            lock (_lock) return new JobCommandResultTotals(_commandResultTotal, _commandResults.Count,
                _commandResultTotal - _commandResults.Count);
        }
    }

    /// <summary>Returns a bounded slice of command receipts without copying every retained output.</summary>
    public IReadOnlyList<JobCommandResult> ReadCommandResults(int start, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        lock (_lock)
        {
            if (start >= _commandResults.Count) return [];
            return _commandResults.GetRange(start, Math.Min(maximum, _commandResults.Count - start));
        }
    }

    /// <summary>Positions in <see cref="JobRequest.Sources"/> of roots whose whole operation committed.</summary>
    public IReadOnlyList<int> CompletedRootIndices
    {
        get
        {
            lock (_lock) return Positions(_completedRoots);
        }
    }

    /// <summary>Positions of roots that failed or were skipped (partly or wholly).</summary>
    public IReadOnlyList<int> FailedRootIndices
    {
        get
        {
            lock (_lock) return Positions(_failedRoots);
        }
    }

    public int CompletedRootCount
    {
        get
        {
            lock (_lock) return _completedRootCount;
        }
    }

    public int FailedRootCount
    {
        get
        {
            lock (_lock) return _failedRootCount;
        }
    }

    /// <summary>The journal's bounded source sample, or a live source beyond it until its capture is released.</summary>
    public string? SourceEvidenceAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (index >= Request.Sources.Count) throw new ArgumentOutOfRangeException(nameof(index));
        var sample = Volatile.Read(ref _sourceSample);
        if (index < sample.Length) return sample[index];
        try
        {
            var source = Request.Sources[index];
            return source.FileSystemPath ?? source.ToString();
        }
        catch (ObjectDisposedException) { return null; }
    }

    internal void SetSourceSample(string[] sample) => Volatile.Write(ref _sourceSample, sample);

    /// <summary>Reads one root receipt without allocating the complete root-index lists.</summary>
    public JobRootOutcome RootOutcomeAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (index >= Request.Sources.Count) throw new ArgumentOutOfRangeException(nameof(index));
        lock (_lock)
        {
            bool completed = HasBit(_completedRoots, index);
            bool failed = HasBit(_failedRoots, index);
            return (completed, failed) switch
            {
                (true, true) => JobRootOutcome.CompletedAndFailed,
                (true, false) => JobRootOutcome.Completed,
                (false, true) => JobRootOutcome.Failed,
                _ => JobRootOutcome.Pending,
            };
        }
    }

    private static bool HasBit(ulong[] bits, int index)
    {
        int word = index >> 6;
        return word < bits.Length && (bits[word] & (1UL << (index & 63))) != 0;
    }

    /// <summary>Transfer roots denied before any item in that root finished. Unrelated failures are excluded.</summary>
    internal IReadOnlyList<int> AccessDeniedRoots
    {
        get { lock (_lock) return _accessDeniedBeforeTransfer ? Enumerable.Range(0, Request.Sources.Count).ToArray() : _accessDeniedRoots.Order().ToArray(); }
    }

    internal long AccessIssueCount => Interlocked.Read(ref _accessIssueCount);
    internal long ChangedIssueCount => Interlocked.Read(ref _changedIssueCount);

    internal void RecordTransferAccessDenied(int? rootIndex)
    {
        lock (_lock)
            if (rootIndex is { } index) _accessDeniedRoots.Add(index);
            else _accessDeniedBeforeTransfer = true;
    }

    private static List<int> Positions(ulong[] bits)
    {
        var list = new List<int>();
        for (int w = 0; w < bits.Length; w++)
        {
            for (ulong word = bits[w]; word != 0; word &= word - 1)
                list.Add((w << 6) + System.Numerics.BitOperations.TrailingZeroCount(word));
        }
        return list;
    }

    public IReadOnlyList<UndoStep> UndoSteps
    {
        get
        {
            lock (_lock) return _undo.ToList();
        }
    }

    public bool CanUndo
    {
        get => UndoState == UndoAttemptState.Available;
    }

    /// <summary>Undo is recorded for at most this many steps; larger operations say why it is not offered.</summary>
    public const int UndoLimit = 100_000;

    /// <summary>Set when the operation was too large to record undo steps.</summary>
    public bool UndoTruncated { get; private set; }

    private volatile LocalizedText? _customSummary;

    /// <summary>An executor's own wording of the outcome (verification says "12 verified, all match", not "12 done").</summary>
    internal void SetSummary(LocalizedText summary) => _customSummary = summary;

    /// <summary>What a verification job found for each file (D-57), shown when it ends; null for other jobs, and once released.</summary>
    public Verification.VerificationReport? VerificationReport { get; internal set; }

    /// <summary>Lets go of the verification results (a finished job is kept a while; its results need not be).</summary>
    public void ReleaseVerificationReport() => VerificationReport = null;

    /// <summary>What became of the operation: "12 done, 1 skipped", or its state while nothing is done.</summary>
    public LocalizedText SummaryText => Summarize(out _);

    /// <summary>The summary, and the state whose name it is when there is nothing else to say.</summary>
    internal LocalizedText Summarize(out JobState? named)
    {
        named = null;
        if (_customSummary is { } custom) return custom;
        var parts = new List<LocalizedText>();
        if (ItemsDone > 0) parts.Add(JobsMsg.ItemsDoneText(ItemsDone));
        if (ItemsSkipped > 0) parts.Add(JobsMsg.ItemsSkippedText(ItemsSkipped));
        if (ItemsFailed > 0) parts.Add(JobsMsg.ItemsFailedText(ItemsFailed));
        long warnings;
        lock (_lock) warnings = _issueWarnings;
        if (warnings > 0) parts.Add(JobsMsg.WarningsText(warnings));
        if (parts.Count > 0) return Fmt.List(parts, ListKind.Plain);
        var state = State;
        named = state;
        return state.Describe();
    }

    [DisplayText]
    public string Summary => SummaryText.ToString();

    // ---- Control (any thread) ------------------------------------------------------------------------

    public void Pause()
    {
        bool changed = false;
        lock (_startLock)
        {
            if (State is not (JobState.Running or JobState.Queued)) return;
            _runGate.Reset();
            if (State == JobState.Running) changed = SetStateCore(JobState.Pausing);
        }
        if (changed) NotifyChanged();
    }

    public void Resume()
    {
        // A transfer's pace starts again after a pause (TransferPace).
        bool changed;
        lock (_startLock)
        {
            if (State.IsFinished() || IsCancellationRequested) return;
            Interlocked.Increment(ref _resumes);
            _runGate.Set();
            changed = State is JobState.Paused or JobState.Pausing ? SetStateCore(JobState.Running) : State == JobState.Queued;
        }
        if (changed) NotifyChanged(); // wake a job paused before its first scheduling pass
    }

    /// <summary>Requests cancellation. The job stops at the next safe boundary; cancellation is not rollback (AI-11).</summary>
    public void Cancel()
    {
        bool changed;
        PendingDecision? decision;
        lock (_startLock)
        {
            if (State.IsFinished()) return;
            Volatile.Write(ref _cancelRequested, 1);
            _runGate.Set();
            decision = Volatile.Read(ref _decision);
            if (State is JobState.Running or JobState.AwaitingDecision or JobState.Paused or JobState.Pausing) changed = SetStateCore(JobState.Stopping);
            // A queued job never started: the manager finishes it as canceled right away.
            else changed = State == JobState.Queued;
        }
        // Cancellation callbacks and decision continuations can reenter job control. Stop is already visible to
        // call admission, and neither callback runs while the control lock is held.
        try { _cts.Cancel(); }
        catch (AggregateException error) { Diagnostics.AppLog.Warn("Job cancellation callback failed", error); }
        decision?.Resolve(new Decision(DecisionAction.CancelJob));
        if (changed) NotifyChanged();
    }

    /// <summary>Atomically chooses start or pre-start cancellation at the worker handoff.</summary>
    internal JobStartDisposition TryStart()
    {
        lock (_startLock)
        {
            if (State != JobState.Queued) return JobStartDisposition.AlreadyOwned;
            if (IsCancellationRequested) return JobStartDisposition.Canceled;
            if (!_runGate.IsSet) return JobStartDisposition.Paused;
            SetStateCore(JobState.Running);
        }
        NotifyChanged();
        return JobStartDisposition.Started;
    }

    // ---- Executor API (job thread) ------------------------------------------------------------------

    internal void SetState(JobState state)
    {
        bool changed;
        lock (_startLock) changed = SetStateCore(state);
        if (changed) NotifyChanged();
    }

    private bool SetStateCore(JobState state)
    {
        if (_state == state) return false;
        if (state == JobState.Running)
        {
            StartedUtc ??= DateTime.UtcNow;
            if (!_clock.IsRunning) _clock.Start();
        }
        if (state.IsFinished())
        {
            WaitingFor = null;
            WaitReason = null;
            FinishedUtc = DateTime.UtcNow;
            FinishedTimestamp = Stopwatch.GetTimestamp();
            _clock.Stop();
        }
        // Publish the terminal state only after its timing is frozen. Readers
        // exporting a finished report must never observe a still-running clock.
        _state = state;
        Diagnostics.FileCatEventSource.Log.JobStateChanged(ShortId, state.ToString());
        return true;
    }

    /// <summary>Blocks while paused and throws when canceled. Called at safe boundaries.</summary>
    internal void Checkpoint()
    {
        while (true)
        {
            bool waiting, changed = false;
            lock (_startLock)
            {
                if (IsCancellationRequested) throw new OperationCanceledException(_cts.Token);
                waiting = !_runGate.IsSet;
                if (waiting && State is JobState.Running or JobState.Pausing) changed = SetStateCore(JobState.Paused);
                else if (!waiting && State is JobState.Paused or JobState.Pausing) changed = SetStateCore(JobState.Running);
            }
            if (changed) NotifyChanged();
            if (!waiting) return;
            _runGate.Wait(_cts.Token);
        }
    }

    internal void AddTotals(long items, long bytes)
    {
        Interlocked.Add(ref _itemsTotal, items);
        Interlocked.Add(ref _bytesTotal, bytes);
    }

    internal void AddBytes(long bytes) => Interlocked.Add(ref _bytesDone, bytes);

    internal void AddDataProcessed(long bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _dataBytesProcessed, bytes);
    }

    internal void AddVerifyTotal(long bytes, bool currentItem = false)
    {
        if (!currentItem) { Interlocked.Add(ref _verifyTotal, bytes); return; }
        lock (_lock)
        {
            if (_itemPlanned >= 0) _itemPlanned += bytes;
            Interlocked.Add(ref _verifyTotal, bytes);
        }
    }

    internal void AddVerified(long bytes) => Interlocked.Add(ref _verifyDone, bytes);

    /// <summary>A file begins: its bytes and verification as planned, so its outcome can settle what was not done.</summary>
    internal void BeginItem(long plannedBytes, long plannedVerify)
    {
        lock (_lock)
        {
            _itemPlanned = Math.Max(0, plannedBytes) + Math.Max(0, plannedVerify);
            _itemPlannedBytes = Math.Max(0, plannedBytes);
            _itemStartBytes = BytesDone;
            _itemStartVerify = VerifyBytesDone;
        }
    }

    /// <summary>Whatever the outcome, the planned work of the file that began is done or settled now.</summary>
    private void EndItem()
    {
        lock (_lock)
        {
            if (_itemPlanned < 0) return;
            long counted = BytesDone - _itemStartBytes + VerifyBytesDone - _itemStartVerify;
            if (_itemPlanned > counted) Interlocked.Add(ref _settled, _itemPlanned - counted);
            _itemPlanned = -1;
        }
    }

    internal void ItemDone()
    {
        EndItem();
        Interlocked.Increment(ref _itemsDone);
    }

    internal void ItemSkipped()
    {
        EndItem();
        Interlocked.Increment(ref _itemsSkipped);
    }

    internal void ItemFailed()
    {
        EndItem();
        Interlocked.Increment(ref _itemsFailed);
    }

    internal void SetCurrent(string? item, JobItemPhase phase = JobItemPhase.Working) => _current = item is null ? null : new(item, phase);

    /// <summary>A step that no single item stands for, such as a check of the whole archive.</summary>
    internal void SetCurrentStep(LocalizedText step) => _current = new(null, Step: step);

    /// <summary>What the job had in hand before a check in between.</summary>
    internal void RestoreCurrent(JobItem? item) => _current = item;

    internal void AddIssue(JobIssue issue)
    {
        if (issue.Cause == ErrorClass.Access.Token()) Interlocked.Increment(ref _accessIssueCount);
        if (issue.Outcome is StepOutcome.Committed or StepOutcome.PartiallyApplied or StepOutcome.Uncertain)
            Interlocked.Increment(ref _changedIssueCount);
        lock (_lock)
        {
            if (_issueTotal < long.MaxValue) _issueTotal++;
            switch (issue.Severity)
            {
                case IssueSeverity.Info: if (_issueInfo < long.MaxValue) _issueInfo++; break;
                case IssueSeverity.Warning: if (_issueWarnings < long.MaxValue) _issueWarnings++; break;
                case IssueSeverity.Error: if (_issueErrors < long.MaxValue) _issueErrors++; break;
            }
            if (_issues.Count < 10_000) _issues.Add(issue);
        }
        NotifyChanged();
    }

    internal void AddCommandResult(JobCommandResult result)
    {
        lock (_lock)
        {
            if (_commandResultTotal < long.MaxValue) _commandResultTotal++;
            if (_commandResults.Count < CommandResultLimit) _commandResults.Add(result);
        }
    }

    /// <summary>Records the outcome of the root at <paramref name="index"/> in the request's sources.</summary>
    internal void RootCompleted(int index)
    {
        lock (_lock) SetBit(ref _completedRoots, index, ref _completedRootCount);
    }

    internal void RootFailed(int index)
    {
        lock (_lock) SetBit(ref _failedRoots, index, ref _failedRootCount);
    }

    private static void SetBit(ref ulong[] bits, int index, ref int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        int word = index >> 6;
        if (word >= bits.Length) Array.Resize(ref bits, Math.Max(word + 1, bits.Length * 2));
        ulong bit = 1UL << (index & 63);
        if ((bits[word] & bit) != 0) return;
        bits[word] |= bit;
        count++;
    }

    internal void AddUndo(UndoStep step)
    {
        lock (_lock)
        {
            if (UndoTruncated) return;
            if (_undo.Count >= UndoLimit)
            {
                // A partial undo of a huge operation would be misleading; offer none and say why.
                _undo.Clear();
                _undo.TrimExcess();
                UndoTruncated = true;
                return;
            }
            _undo.Add(step);
        }
    }

    /// <summary>Undo was performed (or attempted); the steps are not offered again.</summary>
    public void MarkUndone()
    {
        lock (_lock) { _undo.Clear(); _undoConsumed = true; _undoReservation = null; }
        NotifyChanged();
    }

    /// <summary>An administrator retry of this job's failed items was started; it is not offered twice.</summary>
    public bool RetriedAsAdministrator { get; private set; }

    public void MarkRetriedAsAdministrator()
    {
        RetriedAsAdministrator = true;
        NotifyChanged();
    }

    internal void AllowAdministratorRetry()
    {
        RetriedAsAdministrator = false;
        NotifyChanged();
    }

    /// <summary>Whether a class already has a job-scoped "skip all" answer.</summary>
    internal bool HasRememberedSkip([Technical] string classKey)
    {
        lock (_lock) return _applyToAll.TryGetValue(classKey, out var answer) && answer.Action == DecisionAction.Skip;
    }

    /// <summary>Whether a class already has a job-scoped "apply to all" answer, which <see cref="Ask"/> gives without asking.</summary>
    internal bool Remembers([Technical] string classKey)
    {
        lock (_lock) return _applyToAll.ContainsKey(classKey);
    }

    /// <summary>Asks the user (or a remembered "apply to all" answer) and blocks the job thread until answered.</summary>
    internal Decision Ask(DecisionRequest request)
    {
        bool canRemember = request is not ConfirmRequest { OffersApplyToAll: false };
        lock (_lock)
        {
            if (canRemember && _applyToAll.TryGetValue(request.ClassKey, out var remembered)) return remembered;
        }
        var pending = new PendingDecision(this, request);
        Volatile.Write(ref _decision, pending);
        var previous = State;
        SetState(JobState.AwaitingDecision);
        Decision d;
        try
        {
            d = pending.Task.Wait(Timeout.Infinite, _cts.Token) ? pending.Task.Result : new Decision(DecisionAction.CancelJob);
        }
        catch (OperationCanceledException)
        {
            d = new Decision(DecisionAction.CancelJob);
        }
        finally
        {
            Volatile.Write(ref _decision, null);
        }
        if (canRemember && d.ApplyToAll && d.Action is not (DecisionAction.CancelJob or DecisionAction.Retry))
        {
            // Scoped to this job and conflict class only; never becomes a global default (plan §9.1).
            lock (_lock) _applyToAll[request.ClassKey] = d;
        }
        if (d.Action == DecisionAction.CancelJob) Cancel();
        else SetState(previous == JobState.AwaitingDecision ? JobState.Running : previous is JobState.Planning ? JobState.Running : previous);
        return d;
    }

    private long _resumes;
    private int _pacing;

    /// <summary>Whether a worker is waiting now for the job's speed limit (no progress by choice, not a stall).</summary>
    public bool IsPacing => Volatile.Read(ref _pacing) > 0;

    /// <summary>Per-file rate limiting inside copy callbacks, at the file's <see cref="TransferPace"/>.</summary>
    internal void Throttle(long bytesSinceStart, TransferPace pace)
    {
        // One copied buffer can exceed a second of the chosen allowance.
        // Recheck after each bounded wait so large buffers cannot silently
        // run faster than the limit, and live limit changes remain responsive.
        bool pacing = false;
        try
        {
            while (true)
            {
                _cts.Token.ThrowIfCancellationRequested();
                var wait = pace.Delay(bytesSinceStart, RateLimit, Interlocked.Read(ref _resumes), pace.Clock.Elapsed);
                if (wait <= TimeSpan.Zero) return;
                if (!pacing)
                {
                    pacing = true;
                    Interlocked.Increment(ref _pacing);
                }
                if (_cts.Token.WaitHandle.WaitOne(wait < TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1)))
                    _cts.Token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            if (pacing) Interlocked.Decrement(ref _pacing);
        }
    }

    public override string ToString() => $"{TitleText.ToEnglish()} [{State}]";
}
