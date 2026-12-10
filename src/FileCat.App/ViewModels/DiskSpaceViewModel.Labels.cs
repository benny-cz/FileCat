using System.Globalization;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

/// <summary>L-03: the words the disk usage views show for recorded states, in place of enum names.</summary>
public sealed partial class DiskSpaceViewModel
{
    internal static string MeasurementLabel(MeasurementState state) => AnalysisReadFailure.StateWords(state);

    /// <summary>Review round 2, L2: an entry's kind in words ("Folder", not "Directory").</summary>
    internal static string KindLabel(AnalysisKind kind) => kind switch
    {
        AnalysisKind.Directory => "Folder",
        AnalysisKind.File => "File",
        AnalysisKind.Link => "Link",
        AnalysisKind.Special => "Special entry",
        _ => "Unknown kind"
    };

    /// <summary>Review round 2, L2: missing measurements by their state, in words: "Could not be read: 3, Not supported here: 1".</summary>
    internal static string MissingLabel(IReadOnlyDictionary<MeasurementState, ulong> missing) => missing.Count == 0 ? "None recorded" :
        string.Join(", ", missing.OrderBy(pair => pair.Key).Select(pair => MeasurementLabel(pair.Key) + ": " + pair.Value.ToString("N0", CultureInfo.CurrentCulture)));

    /// <summary>Review round 2, L2: a measurement without a value, and why, in words: "Unavailable · Could not be read".</summary>
    internal static string UnavailableLabel(MeasurementState state) => "Unavailable · " + MeasurementLabel(state);

    /// <summary>An entry's metadata state, as a table badge or a sentence fragment.</summary>
    internal static string MetadataLabel(MeasurementState state) => state switch
    {
        MeasurementState.Pending => "Metadata not read yet",
        MeasurementState.Unsupported => "Metadata not supported",
        MeasurementState.Excluded => "Excluded",
        MeasurementState.Failed => "Metadata unreadable",
        MeasurementState.Changed => "Changed while read",
        _ => "Metadata known"
    };

    internal static string OriginLabel(AnalysisOrigin origin) => origin switch
    {
        AnalysisOrigin.LiveSession => "a scan in this session",
        AnalysisOrigin.OwnSavedInventory => "a saved analysis of this profile",
        AnalysisOrigin.ImportedInventory => "an imported inventory",
        _ => "an unknown source"
    };

    internal static string CoverageLabel(NamespaceCoverage coverage) => coverage switch
    {
        NamespaceCoverage.CompleteUnderPolicy => "complete under the scan policy",
        NamespaceCoverage.Partial => "partial",
        _ => "unknown"
    };

    internal static string FreshnessLabel(AnalysisFreshness freshness) => freshness switch
    {
        AnalysisFreshness.Observed => "observed during the scan",
        AnalysisFreshness.PossiblyStale => "possibly out of date",
        AnalysisFreshness.SourceUnavailable => "source unavailable",
        AnalysisFreshness.IdentityMismatch => "source changed since the scan",
        _ => "unknown"
    };
}
