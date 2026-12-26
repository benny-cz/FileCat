using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public enum AnalysisGroupingDimension { FolderHierarchy, FileType, Extension, ModifiedAge, CapturedLocation }
public enum AnalysisGroupKind { Entries, SharedAcrossGroups, DirectoryAllocation }
public sealed record AnalysisGroupDefinition(string Key, string Value, LocalizedText Label, string Family)
{
    /// <summary>The scanned location's own label, as it is shown; null for every other group, whose value says what its label is.</summary>
    internal string? Location { get; init; }
}
public sealed record AnalysisGroupedCharge(AnalysisCharge Charge, string GroupKey);
public sealed record AnalysisGroupSummary(AnalysisGroupDefinition Definition, AnalysisGroupKind Kind, AnalysisTotals Totals,
    AnalysisLogicalTotals Logical, ImmutableArray<ulong> Members, ImmutableArray<AnalysisGroupedCharge> Charges)
{
    public UInt128 ChartArea(AnalysisMetric metric) => !Totals.CompatibleBasis ? 0 : metric == AnalysisMetric.OnDisk ?
        checked(Totals.Known + Totals.IdentityUnverified) : Totals.Known;
}
public sealed record AnalysisGroupingProjection(SessionIdentity Identity, AnalysisGroupingDimension Dimension, AnalysisMetric Metric,
    AnalysisTotals Totals, ImmutableArray<AnalysisGroupSummary> Groups, int RuleVersion = AnalysisGroupingRules.RuleVersion)
{
    public AnalysisTaint Taint { get; init; } = AnalysisTaint.OrdinarySensitive;
}

/// <summary>Versioned classification of captured entries. These keys confer no source or action authority.</summary>
public static class AnalysisGroupingRules
{
    public const int RuleVersion = 1;
    public static LocalizedText Title(AnalysisGroupingDimension dimension) =>
        Enum.IsDefined(dimension) ? AnalysisMsg.GroupingDimensionTitleText(dimension) : throw new ArgumentOutOfRangeException(nameof(dimension));
    internal static readonly AnalysisGroupDefinition Shared = Create("shared", "shared");
    internal static readonly AnalysisGroupDefinition Directory = Create("directory", "directory-allocation");
    public static AnalysisGroupDefinition Classify(AnalysisGroupingDimension dimension, AnalysisNode node, AnalysisObject? obj,
        SessionIdentity identity, IReadOnlyList<RootBinding> roots)
    {
        if (node.Kind != AnalysisKind.File) throw Fault.Attach(new ArgumentException(AnalysisMsg.GroupingClassificationRequiresRealCapturedFile, nameof(node)), AnalysisMsg.GroupingClassificationRequiresRealCapturedFileText);
        switch (dimension)
        {
            case AnalysisGroupingDimension.FileType:
                // l10n: technical (keys of file-type families)
                string family = AnalysisRawNames.HasLosslessText(node) ? AnalysisClassification.Family(node.Name) : "unknown";
                return Create("type:" + family, family);
            case AnalysisGroupingDimension.Extension:
                if (!AnalysisRawNames.HasLosslessText(node)) return Create("extension:unknown", "unknown");
                string extension = AnalysisNames.Extension(node.Name).ToLowerInvariant();
                return Create(extension.Length == 0 ? "extension:none" : "extension:value:" + extension, AnalysisClassification.Family(node.Name));
            case AnalysisGroupingDimension.ModifiedAge:
                // l10n: technical (keys of age bands)
                string age = node.MetadataState != MeasurementState.Known || !node.IncludedByPolicy ? "unknown" : AnalysisChartColors.Age(
                    node.Times is null ? obj?.ModifiedUtc : node.Times.ModifiedUtc,
                    node.Times is null ? obj?.ModifiedPrecisionTicks ?? 0 : node.Times.ModifiedPrecisionTicks, identity.ObservedUtc);
                return Create("age:" + age, "folder");
            case AnalysisGroupingDimension.CapturedLocation:
                var root = roots.FirstOrDefault(r => r.Id == node.RootId) ?? throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedLocationAbsentText);
                return Create("location:" + root.Id, "folder", AnalysisNames.Display(root.Label, 160));
            case AnalysisGroupingDimension.FolderHierarchy:
                throw Fault.Attach(new ArgumentException(AnalysisMsg.FolderHierarchyUsesCapturedNamespaceProjection, nameof(dimension)), AnalysisMsg.FolderHierarchyUsesCapturedNamespaceProjectionText);
            default: throw new ArgumentOutOfRangeException(nameof(dimension));
        }
    }
    /// <param name="location">The label of a scanned location, as it is shown; only for its group.</param>
    internal static AnalysisGroupDefinition Create([Technical] string value, [Technical] string family, string? location = null)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        return new("group:" + RuleVersion.ToString(CultureInfo.InvariantCulture) + ":" + hash, value,
            Label(value, hash[^12..], location) ?? throw new ArgumentException(null, nameof(value)), family) { Location = location };
    }
    /// <summary>What a group is called. Its value says it, so the scratch records of a large analysis hold no text.</summary>
    /// <param name="identifier">Tells an extension that is too long to be shown from others with the same beginning.</param>
    private static LocalizedText? Label([Technical] string value, [Technical] string identifier, string? location)
    {
        switch (value)
        {
            case "shared": return AnalysisMsg.SharedAcrossGroupsText;
            case "directory": return AnalysisMsg.DirectoryAllocationText;
            case "type:other": return AnalysisMsg.OtherUnclassifiedExtensionText;
            case "extension:unknown": return AnalysisMsg.UnknownExtensionRawNameText;
            case "extension:none": return AnalysisMsg.NoExtensionText;
        }
        if (After("type:") is { } family) return Color(AnalysisColorDimension.FileType, family);
        if (After("age:") is { } age) return Color(AnalysisColorDimension.ModifiedAge, age);
        if (After("location:") is { } root) return AnalysisMsg.NameWithIdentifierText(location ?? "", AnalysisNames.Display(root, 64));
        if (After("extension:value:") is not { } extension) return null;
        string shown = "." + AnalysisNames.Display(extension.Replace("\\", "\\\\", StringComparison.Ordinal), 200, escapeTrailing: true);
        return shown.EndsWith('…') ? AnalysisMsg.NameWithIdentifierText(shown, identifier) : AnalysisNames.Value(shown);

        string? After([Technical] string prefix) => value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : null;
        static LocalizedText? Color(AnalysisColorDimension dimension, string key) =>
            AnalysisChartColors.Legend(dimension).FirstOrDefault(category => category.Key == key)?.Label;
    }
}

