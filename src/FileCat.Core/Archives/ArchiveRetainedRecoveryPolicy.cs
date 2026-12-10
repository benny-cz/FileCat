using FileCat.Core.Jobs;

namespace FileCat.Core.Archives;

/// <summary>Classifies one interrupted native archive journal before either frontend can offer exact cleanup.</summary>
public enum ArchiveRetainedRecoveryKind { None, CreationCleanup, ExchangeCleanup, DiscardUnpublished, ContentCleanup }

public static class ArchiveRetainedRecoveryPolicy
{
    public static ArchiveRetainedRecoveryKind Classify(InterruptedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var facts = job.ArchiveTransactions;
        if (job.Kind != nameof(JobKind.ArchiveUpdate) || facts.Problem is not null || facts.Transactions.Count != 1 ||
            job.OpenIntents.Count != 0 || job.StagingDirectories.Count != 0 || job.FillDirectories.Count != 0 ||
            job.FillDirectoriesCut || job.ManifestPath is not null ||
            facts.Transactions[0].RecordVersion != ArchiveTransactionFacts.SchemaVersion ||
            facts.Transactions[0].Profile.Format is not (ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or
                ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Rar5 or
                ArchiveWriteFormat.SevenZip or ArchiveWriteFormat.Gzip or ArchiveWriteFormat.Bzip2 or ArchiveWriteFormat.Zstd or
                ArchiveWriteFormat.Cab))
            return ArchiveRetainedRecoveryKind.None;
        var transaction = facts.Transactions[0];
        if (facts.ContentUpdates.Count == 0 && facts.ContentCleanups.Count == 0 && transaction.Original is null &&
            facts.CreationCleanups.Count == 1 && transaction.Nonce == facts.CreationCleanups[0].Nonce)
            return ArchiveRetainedRecoveryKind.CreationCleanup;
        if (facts.ExchangeUpdates.Count == 1 && facts.ContentUpdates.Count == 0 && facts.ContentCleanups.Count == 0 &&
            facts.CreationCleanups.Count == 0 && transaction.Nonce == facts.ExchangeUpdates[0].Nonce &&
            facts.ExchangeUpdates[0].Phase != ArchiveExchangeUpdatePhase.NeedsReview)
            return ArchiveRetainedRecoveryKind.ExchangeCleanup;
        if (facts.ContentUpdates.Count == 0 && facts.ContentCleanups.Count == 0 && facts.CreationCleanups.Count == 0 &&
            facts.ExchangeUpdates.Count == 0 && ArchiveDiscardFacts.IsDiscardable(transaction) &&
            facts.Discards.All(discard => discard.Nonce == transaction.Nonce) && facts.Discards.Count <= 1)
            return ArchiveRetainedRecoveryKind.DiscardUnpublished;
        if (facts.ContentUpdates.Count == 1 && facts.ContentCleanups.Count == 1 && facts.CreationCleanups.Count == 0 &&
            transaction.Nonce == facts.ContentUpdates[0].Nonce &&
            facts.ContentUpdates[0].Nonce == facts.ContentCleanups[0].Nonce)
            return ArchiveRetainedRecoveryKind.ContentCleanup;
        return ArchiveRetainedRecoveryKind.None;
    }
}
