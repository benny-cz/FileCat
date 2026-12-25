using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>L-03: the words the disk usage views show for recorded states, in place of enum names.</summary>
public sealed partial class DiskSpaceViewModel
{
    internal static LocalizedText MeasurementLabel(MeasurementState state) => AnalysisReadFailure.StateWords(state);

    /// <summary>Review round 2, L2: an entry's kind in words ("Folder", not "Directory").</summary>
    internal static LocalizedText KindLabel(AnalysisKind kind) =>
        DiskUsageMsg.KindNameText(Enum.IsDefined(kind) ? kind : AnalysisKind.Unknown);

    /// <summary>Review round 2, L2: missing measurements by their state, in words: "Could not be read: 3, Not supported here: 1".</summary>
    internal static LocalizedText MissingLabel(IReadOnlyDictionary<MeasurementState, ulong> missing) => missing.Count == 0 ? DiskUsageMsg.NoneRecordedText : StateCounts(missing);

    /// <summary>How many measurements are in each state, in words: "Known: 3, Could not be read: 1".</summary>
    internal static LocalizedText StateCounts(IReadOnlyDictionary<MeasurementState, ulong> states) =>
        Fmt.List(states.OrderBy(pair => pair.Key).Select(pair => Fmt.LabelValue(MeasurementLabel(pair.Key), NumberText(pair.Value))), ListKind.Plain);

    /// <summary>Review round 2, L2: a measurement without a value, and why, in words: "Unavailable · Could not be read".</summary>
    internal static LocalizedText UnavailableLabel(MeasurementState state) => Fmt.Parts(DiskUsageMsg.UnavailableText, MeasurementLabel(state));

    /// <summary>An entry's metadata state, as a table badge or a sentence fragment.</summary>
    internal static LocalizedText MetadataLabel(MeasurementState state) =>
        DiskUsageMsg.MetadataStateText(Enum.IsDefined(state) ? state : MeasurementState.Known);

    internal static LocalizedText OriginLabel(AnalysisOrigin origin) =>
        Enum.IsDefined(origin) ? DiskUsageMsg.DataOriginText(origin) : DiskUsageMsg.DataOriginUnknownText;

    internal static LocalizedText CoverageLabel(NamespaceCoverage coverage) =>
        DiskUsageMsg.CoverageOfText(Enum.IsDefined(coverage) ? coverage : NamespaceCoverage.Unknown);

    internal static LocalizedText FreshnessLabel(AnalysisFreshness freshness) =>
        Enum.IsDefined(freshness) ? DiskUsageMsg.FreshnessText(freshness) : DiskUsageMsg.FreshnessUnknownText;

    /// <summary>A count as the arguments of a text hold it.</summary>
    internal static long Counted(ulong value) => (long)Math.Min(value, long.MaxValue);
    internal static long Counted(UInt128 value) => (long)UInt128.Min(value, long.MaxValue);

    /// <summary>A number that stands alone, for example in a cell.</summary>
    internal static LocalizedText NumberText(UInt128 value) => LocalizedText.Of(MessageArg.Count(Counted(value)));
}
