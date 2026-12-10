using System.Collections.Immutable;
using System.Runtime.InteropServices;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

/// <summary>
/// I-03: one row's place in the tree table: its depth below the scope (0 for the scope's own entries), whether it opens and
/// is open, its share of its parent in tenths of a percent, and its position among its siblings.
/// </summary>
public readonly record struct AnalysisTableRow(int Depth, bool Expandable, bool Expanded, int? Share, int Position, int Siblings);

/// <summary>
/// I-03: the table is a tree, as in TreeSize. It lists the scope's entries, and under each open folder that folder's
/// entries, every level in the table's order, so children stay under their parent and sort within it. A level is ordered
/// off the UI thread; opening or closing a folder whose rows are already ordered only rebuilds the list of shown rows.
/// </summary>
public sealed partial class DiskSpaceViewModel
{
    private ImmutableHashSet<string> _expanded = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private bool _completingTable;
    private CancellationTokenSource? _tableCancel;

    /// <summary>
    /// The UI thread's part of the last folder opened in the background: joining its ordered rows into the shown ones and
    /// refreshing the view. It does not grow with the folder's size beyond copying references (I-03's scale check).
    /// </summary>
    internal TimeSpan LastTableJoin { get; private set; }

    /// <summary>The row's place in the tree table, or null when the table does not show it.</summary>
    public AnalysisTableRow? TableRow(AnalysisTreeItem item) => _orderedRows?.Row(item);

    /// <summary>Whether a folder row is open, its rows shown or still being ordered.</summary>
    public bool IsExpanded(string key) => _expanded.Contains(key);

    /// <summary>The first row under an open folder, once its rows are shown.</summary>
    public AnalysisTreeItem? FirstTableChild(string key) => _orderedRows?.FirstChild(key);

    /// <summary>The open folder a row is shown under; null for the scope's own entries.</summary>
    public AnalysisTreeItem? TableParent(AnalysisTreeItem item) => _orderedRows?.Parent(item);

    /// <summary>
    /// I-03: opens or closes a folder row. Closing a folder also closes the folders opened inside it, and a focused row
    /// inside it gives the focus to the folder, as Left does (review round 1, #11): the inspector, the entry menu and the
    /// cleanup review never act on a row the table no longer shows.
    /// </summary>
    public void SetExpanded(string key, bool expanded)
    {
        if (_disposed || _orderedRows is not { } table || table.Tree.Items.GetValueOrDefault(key) is not { } item ||
            table.Row(item) is not { Expandable: true } || _expanded.Contains(key) == expanded) return;
        _expanded = expanded ? _expanded.Add(key) : WithoutBranch(table.Tree, _expanded, key);
        if (!expanded && Selection.Focus is { } focus && focus != key && IsWithin(table.Tree, focus, key))
        { SetTableAnchor(key); Selection.SetFocus(key); }
        ReshapeTable();
    }

    /// <summary>
    /// I-03: shows an entry below the table's top level in its row: opens the folders that hold it, down from the scope,
    /// and focuses it. False when it is not inside the scope or a folder on the way cannot open.
    /// </summary>
    public bool RevealInTable(string key)
    {
        if (_disposed || _orderedRows is not { } table || table.Tree is not { } tree || !tree.Items.ContainsKey(key)) return false;
        var folders = new List<string>(); string current = key;
        for (int depth = 0; ; depth++)
        {
            if (depth > AnalysisLimits.Depth + 1) return false;
            string parent = tree.ParentOf(current);
            if (parent == table.Scope) break;
            if (parent == AnalysisTree.RootKey || !tree.Items.TryGetValue(parent, out var folder) || !OpensInTable(tree, folder)) return false;
            folders.Add(parent); current = parent;
        }
        if (folders.Count > 0 && !OpensWithin(tree, table.Scope)) return false;
        var expanded = _expanded.Union(folders);
        // The chart's arrows move among deep siblings whose folders are open already: only the focus changes then.
        bool opened = expanded.Count != _expanded.Count;
        _expanded = expanded;
        Focus(key);
        if (opened) ReshapeTable();
        return true;
    }

