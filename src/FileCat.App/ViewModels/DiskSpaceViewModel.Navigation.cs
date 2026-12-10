using System.Collections.Immutable;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

public sealed record AnalysisBreadcrumb(string Key, string Label);

public sealed partial class DiskSpaceViewModel
{
    private sealed record HierarchyTarget(Guid Session, long Epoch, ulong Path);
    private HierarchyTarget? _hierarchyTarget;
    public Task ShowFocusedInHierarchyAsync()
    {
        if (_disposed || Tree is not { } tree || tree.Items.GetValueOrDefault(Selection.Focus ?? "")?.NodeId is not { } path)
            return Task.CompletedTask;
        _grouping = AnalysisGroupingDimension.FolderHierarchy;
        _hierarchyTarget = new(tree.Snapshot.Identity.SessionId, tree.Snapshot.Identity.Epoch, path);
        return RebuildAsync(true);
    }
    private static string ProjectionScope(AnalysisTree tree, string requested, AnalysisGroupingDimension? previous, HierarchyTarget? target)
    {
        string scope = Requested();
        // M-02: with one captured folder the synthetic "All locations" level would list only that folder; open on it.
        return scope == AnalysisTree.RootKey && SingleRootFolder(tree) is { } folder ? folder : scope;
        string Requested()
        {
            if (tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy && target is not null && HierarchyFocus(tree, target) is not null)
            {
                var node = tree.Snapshot.Nodes.First(node => node.Id == target.Path);
                return node.Kind == AnalysisKind.Directory ? AnalysisTree.Key(node.Id) : node.ParentId == 0 ? AnalysisTree.RootKey : AnalysisTree.Key(node.ParentId);
            }
            if (tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy && target is not null) return AnalysisTree.RootKey;
            if (previous is not null && previous != tree.GroupingDimension || tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && !tree.CanExplore(requested))
                return AnalysisTree.RootKey;
            return requested;
        }
    }

    /// <summary>
    /// M-02: the folder a single-location folder hierarchy opens on; null when there are two or more locations (they keep
    /// "All locations" as their real aggregate), when the location is a file, or for other groupings.
    /// </summary>
    internal static string? SingleRootFolder(AnalysisTree tree)
    {
        if (tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy || tree.Snapshot.Roots.Length != 1) return null;
        return tree.ChildrenOf(AnalysisTree.RootKey) is [{ Kind: AnalysisKind.Directory, NodeId: not null } folder] && tree.CanExplore(folder.Key) ? folder.Key : null;
    }
    private static string? HierarchyFocus(AnalysisTree tree, HierarchyTarget? target) => target is not null &&
        tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy && tree.Snapshot.Identity.SessionId == target.Session && tree.Snapshot.Identity.Epoch == target.Epoch &&
        tree.Snapshot.Nodes.Any(node => node.Id == target.Path) ? AnalysisTree.Key(target.Path) : null;
    public AnalysisTableSort Sort { get; set; } = AnalysisTableSort.ActiveMetric;
    public bool SortDescending { get; set; } = true;
    private TableTree? _orderedRows;
    private CancellationTokenSource? _rowOrderCancel;
    private readonly Func<ImmutableArray<AnalysisTreeItem>, AnalysisTableSort, bool, CancellationToken, AnalysisOrderedRows> _orderRows = AnalysisTableOrder.Apply;
    internal DiskSpaceViewModel(AnalysisSnapshot observations,
        Func<ImmutableArray<AnalysisTreeItem>, AnalysisTableSort, bool, CancellationToken, AnalysisOrderedRows> orderRows) : this(observations)
    { _orderRows = orderRows ?? throw new ArgumentNullException(nameof(orderRows)); }
    public ImmutableArray<AnalysisBreadcrumb> Breadcrumbs
    {
        get
        {
            if (Tree is not { } tree) return [];
            var trail = new Stack<AnalysisBreadcrumb>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            string key = Selection.Scope;
            // M-02: a single folder's trail starts at the folder; "All locations" is shown only for two or more.
            string? single = SingleRootFolder(tree);
            while (seen.Add(key))
            {
                if (trail.Count >= AnalysisLimits.Depth + 1) break;
                trail.Push(new(key, tree.NameOf(key)));
                if (key == AnalysisTree.RootKey || key == single) return trail.ToImmutableArray();
                key = tree.ParentOf(key);
            }
            // Very deep synthetic Other chains retain a root exit and the nearest bounded ancestry.
            trail.Push(new(AnalysisTree.RootKey, tree.NameOf(AnalysisTree.RootKey)));
            return trail.ToImmutableArray();
        }
    }
    public void NavigateToScope(string key)
    {
        if (_disposed || Tree is not { } tree || !Breadcrumbs.Any(part => part.Key == key)) return;
        NavigateRows(key, () => Selection.Navigate(key));
    }

