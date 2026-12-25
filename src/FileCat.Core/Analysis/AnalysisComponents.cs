using System.Collections.Immutable;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>Counts recorded facts, not an assertion that every physical component has been measured.</summary>
public sealed record AnalysisComponentFacts(string ComponentId, string BasisId,
    ImmutableDictionary<MeasurementState, ulong> States);

public static class AnalysisComponents
{
    [Technical]
    internal const string NamedStreamComponent = "named-data-streams", NamedStreamBasis = "ntfs-named-stream-allocation-v1";
    [Technical]
    internal const string NamedStreamMethod = "NTFS FileStreamInformation named data stream allocation";
    [Technical]
    internal const string ResourceForkComponent = "resource-fork", ResourceForkBasis = "apfs-resource-fork-allocation-v1";
    [Technical]
    internal const string ResourceForkMethod = "APFS fgetattrlist resource fork allocation";
    [Technical]
    internal const string DarwinTotalAllocationBasis = "darwin-stat-total-blocks-v1", LinuxAllocationBasis = "linux-statx-blocks-v1";
    [Technical]
    internal const string WindowsPrimaryAllocationBasis = "windows-primary-allocation-v1";
    public static LocalizedText UnmeasuredExplanation => AnalysisMsg.UnmeasuredExplanationText;

    internal static bool IsExtraAllocation(StorageFact fact) =>
        fact.ObjectId is not null && fact.Includes.IsEmpty &&
        (fact is { ComponentId: NamedStreamComponent, BasisId: NamedStreamBasis, Method: NamedStreamMethod } ||
         fact is { ComponentId: ResourceForkComponent, BasisId: ResourceForkBasis, Method: ResourceForkMethod });
    internal static bool ExtraAllocationRequested(ScanPolicy policy) =>
        policy.ComponentPreset == "detailed" && (policy.BasisIds.Contains(NamedStreamBasis) || policy.BasisIds.Contains(ResourceForkBasis));

    public static ImmutableArray<AnalysisComponentFacts> Summarize(AnalysisSnapshot snapshot) => snapshot.Facts
        .GroupBy(f => (f.ComponentId, f.BasisId)).OrderBy(g => g.Key.ComponentId, StringComparer.Ordinal).ThenBy(g => g.Key.BasisId, StringComparer.Ordinal)
        .Select(g => new AnalysisComponentFacts(g.Key.ComponentId, g.Key.BasisId,
            g.GroupBy(f => f.Measurement.State).ToImmutableDictionary(states => states.Key, states => (ulong)states.Count()))).ToImmutableArray();

    public static LocalizedText Describe(AnalysisSnapshot snapshot)
    {
        ulong known = 0, unavailable = 0;
        foreach (var component in Summarize(snapshot))
        foreach (var state in component.States)
            if (state.Key == MeasurementState.Known) known = checked(known + state.Value); else unavailable = checked(unavailable + state.Value);
        var facts = Fmt.List([AnalysisMsg.CountKnownText(checked((long)known)), AnalysisMsg.CountUnavailableText(checked((long)unavailable))], ListKind.Plain);
        return snapshot.Policy.ComponentPreset == "detailed"
            ? Fmt.Sentences(AnalysisMsg.DetailedAllocationComponentFactsText(facts), UnmeasuredExplanation)
            : Fmt.Sentences(AnalysisMsg.StandardAllocationComponentFactsText(facts), AnalysisMsg.StreamsAndForksNotMeasuredText);
    }
}