    /// <summary>Whether a row opens in the tree table: a real folder in the folder hierarchy, a group in a grouped view.</summary>
    internal static bool OpensInTable(AnalysisTree tree, AnalysisTreeItem item)
    {
        bool opens = tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy
            ? item.Kind == AnalysisKind.Directory && !item.Synthetic && item.NodeId is not null
            : item.GroupDefinition is not null;
        if (!opens) return false;
        foreach (string child in item.Children) if (tree.Items.TryGetValue(child, out var entry) && entry.Visible) return true;
        return false;
    }

    /// <summary>
    /// The entries of an accounting group of shared or directory allocation refer to paths listed in their own folders,
    /// so inside such a scope nothing opens: no entry is ever listed twice.
    /// </summary>
    private static bool OpensWithin(AnalysisTree tree, string scope) => tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy ||
        tree.Items.GetValueOrDefault(scope) is not { Synthetic: true, Members.Length: > 0 };

    private static ImmutableHashSet<string> WithoutBranch(AnalysisTree tree, ImmutableHashSet<string> expanded, string key)
    {
        var result = expanded.Remove(key);
        foreach (string open in expanded)
        {
            string current = open;
            for (int depth = 0; depth <= AnalysisLimits.Depth + 1 && current != AnalysisTree.RootKey; depth++)
            {
                current = tree.ParentOf(current);
                if (current == key) { result = result.Remove(open); break; }
            }
        }
        return result;
    }

    /// <summary>Clears the open folders when the grouping changes: the rows of another grouping are other entries.</summary>
    private void ForgetExpanded() => _expanded = _expanded.Clear();

    /// <summary>Orders the scope's rows and those of every open folder shown under them, off the UI thread.</summary>
    private TableTree BuildTable(AnalysisTree tree, string scope, ImmutableHashSet<string> expanded, AnalysisTableSort sort, bool descending, CancellationToken token)
    {
        var levels = OrderLevels(tree, scope, [scope], new HashSet<string>(StringComparer.Ordinal), expanded, sort, descending, token);
        try { return TableTree.Take(tree, scope, sort, descending, expanded, levels); }
        finally { foreach (var unused in levels.Values) unused.Dispose(); }
    }

    /// <summary>
    /// Orders the rows of each folder in <paramref name="parents"/> that has none yet, and of the open folders among their
    /// rows, recursively.
    /// </summary>
    private Dictionary<string, TableLevel> OrderLevels(AnalysisTree tree, string scope, IEnumerable<string> parents, IReadOnlySet<string> known,
        ImmutableHashSet<string> expanded, AnalysisTableSort sort, bool descending, CancellationToken token)
    {
        var created = new Dictionary<string, TableLevel>(StringComparer.Ordinal);
        try
        {
            var pending = new Stack<string>(parents);
            while (pending.TryPop(out string? parent))
            {
                if (known.Contains(parent) || created.ContainsKey(parent)) continue;
                token.ThrowIfCancellationRequested();
                var owner = _orderRows(tree.ChildrenOf(parent), sort, descending, token);
                TableLevel level;
                try { level = new TableLevel(tree, owner, parent != scope || OpensWithin(tree, scope), sort == AnalysisTableSort.ActiveMetric && !descending, token); }
                catch { owner.Dispose(); throw; }
                created.Add(parent, level);
                if (expanded.IsEmpty) continue;
                for (int i = 0; i < level.Rows.Length; i++)
                    if (level.Expandable[i] && expanded.Contains(level.Rows[i].Key)) pending.Push(level.Rows[i].Key);
            }
            return created;
        }
        catch { foreach (var level in created.Values) level.Dispose(); throw; }
    }

    /// <summary>Shows the open folders of <see cref="_expanded"/> with the levels already ordered; orders the others next.</summary>
    private void ReshapeTable()
    {
        if (_disposed || _orderedRows is not { } table) return;
        var levels = table.TakeLevels();
        TableTree next;
        try { next = TableTree.Take(table.Tree, table.Scope, table.Sort, table.Descending, _expanded, levels); }
        finally { foreach (var unused in levels.Values) unused.Dispose(); }
        ShowTable(next);
    }

    private void ShowTable(TableTree next)
    {
        var previous = _orderedRows; _orderedRows = next; Rows = next.Rows;
        try { Changed?.Invoke(); }
        finally { previous?.Dispose(); }
        if (next.Missing.Length > 0) _ = CompleteTableAsync();
    }

