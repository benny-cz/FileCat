using FileCat.Core.Jobs;
using FileCat.Core.State;

namespace FileCat.Core.Archives.Unix;

/// <summary>
/// UI-independent, account-owned review of an interrupted Unix archive transaction. Opening observes the recorded native
/// objects without writing. After explicit approval, each protocol rechecks identity and recorded sealed bytes before exact cleanup.
/// </summary>
public sealed class UnixArchiveRetainedRecoveryReview : IDisposable
{
    private readonly object gate = new();
    private readonly AccountMutationCoordinator.Lease? account;
    private readonly IDisposable native;
    private readonly Action<CancellationToken> execute;
    private readonly Action finish;
    private bool disposed, executed, closed;

    public ArchiveRetainedRecoveryKind Kind { get; }
    public string ArchivePath { get; }
    public IReadOnlyList<string> Present { get; }
    public IReadOnlyList<string> Absent { get; }
    public string TargetDescription { get; }
    public bool RemovesBackup { get; }

    private UnixArchiveRetainedRecoveryReview(AccountMutationCoordinator.Lease? account, IDisposable native,
        ArchiveRetainedRecoveryKind kind, string archivePath, IReadOnlyList<string> present, IReadOnlyList<string> absent,
        string targetDescription, bool removesBackup, Action<CancellationToken> execute, Action finish)
    {
        this.account = account; this.native = native; Kind = kind; ArchivePath = archivePath;
        Present = present; Absent = absent; TargetDescription = targetDescription; RemovesBackup = removesBackup;
        this.execute = execute; this.finish = finish;
    }

    public static UnixArchiveRetainedRecoveryReview Open(JobManager jobs, InterruptedJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jobs); ArgumentNullException.ThrowIfNull(job);
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Native Unix archive recovery needs Linux or macOS.");
        AccountMutationCoordinator.Lease? account = jobs.BeginArchiveRecovery();
        IDisposable? native = null;
        try
        {
            account?.Verify();
            if (!jobs.IsInterrupted(job, ct))
                throw new IOException("This archive journal is live, closed or changed; keep its files for review.");
            var current = JournalRecovery.ReadArchiveTransactions(job.JournalPath);
            var kind = ArchiveRetainedRecoveryPolicy.Classify(job with { ArchiveTransactions = current });
            if (kind is not (ArchiveRetainedRecoveryKind.CreationCleanup or ArchiveRetainedRecoveryKind.ExchangeCleanup or
                ArchiveRetainedRecoveryKind.DiscardUnpublished))
                throw new IOException("This archive transaction has no qualified Unix cleanup protocol; keep its files.");
            var transaction = current.Transactions[0];
            Guid nonce = transaction.Nonce;
            UnixArchiveRetainedRecoveryReview review;
            if (kind == ArchiveRetainedRecoveryKind.CreationCleanup)
            {
                var lease = UnixArchiveCreationCleanupRecovery.OpenCurrentLease(job.JournalPath, nonce, ct);
                var cleanup = new ArchiveCreationCleanup(lease); native = cleanup;
                var present = new List<string>(); var absent = new List<string>();
                for (int i = cleanup.Facts.ReviewedCount; i < cleanup.Facts.Artifacts.Count; i++)
                    (lease.HasArtifact(i) ? present : absent).Add(cleanup.Facts.Artifacts[i].Path);
                if (lease.FolderToRemove is { } folder) present.Add(folder + Path.DirectorySeparatorChar);
                review = new(account, cleanup, kind, transaction.ArchivePath, present.AsReadOnly(), absent.AsReadOnly(),
                    "The journal records a verified creation. Its public archive and private files are checked again before cleanup.",
                    false, token => cleanup.Execute(token),
                    () => cleanup.Finish("User approved exact cleanup of the verified created archive's private files."));
            }
            else if (kind == ArchiveRetainedRecoveryKind.ExchangeCleanup)
            {
                var recovery = UnixArchiveExchangeRecovery.Open(job.JournalPath, nonce, ct); native = recovery;
                var inspection = recovery.Inspect(ct);
                var present = inspection.PrivateDirectoryPresent
                    ? inspection.Present.Append(inspection.PrivateDirectory + Path.DirectorySeparatorChar).ToArray()
                    : inspection.Present.ToArray();
                bool removesBackup = inspection.Published &&
                    inspection.Present.Contains(recovery.Facts.StagePath, StringComparer.Ordinal);
                review = new(account, recovery, kind, transaction.ArchivePath, present, inspection.Absent,
                    inspection.Published
                        ? removesBackup
                            ? "The recorded update is public. Native recovery will verify both versions before removing the retained previous one."
                            : "The prepared update is public. Its retained previous version is already absent; only remaining private files need cleanup."
                        : inspection.Present.Contains(recovery.Facts.StagePath, StringComparer.Ordinal)
                            ? "The original archive remains public. Native recovery will verify it before removing the unpublished update."
                            : "The original archive remains public. Its unpublished stage is already absent; only remaining private files need cleanup.",
                    removesBackup, token => recovery.Resume(token),
                    () => recovery.Finish("User approved keeping the reviewed archive and removing its exact private files."));
            }
            else
            {
                var lease = UnixArchiveDiscard.OpenRecovery(job.JournalPath, nonce, ct);
                var discard = new ArchiveTransactionDiscard(lease); native = discard;
                var (present, absent) = discard.Observe();
                review = new(account, discard, kind, transaction.ArchivePath, present, absent,
                    transaction.Original is null
                        ? "This new archive was never saved. Only its unfinished private files will be removed."
                        : "This archive change was never saved. The archive stays unchanged; only unfinished private files will be removed.",
                    false, token =>
                    {
                        if (!discard.Execute(token).IsResolved)
                            throw new IOException("The native discard did not resolve; retain its journal and private files.");
                    },
                    () => discard.Finish("User approved removing the unfinished files of an unpublished archive change."));
            }
            account?.Verify();
            return review;
        }
        catch
        {
            try { native?.Dispose(); }
            finally { account?.Dispose(); }
            throw;
        }
    }

    public void Execute(CancellationToken ct = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (executed) throw new InvalidOperationException("This archive cleanup was already executed.");
            account?.Verify(); execute(ct); executed = true; account?.Verify();
        }
    }

    public void Finish()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!executed || closed) throw new InvalidOperationException("Archive cleanup must execute once before closure.");
            account?.Verify(); finish(); closed = true; account?.Verify();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { native.Dispose(); }
            finally { account?.Dispose(); }
        }
    }
}
