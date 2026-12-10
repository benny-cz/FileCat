using System.Collections.Immutable;
using FileCat.App.Services;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

/// <summary>
/// An item of the captured result that the scan could not read (M-04, M-05): its row key, its kind, where it is and the
/// issue recorded for it, whose code says why (I-01).
/// </summary>
public sealed record AnalysisUnreadItem(string Key, AnalysisNode Node, string Path, AnalysisIssue Issue)
{
    public ulong NodeId => Node.Id;
    /// <summary>The name as Disk usage shows names (review round 2, nit c): literal backslashes doubled, raw Unix bytes as such.</summary>
    public string Name => AnalysisNames.DisplayName(Node, 256);
    public bool IsFolder => Node.Kind == AnalysisKind.Directory;
}

/// <summary>Review round 1, #1: why a partial capture is partial whatever scope is viewed.</summary>
public enum AnalysisPartialCapture
{
    /// <summary>The scan was stopped before it listed every queued folder.</summary>
    Stopped,
    /// <summary>The scan failed before it listed every queued folder.</summary>
    Failed,
    /// <summary>A Fast NTFS scan: which folders the volume's records covered is not known.</summary>
    CoverageUnknown,
    /// <summary>A bounded preview of a larger recorded result.</summary>
    Preview,
    /// <summary>Some gaps are tied to no entry, or only some of the capture's issues were kept.</summary>
    Unplaced
}

public sealed partial class DiskSpaceViewModel
{
    /// <summary>The most unread items Coverage details lists; the recipe "Unmeasured and unreadable locations" lists every one.</summary>
    internal const int UnreadItemsShown = 100;
    private (AnalysisTree Tree, ImmutableArray<(string Key, ulong Id)> Folders)? _unreadFolders;

    /// <summary>
    /// M-04: how complete the viewed scope is. <c>Complete</c> describes this scope's own subtree; <c>Here</c> and
    /// <c>Elsewhere</c> count the folders the scan could not read inside it and outside it. <c>Whole</c> names why the
    /// whole capture is partial whatever scope is viewed (<see cref="WholeCapturePartial"/>); then no scope is complete.
    /// </summary>
    internal (bool Complete, int Here, int Elsewhere, AnalysisPartialCapture? Whole) ScopeCoverage()
    {
        if (Tree is not { } tree) return (true, 0, 0, null);
        string scope = Selection.Scope;
        var whole = WholeCapturePartial(tree.Snapshot);
        bool complete = whole is null && (scope == AnalysisTree.RootKey
            ? tree.Snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy
            : tree.Items.GetValueOrDefault(scope) is { NamespaceIncomplete: false });
        var unread = UnreadFolders(tree);
        int here = unread.Count(folder => scope == AnalysisTree.RootKey || IsWithin(tree, folder.Key, scope));
        return (complete, here, unread.Length - here, whole);
    }

    /// <summary>Whether a scan's progress said its preview holds only part of what it read (an indexed scan's bounded preview).</summary>
    private bool _previewLimited;

    /// <summary>
    /// Review round 1, #1: why a partial capture is partial everywhere rather than in the entries its issues name. A scope
    /// is complete when every entry in it was read, but only if every gap of the capture is an entry's: one that stopped or
    /// failed left queued folders unlisted without an issue each; Fast NTFS reads the volume's records, so which folders
    /// it covered is not known; a bounded preview shows only part of what was read; and an issue tied to no entry, or a
    /// capture that kept only some of its issues, leaves gaps that cannot be placed. Null when the capture is complete or
    /// its every gap is an entry's.
    /// </summary>
    internal AnalysisPartialCapture? WholeCapturePartial(AnalysisSnapshot snapshot)
    {
        if (snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy) return null;
        if (_previewLimited && (IsIndexedRuntimePreview || _capturedPreviewNotice is not null)) return AnalysisPartialCapture.Preview;
        if (snapshot.Phase == AnalysisPhase.Failed) return AnalysisPartialCapture.Failed;
        if (snapshot.Phase != AnalysisPhase.Finished) return AnalysisPartialCapture.Stopped;
        if (snapshot.CoverageDetails?.Qualification is { EnumerationKnown: false }) return AnalysisPartialCapture.CoverageUnknown;
        ulong recorded = snapshot.IssueTotals.Values.Aggregate(0UL, (sum, count) => checked(sum + count));
        if (snapshot.CoverageDetails is { EnumerationPending: > 0 } || recorded > (ulong)snapshot.Issues.Length ||
            snapshot.Issues.Any(issue => issue.NodeId is null && issue.State != MeasurementState.Excluded))
            return AnalysisPartialCapture.Unplaced;
        return null;
    }

    /// <summary>The folders whose listing failed, once each; kept per published tree, since every refresh asks.</summary>
    private ImmutableArray<(string Key, ulong Id)> UnreadFolders(AnalysisTree tree)
    {
        if (_unreadFolders is { } cached && ReferenceEquals(cached.Tree, tree)) return cached.Folders;
        var folders = ImmutableArray.CreateBuilder<(string, ulong)>(); var seen = new HashSet<ulong>();
        foreach (var issue in tree.Snapshot.Issues)
        {
            if (issue.NodeId is not { } id || issue.State != MeasurementState.Failed || AnalysisCoverage.BoundaryKind(issue.Code) is not null || !seen.Add(id)) continue;
            string key = AnalysisTree.Key(id);
            if (tree.Items.GetValueOrDefault(key) is { Kind: AnalysisKind.Directory }) folders.Add((key, id));
        }
        _unreadFolders = (tree, folders.ToImmutable());
        return _unreadFolders.Value.Folders;
    }

