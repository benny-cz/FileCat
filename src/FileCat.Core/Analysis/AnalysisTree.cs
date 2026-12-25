using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public sealed record AnalysisTreeItem([Technical] string Key, string ParentKey, string Name, ulong? NodeId, AnalysisKind Kind,
    bool Synthetic, bool Visible, UInt128 Value, UInt128 LogicalSize, ulong Files, bool Unknown,
    bool SharedElsewhere, [Technical] string Family, ImmutableArray<string> Children, ImmutableArray<ulong> Members)
{
    /// <summary>A row of FileCat's own, which stands for several entries.</summary>
    public AnalysisTreeItem([Technical] string key, string parentKey, LocalizedText title, ulong? nodeId, AnalysisKind kind,
        bool synthetic, bool visible, UInt128 value, UInt128 logicalSize, ulong files, bool unknown,
        bool sharedElsewhere, [Technical] string family, ImmutableArray<string> children, ImmutableArray<ulong> members)
        : this(key, parentKey, "", nodeId, kind, synthetic, visible, value, logicalSize, files, unknown, sharedElsewhere, family, children, members) => Title = title;
    /// <summary>The name of a captured entry as it is shown, or the title of a row of FileCat's own in the language of the interface.</summary>
    public string Name { get => Title is null ? field : AnalysisNames.Shown(Title); init; } = Name;
    /// <summary>What a row of FileCat's own is called; null for a captured entry.</summary>
    public LocalizedText? Title { get; init; }
    public UInt128 IdentityUnverified { get; init; }
    public MeasurementState MetadataState { get; init; } = MeasurementState.Known;
    public bool IncludedByPolicy { get; init; } = true;
    public bool LogicalUnknown { get; init; }
    public LocalizedText? NameEvidence { get; init; }
    public AnalysisChange? ComparisonChange { get; init; }
    public DateTimeOffset? ModifiedUtc { get; init; }
    public ulong ModifiedPrecisionTicks { get; init; }
    public int? CapturedDepth { get; init; }
    public AnalysisGroupDefinition? GroupDefinition { get; init; }
    public AnalysisGroupingDimension GroupingDimension { get; init; }
    public LocalizedText? ChargeLocation { get; init; }
    public bool IsFilterContext { get; init; }
    public AnalysisLogicalTotals? ReferenceLogical { get; init; }
    public bool NamespaceIncomplete { get; init; }
    internal AnalysisTotals? ReportTotals { get; init; }
    internal AnalysisLogicalTotals? ReportLogical { get; init; }
    internal bool ReportAccountingReference { get; init; }
    // Only the bounded-memory tree references its already owned path observation.
    // Indexed chart rows do not retain raw observations or full ordering names.
    internal AnalysisNode? CapturedNode { get; init; }
    internal string? CapturedOrderName => CapturedNode?.Name;
    // Known namespace metadata for these entries is not a measured zero for their targets.
    public bool IsNonFileLeaf => !Synthetic && (Kind is AnalysisKind.Link or AnalysisKind.Special);
}

