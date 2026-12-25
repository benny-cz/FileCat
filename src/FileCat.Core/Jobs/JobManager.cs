using System.Collections.Immutable;
using FileCat.Core.Analysis;
using FileCat.Core.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Jobs;

/// <summary>
/// Owns jobs independently of tabs and panels (plan §6.3). Jobs queue per device; overlapping jobs wait
/// and say which job they wait for; independent devices run in parallel within a global limit (§9.1).
/// </summary>
public sealed partial class JobManager
{
    private const int ExactScopeLimit = 4096;
    [Technical]
    private const string GlobalScope = "<all locations>";
    private readonly object _lock = new();
    private readonly List<Job> _jobs = [];
    private readonly List<SyncGroup> _syncGroups = [];
    private readonly Dictionary<Job, SyncGroup> _syncByJob = [];
    private readonly HashSet<Job> _starting = []; // chosen to start, not yet Running: no other Schedule may choose them
    private readonly HashSet<Job> _handoffs = []; // one consumer of each reserved launch claim
    private readonly HashSet<Job> _retiring = []; // canceled before start; ownership retires outside the manager lock
    private readonly HashSet<Job> _admitting = []; // observers and ownership must settle before scheduling
    private readonly HashSet<Job> _removeAfterAdmission = []; // explicit removal of a canceled admission waits for terminal ownership cleanup
    private readonly Dictionary<Job, ArchiveJobOperation> _archiveOperations = [];
    private readonly ArchiveJobBackends _archiveBackends;
    private readonly IStorageTransforms _storageTransforms;
    private readonly IFileSystemOperations _fs;
    private readonly ProviderRegistry _providers;
    private readonly string _journalDirectory;
    private readonly LinuxHeldJournalDirectory? _heldJournalDirectory;
    private readonly Func<string, string, CancellationToken, StorageJournalFile>? _createStorageJournal;
    private readonly StorageEvidenceBackend? _storageEvidenceBackend;
    private readonly Func<string, CancellationToken, PermissionJournalFile>? _createPermissionJournal;
    private readonly AccountMutationCoordinator? _mutationCoordinator;
    private readonly Dictionary<Job, AccountMutationCoordinator.Lease> _mutationLeases = [];
    private int _mutationLeasesReleasing;
    private int _order;
    private int _suppressScheduling;

    public JobManager(IFileSystemOperations fs, ProviderRegistry providers, string journalDirectory)
        : this(fs, providers, journalDirectory, ArchiveJobBackends.Empty, new NoStorageTransforms()) { }

    public static JobManager WithMutationOwner(IFileSystemOperations fs, ProviderRegistry providers,
        string journalDirectory, AccountMutationCoordinator mutationCoordinator,
        LinuxHeldJournalDirectory? heldJournalDirectory = null) =>
        new(fs, providers, journalDirectory, ArchiveJobBackends.Empty, new NoStorageTransforms(),
            mutationCoordinator: mutationCoordinator ?? throw new ArgumentNullException(nameof(mutationCoordinator)),
            heldJournalDirectory: heldJournalDirectory);