    /// <summary>Runs where the unread items are gathered, for tests (review round 1, #9: off the UI thread).</summary>
    internal Action? UnreadItemsProbe { get; set; }

    /// <summary>
    /// M-05: the items the scan could not read or measure, with their paths: the qualifying issues of the recipe
    /// "Unmeasured and unreadable locations", one row per item (its first issue), folders first. At most
    /// <see cref="UnreadItemsShown"/> are returned; <c>Total</c> counts them all. Gathered off the UI thread (review round 1,
    /// #9): a grouped table reads the nodes from the snapshot, and only the items' own ancestor chains.
    /// </summary>
    internal Task<(ImmutableArray<AnalysisUnreadItem> Items, int Total)> UnreadItemsAsync(CancellationToken cancellation = default)
    {
        if (Tree is not { } tree) return Task.FromResult<(ImmutableArray<AnalysisUnreadItem>, int)>(([], 0));
        var probe = UnreadItemsProbe;
        return Task.Run(() => { probe?.Invoke(); return UnreadItems(tree, cancellation); }, cancellation);
    }

    private static (ImmutableArray<AnalysisUnreadItem> Items, int Total) UnreadItems(AnalysisTree tree, CancellationToken cancellation)
    {
        int total = 0;
        var snapshot = tree.Snapshot;
        var first = new Dictionary<ulong, AnalysisIssue>();
        foreach (var issue in snapshot.Issues)
            if (issue.NodeId is { } id && AnalysisRecipePreviews.QualifyingIssue(issue) && AnalysisCoverage.BoundaryKind(issue.Code) is null)
                first.TryAdd(id, issue);
        if (first.Count == 0) return ([], 0);
        // The folder table holds every captured node; a grouped table may not, so it reads the snapshot instead: the items
        // and their ancestors only. Parents come before their children in a snapshot, so one pass from the end finds each
        // node before its parent, which it then asks for.
        Dictionary<ulong, AnalysisNode>? nodes = null;
        if (tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy)
        {
            var wanted = new HashSet<ulong>(first.Keys); nodes = [];
            for (int at = snapshot.Nodes.Length - 1; at >= 0; at--)
            {
                if ((at & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                var node = snapshot.Nodes[at];
                if (!wanted.Contains(node.Id)) continue;
                nodes[node.Id] = node;
                if (node.ParentId != 0) wanted.Add(node.ParentId);
            }
        }
        AnalysisNode? Node(ulong id) => nodes is null ? tree.Items.GetValueOrDefault(AnalysisTree.Key(id))?.CapturedNode : nodes.GetValueOrDefault(id);
        var rows = new List<AnalysisUnreadItem>();
        foreach (var (id, issue) in first)
        {
            if (Node(id) is not { Kind: AnalysisKind.Directory or AnalysisKind.File } node) continue;
            total++;
            var root = snapshot.Roots.First(binding => binding.Id == node.RootId);
            var (path, refusal) = AnalysisClipboardPath.Format(root, Ancestry(node, Node));
            rows.Add(new(AnalysisTree.Key(id), node,
                path is not null ? WithoutLongPathPrefix(AnalysisNames.DisplayPath(path, root.NameRules)) : AnalysisNames.DisplayName(node, 256) + " · " + refusal, issue));
        }
        return ([.. rows.OrderBy(row => row.IsFolder ? 0 : 1).ThenBy(row => row.Path, StringComparer.CurrentCultureIgnoreCase).Take(UnreadItemsShown)], total);
    }

    private static IEnumerable<AnalysisClipboardPath.Part> Ancestry(AnalysisNode node, Func<ulong, AnalysisNode?> lookup)
    {
        var current = node;
        for (int depth = 0; depth <= AnalysisLimits.Depth + 1; depth++)
        {
            yield return new(current.Name, current.NameEncoding, current.RawName, current.ParentId == 0);
            if (current.ParentId == 0 || lookup(current.ParentId) is not { } parent) yield break;
            current = parent;
        }
    }

    /// <summary>
    /// M-05: shows an entry in the folder table: opens the folder that holds it and focuses it there. A captured folder
    /// that is itself the top of the table opens on its own contents.
    /// </summary>
    public bool ShowInResults(string key)
    {
        if (_disposed || Tree is not { GroupingDimension: AnalysisGroupingDimension.FolderHierarchy } tree || !tree.Items.ContainsKey(key)) return false;
        string parent = tree.ParentOf(key);
        if (key == SingleRootFolder(tree)) parent = key;
        else Focus(key);
        if (parent != Selection.Scope) NavigateRows(parent, () => Selection.Navigate(parent));
        return true;
    }

    private static bool IsWithin(AnalysisTree tree, string key, string scope)
    {
        for (int depth = 0; depth <= AnalysisLimits.Depth + 1; depth++)
        {
            if (key == scope) return true;
            if (key == AnalysisTree.RootKey) return false;
            key = tree.ParentOf(key);
        }
        return false;
    }
}