    /// <summary>After a new projection or scope: catches up with folders opened or closed while it was being built.</summary>
    private void AfterTablePublished()
    {
        if (_disposed || _orderedRows is not { } table) return;
        if (!ReferenceEquals(table.Expanded, _expanded)) ReshapeTable();
        else if (table.Missing.Length > 0) _ = CompleteTableAsync();
    }

    /// <summary>
    /// Orders the rows of open folders that have none yet, off the UI thread, then shows them. The UI thread only joins the
    /// ordered levels into the list of shown rows.
    /// </summary>
    private async Task CompleteTableAsync()
    {
        // A running pass goes on while open folders lack rows, those opened meanwhile included.
        if (_completingTable) return;
        _completingTable = true;
        try
        {
            while (!_disposed && _orderedRows is { Missing.Length: > 0 } table)
            {
                var known = table.LevelKeys(); var missing = table.Missing; var expanded = _expanded;
                _tableCancel?.Dispose(); var cancellation = _tableCancel = new CancellationTokenSource();
                Dictionary<string, TableLevel> created;
                IDisposable? actualWork = null; AnalysisSnapshotLease? retained = null;
                try
                {
                    actualWork = _actualWork.Enter(); retained = _lease?.Retain();
                    created = await Task.Run(() => OrderLevels(table.Tree, table.Scope, missing, known, expanded, table.Sort, table.Descending, cancellation.Token), cancellation.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) when (_disposed) { return; }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or OverflowException)
                {
                    // The folders stay closed; the status says why.
                    foreach (string key in missing) _expanded = WithoutBranch(table.Tree, _expanded, key);
                    SetStatus("This folder's entries could not be shown: " + AnalysisNames.Display(ex.Message, 240));
                    ReshapeTable();
                    return;
                }
                finally { retained?.Dispose(); actualWork?.Dispose(); }
                if (_disposed || _orderedRows is not { } current || current.Tree != table.Tree || current.Scope != table.Scope ||
                    current.Sort != table.Sort || current.Descending != table.Descending)
                {
                    // Another projection or scope replaced the table; it brings its own levels.
                    foreach (var level in created.Values) level.Dispose();
                    continue;
                }
                var join = System.Diagnostics.Stopwatch.StartNew();
                var levels = current.TakeLevels();
                foreach (var (key, level) in created) if (!levels.TryAdd(key, level)) level.Dispose();
                TableTree next;
                try { next = TableTree.Take(current.Tree, current.Scope, current.Sort, current.Descending, _expanded, levels); }
                finally { foreach (var unused in levels.Values) unused.Dispose(); }
                var previous = _orderedRows; _orderedRows = next; Rows = next.Rows;
                try { Changed?.Invoke(); }
                finally { previous?.Dispose(); LastTableJoin = join.Elapsed; }
            }
        }
        finally { _completingTable = false; }
    }

    /// <summary>One folder's rows in the table's order, with their shares of it and whether each opens.</summary>
    private sealed class TableLevel : IDisposable
    {
        private AnalysisOrderedRows? _owner;
        internal ImmutableArray<AnalysisTreeItem> Rows { get; }
        internal int[] Shares { get; }
        internal bool[] Expandable { get; }
        internal Dictionary<string, int> Index { get; }

        internal TableLevel(AnalysisTree tree, AnalysisOrderedRows owner, bool opens, bool smallestFirst, CancellationToken token)
        {
            _owner = owner; Rows = owner.Rows;
            // Listed from the smallest amount up, rows of equal amount give their left-over tenths to the last ones, so the
            // shares read in order as well.
            Shares = ShareTenths(Rows, lastFirst: smallestFirst);
            Expandable = new bool[Rows.Length];
            Index = new Dictionary<string, int>(Rows.Length, StringComparer.Ordinal);
            for (int i = 0; i < Rows.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                Index[Rows[i].Key] = i;
                Expandable[i] = opens && OpensInTable(tree, Rows[i]);
            }
        }

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Dispose();
    }

