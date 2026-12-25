using FileCat.Core.Localization;

namespace FileCat.Core.Jobs;

/// <summary>What is being done to the item that an operation has in hand.</summary>
public enum JobItemPhase
{
    Working,
    Verifying,
    VerifyingMovedSource,
    CheckingDestination,

    /// <summary>The original is removed after its copy was checked.</summary>
    RemovingOriginal,
}

/// <summary>What an operation has in hand at one moment: an item and what is done to it, or a step that no single item stands for.</summary>
/// <param name="Path">The item's path or name; null for a step.</param>
/// <param name="Step">The step, as a sentence; null for an item.</param>
public sealed record JobItem(string? Path, JobItemPhase Phase = JobItemPhase.Working, LocalizedText? Step = null);
