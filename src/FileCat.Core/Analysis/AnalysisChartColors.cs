using System.Collections.Immutable;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public enum AnalysisColorDimension { FileType, HierarchyDepth, ModifiedAge, Growth }
public sealed record AnalysisColorCategory(string Key, LocalizedText Label);

/// <summary>Recorded-data color meanings only; no filesystem access, cleanup advice or accounting changes.</summary>
public static class AnalysisChartColors
{
    public const int RuleVersion = 1;
    public static LocalizedText Title(AnalysisColorDimension dimension) =>
        Enum.IsDefined(dimension) ? AnalysisMsg.ColorDimensionTitleText(dimension) : throw new ArgumentOutOfRangeException(nameof(dimension));
    private static readonly ImmutableArray<AnalysisColorCategory> Special = [new("shared", AnalysisMsg.SharedFilesText),
        new("directory-allocation", AnalysisMsg.DirectoryAllocationText), new("other", AnalysisMsg.AggregatedUnknownText)];
    private static readonly ImmutableArray<AnalysisColorCategory> Types = [new("folder", AnalysisMsg.FoldersMixedContentsText),
        new("text", AnalysisMsg.FamilyTextText), new("code", AnalysisMsg.FamilyCodeText), new("image", AnalysisMsg.FamilyImagesText),
        new("audio", AnalysisMsg.FamilyAudioText), new("video", AnalysisMsg.FamilyVideoText), new("archive", AnalysisMsg.FamilyArchivesText),
        new("executable", AnalysisMsg.FamilyApplicationsText), new("document", AnalysisMsg.FamilyDocumentsText),
        new("other-type", AnalysisMsg.OtherNoExtensionText), new("unknown", AnalysisMsg.UnknownSpecialEntryText), .. Special];
    private static readonly ImmutableArray<AnalysisColorCategory> Depths = [new("depth-0", AnalysisMsg.AllLocationsText),
        new("depth-1", AnalysisMsg.Depth1To2Text), new("depth-3", AnalysisMsg.Depth3To5Text), new("depth-6", AnalysisMsg.Depth6To10Text),
        new("depth-11", AnalysisMsg.Depth11OrMoreText), new("unknown", AnalysisMsg.UnknownDepthText), .. Special];
    private static readonly ImmutableArray<AnalysisColorCategory> Ages = [new("age-7", AnalysisMsg.AgeUpTo7DaysText),
        new("age-30", AnalysisMsg.AgeOver7To30DaysText), new("age-180", AnalysisMsg.AgeOver30To180DaysText),
        new("age-365", AnalysisMsg.AgeOver180To365DaysText), new("age-old", AnalysisMsg.AgeOver365DaysText),
        new("age-future", AnalysisMsg.FutureTimestampText), new("unknown", AnalysisMsg.UnknownUncertainModificationAgeText), .. Special];
    private static readonly ImmutableArray<AnalysisColorCategory> Growth = [new("growth-up", AnalysisMsg.ChangeGrowingText),
        new("growth-down", AnalysisMsg.ChangeShrinkingText), new("growth-added", AnalysisMsg.ChangeAddedText),
        new("growth-removed", AnalysisMsg.ChangeRemovedText), new("growth-attribution", AnalysisMsg.ChangeAttributionText),
        new("growth-moved", AnalysisMsg.ChangeMovedText), new("growth-stable", AnalysisMsg.ChangeNoAmountText),
        new("growth-unknown", AnalysisMsg.ChangeUnknownMixedText), new("unknown", AnalysisMsg.ChangeNoEvidenceText), .. Special];
    public static ImmutableArray<AnalysisColorCategory> Legend(AnalysisColorDimension dimension) => dimension switch
    {
        AnalysisColorDimension.FileType => Types,
        AnalysisColorDimension.HierarchyDepth => Depths,
        AnalysisColorDimension.ModifiedAge => Ages,
        AnalysisColorDimension.Growth => Growth,
        _ => throw new ArgumentOutOfRangeException(nameof(dimension))
    };
    public static AnalysisColorCategory Category(IAnalysisChartData tree, AnalysisTreeItem item, AnalysisColorDimension dimension)
    {
        if (dimension == AnalysisColorDimension.Growth && item.ComparisonChange is { } change)
            return Find(change switch
            {
                AnalysisChange.Growing => "growth-up", AnalysisChange.Shrinking => "growth-down", AnalysisChange.Added => "growth-added",
                AnalysisChange.Removed => "growth-removed", AnalysisChange.Attribution => "growth-attribution", AnalysisChange.Moved => "growth-moved",
                AnalysisChange.NoObservedMetadataChange or AnalysisChange.MetadataChanged => "growth-stable", _ => "growth-unknown"
            });
        if (item.Family is "shared" or "directory-allocation")
            return Find(item.Family);
        if (item.GroupDefinition is { } group)
        {
            // l10n: technical (keys of color categories)
            string groupColor = dimension switch
            {
                AnalysisColorDimension.FileType => item.GroupingDimension is AnalysisGroupingDimension.FileType or AnalysisGroupingDimension.Extension ?
                    group.Family == "other" ? "other-type" : group.Family : "folder",
                AnalysisColorDimension.ModifiedAge => item.GroupingDimension == AnalysisGroupingDimension.ModifiedAge && group.Value.StartsWith("age:", StringComparison.Ordinal) ? group.Value[4..] : "unknown",
                _ => "unknown"
            };
            return Find(groupColor);
        }
        if (item.Family == "other" && item.Synthetic) return Find("other");
        // l10n: technical (keys of color categories)
        string key = dimension switch
        {
            AnalysisColorDimension.FileType => item.Kind == AnalysisKind.Directory ? "folder" : item.Kind != AnalysisKind.File ? "unknown" :
                AnalysisClassification.Families.Contains(item.Family) ? item.Family == "other" ? "other-type" : item.Family : "unknown",
            AnalysisColorDimension.HierarchyDepth => Depth(tree, item),
            AnalysisColorDimension.ModifiedAge => item.MetadataState != MeasurementState.Known || !item.IncludedByPolicy ? "unknown" : Age(item.ModifiedUtc, item.ModifiedPrecisionTicks, tree.ObservedUtc),
            AnalysisColorDimension.Growth => "unknown",
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };
        return Find(key);
        AnalysisColorCategory Find([Technical] string value) => Legend(dimension).First(x => x.Key == value);
    }
    [return: Technical]
    private static string Depth(IAnalysisChartData tree, AnalysisTreeItem item)
    {
        if (item.Key == AnalysisTree.RootKey) return "depth-0";
        if (item.CapturedDepth is { } captured) return captured < 0 || captured > AnalysisLimits.Depth + 1 ? "unknown" : DepthBand(captured);
        string parent = item.ParentKey; int depth = 1;
        while (parent != AnalysisTree.RootKey)
        {
            if (++depth > AnalysisLimits.Depth + 1 || !tree.Items.ContainsKey(parent)) return "unknown";
            parent = tree.ParentOf(parent);
        }
        return DepthBand(depth);
    }
    [return: Technical]
    private static string DepthBand(int depth) => depth == 0 ? "depth-0" : depth <= 2 ? "depth-1" : depth <= 5 ? "depth-3" : depth <= 10 ? "depth-6" : "depth-11";
    [return: Technical]
    internal static string Age(DateTimeOffset? modified, ulong precision, DateTimeOffset observed)
    {
        if (modified is null || precision == 0) return "unknown";
        UInt128 first = (ulong)modified.Value.UtcTicks, last = checked(first + precision - 1), reference = (ulong)observed.UtcTicks;
        if (last > (ulong)DateTimeOffset.MaxValue.UtcTicks) return "unknown";
        if (first > reference) return "age-future";
        if (last > reference) return "unknown";
        string youngest = Band(reference - last), oldest = Band(reference - first);
        return youngest == oldest ? youngest : "unknown";
        [return: Technical]
        static string Band(UInt128 ticks) => ticks <= (UInt128)(7L * TimeSpan.TicksPerDay) ? "age-7" :
            ticks <= (UInt128)(30L * TimeSpan.TicksPerDay) ? "age-30" : ticks <= (UInt128)(180L * TimeSpan.TicksPerDay) ? "age-180" :
            ticks <= (UInt128)(365L * TimeSpan.TicksPerDay) ? "age-365" : "age-old";
    }
}