    /// <summary>
    /// I-09: the captured entry a typed location names, as the breadcrumb's path box takes it: a full path under a captured
    /// location ("C:\Data\Projects"), a path from a captured location's name ("Data/Projects"), or one relative to the folder
    /// shown ("Projects/src", "..", "../Photos"). Names compare as their location's file system does (Windows names in any
    /// letter case). Null when no captured folder or entry is there.
    /// </summary>
    internal AnalysisTreeItem? ResolveTypedLocation(string typed)
    {
        if (Tree is not { } tree || string.IsNullOrWhiteSpace(typed)) return null;
        string text = typed.Trim();
        foreach (var root in tree.Snapshot.Roots)
        {
            bool windows = root.NameRules == AnalysisNameRules.Windows;
            var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string locator = WithoutLongPathPrefix(root.DisplayLocator).TrimEnd('/', '\\');
            if (locator.Length == 0 || !text.StartsWith(locator, comparison)) continue;
            string rest = text[locator.Length..];
            if (rest.Length != 0 && rest[0] is not ('/' or '\\')) continue;
            if (RootItem(tree, root.Id) is { } top && Walk(tree, top.Key, rest, windows) is { } found) return found;
        }
        bool anyWindows = tree.Snapshot.Roots.Any(root => root.NameRules == AnalysisNameRules.Windows);
        return Walk(tree, Selection.Scope, text, anyWindows) ?? Walk(tree, AnalysisTree.RootKey, text, anyWindows);

        static AnalysisTreeItem? RootItem(AnalysisTree tree, string rootId) => tree.ChildrenOf(AnalysisTree.RootKey)
            .FirstOrDefault(item => item.NodeId is { } id && tree.Snapshot.Nodes.FirstOrDefault(node => node.Id == id) is { ParentId: 0 } node &&
                node.RootId == rootId);
        static AnalysisTreeItem? Walk(AnalysisTree tree, string from, string path, bool windows)
        {
            string key = from;
            var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (string name in path.Split(windows ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (name == ".") continue;
                if (name == "..") { if (key == AnalysisTree.RootKey) return null; key = tree.ParentOf(key); continue; }
                if (tree.ChildrenOf(key).FirstOrDefault(child => !child.Synthetic && string.Equals(child.Name, name, comparison)) is not { } next) return null;
                key = next.Key;
            }
            return key == AnalysisTree.RootKey ? null : tree.Items.GetValueOrDefault(key);
        }
    }

    /// <summary>I-09: the folder shown as the path box offers it to edit: its captured location's path and the names below it.</summary>
    internal string TypedLocationText()
    {
        if (Tree is not { } tree || Selection.Scope == AnalysisTree.RootKey || !tree.Items.ContainsKey(Selection.Scope)) return "";
        var names = new Stack<string>();
        string key = Selection.Scope;
        for (int depth = 0; depth <= AnalysisLimits.Depth && tree.Items.GetValueOrDefault(key) is { } item; depth++)
        {
            if (item.ParentKey == AnalysisTree.RootKey)
            {
                var node = item.NodeId is { } id ? tree.Snapshot.Nodes.FirstOrDefault(entry => entry.Id == id) : null;
                var root = node is null ? null : tree.Snapshot.Roots.FirstOrDefault(binding => binding.Id == node.RootId);
                if (root is null) return string.Join("/", names.Prepend(item.Name));
                string separator = root.NameRules == AnalysisNameRules.Windows ? "\\" : "/";
                string location = WithoutLongPathPrefix(root.DisplayLocator);
                return names.Count == 0 ? location : location.TrimEnd('/', '\\') + separator + string.Join(separator, names);
            }
            names.Push(item.Name);
            key = item.ParentKey;
        }
        return string.Join("/", names);
    }

    /// <summary>I-09: opens the folder a typed location names, or the folder holding the entry it names with that entry focused.</summary>
    internal bool GoToTypedLocation(string typed)
    {
        if (_disposed || Tree is not { } tree || ResolveTypedLocation(typed) is not { } item) return false;
        if (item.Kind == AnalysisKind.Directory && tree.CanExplore(item.Key))
        {
            if (item.Key != Selection.Scope) NavigateRows(item.Key, () => Selection.Navigate(item.Key));
            return true;
        }
        string parent = item.ParentKey;
        if (parent == Selection.Scope) Focus(item.Key);
        else NavigateRows(parent, () => { Selection.Navigate(parent); SetTableAnchor(item.Key); Selection.SetFocus(item.Key); });
        return true;
    }
}
