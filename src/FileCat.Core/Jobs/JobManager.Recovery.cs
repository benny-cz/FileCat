using FileCat.Core.State;

namespace FileCat.Core.Jobs;

public sealed partial class JobManager
{
    /// <summary>
    /// Claim account mutation authority for a reviewed write outside the job scheduler. It names no writes, so it is
    /// refused while <see cref="WriteAdmission"/> needs them (a live-device scan is open).
    /// </summary>
    public AccountMutationCoordinator.Lease? BeginDirectMutation() => AcquireMutationLease();

    /// <summary>Claim account mutation authority for a write outside the job scheduler that names where it writes.</summary>
    public AccountMutationCoordinator.Lease? BeginDirectMutation(IReadOnlyList<string> writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        return AcquireMutationLease(writes);
    }

    /// <summary>Retain the account owner and exact reviewed-copy journal through an artifact cleanup prompt.</summary>
    public DirectCopyCleanupAdmission BeginDirectCopyCleanup(InterruptedJob job,
        LinuxHeldJournalDirectory? heldJournals = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        AccountMutationCoordinator.Lease? lease = null;
        try
        {
            if (OperatingSystem.IsWindows() && _mutationCoordinator is null)
                throw new IOException("Windows copy cleanup requires the shared account mutation owner.");
            lease = AcquireMutationLease();
            var claim = JournalRecovery.TryClaimReviewedCopyCleanup(job, heldJournals,
                _fs as IWindowsCopyArtifactRetirement) ??
                throw new IOException("The reviewed copy journal is live, changed, or cannot be exclusively claimed.");
            return new DirectCopyCleanupAdmission(lease, claim);
        }
        catch { lease?.Dispose(); throw; }
    }

    public sealed class DirectCopyCleanupAdmission : IDisposable
    {
        private AccountMutationCoordinator.Lease? _lease;
        private JournalRecovery.ReviewedCopyCleanupClaim? _claim;

        internal DirectCopyCleanupAdmission(AccountMutationCoordinator.Lease? lease,
            JournalRecovery.ReviewedCopyCleanupClaim claim)
        { _lease = lease; _claim = claim; }

        public DirectCopyCleanupReview? Review(CopyArtifactReceipt receipt)
        {
            _lease?.Verify();
            return (_claim ?? throw new ObjectDisposedException(nameof(DirectCopyCleanupAdmission))).Review(receipt);
        }

        public PendingDirectCopyCleanupReview? ReviewPending(CopyArtifactReceipt receipt)
        {
            _lease?.Verify();
            return (_claim ?? throw new ObjectDisposedException(nameof(DirectCopyCleanupAdmission))).ReviewPending(receipt);
        }

        public DirectCopyCleanupResult Delete(DirectCopyCleanupReview review)
        {
            _lease?.Verify();
            return (_claim ?? throw new ObjectDisposedException(nameof(DirectCopyCleanupAdmission))).Delete(review);
        }

        public DirectCopyCleanupResult Finish(PendingDirectCopyCleanupReview review)
        {
            _lease?.Verify();
            return (_claim ?? throw new ObjectDisposedException(nameof(DirectCopyCleanupAdmission))).Finish(review);
        }

        public void Dispose()
        {
            try { _claim?.Dispose(); _claim = null; }
            finally { _lease?.Dispose(); _lease = null; }
        }
    }

    /// <summary>
    /// Hold account mutation authority before opening a native archive recovery journal lease.
    /// The caller retains this through reviewed cleanup, durable report and native closure.
    /// </summary>
    public AccountMutationCoordinator.Lease? BeginArchiveRecovery() => AcquireMutationLease();

    /// <summary>Acquire the account mutation owner before one exact ordinary recovery journal claim.</summary>
    public RecoveryAdmission BeginRecovery(InterruptedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        AccountMutationCoordinator.Lease? lease = null;
        try
        {
            lease = AcquireMutationLease();
            var claim = JournalRecovery.TryClaimCleanup(job) ??
                throw new IOException("The interrupted journal is live, changed, or cannot be exclusively claimed for cleanup.");
            return new RecoveryAdmission(lease, claim);
        }
        catch { lease?.Dispose(); throw; }
    }

    public sealed class RecoveryAdmission : IDisposable
    {
        private AccountMutationCoordinator.Lease? _lease;
        private JournalRecovery.OrdinaryRecoveryClaim? _claim;

        internal RecoveryAdmission(AccountMutationCoordinator.Lease? lease, JournalRecovery.OrdinaryRecoveryClaim claim)
        { _lease = lease; _claim = claim; }

        public void Verify()
        {
            _lease?.Verify();
            (_claim ?? throw new ObjectDisposedException(nameof(RecoveryAdmission))).Verify();
        }

        public bool TryClose(string resolution)
        {
            _lease?.Verify();
            return (_claim ?? throw new ObjectDisposedException(nameof(RecoveryAdmission))).TryClose(resolution);
        }

        public void Dispose()
        {
            try { _claim?.Dispose(); _claim = null; }
            finally { _lease?.Dispose(); _lease = null; }
        }
    }
}
