using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public enum AnalysisVerb { Preview, Copy, Replace, Move, Recycle, PermanentDelete, FastNtfs, ArchiveContents, StableHash }
public sealed record AnalysisCapability(AnalysisVerb Verb, bool Enabled, AnalysisAssurance Assurance, LocalizedText Reason);

/// <summary>Runtime capability registry. Inventory flags and UI state cannot register capabilities.</summary>
public sealed class AnalysisCapabilities
{
    public AnalysisCapability For(AnalysisVerb verb) => new(verb, false, AnalysisAssurance.ObservedMetadata, verb switch
    {
        AnalysisVerb.Preview => AnalysisMsg.PreviewUnavailableText,
        AnalysisVerb.Copy => AnalysisMsg.ReviewedCopyUnavailableText,
        AnalysisVerb.Move => AnalysisMsg.ReviewedMoveUnavailableText,
        AnalysisVerb.Replace => AnalysisMsg.ReviewedReplacementUnavailableText,
        AnalysisVerb.Recycle => AnalysisMsg.ReviewedRecyclingUnavailableText,
        AnalysisVerb.PermanentDelete => AnalysisMsg.ReviewedDeletionUnavailableText,
        AnalysisVerb.FastNtfs => AnalysisMsg.NtfsHelperNotQualifiedText,
        AnalysisVerb.ArchiveContents => AnalysisMsg.ArchiveContentAnalysisNotQualifiedText,
        AnalysisVerb.StableHash => AnalysisMsg.ContentReaderNotQualifiedText,
        _ => AnalysisMsg.ActionNeedsLiveSourceText
    });
}