/// <summary>Memory-backed grouping with attribution across ALL captured aliases before filtering.</summary>
public static class AnalysisGrouping
{
    public static AnalysisGroupingProjection Project(AnalysisSnapshot snapshot, AnalysisProjection projection,
        AnalysisGroupingDimension dimension, CancellationToken cancellation = default)
    {
        if (dimension == AnalysisGroupingDimension.FolderHierarchy || !Enum.IsDefined(dimension)) throw new ArgumentOutOfRangeException(nameof(dimension));
        if (snapshot.Identity.SessionId != projection.SessionId || snapshot.Identity.Epoch != projection.Epoch || snapshot.Identity.Revision != projection.Revision)
            throw Fault.New<InvalidOperationException>(AnalysisMsg.GroupingBelongsToAnotherObservationRevisionText);
        var nodes = snapshot.Nodes.ToDictionary(n => n.Id); var objects = snapshot.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        var definitions = new Dictionary<ulong, AnalysisGroupDefinition>();
        foreach (var node in snapshot.Nodes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (node.Kind != AnalysisKind.File || !node.IncludedByPolicy) continue;
            var obj = node.ObjectId is { } id ? objects.GetValueOrDefault(id) : null;
            var definition = AnalysisGroupingRules.Classify(dimension, node, obj, snapshot.Identity, snapshot.Roots);
            definitions.Add(node.Id, definition);
            if (!projection.MatchingNodes.Contains(node.Id)) continue;
            var group = Get(definition, AnalysisGroupKind.Entries); group.Members.Add(node.Id); group.Files = checked(group.Files + 1);
            if (obj?.LogicalLength.IsKnown == true) group.Logical = checked(group.Logical + obj.LogicalLength.Value!.Value);
            else
            {
                var state = obj?.LogicalLength.State ?? MeasurementState.Unsupported;
                if (state == MeasurementState.Known) state = MeasurementState.Unsupported;
                group.LogicalMissing[state] = checked(group.LogicalMissing.GetValueOrDefault(state) + 1);
            }
            // Unique file size retains unverified path evidence separately from asserted chart area.
            if (projection.Metric == AnalysisMetric.UniqueFileSize && obj is { VerifiedIdentity: null, LogicalLength.IsKnown: true })
                group.Unverified = checked(group.Unverified + obj.LogicalLength.Value!.Value);
        }
        foreach (var charge in projection.Charges)
        {
            cancellation.ThrowIfCancellationRequested();
            var group = charge.DirectorySelf ? Get(AnalysisGroupingRules.Directory, AnalysisGroupKind.DirectoryAllocation) : ChargeGroup(charge.Aliases);
            if (charge.DirectorySelf) group.Members.Add(charge.ParentId);
            if (charge.IdentityUnverified) group.Unverified = checked(group.Unverified + charge.Value); else group.Known = checked(group.Known + charge.Value);
            group.Charges.Add(new(charge, group.Definition.Key));
            if (group.Kind == AnalysisGroupKind.SharedAcrossGroups)
                foreach (ulong alias in charge.Aliases) if (projection.MatchingNodes.Contains(alias)) group.Members.Add(alias);
        }
        foreach (var charge in projection.MissingCharges)
        {
            cancellation.ThrowIfCancellationRequested();
            var group = charge.DirectoryId is { } directory ? Get(AnalysisGroupingRules.Directory, AnalysisGroupKind.DirectoryAllocation) : ChargeGroup(charge.Aliases);
            if (charge.DirectoryId is { } owner) group.Members.Add(owner);
            group.Missing[charge.State] = checked(group.Missing.GetValueOrDefault(charge.State) + 1);
            if (group.Kind == AnalysisGroupKind.SharedAcrossGroups)
                foreach (ulong alias in charge.Aliases) if (projection.MatchingNodes.Contains(alias)) group.Members.Add(alias);
        }
        var result = groups.Values.Select(g => new AnalysisGroupSummary(g.Definition, g.Kind,
            new(g.Known, g.Unverified, g.Files, g.Missing.ToImmutableDictionary(), projection.Totals.CompatibleBasis),
            new(g.Logical, g.Files, g.LogicalMissing.ToImmutableDictionary()), g.Members.Order().ToImmutableArray(), g.Charges.ToImmutableArray()))
            .OrderByDescending(g => g.ChartArea(projection.Metric)).ThenBy(g => g.Definition.Key, StringComparer.Ordinal).ToImmutableArray();
        UInt128 known = 0, uncertain = 0; ulong files = 0; var missing = new Dictionary<MeasurementState, ulong>();
        foreach (var group in result)
        {
            cancellation.ThrowIfCancellationRequested();
            known = checked(known + group.Totals.Known); uncertain = checked(uncertain + group.Totals.IdentityUnverified); files = checked(files + group.Totals.MatchingPaths);
            foreach (var entry in group.Totals.Missing) missing[entry.Key] = checked(missing.GetValueOrDefault(entry.Key) + entry.Value);
        }
        if (known != projection.Totals.Known || uncertain != projection.Totals.IdentityUnverified || files != projection.Totals.MatchingPaths ||
            missing.Count != projection.Totals.Missing.Count || missing.Any(p => projection.Totals.Missing.GetValueOrDefault(p.Key) != p.Value))
            throw Fault.New<InvalidDataException>(AnalysisMsg.GroupedAccountingDoesNotMatchCapturedText);
        return new(snapshot.Identity, dimension, projection.Metric, projection.Totals, result) { Taint = AnalysisPrivacy.Join(snapshot.Taint, projection.Taint) };

        Group Get(AnalysisGroupDefinition definition, AnalysisGroupKind kind)
        {
            if (groups.TryGetValue(definition.Key, out var found))
            { if (found.Definition.Value != definition.Value || found.Kind != kind) throw Fault.New<InvalidDataException>(AnalysisMsg.ConflictingGroupKeysText); return found; }
            var created = new Group(definition, kind); groups.Add(definition.Key, created); return created;
        }
        Group ChargeGroup(ImmutableArray<ulong> aliases)
        {
            if (aliases.IsEmpty) throw Fault.New<InvalidDataException>(AnalysisMsg.FileChargeHasNoCapturedAliasesText);
            AnalysisGroupDefinition? first = null; bool shared = false;
            foreach (ulong alias in aliases)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!nodes.ContainsKey(alias) || !definitions.TryGetValue(alias, out var definition)) throw Fault.New<InvalidDataException>(AnalysisMsg.ChargeAliasAbsentExcludedText);
                if (first is null) first = definition;
                else if (first.Value != definition.Value) shared = true;
            }
            return shared ? Get(AnalysisGroupingRules.Shared, AnalysisGroupKind.SharedAcrossGroups) : Get(first!, AnalysisGroupKind.Entries);
        }
    }
    private sealed class Group(AnalysisGroupDefinition definition, AnalysisGroupKind kind)
    {
        internal readonly AnalysisGroupDefinition Definition = definition;
        internal readonly AnalysisGroupKind Kind = kind;
        internal UInt128 Known, Unverified, Logical;
        internal ulong Files;
        internal readonly HashSet<ulong> Members = [];
        internal readonly List<AnalysisGroupedCharge> Charges = [];
        internal readonly Dictionary<MeasurementState, ulong> Missing = [], LogicalMissing = [];
    }
}