/// <summary>One exact hierarchy shared by charts, the ranked table and navigation. Geometry never computes accounting.</summary>
public sealed partial class AnalysisTree : IAnalysisChartData
{
    [Technical]
    public const string RootKey = "scope";
    public AnalysisSnapshot Snapshot { get; }
    public DateTimeOffset ObservedUtc => Snapshot.Identity.ObservedUtc;
    public AnalysisProjection Projection { get; }
    public AnalysisMetric Metric => Projection.Metric;
    public bool FilterApplied { get; }
    public AnalysisGroupingDimension GroupingDimension { get; private init; }
    public ImmutableDictionary<string, AnalysisGroupSummary> Groups { get; private init; } = ImmutableDictionary<string, AnalysisGroupSummary>.Empty;
    public LocalizedText ComponentCoverageDescription { get; }
    public ulong BoundaryCount { get; }
    public ImmutableDictionary<string, AnalysisTreeItem> Items { get; }
    private ImmutableHashSet<ulong>? FilterVisible { get; init; }
    private readonly ConcurrentDictionary<string, ImmutableArray<AnalysisTreeItem>> _children = new(StringComparer.Ordinal);
    private AnalysisTree(AnalysisSnapshot snapshot, AnalysisProjection projection, ImmutableDictionary<string, AnalysisTreeItem> items, bool filterApplied)
    { Snapshot = snapshot; Projection = projection; Items = items; FilterApplied = filterApplied;
        ComponentCoverageDescription = AnalysisComponents.Describe(snapshot);
        BoundaryCount = snapshot.CoverageDetails?.Boundaries ?? AnalysisCoverage.Create(snapshot).Boundaries; }
    [return: Technical]
    public static string Key(ulong id) => "n:" + id.ToString(CultureInfo.InvariantCulture);
    [return: Technical]
    public static string OtherKey(string parent, int skipped) => skipped > 0 ? "other:" + skipped.ToString(CultureInfo.InvariantCulture) + ":" + parent : throw new ArgumentOutOfRangeException(nameof(skipped));
    internal static bool Other(string key, out int skipped, out string parent)
    {
        skipped = 0; parent = "";
        if (!key.StartsWith("other:", StringComparison.Ordinal)) return false;
        int end = key.IndexOf(':', 6);
        if (end < 0 || !int.TryParse(key.AsSpan(6, end - 6), NumberStyles.None, CultureInfo.InvariantCulture, out skipped) || skipped <= 0)
            throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidDisplayAggregationKeyText);
        parent = key[(end + 1)..]; return true;
    }
    public string ParentOf(string key) => Other(key, out _, out string parent) ? parent : Items.GetValueOrDefault(key)?.ParentKey ?? RootKey;
    public string NameOf(string key) => AnalysisNames.Shown(TitleOf(key));
    /// <summary>What the row is called, for a text that a report writes in its own language.</summary>
    internal LocalizedText TitleOf(string key) => key.StartsWith("other:", StringComparison.Ordinal) ? AnalysisMsg.OtherSmallItemsText
        : Items.GetValueOrDefault(key) is not { } item ? AnalysisMsg.ScopeAnalysisText : item.Title ?? AnalysisNames.Value(item.Name);
    internal static LocalizedText BucketTitle(bool directory) => directory ? AnalysisMsg.DirectoryAllocationText : AnalysisMsg.SharedHardLinkedFilesText;
    public ImmutableArray<AnalysisTreeItem> ChildrenOf(string key)
    {
        if (_children.TryGetValue(key, out var cached)) return cached;
        string originalKey = key; int skip = 0;
        while (Other(key, out int skipped, out string parentKey)) { skip = checked(skip + skipped); key = parentKey; }
        if (skip > 0) return ChildrenOf(key).Skip(skip).ToImmutableArray();
        if (!Items.TryGetValue(key, out var parent)) return [];
        var result = GroupingDimension == AnalysisGroupingDimension.FolderHierarchy && parent.Members.Length > 0 ? parent.Members.Select(id => Items[Key(id)]).Where(n => n.Visible).ToImmutableArray() : parent.Children.Select(k => Items[k]).Where(n => n.Visible)
            .OrderBy(n => n.Unknown && n.Value == 0).ThenByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).ToImmutableArray();
        if (_children.Count < 512) _children.TryAdd(originalKey, result);
        return result;
    }
    public UInt128 ScopeValue(string key)
    {
        if (Items.TryGetValue(key, out var item)) return item.Value;
        UInt128 total = 0; foreach (var child in ChildrenOf(key)) total = checked(total + child.Value); return total;
    }
    public bool CanExplore(string key)
    {
        int depth = 0;
        while (Other(key, out _, out string parent))
        { if (++depth > AnalysisLimits.Depth + 1) throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidGroupedNavigationDepthText); key = parent; }
        if (key == RootKey) return true;
        return Items.TryGetValue(key, out var item) && (GroupingDimension == AnalysisGroupingDimension.FolderHierarchy
            ? item.Kind == AnalysisKind.Directory || item.Members.Length > 0 : item.GroupDefinition is not null);
    }
    public ImmutableArray<ulong> CaptureMembers(string key, bool matchingOnly = true)
    {
        var result = ImmutableArray.CreateBuilder<ulong>(); var unique = new HashSet<ulong>(); var pending = new Stack<string>(); pending.Push(key);
        while (pending.TryPop(out string? current))
        {
            if (current.StartsWith("other:", StringComparison.Ordinal)) { foreach (var child in ChildrenOf(current)) pending.Push(child.Key); continue; }
            if (!Items.TryGetValue(current, out var item)) continue;
            if (GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && item.Members.Length > AnalysisLimits.ReviewPaths)
                throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionPathsText(AnalysisLimits.ReviewPaths));
            if (item.NodeId is { } id && (!matchingOnly || item.Visible &&
                (GroupingDimension != AnalysisGroupingDimension.FolderHierarchy || (FilterApplied ? Projection.MatchingNodes.Contains(id) : item.Kind != AnalysisKind.File || Projection.MatchingNodes.Contains(id)))))
            { Capture(id); }
            foreach (ulong member in item.Members)
                if (!matchingOnly || (GroupingDimension != AnalysisGroupingDimension.FolderHierarchy ? Items.GetValueOrDefault(Key(member))?.Visible == true : Projection.MatchingNodes.Contains(member))) Capture(member);
            foreach (string child in item.Children) if (!matchingOnly || Items[child].Visible) pending.Push(child);
            if (result.Count > AnalysisLimits.ReviewPaths) throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionPathsText(AnalysisLimits.ReviewPaths));
        }
        return result.ToImmutable();
        void Capture(ulong id)
        {
            if (!unique.Add(id)) return;
            if (result.Count == AnalysisLimits.ReviewPaths) throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionPathsText(AnalysisLimits.ReviewPaths));
            result.Add(id);
        }
    }
    public static AnalysisTree Build(AnalysisSnapshot snapshot, AnalysisProjection projection, bool filterApplied, CancellationToken cancellation = default,
        Func<AnalysisNode, bool>? namespaceVisible = null, bool retainReportStatistics = false)
    {
        if (snapshot.Identity.SessionId != projection.SessionId || snapshot.Identity.Epoch != projection.Epoch || snapshot.Identity.Revision != projection.Revision)
            throw Fault.New<InvalidOperationException>(AnalysisMsg.ProjectionBelongsToAnotherObservationRevisionText);
        var objects = snapshot.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var facts = snapshot.Facts.Where(f => f.ObjectId is not null).ToLookup(f => f.ObjectId!, StringComparer.Ordinal);
        var incomplete = snapshot.Issues.Where(i => i.NodeId.HasValue && i.State != MeasurementState.Excluded).Select(i => i.NodeId!.Value).ToHashSet();
        var map = new Dictionary<string, Builder>(StringComparer.Ordinal) { [RootKey] = new(RootKey, "", "", null, AnalysisKind.Directory, true, true, "folder") { Title = AnalysisMsg.AllLocationsText } };
        var order = new List<string> { RootKey };
        int count = 0;
        foreach (var node in snapshot.Nodes)
        {
            if ((count++ & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            string key = Key(node.Id), parent = node.ParentId == 0 ? RootKey : Key(node.ParentId);
            if (!map.TryGetValue(parent, out var parentItem)) throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidAnalysisHierarchyText);
            bool matching = projection.MatchingNodes.Contains(node.Id);
            var item = new Builder(key, parent, AnalysisNames.DisplayName(node), node.Id, node.Kind, false,
                !filterApplied || matching || projection.AliasContextNodes.Contains(node.Id) || node.Kind == AnalysisKind.Directory && node.IncludedByPolicy && namespaceVisible?.Invoke(node) == true,
                node.Kind == AnalysisKind.Directory ? "folder" : AnalysisClassification.Family(node.Name));
            item.MetadataState = node.MetadataState; item.IncludedByPolicy = node.IncludedByPolicy;
            item.CapturedNode = node;
            item.FilterContext = projection.AliasContextNodes.Contains(node.Id) && !matching;
            item.SharedElsewhere = item.FilterContext;
            item.ModifiedUtc = node.Times?.ModifiedUtc; item.ModifiedPrecisionTicks = node.Times?.ModifiedPrecisionTicks ?? 0;
            if (node.Times is null && node.ObjectId is { } objectKey && objects.TryGetValue(objectKey, out var observedObject))
            { item.ModifiedUtc = observedObject.ModifiedUtc; item.ModifiedPrecisionTicks = observedObject.ModifiedPrecisionTicks; }
            item.NameEvidence = AnalysisNames.NameEvidence(node);
            bool namespaceUnknown = incomplete.Contains(node.Id) || node.IncludedByPolicy && node.MetadataState != MeasurementState.Known;
            item.NamespaceUnknown = namespaceUnknown;
            item.Unknown = namespaceUnknown || projection.UnmeasuredStates.ContainsKey(node.Id);
            item.LogicalUnknown = node.IncludedByPolicy && (node.Kind == AnalysisKind.Unknown || node.Kind == AnalysisKind.Directory && namespaceUnknown);
            if (node.Kind == AnalysisKind.File && matching)
            {
                item.Files = 1;
                var obj = node.ObjectId is { } id ? objects.GetValueOrDefault(id) : null;
                item.PathLogical = obj?.LogicalLength ?? AnalysisMeasurement.Missing(MeasurementState.Unsupported);
                if (obj?.LogicalLength.IsKnown == true) item.Logical = obj.LogicalLength.Value!.Value;
                else item.LogicalUnknown = true;
                if (retainReportStatistics && !item.PathLogical.Value.IsKnown) item.AddLogicalMissing(item.PathLogical.Value.State, 1);
                item.Unknown |= !projection.Totals.CompatibleBasis || projection.UnmeasuredStates.ContainsKey(node.Id) || projection.Metric switch
                {
                    AnalysisMetric.Files => false,
                    AnalysisMetric.OnDisk => obj is null || !facts[obj.Id].Any() || facts[obj.Id].Any(f => !f.Measurement.IsKnown),
                    AnalysisMetric.UniqueFileSize => obj?.VerifiedIdentity is null || !obj.LogicalLength.IsKnown,
                    _ => obj?.LogicalLength.IsKnown != true
                };
            }
            map.Add(key, item); parentItem.Children.Add(key); order.Add(key);
        }
        foreach (var charge in projection.Charges.Concat(projection.UnverifiedCharges))
        {
            cancellation.ThrowIfCancellationRequested();
            bool unverifiedUnique = projection.Metric == AnalysisMetric.UniqueFileSize && charge.IdentityUnverified;
            string parent = charge.ParentId == 0 ? RootKey : Key(charge.ParentId);
            if (!map.ContainsKey(parent)) throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidChargeParentText);
            if (!charge.Shared && !charge.DirectorySelf && charge.Aliases.Length == 1)
            {
                var item = map[Key(charge.Aliases[0])]; if (!unverifiedUnique) item.Value = checked(item.Value + charge.Value);
                if (charge.IdentityUnverified) item.Unverified = checked(item.Unverified + charge.Value);
                item.Unknown |= unverifiedUnique;
                item.Visible = true; continue;
            }
            // l10n: technical (keys of tree items)
            string key = (charge.DirectorySelf ? "directory:" : "shared:") + parent;
            if (!map.TryGetValue(key, out var bucket))
            {
                bucket = new(key, parent, "", null, AnalysisKind.Special, true, true, charge.DirectorySelf ? "directory-allocation" : "shared")
                    { Title = BucketTitle(charge.DirectorySelf), PathMemberStatistics = !charge.DirectorySelf };
                map.Add(key, bucket); map[parent].Children.Add(key); order.Add(key);
            }
            if (!unverifiedUnique) bucket.Value = checked(bucket.Value + charge.Value);
            bucket.Unknown |= unverifiedUnique;
            if (charge.IdentityUnverified) bucket.Unverified = checked(bucket.Unverified + charge.Value);
            foreach (ulong alias in charge.Aliases)
            {
                bucket.Members.Add(alias);
                if (map.TryGetValue(Key(alias), out var aliasItem))
                {
                    aliasItem.SharedElsewhere = true;
                    if (!charge.DirectorySelf && !projection.MatchingNodes.Contains(alias))
                    { aliasItem.Visible = true; aliasItem.FilterContext = true; }
                }
            }
        }
        Dictionary<ulong, AnalysisNode>? capturedNodes = null;
        foreach (var missing in projection.MissingCharges)
        {
            cancellation.ThrowIfCancellationRequested();
            if (retainReportStatistics && missing.DirectoryId is null && missing.Aliases.Length == 1)
                map[Key(missing.Aliases[0])].AddMissing(missing.State, 1);
            if (missing.DirectoryId is not null || missing.Aliases.Length >= 2)
            {
                ulong owner;
                if (missing.DirectoryId is { } directory) owner = directory;
                else
                {
                    capturedNodes ??= snapshot.Nodes.ToDictionary(node => node.Id);
                    owner = AnalysisAggregate.CommonParent(missing.Aliases.Select(id => capturedNodes[id]).ToList(), capturedNodes);
                }
                string parent = owner == 0 ? RootKey : Key(owner);
                // l10n: technical (keys of tree items)
                string key = (missing.DirectoryId is not null ? "directory:" : "shared:") + parent;
                if (!map.TryGetValue(key, out var bucket))
                {
                    bucket = new(key, parent, "", null, AnalysisKind.Special, true, true, missing.DirectoryId is not null ? "directory-allocation" : "shared")
                        { Title = BucketTitle(missing.DirectoryId is not null), PathMemberStatistics = missing.DirectoryId is null };
                    map.Add(key, bucket); map[parent].Children.Add(key); order.Add(key);
                }
                bucket.Unknown = true; foreach (ulong alias in missing.Aliases) bucket.Members.Add(alias);
                if (retainReportStatistics) bucket.AddMissing(missing.State, 1);
            }
            if (missing.DirectoryId is not null || missing.Aliases.Length < 2) continue;
            foreach (ulong alias in missing.Aliases)
                if (map.TryGetValue(Key(alias), out var item))
                {
                    item.SharedElsewhere = true;
                    if (!projection.MatchingNodes.Contains(alias)) { item.Visible = true; item.FilterContext = true; }
                }
        }
        // Charge buckets were appended after real children. Folding in reverse parent-before-child order preserves additivity.
        foreach (string key in order.AsEnumerable().Reverse())
        {
            var item = map[key];
            if (item.Parent.Length == 0) continue;
            var parent = map[item.Parent];
            parent.Value = checked(parent.Value + item.Value); parent.Logical = checked(parent.Logical + item.Logical); parent.Files = checked(parent.Files + item.Files);
            parent.Unverified = checked(parent.Unverified + item.Unverified);
            parent.Unknown |= item.Unknown; parent.SharedElsewhere |= item.SharedElsewhere; parent.Visible |= item.Visible;
            parent.LogicalUnknown |= item.LogicalUnknown;
            parent.NamespaceUnknown |= item.NamespaceUnknown;
            if (retainReportStatistics)
            {
                if (item.Missing is not null) foreach (var pair in item.Missing) parent.AddMissing(pair.Key, pair.Value);
                if (item.LogicalMissing is not null) foreach (var pair in item.LogicalMissing) parent.AddLogicalMissing(pair.Key, pair.Value);
            }
        }
        // These are references to real namespace paths, which already contributed
        // their logical bytes/counts. Keep descriptive statistics separate so chart
        // remainders and later folds cannot count the same paths twice.
        foreach (var bucket in map.Values.Where(i => i.PathMemberStatistics && i.Members.Count > 0))
            foreach (ulong member in bucket.Members)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!projection.MatchingNodes.Contains(member) || !map.TryGetValue(Key(member), out var item) || item.Files == 0) continue;
                (bucket.ReferenceLogical ??= new()).Add(item.PathLogical ?? AnalysisMeasurement.Missing(MeasurementState.Unsupported));
                bucket.LogicalUnknown |= item.LogicalUnknown;
            }
        return new(snapshot, projection, map.ToImmutableDictionary(p => p.Key, p => p.Value.Freeze(retainReportStatistics, projection), StringComparer.Ordinal), filterApplied);
    }
    private sealed class Builder(string key, string parent, string name, ulong? node, AnalysisKind kind, bool synthetic, bool visible, [Technical] string family)
    {
        public readonly string Parent = parent;
        public UInt128 Value, Logical, Unverified;
        public ulong Files;
        public bool Unknown, SharedElsewhere, FilterContext, Visible = visible, NamespaceUnknown;
        public MeasurementState MetadataState = MeasurementState.Known;
        public bool IncludedByPolicy = true;
        public bool LogicalUnknown;
        public bool PathMemberStatistics;
        public AnalysisMeasurement? PathLogical;
        public AnalysisPathStatistics? ReferenceLogical;
        public LocalizedText? Title;
        public LocalizedText? NameEvidence;
        public AnalysisNode? CapturedNode;
        public DateTimeOffset? ModifiedUtc;
        public ulong ModifiedPrecisionTicks;
        public List<string> Children = [];
        public HashSet<ulong> Members = [];
        public Dictionary<MeasurementState, ulong>? Missing, LogicalMissing;
        public void AddMissing(MeasurementState state, ulong count)
        { Missing ??= []; Missing[state] = checked(Missing.GetValueOrDefault(state) + count); }
        public void AddLogicalMissing(MeasurementState state, ulong count)
        { LogicalMissing ??= []; LogicalMissing[state] = checked(LogicalMissing.GetValueOrDefault(state) + count); }
        public AnalysisTreeItem Freeze(bool report, AnalysisProjection projection) => new(key, Parent, name, node, kind, synthetic, Visible, Value, Logical, Files, Unknown,
            SharedElsewhere, family, Children.ToImmutableArray(), Members.Order().ToImmutableArray())
            { Title = Title, IdentityUnverified = Unverified, MetadataState = MetadataState, IncludedByPolicy = IncludedByPolicy, IsFilterContext = FilterContext,
                LogicalUnknown = LogicalUnknown, ReferenceLogical = ReferenceLogical?.Export(), NameEvidence = NameEvidence, CapturedNode = CapturedNode,
                ModifiedUtc = ModifiedUtc, ModifiedPrecisionTicks = ModifiedPrecisionTicks,
                ReportTotals = report ? new(projection.Metric == AnalysisMetric.UniqueFileSize ? Value : checked(Value - Unverified), Unverified, Files,
                    Missing?.ToImmutableDictionary() ?? ImmutableDictionary<MeasurementState, ulong>.Empty, projection.Totals.CompatibleBasis) : null,
                ReportLogical = report ? new(Logical, Files, LogicalMissing?.ToImmutableDictionary() ?? ImmutableDictionary<MeasurementState, ulong>.Empty) : null,
                NamespaceIncomplete = NamespaceUnknown };
    }
}
