namespace FileCat.Core.Jobs;

/// <summary>One native, held-handle retirement of a recorded incomplete Windows copy output.</summary>
internal interface IWindowsCopyArtifactRetirement
{
    DirectCopyCleanupResult RetireIncomplete(CopyArtifactReceipt receipt, long observedLength,
        Action recordDurableIntent, CancellationToken ct);
}
