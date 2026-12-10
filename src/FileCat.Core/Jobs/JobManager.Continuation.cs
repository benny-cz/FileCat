using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Jobs;

public sealed partial class JobManager
{
    private readonly Dictionary<Job, JobJournal> _preparedJournals = [];

    /// <summary>
    /// Take mutation ownership before claiming the predecessor. The caller may perform only its separately
    /// reviewed cleanup while holding this admission, then submit the assigned child. A cancellation
    /// before submission releases the still-unreserved claim; admission reserves durably first.
    /// </summary>
    public ContinuationAdmission BeginContinuation(InterruptedJob predecessor, JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(predecessor);
        ArgumentNullException.ThrowIfNull(request);
        if (predecessor.ContinuationReserved || predecessor.JournalDamaged || predecessor.IsReviewedLocalCopy ||
            predecessor.Kind is not (nameof(JobKind.Copy) or nameof(JobKind.Move)) ||
            request.Kind.ToString() != predecessor.Kind || request.Sources.Count == 0 ||
            request.Destination is not { IsFileSystem: true } ||
            request.Sources.Any(s => s.FileSystemPath is not { } path || !RecoverableTransferIntent.ValidPath(path)))
            throw new InvalidDataException("The reviewed local continuation does not match an eligible predecessor.");
        var oldSources = JournalRecovery.LoadSources(predecessor);
        if (oldSources is null || oldSources.Count != predecessor.SourceCount ||
            !request.Sources.All(s => oldSources.Contains(s.FileSystemPath!, PathUtil.SafetyComparer)))
            throw new InvalidDataException("The continuation sources are not a subset of the recorded predecessor scope.");
        var (title, device, reads, writes) = Describe(request);
        var job = new Job(request, title, device, reads, writes)
        {
            ContinuationParentId = predecessor.JournalId,
            ContinuationParentJournal = Path.GetFileName(predecessor.JournalPath),
        };
        AccountMutationCoordinator.Lease? lease = null;
        try
        {
            lease = AcquireMutationLease(writes);
            var claim = JournalRecovery.TryClaimContinuation(predecessor, job.Id, oldSources,
                _heldJournalDirectory) ??
                throw new IOException("The predecessor journal could not be claimed for one continuation.");
            return new ContinuationAdmission(this, request, job, claim, lease);
        }
        catch { lease?.Dispose(); throw; }
    }

    /// <summary>Transfer the predecessor claim and account owner to the child before scheduling its worker.</summary>
    public Job SubmitContinuation(ContinuationAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (!ReferenceEquals(admission.Manager, this)) throw new ArgumentException("The continuation belongs to another job manager.", nameof(admission));
        return Submit(admission.Request, null, continuation: admission);
    }

    private JobJournal? TakePreparedJournal(Job job)
    {
        lock (_lock)
        {
            _preparedJournals.Remove(job, out var journal);
            return journal;
        }
    }

    public sealed class ContinuationAdmission : IDisposable
    {
        private AccountMutationCoordinator.Lease? _lease;
        private JournalRecovery.ContinuationClaim? _claim;
        private bool _submitted;

        internal ContinuationAdmission(JobManager manager, JobRequest request, Job job,
            JournalRecovery.ContinuationClaim claim, AccountMutationCoordinator.Lease? lease)
        { Manager = manager; Request = request; Job = job; _claim = claim; _lease = lease; }

        internal JobManager Manager { get; }
        internal JobRequest Request { get; }
        internal Job Job { get; }
        public Guid ChildId => Job.Id;
        public string ParentId => Job.ContinuationParentId!;

        public void Verify()
        {
            _lease?.Verify();
            (_claim ?? throw new ObjectDisposedException(nameof(ContinuationAdmission))).Verify();
        }

        internal AccountMutationCoordinator.Lease? TakeLease()
        {
            if (_submitted || _claim is null) throw new InvalidOperationException("The continuation was already submitted or released.");
            Verify();
            _claim.Reserve();
            _submitted = true;
            var lease = _lease;
            _lease = null;
            return lease;
        }

        internal void Complete(JobJournal child)
        {
            var claim = _claim ?? throw new ObjectDisposedException(nameof(ContinuationAdmission));
            claim.Complete(child);
            claim.Dispose();
            _claim = null;
        }

        public void Dispose()
        {
            _claim?.Dispose(); _claim = null;
            _lease?.Dispose(); _lease = null;
        }
    }
}