    /// <summary>Unix terminal jobs with the same private permissions journal writer as the desktop.</summary>
    public static JobManager WithUnixPermissions(IFileSystemOperations fs, ProviderRegistry providers,
        string journalDirectory, AccountMutationCoordinator mutationCoordinator,
        LinuxHeldJournalDirectory? heldJournalDirectory = null)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw Fault.New<PlatformNotSupportedException>(JobsMsg.UnixPermissionsJournalsRequireUnixHostText);
        return new(fs, providers, journalDirectory, ArchiveJobBackends.Empty, new NoStorageTransforms(),
            createPermissionJournal: (leaf, ct) => UnixAnalysisPrivateDirectory.CreatePermissionJournal(journalDirectory, leaf, ct),
            mutationCoordinator: mutationCoordinator ?? throw new ArgumentNullException(nameof(mutationCoordinator)),
            heldJournalDirectory: heldJournalDirectory);
    }

    public JobManager(IFileSystemOperations fs, ProviderRegistry providers, IStorageTransforms storageTransforms, string journalDirectory)
        : this(fs, providers, journalDirectory, ArchiveJobBackends.Empty, storageTransforms) { }

    internal JobManager(IFileSystemOperations fs, ProviderRegistry providers, string journalDirectory, ArchiveJobBackends archiveBackends)
        : this(fs, providers, journalDirectory, archiveBackends, new NoStorageTransforms()) { }

    internal JobManager(IFileSystemOperations fs, ProviderRegistry providers, string journalDirectory, ArchiveJobBackends archiveBackends,
        IStorageTransforms storageTransforms, Func<string, string, CancellationToken, StorageJournalFile>? createStorageJournal = null,
        StorageEvidenceBackend? storageEvidenceBackend = null, Func<string, CancellationToken, PermissionJournalFile>? createPermissionJournal = null,
        AccountMutationCoordinator? mutationCoordinator = null, LinuxHeldJournalDirectory? heldJournalDirectory = null)
    {
        _fs = fs;
        _providers = providers;
        _journalDirectory = journalDirectory;
        _heldJournalDirectory = heldJournalDirectory;
        _archiveBackends = archiveBackends ?? throw new ArgumentNullException(nameof(archiveBackends));
        _storageTransforms = storageTransforms ?? throw new ArgumentNullException(nameof(storageTransforms));
        CompressionUnavailable = _storageTransforms.Unavailable(StorageAction.Compress);
        _createStorageJournal = createStorageJournal;
        _storageEvidenceBackend = storageEvidenceBackend;
        _createPermissionJournal = createPermissionJournal;
        _mutationCoordinator = mutationCoordinator;
    }

    public int MaxConcurrent { get; set; } = 4;

    /// <summary>The actual worker handoff for a claimed job. Tests inject a real handoff failure here; a failure
    /// finalizes the claim as a pre-start failure, because no worker can have entered.</summary>
    internal Action<Thread> StartWorker { get; set; } = static thread => thread.Start();

    /// <summary>Process-death witnesses stop a continuation after its durable reservation ("reserved") or
    /// after the assigned child's journal exists ("child-journal"), before the predecessor is disposed.</summary>
    internal Action<string>? ContinuationBoundaryForTest { get; set; }

    /// <summary>Retention of finished jobs in the list (history survives in the journal).</summary>
    public int KeepFinished { get; set; } = 50;

    public IFileSystemOperations FileOperations => _fs;

    public event Action<Job>? JobAdded;
    /// <summary>A finished job leaves retained history; observers run outside the manager lock.</summary>
    public event Action<Job>? JobRemoved;
    public event Action<Job>? JobChanged;
    public event Action<Job>? JobFinished;
    /// <summary>Submission created a job but failed before admission completed; no JobFinished follows.</summary>
    public event Action<Job>? JobAdmissionRolledBack;
    public event Action<SyncGroup>? SyncGroupAdded;
    public event Action<SyncGroup>? SyncGroupRemoved;
    public event Action<PendingDecision>? DecisionRequested;

    public IReadOnlyList<Job> Jobs
    {
        get
        {
            lock (_lock) return _jobs.ToList();
        }
    }

    public IReadOnlyList<SyncGroup> SyncGroups
    {
        get { lock (_lock) return _syncGroups.ToList(); }
    }

    public SyncGroup? SyncGroupFor(Job job)
    {
        lock (_lock) return _syncByJob.GetValueOrDefault(job);
    }

    public bool HasActiveWork
    {
        get
        {
            // A terminal state can be published just before its account lease closes. Callers must not treat that
            // short interval as idle and admit another session against an owner this job still holds.
            lock (_lock) return _jobs.Any(j => !j.State.IsFinished()) ||
                _mutationLeases.Count != 0 || _mutationLeasesReleasing != 0;
        }
    }

    public Job Submit(JobRequest request) => Submit(request, null);

    /// <summary>
    /// Attaches a caller's ownership before JobAdded can cancel or finish a queued job synchronously.
    /// The callback must only register the new job and must not submit or schedule other work.
    /// </summary>
    public Job SubmitWithRegistration(JobRequest request, Action<Job> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        return Submit(request, null, register);
    }

    /// <summary>Admits every reviewed synchronization step under one owner before any step can start.</summary>
    public SyncGroup SubmitSyncGroup(IReadOnlyList<JobRequest> requests, string source, string target, LocalizedText reviewedPlan)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0 || requests.Count > 4 || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            throw Fault.Attach(new ArgumentException(JobsMsg.SynchronizationNeedsCapturedEndpointsOneTo, nameof(requests)), JobsMsg.SynchronizationNeedsCapturedEndpointsOneToText);
        bool seenRemoval = false;
        foreach (var request in requests)
        {
            if (request.StorageTransform is not null) throw Fault.Attach(new ArgumentException(JobsMsg.StorageApprovalMustSubmittedThroughIts, nameof(requests)), JobsMsg.StorageApprovalMustSubmittedThroughItsText);
            bool removal = request.Kind is JobKind.Delete or JobKind.Recycle;
            if (request.Kind != JobKind.Copy && !removal || request.Mode != QueueMode.Queue ||
                seenRemoval && !removal || removal && seenRemoval || request.Sources.Count == 0)
                throw Fault.Attach(new ArgumentException(JobsMsg.SynchronizationStepsMustOrderedQueuedTransfers, nameof(requests)), JobsMsg.SynchronizationStepsMustOrderedQueuedTransfersText);
            if (removal) seenRemoval = true;
        }
        var jobs = requests.Select(request =>
        {
            var (title, device, reads, writes) = Describe(request);
            return new Job(request, title, device, reads, writes);
        }).ToArray();
        foreach (var job in jobs)
        {
            job.SetState(JobState.Queued);
            if (job.Kind is JobKind.Delete or JobKind.Recycle) job.Pause();
        }
        var mutationOwnership = new Dictionary<Job, AccountMutationCoordinator.Lease>();
        var readOwnership = new Dictionary<Job, List<IDisposable>>();
        try
        {
            foreach (var job in jobs)
            {
                if (AcquireMutationLease(job.WriteSet) is { } lease) mutationOwnership.Add(job, lease);
                readOwnership.Add(job, CaptureReadLeases(job.Request));
            }
        }
        catch
        {
            foreach (var leases in readOwnership.Values) DisposeReadLeases(leases);
            foreach (var lease in mutationOwnership.Values) lease.Dispose();
            throw;
        }
        var group = new SyncGroup(this, source, target, reviewedPlan, jobs);
        IReadOnlyList<Job> retired;
        IReadOnlyList<SyncGroup> retiredGroups;
        lock (_lock)
        {
            foreach (var job in jobs)
            {
                job.QueueOrder = ++_order;
                _jobs.Add(job);
                _readLeases.Add(job, readOwnership[job]);
                if (mutationOwnership.TryGetValue(job, out var lease)) _mutationLeases.Add(job, lease);
                _syncByJob.Add(job, group);
                job.Changed += OnJobChanged;
            }
            _syncGroups.Add(group);
            retired = TrimFinishedLocked();
            retiredGroups = _syncGroups.Where(g => g.IsFinished).Take(Math.Max(0, _syncGroups.Count(g => g.IsFinished) - KeepFinished)).ToArray();
            foreach (var old in retiredGroups) RetireSyncGroupLocked(old);
        }
        foreach (var old in retired) Notify(JobRemoved, old);
        foreach (var old in retiredGroups) Notify(SyncGroupRemoved, old);
        Notify(SyncGroupAdded, group);
        foreach (var job in jobs) Notify(JobAdded, job);
        foreach (var job in jobs) job.SealAdmission();
        group.Begin();
        Schedule();
        return group;
    }

    /// <summary>Transfers an approved reservation into independently tracked mutation and shutdown ownership.</summary>
    public Job SubmitUndo(UndoReservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        var plan = reservation.Plan;
        if (plan.Steps.Count == 0) throw Fault.Attach(new ArgumentException(JobsMsg.NoInverseStepsRecorded, nameof(reservation)), JobsMsg.NoInverseStepsRecordedText);
        bool registry = plan.Steps.All(s => s.Kind == UndoKind.RegistryInverse);
        if (!registry && plan.Steps.Any(s => s.Kind == UndoKind.RegistryInverse))
            throw Fault.New<NotSupportedException>(JobsMsg.MixedRegistryFilesystemInverseMustReviewedText);
        var changes = registry ? plan.Steps.Reverse().Select(s => s.Registry ?? throw Fault.New<ArgumentException>(JobsMsg.RegistryInverseMissingText)).ToArray() : [];
        return Submit(new JobRequest
        {
            Kind = registry ? JobKind.Registry : JobKind.Undo, UndoPlan = plan,
            RegistryChanges = changes, IndependentSteps = registry, Destination = registry ? changes[0].Key : null,
            Mode = QueueMode.Queue,
        }, reservation);
    }

    private Job Submit(JobRequest request, UndoReservation? reservation, Action<Job>? register = null, ArchiveJobOperation? archiveOperation = null,
        StorageReviewOwner? storageOwner = null, ReviewedAnalysisCopyOperation? reviewedAnalysisCopy = null,
        ReviewedPermissionOperation? permissions = null, ContinuationAdmission? continuation = null)
    {
        Job? job = null;
        JobJournal? preparedJournal = null;
        List<IDisposable>? readLeases = null;
        AccountMutationCoordinator.Lease? mutationLease = null;
        try
        {
            ValidateStorageRequest(request, storageOwner);
            if ((request.Kind == JobKind.ReviewedAnalysisCopy) != (reviewedAnalysisCopy is not null))
                throw Fault.Attach(new ArgumentException(JobsMsg.ReviewedAnalysisCopyRequiresItsLive, nameof(request)), JobsMsg.ReviewedAnalysisCopyRequiresItsLiveText);
            if ((request.Kind == JobKind.Permissions) != (permissions is not null))
                throw Fault.Attach(new ArgumentException(JobsMsg.PermissionsJobRequiresItsLiveReviewed, nameof(request)), JobsMsg.PermissionsJobRequiresItsLiveReviewedText);
            if (request.Kind == JobKind.Attributes && !OperatingSystem.IsWindows() && request.Attributes is { AffectsUnixPermissions: true })
                throw Fault.New<NotSupportedException>(JobsMsg.UnixModeChangesRequireBoundPermissionsText);
            if (reservation is null && (request.Kind == JobKind.Undo || request.UndoPlan is not null))
                throw Fault.Attach(new ArgumentException(JobsMsg.InverseMustAdmittedThroughApprovedUndo, nameof(request)), JobsMsg.InverseMustAdmittedThroughApprovedUndoText);
            var (title, device, reads, writes) = Describe(request);
            job = continuation?.Job ?? new Job(request, title, device, reads, writes)
                { ReviewedAnalysisCopy = reviewedAnalysisCopy, PermissionOperation = permissions };
            mutationLease = continuation is null ? AcquireMutationLease(writes) : continuation.TakeLease();
            // l10n: technical (a place where a test may stop)
            if (continuation is not null) ContinuationBoundaryForTest?.Invoke("reserved");
            readLeases = CaptureReadLeases(request);
            if (continuation is not null)
            {
                preparedJournal = JobJournal.Create(_journalDirectory, job, _createStorageJournal,
                    _createPermissionJournal, _heldJournalDirectory);
                // l10n: technical (a place where a test may stop)
                ContinuationBoundaryForTest?.Invoke("child-journal");
            }
            IReadOnlyList<Job> retired = [];
            lock (_lock)
            {
                void Admit()
                {
                    job.QueueOrder = ++_order;
                    _jobs.Add(job);
                    _admitting.Add(job);
                    if (archiveOperation is not null) _archiveOperations.Add(job, archiveOperation);
                    if (storageOwner is not null) _storageOwners.Add(job, storageOwner);
                    _readLeases.Add(job, readLeases ?? throw Fault.New<InvalidOperationException>(JobsMsg.MissingSourceReadOwnershipText));
                    readLeases = null;
                    if (preparedJournal is not null) _preparedJournals.Add(job, preparedJournal);
                    if (mutationLease is not null)
                    {
                        _mutationLeases.Add(job, mutationLease);
                        mutationLease = null;
                    }
                }
                if (reservation is null) Admit();
                else if (!reservation.TryAdmit(job, Admit)) throw Fault.New<InvalidOperationException>(JobsMsg.ThisUndoApprovalNoLongerOwnsText);
                retired = TrimFinishedLocked();
            }
            reservation?.Original.UndoAdmissionChanged();
            foreach (var finished in retired) Notify(JobRemoved, finished);
            // A queued state change must not start or finish the job before its owner and JobAdded
            // subscribers can observe it. SubmitSyncGroup uses this same ordering.
            job.SetState(JobState.Queued);
            register?.Invoke(job);
            job.Changed += OnJobChanged;
            JobAdded?.Invoke(job);
            if (continuation is not null) continuation.Complete(preparedJournal!);
        }
        catch
        {
            if (job is not null)
            {
                lock (_lock)
                {
                    _jobs.Remove(job);
                    _admitting.Remove(job);
                    _removeAfterAdmission.Remove(job);
                    _archiveOperations.Remove(job);
                    _storageOwners.Remove(job);
                    _preparedJournals.Remove(job);
                    job.TakeReviewedAnalysisCopy();
                    job.TakePermissionOperation();
                    job.Changed -= OnJobChanged;
                }
            }
            archiveOperation?.Dispose();
            storageOwner?.Dispose();
            if (readLeases is not null) DisposeReadLeases(readLeases);
            if (job is not null) ReleaseReadLeases(job);
            try { preparedJournal?.Dispose(); }
            catch (Exception ex) { AppLog.Warn("Failed continuation journal close during admission rollback", ex); }
            continuation?.Dispose();
            if (job is not null)
            {
                job.SealAdmission(); // rollback notifications cannot prevent retirement or another owner's cleanup
                try { job.Cancel(); job.SetState(JobState.Canceled); }
                catch (Exception ex) { AppLog.Warn("Failed submission observer cleanup failed", ex); }
                Notify(JobRemoved, job);
                Notify(JobAdmissionRolledBack, job);
            }
            mutationLease?.Dispose();
            if (job is not null) ReleaseMutationLease(job);
            // Reentrant observers may have queued other work behind this admission.
            try { Schedule(); }
            catch (Exception ex) { AppLog.Warn("Scheduling after a failed submission failed", ex); }
            throw;
        }
        job.SealAdmission();
        lock (_lock) _admitting.Remove(job);
        if (continuation is null) Schedule();
        else
        {
            // The predecessor is already durably disposed. A scheduler fault must still return the
            // admitted child to its caller, where Operations can show and retry its queued state.
            try { Schedule(); }
            catch (Exception ex) { AppLog.Warn("Continuation scheduling failed after durable admission", ex); }
        }
        return job;
    }

    public void Remove(Job job)
    {
        bool removed;
        lock (_lock)
        {
            if(!job.State.IsFinished())
            {
                if(_admitting.Contains(job)&&job.State==JobState.Queued&&job.IsCancellationRequested)
                    _removeAfterAdmission.Add(job);
                return;
            }
            _removeAfterAdmission.Remove(job);
            removed = _jobs.Remove(job);
            if (removed) job.Changed -= OnJobChanged;
        }
        if (removed) Notify(JobRemoved, job);
        Notify(JobChanged, job);
    }

    public void ClearFinished()
    {
        List<Job> retired;
        List<SyncGroup> retiredGroups;
        lock (_lock)
        {
            retired = _jobs.Where(j => j.State.IsFinished()).ToList();
            foreach (var job in retired)
            {
                _jobs.Remove(job);
                job.Changed -= OnJobChanged;
            }
            retiredGroups = _syncGroups.Where(g => g.IsFinished).ToList();
            foreach (var group in retiredGroups) RetireSyncGroupLocked(group);
        }
        foreach (var job in retired) Notify(JobRemoved, job);
        foreach (var group in retiredGroups) SyncGroupRemoved?.Invoke(group);
    }

    public void RemoveSyncGroup(SyncGroup group)
    {
        if (!group.IsFinished) return;
        bool removed;
        lock (_lock) removed = RetireSyncGroupLocked(group);
        if (removed) SyncGroupRemoved?.Invoke(group);
    }

    private bool RetireSyncGroupLocked(SyncGroup group)
    {
        if (!_syncGroups.Remove(group)) return false;
        foreach (var job in group.Steps) _syncByJob.Remove(job);
        return true;
    }

    public bool CanMoveEarlier(Job job)
    {
        lock (_lock)
            return job.State == JobState.Queued && _jobs.Contains(job) && !_syncByJob.ContainsKey(job) &&
                   _jobs.Any(other => other.State == JobState.Queued && other.QueueOrder < job.QueueOrder);
    }

    /// <summary>One bounded snapshot for rendering all queue actions without probing the manager once per row.</summary>
    public IReadOnlySet<Job> MovableQueuedJobs()
    {
        lock (_lock)
            return _jobs.Where(job => job.State == JobState.Queued).OrderBy(job => job.QueueOrder)
                .Skip(1).Where(job => !_syncByJob.ContainsKey(job)).ToHashSet();
    }

    /// <summary>Returns false if the operation is no longer queued or its requested move has no effect.</summary>
    public bool MoveInQueue(Job job, int delta)
    {
        Job displaced;
        lock (_lock)
        {
            // A synchronization step follows its reviewed order, even while an unrelated queue is reordered.
            if (job.State != JobState.Queued || _syncByJob.ContainsKey(job)) return false;
            var queued = _jobs.Where(j => j.State == JobState.Queued).OrderBy(j => j.QueueOrder).ToList();
            int i = queued.IndexOf(job);
            int k = i + delta;
            if (i < 0 || k < 0 || k >= queued.Count || i == k) return false;
            displaced = queued[k];
            (queued[i].QueueOrder, queued[k].QueueOrder) = (queued[k].QueueOrder, queued[i].QueueOrder);
        }
        Notify(JobChanged, job);
        Notify(JobChanged, displaced);
        Schedule();
        return true;
    }

    /// <summary>Publishes cancellation to every child before another schedule pass can admit a sibling.</summary>
    internal void CancelTogether(IReadOnlyList<Job> jobs)
    {
        lock (_lock) _suppressScheduling++;
        try { foreach (var job in jobs) job.Cancel(); }
        finally { lock (_lock) _suppressScheduling--; }
        Schedule();
    }

    /// <summary>Requests cancellation of the current active and queued jobs before scheduling again.</summary>
    public void CancelActiveWork() => CancelTogether(Jobs.Where(job => !job.State.IsFinished()).ToArray());

    private IReadOnlyList<Job> TrimFinishedLocked()
    {
        var finished = _jobs.Where(j => j.State.IsFinished()).OrderBy(j => j.FinishedUtc).ToList();
        var retired = finished.Take(Math.Max(0, finished.Count - KeepFinished)).ToList();
        foreach (var j in retired)
        {
            _jobs.Remove(j);
            j.Changed -= OnJobChanged;
        }
        return retired;
    }

    private void OnJobChanged(Job job)
    {
        Notify(JobChanged, job);
        if (job.State == JobState.AwaitingDecision && job.Decision is { } d) Notify(DecisionRequested, d);
        if (job.State == JobState.Queued) Schedule();
    }

    private static void Notify<T>(Action<T>? handlers, T value)
    {
        if (handlers is null) return;
        foreach (Action<T> observer in handlers.GetInvocationList())
            try { observer(value); }
            catch (Exception error) { AppLog.Warn("Job manager observer failed after admission", error); }
    }

    private void PublishFinished(Job job)
    {
        if (job.TryPublishTerminal())
        {
            PublishStorageReview(job);
            Notify(JobFinished, job);
        }
    }

    /// <summary>Starts queued jobs whose preconditions hold. Called after every submission and completion.</summary>
    public void Schedule()
    {
        var toStart = new List<Job>();
        var canceled = new List<(Job Job,bool Remove)>();
        lock (_lock)
        {
            if (_suppressScheduling > 0) return;
            // Schedule runs on the submitting thread and on every finishing job's thread; a job is chosen by one of them.
            int running = _jobs.Count(j => j.State.IsActive() || _starting.Contains(j));
            foreach (var job in _jobs.Where(j => j.State == JobState.Queued).OrderBy(j => j.QueueOrder).ToList())
            {
                if (job.State != JobState.Queued || _starting.Contains(job) || _admitting.Contains(job) || _retiring.Contains(job)) continue;
                if (job.IsCancellationRequested)
                {
                    bool remove=_removeAfterAdmission.Remove(job);
                    _retiring.Add(job);
                    canceled.Add((job,remove));
                    continue;
                }
                if (job.IsPaused)
                {
                    job.WaitingFor = null;
                    job.WaitReason = JobsMsg.PausedBeforeStartText;
                    continue;
                }
                var blocker = FindBlocker(job);
                if (blocker is not null)
                {
                    job.WaitingFor = blocker;
                    job.WaitReason = job.Kind == JobKind.StorageTransform || blocker.Kind == JobKind.StorageTransform
                        ? JobsMsg.WaitsForStorageChangeText(blocker.TitleText)
                        : JobsMsg.WaitsForSameItemsText(blocker.TitleText);
                    continue;
                }
                if (PreparesArchive(job) && _jobs.FirstOrDefault(j => !ReferenceEquals(j, job) && PreparesArchive(j) &&
                    (j.State.IsActive() || _starting.Contains(j))) is { } preparing)
                {
                    job.WaitingFor = preparing;
                    job.WaitReason = JobsMsg.WaitsForArchiveChangeText(preparing.TitleText);
                    continue;
                }
                if (job.Request.Mode == QueueMode.Queue)
                {
                    var devBusy = _jobs.FirstOrDefault(j => !ReferenceEquals(j, job) && j.DeviceKey == job.DeviceKey &&
                        (j.State.IsActive() || j.State == JobState.Queued && j.QueueOrder < job.QueueOrder));
                    if (devBusy is not null)
                    {
                        job.WaitingFor = devBusy;
                        job.WaitReason = JobsMsg.QueuedBehindText(devBusy.TitleText);
                        continue;
                    }
                }
                if (running >= MaxConcurrent)
                {
                    job.WaitingFor = null;
                    job.WaitReason = JobsMsg.WaitingForFreeSlotText;
                    continue;
                }
                job.WaitingFor = null;
                job.WaitReason = null;
                running++;
                _starting.Add(job);
                toStart.Add(job);
            }
        }
        foreach (var (job,remove) in canceled)
            RetireUnstarted(job, JobState.Canceled, remove);
        foreach (var job in toStart) Start(job);
        if (canceled.Count > 0) Schedule(); // retirement may have unblocked a job omitted from this pass
    }

    private Job? FindBlocker(Job job)
    {
        foreach (var other in _jobs)
        {
            if (ReferenceEquals(other, job) || other.State.IsFinished()) continue;
            bool ahead = other.State.IsActive() || _starting.Contains(other) || _retiring.Contains(other) ||
                other.State == JobState.Queued && other.QueueOrder < job.QueueOrder;
            if (!ahead) continue;
            if (Overlaps(job, other)) return other;
        }
        return null;
    }

    /// <summary>Two jobs overlap when one writes where the other reads or writes (subtree-aware, conservative).</summary>
    public static bool Overlaps(Job a, Job b)
    {
        if (a.Kind == JobKind.StorageTransform || b.Kind == JobKind.StorageTransform) return true;
        if (a.Kind == JobKind.Permissions && b.Kind == JobKind.Permissions && a.PermissionDevices.Overlaps(b.PermissionDevices)) return true;
        foreach (var w in a.WriteSet)
        {
            foreach (var x in b.WriteSet) if (ScopesOverlap(w, x)) return true;
            foreach (var x in b.ReadSet) if (ScopesOverlap(w, x)) return true;
        }
        foreach (var r in a.ReadSet)
        {
            foreach (var x in b.WriteSet) if (ScopesOverlap(r, x)) return true;
        }
        return false;
    }

    private static bool ScopesOverlap(string a, string b) =>
        a == GlobalScope || b == GlobalScope || PathUtil.SubtreesOverlap(a, b);

    // A profiled archive job keeps its catalogs, captured inputs and expected manifest in this process, charged up to
    // ArchiveWritePolicy.MaxRetainedHeapBytes. Running one at a time makes that charge the global bound (plan §9.2: one
    // active archive worker, queued through the job center). Legacy ZIP updates keep their existing scheduling.
    private static bool PreparesArchive(Job job) => job.Kind == JobKind.ArchiveUpdate && job.Request.Archive?.Profile is not null;

    private void Start(Job job)
    {
        lock (_lock)
            if (!_starting.Contains(job) || !_handoffs.Add(job)) return;
        try
        {
            switch (job.TryStart())
            {
                case JobStartDisposition.Canceled:
                    RetireUnstarted(job, JobState.Canceled, false);
                    return;
                case JobStartDisposition.Paused or JobStartDisposition.AlreadyOwned:
                    return; // a stale attempt never retires another worker's owner
            }
            var thread = new Thread(() => Run(job)) { IsBackground = true, Name = "FileCat job " + job.ShortId };
            StartWorker(thread);
        }
        catch (Exception error)
        {
            AppLog.Error("Job worker handoff failed", error);
            job.AddIssue(new(IssueSeverity.Error, string.Empty, JobsMsg.OperationCouldNotStartText(ErrorText.ForPeople(error)), StepOutcome.Failed));
            RetireUnstarted(job, JobState.Failed, false);
        }
        finally
        {
            lock (_lock) { _starting.Remove(job); _handoffs.Remove(job); }
            Schedule();
        }
    }

    private void RetireUnstarted(Job job, JobState final, bool remove)
    {
        if (job.ReviewedAnalysisCopy is null) RetireUnstartedCore(job, final, remove);
        else
        {
            lock (_lock) _retiring.Add(job);
            _ = Task.Run(() =>
            {
                RetireUnstartedCore(job, final, remove);
                Schedule();
            });
        }
    }

    private void RetireUnstartedCore(Job job, JobState final, bool remove)
    {
        try
        {
            var prepared = TakePreparedJournal(job);
            if (prepared is not null)
            {
                try { prepared.Finish(final, "The assigned continuation was canceled before it started."); }
                catch (Exception ex) { prepared.RequireRecovery(); final = JobState.Failed; AppLog.Warn("Prepared continuation could not be finished", ex); }
                finally
                {
                    try { prepared.Dispose(); }
                    catch (Exception ex) { final = JobState.Failed; AppLog.Warn("Prepared continuation could not be closed", ex); }
                }
            }
            ReleaseArchiveOperation(job);
            ReleaseReadLeases(job);
            ReleaseStorageOwner(job);
            if (!ReleaseReviewedAnalysisCopy(job)) final = JobState.Failed;
            if (!ReleasePermissionOperation(job)) final = JobState.Failed;
            if (job.Request.StorageTransform is { } storage)
                job.SetStorageResult(new(storage.Action, storage.Scope, storage.ReviewRevision, new(NotProcessed: storage.Roots.Select(r => r.PinIndex).Distinct().Count()))
                {
                    Canceled = final == JobState.Canceled, ExecutionRefused = final == JobState.Failed,
                    Roots = storage.Roots.Select(r => new StorageRootResult(r.SourceIndex, r.Observation.Identity, StorageCompleteness.Incomplete, false)).ToImmutableArray(),
                });
            if (job.Kind == JobKind.Undo && job.Request.UndoPlan is { } plan)
                job.SetUndoReport(UndoReport.NotStarted(plan, JobsMsg.InverseDidNotStartText));
            job.SetState(final);
            if (remove) Remove(job);
            ReleaseMutationLease(job);
            PublishFinished(job);
        }
        finally { lock (_lock) _retiring.Remove(job); }
    }

    private void Run(Job job)
    {
        JobJournal? journal = null;
        IDisposable? storageNative = null;
        IDisposable? storageEvidence = null;
        JobState final;
        try
        {
            journal = TakePreparedJournal(job);
            MutationLease(job)?.Verify();
            if (job.Kind == JobKind.StorageTransform)
            {
                storageEvidence = StorageEvidenceBudget.Shared.Reserve(_journalDirectory, job.Id, job.Token, _storageEvidenceBackend);
                storageNative = StorageReviewResources.EnterNative(job.Token, job);
            }
            journal ??= JobJournal.Create(_journalDirectory, job, _createStorageJournal,
                _createPermissionJournal, _heldJournalDirectory);
            ArchiveJobOperation? archiveOperation;
            StorageReviewOwner? storageOwner;
            lock (_lock)
            {
                archiveOperation = _archiveOperations.GetValueOrDefault(job);
                storageOwner = _storageOwners.GetValueOrDefault(job);
            }
            var executor = JobExecutors.Create(job, _fs, _providers, journal, _archiveBackends, archiveOperation, _storageTransforms, storageOwner);
            executor.Execute();
            job.TotalsFinal = job.StorageResult is not { } storageTotals || storageTotals.Discovery == StorageCompleteness.Complete;
            final = FinalState(job);
        }
        catch (OperationCanceledException)
        {
            final = JobState.Canceled;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Job {job.ShortId} failed", ex);
            // Archive refusals carry the plan's user text; the technical message stays available as details.
            if (Archives.ArchiveWriteMessages.Attached(ex) is { } message && Archives.ArchiveWriteMessages.OwnText(ex) is var own && message != own)
                job.AddIssue(new JobIssue(IssueSeverity.Error, job.Request.Archive?.ArchivePath ?? string.Empty, message, StepOutcome.Failed) { Details = own });
            else job.AddIssue(new JobIssue(IssueSeverity.Error, string.Empty, ErrorText.ForPeople(ex), StepOutcome.Failed));
            final = JobState.Failed;
        }
        finally { ReleaseArchiveOperation(job); ReleaseReadLeases(job); }
        if (!ReleaseReviewedAnalysisCopy(job))
        {
            journal?.RequireRecovery();
            final = JobState.Failed;
        }
        if (!ReleasePermissionOperation(job))
        {
            journal?.RequireRecovery();
            final = JobState.Failed;
        }
        if (job.StorageResult is null && job.IsCancellationRequested && final != JobState.Failed) final = JobState.Canceled;
        if (job.Kind == JobKind.Undo && job.UndoReport is null && job.Request.UndoPlan is { } undoPlan)
            job.SetUndoReport(UndoReport.NotStarted(undoPlan,
                Fmt.Sentences(JobsMsg.InverseCouldNotStartText, JobIssue.Summarize(job.Issues) ?? final.Describe()), journal?.Path));
        if (job.Request.StorageTransform is { } missing && job.StorageResult is null)
            job.SetStorageResult(new(missing.Action, missing.Scope, missing.ReviewRevision, new(NotProcessed: missing.Roots.Select(r => r.PinIndex).Distinct().Count()))
            {
                Canceled = final == JobState.Canceled, ExecutionRefused = final == JobState.Failed,
                Roots = missing.Roots.Select(r => new StorageRootResult(r.SourceIndex, r.Observation.Identity, StorageCompleteness.Incomplete, false)).ToImmutableArray(),
            });
        try
        {
            if (job.StorageResult is { } storageFinal)
            {
                journal?.FinishStorage(storageFinal);
                if (journal is not null) job.SetStorageResult(storageFinal with { DurablePrefix = journal.StoragePrefix });
            }
            else if (journal is { NeedsRecovery: true })
            {
                if (job.Kind != JobKind.Permissions) journal.Note(job.Kind == JobKind.ReviewedAnalysisCopy
                    ? "Reviewed copy has an unconfirmed outcome or release. Inspect its receipt before a fresh review."
                    : "Temporary items remain unresolved; the journal is retained for recovery.");
            }
            else
            {
                var summary = job.Summarize(out var named);
                journal?.Finish(final, summary, named);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Journal finish failed", ex);
            final = JobState.Failed;
            if (job.StorageResult is { } storage) job.SetStorageResult(storage with { PersistenceFault = true, ReviewPending = true });
        }
        finally
        {
            try { journal?.Dispose(); }
            catch (Exception ex)
            {
                AppLog.Warn("Journal close failed", ex);
                final = JobState.Failed;
                if (job.StorageResult is { } storage) job.SetStorageResult(storage with { PersistenceFault = true, ReviewPending = true });
            }
            finally
            {
                try { storageNative?.Dispose(); }
                finally { try { ReleaseStorageOwner(job); } finally { storageEvidence?.Dispose(); } }
            }
        }
        job.SetState(final);
        ReleaseMutationLease(job);
        PublishFinished(job);
        Schedule();
    }

    /// <summary>
    /// While set, every file change is checked before it is admitted: what it writes (its write scopes; null when it does
    /// not say) goes in, a refusal comes out (null admits it). The desktop sets it while it holds the exclusive scan of a
    /// live device, so its own changes go only to other physical disks.
    /// </summary>
    public Func<IReadOnlyList<string>?, LocalizedText?>? WriteAdmission { get; set; }

    /// <summary>The scope a change names when it cannot name its writes exactly (it may write anywhere).</summary>
    public static bool IsUnboundedWriteScope(string scope) => scope == GlobalScope;

    private AccountMutationCoordinator.Lease? AcquireMutationLease(IReadOnlyList<string>? writes = null)
    {
        if (WriteAdmission?.Invoke(writes) is { } refusal) throw Fault.New<IOException>(refusal);
        return _mutationCoordinator is null ? null :
            _mutationCoordinator.TryAcquire() ?? throw Fault.New<IOException>(
                JobsMsg.AnotherFileCatSessionChangingFilesBrowseText);
    }

    private AccountMutationCoordinator.Lease? MutationLease(Job job)
    {
        lock (_lock) return _mutationLeases.GetValueOrDefault(job);
    }

    private void ReleaseMutationLease(Job job)
    {
        AccountMutationCoordinator.Lease? lease;
        lock (_lock)
        {
            _mutationLeases.Remove(job, out lease);
            if (lease is not null) _mutationLeasesReleasing++;
        }
        if (lease is null) return;
        try { lease.Dispose(); }
        finally { lock (_lock) _mutationLeasesReleasing--; }
    }

    private static JobState FinalState(Job job)
    {
        if (job.StorageResult is { } storage) return storage.FinalState();
        if (job.IsCancellationRequested) return JobState.Canceled;
        bool archiveTest = job.Request.Kind == JobKind.ArchiveTest;
        bool anyFailed = job.ItemsFailed > 0 || (archiveTest ? job.IssueTotals.Error > 0 :
            job.Issues.Any(i => i.Severity == IssueSeverity.Error));
        bool anyDone = job.ItemsDone > 0;
        if (anyFailed && !anyDone && job.ItemsSkipped == 0) return JobState.Failed;
        if (anyFailed || job.ItemsSkipped > 0 || (archiveTest ? job.IssueTotals.Warning > 0 :
            job.Issues.Any(i => i.Severity == IssueSeverity.Warning))) return JobState.CompletedWithIssues;
        return JobState.Completed;
    }

    // ---- Descriptions and read/write sets ----------------------------------------------------------------

    internal (LocalizedText Title, string Device, IReadOnlyList<string> Reads, IReadOnlyList<string> Writes) Describe(JobRequest r)
    {
        // A title names the one item, or says how many there are.
        string? only = r.Sources.Count == 1 ? r.Sources[0].Name : null;
        int count = r.Sources.Count;
        PathValue Dest() => r.Destination is null ? PathValue.Shown(string.Empty) : _providers.Shown(r.Destination);
        var reads = new List<string>();
        var writes = new List<string>();
        bool large = r.Sources.Count > ExactScopeLimit;
        string P(ItemRef i) => i.FileSystemPath ?? i.Parent + "/" + i.Name;
        void AddSourceScopes(List<string> destination)
        {
            if (!large) { destination.AddRange(r.Sources.Select(P)); return; }
            // Huge selections are scoped by their parent folders; a captured listing answers without enumerating.
            var parents = Listing.ItemSources.Parents(r.Sources, 128);
            if (parents is null || parents.Count == 0 || parents.Any(p => !p.IsFileSystem)) destination.Add(GlobalScope);
            else destination.AddRange(parents.Select(p => p.Path).Distinct(PathUtil.SafetyComparer));
        }
        void AddDestinationScopes()
        {
            if (large) writes.Add(r.Destination is { IsFileSystem: true } dest ? dest.Path : GlobalScope);
            else writes.AddRange(r.Sources.Select(s => D(r.TransferTargetName(s))));
        }
        string D(string name) => r.Destination is { IsFileSystem: true } d ? Path.Join(d.Path, name) : (r.Destination?.ToString() ?? "") + "/" + name;
        LocalizedText title;
        switch (r.Kind)
        {
            case JobKind.StorageTransform:
                var storage = r.StorageTransform ?? throw Fault.Attach(new ArgumentException(JobsMsg.StorageApprovalRequired, nameof(r)), JobsMsg.StorageApprovalRequiredText);
                if (!Enum.IsDefined(storage.Action))
                    throw Fault.Attach(new ArgumentOutOfRangeException(nameof(r), JobsMsg.ChooseStorageAction), JobsMsg.ChooseStorageActionText);
                title = Fmt.Parts(
                    only is null ? JobTitlesMsg.TransformStorageOfItemsText(storage.Action, count) : JobTitlesMsg.TransformStorageOfItemText(storage.Action, only),
                    JobTitlesMsg.StorageScopeNameText(storage.Scope));
                writes.Add(GlobalScope);
                break;
            case JobKind.Undo:
            {
                var inverse = r.UndoPlan ?? throw Fault.Attach(new ArgumentException(JobsMsg.ApprovedInversePlanRequired, nameof(r)), JobsMsg.ApprovedInversePlanRequiredText);
                title = JobTitlesMsg.UndoOperationText(inverse.OriginalTitle);
                if (inverse.Steps.Count > ExactScopeLimit) { reads.Add(GlobalScope); writes.Add(GlobalScope); break; }
                foreach (var step in inverse.Steps)
                {
                    if (step.Kind == UndoKind.RestoreRecycled) writes.Add(GlobalScope);
                    else writes.Add(step.From);
                    if (step.Kind is UndoKind.MoveBack or UndoKind.RenameBatchBack or UndoKind.RestoreRecycled) writes.Add(step.To);
                    if (step.Kind == UndoKind.RemoveCreatedHardLink) reads.Add(step.To);
                }
                break;
            }
            case JobKind.ReviewedAnalysisCopy:
                title = JobTitlesMsg.CopyReviewedEntriesText(count, Dest());
                AddSourceScopes(reads);
                AddDestinationScopes();
                break;
            case JobKind.Permissions:
                title = only is null ? JobTitlesMsg.ReviewPermissionsOfItemsText(count) : JobTitlesMsg.ReviewPermissionsOfItemText(only);
                AddSourceScopes(writes);
                break;
            case JobKind.Copy:
            case JobKind.Extract:
                title = r.Kind == JobKind.Copy
                    ? only is null ? JobTitlesMsg.CopyItemsText(count, Dest()) : JobTitlesMsg.CopyItemText(only, Dest())
                    : only is null ? JobTitlesMsg.ExtractItemsText(count, Dest()) : JobTitlesMsg.ExtractItemText(only, Dest());
                AddSourceScopes(reads);
                AddDestinationScopes();
                break;
            case JobKind.Move:
                title = only is null ? JobTitlesMsg.MoveItemsText(count, Dest()) : JobTitlesMsg.MoveItemText(only, Dest());
                AddSourceScopes(reads);
                AddSourceScopes(writes);
                AddDestinationScopes();
                break;
            case JobKind.Recycle:
                title = only is null ? JobTitlesMsg.RecycleItemsText(RecycleText.Kind, count) : JobTitlesMsg.RecycleItemText(RecycleText.Kind, only);
                AddSourceScopes(writes);
                break;
            case JobKind.Delete:
                title = only is null ? JobTitlesMsg.DeleteItemsText(count) : JobTitlesMsg.DeleteItemText(only);
                AddSourceScopes(writes);
                break;
            case JobKind.CreateDirectory:
                title = JobTitlesMsg.CreateFolderText(r.NewName ?? "");
                writes.Add(D(r.NewName ?? ""));
                break;
            case JobKind.CreateFile:
                title = JobTitlesMsg.CreateFileText(r.NewName ?? "");
                writes.Add(D(r.NewName ?? ""));
                break;
            case JobKind.Attributes:
            {
                var change = r.Attributes;
                bool attributes = change is null || change.Set != 0 || change.Clear != 0 || change.ChangesPermissions;
                bool modified = change?.ModifiedUtc is not null;
                bool created = change?.CreatedUtc is not null;
                var kind = attributes
                    ? modified || created ? AttributeChangeKind.AttributesAndTimes : AttributeChangeKind.Attributes
                    : modified && created ? AttributeChangeKind.FileTimes : modified ? AttributeChangeKind.ModifiedTime : AttributeChangeKind.CreationTime;
                title = only is null ? JobTitlesMsg.ChangeAttributesOfItemsText(kind, count) : JobTitlesMsg.ChangeAttributesOfItemText(kind, only);
                AddSourceScopes(writes);
                break;
            }
            case JobKind.ApplyCommand:
                title = only is null ? JobTitlesMsg.RunCommandForItemsText(count) : JobTitlesMsg.RunCommandForItemText(only);
                // The program may change the items and write next to them.
                AddSourceScopes(reads);
                writes.AddRange(r.Sources.Select(s => s.FileSystemPath is { } ap ? Path.GetDirectoryName(ap) ?? ap : GlobalScope).Distinct(PathUtil.SafetyComparer).Take(256));
                break;
            case JobKind.VerifyChecksums:
                title = only is null ? JobTitlesMsg.VerifyChecksumsInManifestsText(count) : JobTitlesMsg.VerifyChecksumsInFileText(only);
                // The listed files lie in and below each manifest's folder.
                reads.AddRange(r.Sources.Select(s => s.FileSystemPath is { } mp ? Path.GetDirectoryName(mp) ?? mp : GlobalScope).Distinct(PathUtil.SafetyComparer));
                break;
            case JobKind.CreateLink:
            {
                title = r.Link is { } link
                    ? only is null ? JobTitlesMsg.CreateLinksOfKindToItemsText(link.Kind, count, Dest()) : JobTitlesMsg.CreateLinkOfKindToItemText(link.Kind, only, Dest())
                    : only is null ? JobTitlesMsg.CreateLinksToItemsText(count, Dest()) : JobTitlesMsg.CreateLinkToItemText(only, Dest());
                AddSourceScopes(reads);
                if (large) writes.Add(r.Destination is { IsFileSystem: true } ld ? ld.Path : GlobalScope);
                else
                {
                    for (int i = 0; i < r.Sources.Count; i++) writes.Add(D(r.NewNames is { } ln && i < ln.Count ? ln[i] : r.Sources[i].Name));
                }
                break;
            }
            case JobKind.Rename when r.NewNames is { } newNames:
                title = only is null ? JobTitlesMsg.RenameItemsText(count) : JobTitlesMsg.RenameItemText(only);
                AddSourceScopes(writes);
                for (int i = 0; i < Math.Min(newNames.Count, r.Sources.Count) && !large; i++)
                    if (r.Sources[i].FileSystemPath is { } bp) writes.Add(Path.Join(Path.GetDirectoryName(bp), newNames[i]));
                break;
            case JobKind.Rename:
                title = JobTitlesMsg.RenameItemToText(r.Sources[0].Name, r.NewName ?? "");
                writes.Add(P(r.Sources[0]));
                if (r.Sources[0].FileSystemPath is { } rp) writes.Add(Path.Join(Path.GetDirectoryName(rp), r.NewName));
                break;
            case JobKind.ArchiveUpdate:
            {
                var archive = r.Archive ?? throw Fault.Attach(new ArgumentException(JobTitlesMsg.ArchivePlanRequired, nameof(r)), JobTitlesMsg.ArchivePlanRequiredText);
                title = JobTitlesMsg.UpdateArchiveText(Path.GetFileName(archive.ArchivePath));
                foreach (var source in archive.Changes.Select(c => c.SourcePath).OfType<string>())
                { reads.Add(source); if (archive.MoveSources) writes.Add(source); }
                // The archive is rewritten as a whole: any job reading or writing it overlaps.
                writes.Add(Path.GetFullPath(archive.ArchivePath));
                break;
            }
            case JobKind.ArchiveTest:
                title = only is null ? JobTitlesMsg.TestItemsText(count) : JobTitlesMsg.TestItemText(only);
                AddSourceScopes(reads);
                break;
            case JobKind.VerifyBeside:
                title = only is null ? JobTitlesMsg.VerifyItemsText(count) : JobTitlesMsg.VerifyItemText(only);
                AddSourceScopes(reads);
                break;
            case JobKind.Elevated:
                // Sources and destination are the original (display) locations, so overlap checks see the same
                // paths as ordinary jobs; the plan itself carries the volume-GUID paths the broker runs.
                title = r.Elevation is { } planned ? planned.ShownTitle : JobTitlesMsg.RunAsAdministratorText;
                AddSourceScopes(writes);
                if (r.Destination is not null) AddDestinationScopes();
                foreach (var step in r.Elevation?.Steps ?? [])
                    // l10n: technical (a location for the overlap check)
                    if (step.Registry is { } reg) writes.Add("reg:" + reg.KeyPath + "/" + reg.Name);
                break;
            case JobKind.Registry:
                title = r.UndoPlan is { } undo ? JobTitlesMsg.UndoOperationText(undo.OriginalTitle) : JobTitlesMsg.ChangeRegistryDataText;
                var registryChanges = r.RegistryChanges.Count > 0 ? r.RegistryChanges :
                    r.Registry is { } single ? [single] : throw Fault.Attach(new ArgumentException(JobTitlesMsg.RegistryChangeRequired, nameof(r)), JobTitlesMsg.RegistryChangeRequiredText);
                foreach (var change in registryChanges)
                {
                    writes.Add(change.Key.ToString() + "/" + change.Name);
                    if (change.TargetKey is { } target) writes.Add(target.ToString() + "/" + (change.TargetName ?? change.Name));
                }
                break;
            default:
                title = NamesMsg.JobKindNameText(r.Kind);
                AddSourceScopes(reads);
                break;
        }
        var deviceLoc = r.Kind is JobKind.Copy or JobKind.Move or JobKind.Extract or JobKind.CreateDirectory or JobKind.CreateFile
            ? r.Destination
            : r.Kind == JobKind.ArchiveUpdate && r.Archive is { } plan ? Location.FileSystem(Path.GetDirectoryName(Path.GetFullPath(plan.ArchivePath)) ?? plan.ArchivePath)
            : r.Kind == JobKind.Registry ? r.Registry?.Key ?? r.RegistryChanges.FirstOrDefault()?.Key : r.Sources.FirstOrDefault()?.Parent;
        // l10n: technical (the key of a device)
        string device = deviceLoc is not null && _providers.TryGet(deviceLoc.Scheme, out var prov) && prov is not null ? prov.GetDeviceKey(deviceLoc) : "local";
        return (r.Description ?? title, device, reads, writes);
    }
}