    /// <summary>
    /// The shown rows: the scope's level, and under each open folder its own level, depth first. The table owns the levels
    /// it shows; each holds its ordering memory reservation until the table is replaced.
    /// </summary>
    private sealed class TableTree : IDisposable
    {
        private Dictionary<string, TableLevel> _levels;
        private readonly Dictionary<string, int> _depths;
        internal AnalysisTree Tree { get; }
        internal string Scope { get; }
        internal AnalysisTableSort Sort { get; }
        internal bool Descending { get; }
        internal ImmutableHashSet<string> Expanded { get; }
        internal ImmutableArray<AnalysisTreeItem> Rows { get; }
        /// <summary>Open folders shown without rows yet: theirs are still being ordered.</summary>
        internal ImmutableArray<string> Missing { get; }

        private TableTree(AnalysisTree tree, string scope, AnalysisTableSort sort, bool descending, ImmutableHashSet<string> expanded,
            Dictionary<string, TableLevel> levels, Dictionary<string, int> depths, ImmutableArray<AnalysisTreeItem> rows, ImmutableArray<string> missing)
        {
            Tree = tree; Scope = scope; Sort = sort; Descending = descending; Expanded = expanded;
            _levels = levels; _depths = depths; Rows = rows; Missing = missing;
        }

        /// <summary>Shows the levels reachable from the scope through open folders and takes them out of <paramref name="levels"/>.</summary>
        internal static TableTree Take(AnalysisTree tree, string scope, AnalysisTableSort sort, bool descending, ImmutableHashSet<string> expanded,
            Dictionary<string, TableLevel> levels)
        {
            var shown = new Dictionary<string, TableLevel>(StringComparer.Ordinal); var depths = new Dictionary<string, int>(StringComparer.Ordinal);
            var rows = new List<AnalysisTreeItem>(); var missing = ImmutableArray.CreateBuilder<string>();
            void Walk(string parent, int depth)
            {
                var level = levels[parent]; levels.Remove(parent);
                shown.Add(parent, level); depths.Add(parent, depth);
                var entries = level.Rows.AsSpan(); int start = 0;
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!level.Expandable[i] || !expanded.Contains(entries[i].Key)) continue;
                    rows.AddRange(entries[start..(i + 1)]); start = i + 1;
                    if (levels.ContainsKey(entries[i].Key)) Walk(entries[i].Key, depth + 1);
                    else missing.Add(entries[i].Key);
                }
                rows.AddRange(entries[start..]);
            }
            if (levels.ContainsKey(scope)) Walk(scope, 0);
            return new(tree, scope, sort, descending, expanded, shown, depths, ImmutableCollectionsMarshal.AsImmutableArray(rows.ToArray()), missing.ToImmutable());
        }

        internal IReadOnlySet<string> LevelKeys() => new HashSet<string>(_levels.Keys, StringComparer.Ordinal);

        /// <summary>Hands this table's levels to its successor, which takes those it still shows.</summary>
        internal Dictionary<string, TableLevel> TakeLevels()
        {
            var levels = _levels; _levels = new(StringComparer.Ordinal); _depths.Clear();
            return levels;
        }

        private string LevelOf(AnalysisTreeItem item) =>
            item.ParentKey != Scope && _depths.ContainsKey(item.ParentKey) ? item.ParentKey : Scope;

        internal AnalysisTableRow? Row(AnalysisTreeItem item)
        {
            string parent = LevelOf(item);
            if (!_levels.TryGetValue(parent, out var level) || !level.Index.TryGetValue(item.Key, out int at)) return null;
            bool open = level.Expandable[at] && Expanded.Contains(item.Key);
            return new(_depths[parent], level.Expandable[at], open, level.Shares[at] >= 0 ? level.Shares[at] : null, at + 1, level.Rows.Length);
        }

        internal AnalysisTreeItem? FirstChild(string key) =>
            _depths.ContainsKey(key) && _levels.TryGetValue(key, out var level) && level.Rows.Length > 0 ? level.Rows[0] : null;

        internal AnalysisTreeItem? Parent(AnalysisTreeItem item)
        {
            if (Row(item) is null) return null;
            string parent = LevelOf(item);
            return parent == Scope ? null : Tree.Items.GetValueOrDefault(parent);
        }

        public void Dispose()
        {
            foreach (var level in _levels.Values) level.Dispose();
            _levels.Clear(); _depths.Clear();
        }
    }
}
