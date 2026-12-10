using System.Diagnostics;
using System.Globalization;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Disk usage (D): the shared analysis engine reads the active folder's metadata, never following a link or entering
/// another mount, and the shared hierarchy (<see cref="AnalysisTree"/>) is shown as a table of the scope's children by
/// size, with each one's share of the scope. Enter opens a folder, Backspace goes up, M changes the measure (on disk, file
/// size, unique size, files), G opens the focused item's folder in the panel and C stops the scan, keeping what it read.
/// E reviews a create-new report export. Removing an analyzed item goes through the panel's own reviewed deletion. Esc
/// returns to the panels and keeps the analysis for D, as G does; X discards it after asking (M-27).
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private static readonly AnalysisMetric[] UsageMetrics =
        [AnalysisMetric.OnDisk, AnalysisMetric.FileSize, AnalysisMetric.UniqueFileSize, AnalysisMetric.Files];

    private sealed class UsageRun(string root) : IProgress<AnalysisProgress>
    {
        internal string Root { get; } = root;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal readonly Stack<(string Scope, string? FocusKey)> Up = new();
        internal AnalysisSession? Session;
        internal volatile string? Problem;
        internal volatile AnalysisProgress? Progress;
        internal volatile AnalysisTree? Tree;
        internal volatile bool Finished;
        internal AnalysisMetric Metric = AnalysisMetric.OnDisk;
        internal string Scope = AnalysisTree.RootKey;
        internal string? FocusKey;
        internal int Building;
        internal bool Again;
        internal TimeSpan? Took;
        internal Timer? Refresh;
        internal Dictionary<ulong, AnalysisNode>? Nodes;
        internal AnalysisTree? NodesOf;
        // The scope's rows sorted, and its issue counts, for one tree (a rebuild or another measure is a new tree) and one
        // scope (M-32): keys and frames reuse them instead of sorting every child again.
        internal AnalysisTree? RowsOf, CoverageOf;
        internal string? RowsScope, CoverageScope;
        internal System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> Rows;
        internal (long NotRead, long NotEntered, long Elsewhere) Coverage;
        // Whether the tree's scan stopped at the analysis store's memory or entry limit (M-32), for one tree.
        internal AnalysisTree? LimitedOf;
        internal bool Limited;
        // The latest tree built after the scan ended: until it shows, the totals are still being summarized, so the
        // heading does not say "Done" over a tree from before the end (M-32).
        internal volatile AnalysisTree? FinalTree;
        // The shown scope's rows of a new tree, sorted where the tree is built, so the frame that first shows a scan's or a
        // measure's tree does not sort them on the terminal loop (M-32).
        internal volatile SortedUsageRows? Presorted;
        // The scope's files grouped (P), built off the terminal loop with each tree or when asked for (review round 2,
        // #12); a grouping of the same scope and kind shows meanwhile. GroupWanted asks the next frame to build one.
        internal volatile GroupedUsageRows? Grouped;
        internal bool GroupWanted;
        internal int GroupBuilding;
        /// <summary>I shows what was not read or not entered instead of the table, with each item's path.</summary>
        internal bool ShowProblems;
        internal bool ShowProblemDetail;
        internal int ProblemIndex;
        internal bool ExportWhenReady;
        /// <summary>X asked whether to discard the analysis; Y discards it, any other key keeps it (M-27).</summary>
        internal bool DiscardAsked;
        /// <summary>Kept after another analysis took its place (I-05): its scan is released and its final table stays.</summary>
        internal bool Released;
        /// <summary>The table's order (I-04): N name, S size, F file count, T modification time; the same key reverses it.</summary>
        internal UsageSort Sort = UsageSort.Size;
        internal bool Ascending;
        /// <summary>P groups the scope's files by extension, type or age (I-04), as the desktop's grouping does.</summary>
        internal UsageGroup Group = UsageGroup.None;
        /// <summary>The hard links whose bytes a "Shared hard-linked files" row counts, for the tree they came from (M-30).</summary>
        internal HashSet<ulong>? Shared;
        internal AnalysisTree? SharedOf;
        /// <summary>
        /// L-26: the generation its rows' facts are cached under, apart from every listing's (those count up from 0): each
        /// analysis reads its items' markers afresh.
        /// </summary>
        internal readonly int FactsGeneration = Interlocked.Decrement(ref s_usageFactsGenerations);

        public void Report(AnalysisProgress value) => Progress = value;
    }

    private static int s_usageFactsGenerations;

    private UsageRun? _usage;

    private enum UsageSort { Size, Name, Files, Modified }

    private enum UsageGroup { None, Extension, Type, Age }

    /// <summary>D in the table opened a removal review (I-04): closing it returns to the analysis.</summary>
    private bool _usageDeleteReturn;
    // Finished analyses kept when another took the page (I-05), oldest first; [ and ] step through them with the shown one:
    // [ to the latest kept, ] to the oldest.
    private readonly List<UsageRun> _keptUsages = [];
    private const int MaxKeptUsages = 4;

    private void OpenDiskUsage()
    {
        if (RefuseInArchive()) return;
        const string Refused = "Open an ordinary local folder to analyze its disk usage.";
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } location) { _status = Refused; return; }
        if (AnalysisAdmission.Refusal() is { } refusal) { _status = refusal; return; }
        // G left the analysis open: D comes back to it while the panel is inside what it analyzed (R rescans there).
        if (_usage is { } kept && PathUtil.IsSameOrUnder(location.Path, kept.Root))
        {
            _page = Page.DiskUsage;
            _status = "The analysis as it was read; R reads it again.";
            return;
        }
        // A finished analysis kept from before (I-05): the latest that covers this folder comes back as it was read.
        if (_keptUsages.LastOrDefault(earlier => PathUtil.IsSameOrUnder(location.Path, earlier.Root)) is { } earlier)
        {
            _keptUsages.Remove(earlier);
            ParkUsage(atEnd: true);
            _usage = earlier;
            _page = Page.DiskUsage;
            _status = "The analysis kept from before; R reads it again.";
            return;
        }
        // A new scan: its folder's refusal stats every folder on the path, so it is read off the loop, and the scan starts
        // when it comes (review round 2, #3). Going back to an analysis already read needs no check.
        WhenPanelPathAllowed(location.Path, () =>
        {
            if (_exitWhenIdle) { _status = Refused; return; }
            // Refused between D and the check's answer: the admission's own reason, as at the key (review round 3, nit 15).
            if (AnalysisAdmission.Refusal() is { } refusal) { _status = refusal; return; }
            StartUsage(location.Path);
        }, Refused);
    }

    /// <summary>Whether an analysis can be kept: finished, summarized for the last time and without a failure.</summary>
    private static bool Keepable(UsageRun run) =>
        run.Finished && run.Problem is null && run.Tree is { } tree && ReferenceEquals(run.FinalTree, tree);

    /// <summary>
    /// The shown analysis makes way for another (I-05). A finished one is kept, as the desktop keeps tabs: its scan is
    /// released, so its share of the analysis memory goes to the next scan, and its final table stays to browse and to
    /// measure again. An unfinished one stops and goes, as before.
    /// </summary>
    private void ParkUsage(bool atEnd)
    {
        if (_usage is not { } run) return;
        if (!Keepable(run)) { DisposeDiskUsage(); return; }
        _usage = null;
        if (!run.Released)
        {
            run.Released = true;
            run.Refresh?.Dispose();
            run.Refresh = null;
            run.Session?.Dispose();
            run.Session = null;
        }
        if (atEnd) _keptUsages.Add(run); else _keptUsages.Insert(0, run);
        while (_keptUsages.Count > MaxKeptUsages) _keptUsages.RemoveAt(atEnd ? 0 : _keptUsages.Count - 1);
    }

    private void StartUsage(string root)
    {
        ParkUsage(atEnd: true);
        // A kept analysis of the same folder is out of date once it is read again (R, or D from elsewhere).
        _keptUsages.RemoveAll(earlier => string.Equals(earlier.Root, root, StringComparison.Ordinal));
        var run = _usage = new UsageRun(root);
        _page = Page.DiskUsage;
        _status = "";
        var backend = AnalysisBackendForTests ?? _paths.AnalysisBackend ?? (path => new UnixAnalysisBackend(path));
        _ = StartDiskUsageAsync(run, backend);
    }

    /// <summary>For tests: the analysis source in place of the platform's, so a test can hold a scan in one folder.</summary>
    internal Func<string, IAnalysisBackend>? AnalysisBackendForTests { get; set; }

    private async Task StartDiskUsageAsync(UsageRun run, Func<string, IAnalysisBackend> backend)
    {
        try
        {
            var device = new AnalysisIoDevices(PathUtil.GetDeviceKey(run.Root));
            var source = await AnalysisIo.Run(_io, device, _ => backend(run.Root), run.Stop.Token).ConfigureAwait(false);
            _owner.Post(() =>
            {
                if (_disposed || _usage != run || run.Stop.IsCancellationRequested)
                {
                    _ = AnalysisIo.ReleaseAsync(_io, source);
                    return;
                }
                try
                {
                    // The session owns the prepared source from here, including a native request still running.
                    run.Session = new AnalysisCoordinator(_io).Start([source], run);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    run.Problem = ex.Message;
                    _ = AnalysisIo.ReleaseAsync(_io, source);
                    Changed?.Invoke();
                    return;
                }
                run.Refresh = new Timer(_ => _owner.Post(() =>
                {
                    if (!_disposed && _usage == run && !run.Finished) RebuildUsage(run);
                }), null, 400, 1000);
                _ = run.Session.Completion.ContinueWith(_ => _owner.Post(() =>
                {
                    run.Finished = true;
                    run.Took = run.Clock.Elapsed;
                    run.Refresh?.Dispose();
                    run.Refresh = null;
                    if (!_disposed && _usage == run) RebuildUsage(run);
                }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or NotSupportedException or AnalysisDeviceUnavailableException)
        {
            run.Problem = TerminalText.Reason(ex);
            _owner.Post(() => { if (!_disposed && _usage == run) Changed?.Invoke(); });
        }
    }

    /// <summary>Projects the latest snapshot in the chosen measure and rebuilds the hierarchy off the terminal loop.</summary>
    private void RebuildUsage(UsageRun run)
    {
        // A kept analysis measures again from its final snapshot; its scan was released (I-05).
        var session = run.Session;
        var keptSnapshot = session is null && run.Released ? run.Tree?.Snapshot : null;
        if (session is null && keptSnapshot is null) return;
        if (run.Building != 0) { run.Again = true; return; }
        run.Building = 1;
        var metric = run.Metric;
        bool final = run.Finished;
        var hold = final ? HoldFinalUsageBuildForTests : null;
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                hold?.Invoke();
                var snapshot = keptSnapshot ?? session!.Snapshot();
                var projection = AnalysisAggregate.Project(snapshot, metric, cancellation: run.Stop.Token);
                var built = AnalysisTree.Build(snapshot, projection, false, run.Stop.Token);
                PublishUsageTree(run, built);
                if (final) run.FinalTree = built;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or OverflowException)
            { run.Problem = "The results could not be summarized: " + ex.Message; }
            finally
            {
                _owner.Post(() =>
                {
                    run.Building = 0;
                    if (_disposed || _usage != run) return;
                    if (run.Again) { run.Again = false; RebuildUsage(run); }
                    // The export opens on disk usage's own page; under Help it opens when Help closes.
                    else if (run.ExportWhenReady && _page == Page.DiskUsage && !Covered)
                    { run.ExportWhenReady = false; OpenDiskUsageExport(run); }
                    Changed?.Invoke();
                });
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void DiskUsageKey(KeyChord key)
    {
        if (_usage is not { } run) { _page = Page.Panels; return; }
        // Any key ends a message an earlier key set (L-29): "Only folders open here" does not outlive Backspace.
        if (_statusSerial != _inputSerial) _status = "";
        if (run.DiscardAsked)
        {
            run.DiscardAsked = false;
            if (key.Key == "Y" && key.Mods is KeyMods.None or KeyMods.Shift)
            {
                DisposeDiskUsage();
                _page = Page.Panels;
                // D next comes back to a kept analysis that covers the panel's folder (I-05), else reads the folder.
                StatusEvidence(Active.Location is { IsFileSystem: true } here &&
                    _keptUsages.LastOrDefault(kept => PathUtil.IsSameOrUnder(here.Path, kept.Root)) is { } covering
                    ? "The analysis was discarded; D returns to the kept analysis of " + TerminalText.PathEvidence(covering.Root) + "."
                    : "The analysis was discarded; D reads the folder again.");
            }
            else _status = "The analysis is kept.";
            return;
        }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (run.ShowProblemDetail)
            {
                run.ShowProblemDetail = false;
                _detailOffset = 0;
                return;
            }
            // Esc in the issues list goes back to the table; from the table it returns to the panels and keeps the
            // analysis, as G does, so D comes back to it instead of reading everything again (M-27).
            if (run.ShowProblems) { run.ShowProblems = false; return; }
            // The panels show their focused item's line, not a disk-usage hint (M-31); the footer here said Esc Panels.
            _page = Page.Panels;
            return;
        }
        // [ and ] step through the kept analyses (I-05), as tabs: ] to the oldest kept, [ to the latest.
        if (_keptUsages.Count > 0 && key.Mods == KeyMods.None && key.Key is "[" or "]")
        {
            if (!Keepable(run))
            { _status = "Wait for this scan to finish, or C stops it, before switching analyses."; return; }
            bool forward = key.Key == "]";
            var next = forward ? _keptUsages[0] : _keptUsages[^1];
            _keptUsages.Remove(next);
            ParkUsage(atEnd: forward);
            _usage = next;
            StatusEvidence($"The analysis of {TerminalText.PathEvidence(next.Root)}, one of {UiCount(_keptUsages.Count + 1)}; [ and ] step through them.");
            return;
        }
        if (key.Key == "X" && key.Mods is KeyMods.None or KeyMods.Shift && !run.ShowProblems)
        {
            run.DiscardAsked = true;
            _status = "Discard this analysis? Y discards it; any other key keeps it.";
            return;
        }
        if (key == new KeyChord("C", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl))
        {
            if (run.Session is { } session && !run.Finished) { session.Stop(); _status = "Scan stopped; the table keeps what was read."; }
            return;
        }
        if (key == new KeyChord("R", KeyMods.None))
        {
            // R reads again the folder shown (I-04), as ncdu's r: at the top the whole analysis; in a folder below it, that
            // folder as an analysis of its own, while the whole one is kept (I-05). [ comes back to it: it is the latest
            // kept, and ] would step to the oldest. Below the top R waits for the scan: an unfinished analysis is not kept,
            // so R would throw away what it read.
            var (metric, sort, ascending) = (run.Metric, run.Sort, run.Ascending);
            string root = run.Root;
            if (run.Tree is { } shown && run.Scope != AnalysisTree.RootKey && run.Scope != UsageTop(shown) &&
                shown.Items.TryGetValue(run.Scope, out var scopeItem) && scopeItem.NodeId is { } scopeId &&
                UsagePath(run, shown, scopeId) is { } scopePath)
                root = Path.TrimEndingDirectorySeparator(scopePath);
            // Also while the finished scan is summarized for the last time, as [ and ] wait: until then it cannot be kept
            // (review round 2, #6). A scan that failed is not kept either way, and R goes on there.
            if (root != run.Root && (!run.Finished || run.Problem is null && !Keepable(run)))
            { _status = "Wait for this scan to finish, or C stops it, before reading a folder below on its own."; return; }
            bool kept = Keepable(run);
            StartUsage(root);
            if (_usage is { } fresh) (fresh.Metric, fresh.Sort, fresh.Ascending) = (metric, sort, ascending);
            if (root != run.Root)
                StatusEvidence("Reading " + TerminalText.PathEvidence(root) + " on its own; " +
                    (kept ? "[ returns to the whole analysis." : "the whole analysis could not be kept."));
            return;
        }
        // N, S, F and T order the table by name, size, file count or modification time; the same key reverses it (I-04).
        if (key.Mods == KeyMods.None && key.Key is "N" or "S" or "F" or "T")
        {
            var sort = key.Key switch { "N" => UsageSort.Name, "F" => UsageSort.Files, "T" => UsageSort.Modified, _ => UsageSort.Size };
            run.Ascending = run.Sort == sort ? !run.Ascending : sort == UsageSort.Name;
            run.Sort = sort;
            run.RowsOf = null;
            _status = "Ordered by " + UsageSortText(run) + ".";
            return;
        }
        // P groups the scope's files by extension, type or age, and back to the folders (I-04).
        if (key == new KeyChord("P", KeyMods.None))
        {
            run.Group = (UsageGroup)(((int)run.Group + 1) % 4);
            run.RowsOf = null;
            run.FocusKey = null;
            _status = run.Group switch
            {
                UsageGroup.Extension => "Files grouped by extension; P groups by type.",
                UsageGroup.Type => "Files grouped by type; P groups by age.",
                UsageGroup.Age => "Files grouped by age; P returns to the folders.",
                _ => "The folder's own items again.",
            };
            return;
        }
        if (key == new KeyChord("I", KeyMods.None))
        {
            run.ShowProblems = !run.ShowProblems;
            run.ShowProblemDetail = false;
            run.ProblemIndex = 0;
            return;
        }
        if (key == new KeyChord("E", KeyMods.None)) { OpenDiskUsageExport(run); return; }
        if (run.ShowProblems)
        {
            if (run.ShowProblemDetail)
            {
                if (key.Key is "Down" or "PageDown") _detailOffset += key.Key == "Down" ? 1 : Math.Max(1, _height - 5);
                else if (key.Key is "Up" or "PageUp") _detailOffset = Math.Max(0, _detailOffset -
                    (key.Key == "Up" ? 1 : Math.Max(1, _height - 5)));
                else if (key.Key == "Home") _detailOffset = 0;
                return;
            }
            int issueCount = run.Tree?.Snapshot.Issues.Length ?? 0;
            if (key.Key == "Enter" && issueCount > 0)
            {
                run.ProblemIndex = Math.Clamp(run.ProblemIndex, 0, issueCount - 1);
                run.ShowProblemDetail = true;
                _detailOffset = 0;
                return;
            }
            if (key.Key is "Down" or "PageDown") run.ProblemIndex += key.Key == "Down" ? 1 : Math.Max(1, _height - 5);
            else if (key.Key is "Up" or "PageUp") run.ProblemIndex -= key.Key == "Up" ? 1 : Math.Max(1, _height - 5);
            else if (key.Key == "Home") run.ProblemIndex = 0;
            else if (key.Key == "End") run.ProblemIndex = issueCount - 1;
            run.ProblemIndex = Math.Clamp(run.ProblemIndex, 0, Math.Max(0, issueCount - 1));
            return;
        }
        if (key == new KeyChord("M", KeyMods.None))
        {
            run.Metric = UsageMetrics[(Array.IndexOf(UsageMetrics, run.Metric) + 1) % UsageMetrics.Length];
            _status = "Measure: " + MetricLabel(run.Metric) + ".";
            RebuildUsage(run);
            return;
        }
        if (run.Tree is not { } tree) return;
        var rows = UsageRows(run, tree);
        int focus = UsageFocus(run, rows), page = UsagePageRows, moved = focus;
        switch (key.Key)
        {
            case "Down" when key.Mods == KeyMods.None: moved++; break;
            case "Up" when key.Mods == KeyMods.None: moved--; break;
            case "PageDown": moved += page; break;
            case "PageUp": moved -= page; break;
            case "Home": moved = 0; break;
            case "End": moved = rows.Length - 1; break;
            case "Enter" or "Right" when key.Mods == KeyMods.None:
                if (rows.Length == 0) return;
                var item = rows[focus];
                if (item.Kind == AnalysisKind.Directory && !item.Synthetic && tree.CanExplore(item.Key))
                {
                    run.Up.Push((run.Scope, item.Key));
                    run.Scope = item.Key;
                    run.FocusKey = null;
                }
                else _status = item.Synthetic
                    ? "This row groups items (" + item.Name + "); it has no single path to go to."
                    : "Only folders open here. " + (_viKeys ? ": then Go to" : "G") + " opens this item's folder in the panel.";
                return;
            case "Back" or "Left" when key.Mods == KeyMods.None:
                if (run.Up.TryPop(out var previous)) (run.Scope, run.FocusKey) = previous;
                else if (UsageTop(tree) != run.Scope && run.Scope != AnalysisTree.RootKey)
                {
                    // Up from a folder reached another way: the folder just left stays focused.
                    run.FocusKey = run.Scope;
                    run.Scope = tree.ParentOf(run.Scope);
                }
                else _status = "This is the analyzed folder.";
                return;
            case "G" when key.Mods == KeyMods.None:
                if (rows.Length > 0) GoToUsageItem(run, tree, rows[focus]);
                return;
            // D reviews moving the focused item to the bin, as F8 does in the panel, and comes back here (I-04).
            case "D" when key.Mods == KeyMods.None:
                if (rows.Length > 0) DeleteUsageItem(run, tree, rows[focus]);
                return;
            default: return;
        }
        // A chosen row keeps its focus by identity when the measure or a growing scan reorders the table.
        if (rows.Length > 0) run.FocusKey = rows[Math.Clamp(moved, 0, rows.Length - 1)].Key;
    }

    /// <summary>
    /// The focused row: the one chosen by its key, or the largest while nothing is chosen in this scope, so that the
    /// top of a table that is still being read follows its sorting.
    /// </summary>
    private static int UsageFocus(UsageRun run, System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> rows)
    {
        if (run.FocusKey is { } key)
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Key == key) return i;
        return 0;
    }

    private int UsagePageRows => Math.Max(1, _height - 8);

    /// <summary>Whether a new measure or scan result is being summarized, for tests that time the frames after M (M-32).</summary>
    internal bool UsageRebuildingForTests => _usage is { Building: not 0 };

    /// <summary>For tests: runs before the last summary of a finished scan is built, off the loop; it can hold it.</summary>
    internal Action? HoldFinalUsageBuildForTests { get; set; }

    /// <summary>For tests: runs before files are grouped for P, off the loop; it can hold the grouping.</summary>
    internal Action? HoldUsageGroupingForTests { get; set; }

    /// <summary>The analyzed folder's own key: the single child of the tree's synthetic scope.</summary>
    private static string UsageTop(AnalysisTree tree) =>
        tree.ChildrenOf(AnalysisTree.RootKey) is { Length: 1 } top ? top[0].Key : AnalysisTree.RootKey;

    private static System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> UsageRows(UsageRun run, AnalysisTree tree)
    {
        if (run.Scope == AnalysisTree.RootKey) run.Scope = UsageTop(tree);
        if (run.Scope != AnalysisTree.RootKey && !tree.Items.ContainsKey(run.Scope)) run.Scope = UsageTop(tree);
        if (ReferenceEquals(run.RowsOf, tree) && run.RowsScope == run.Scope) return run.Rows;
        if (run.Group != UsageGroup.None)
        {
            // Grouping walks every file of the scope: it is built off the loop (review round 2, #12). Until the grouping
            // of this tree lands, the last one of the same scope and kind shows, or none.
            if (run.Grouped is not { } grouped || !grouped.Of(run.Scope, run.Group, run.Sort, run.Ascending))
            { run.GroupWanted = true; return []; }
            if (!ReferenceEquals(grouped.Tree, tree)) { run.GroupWanted = true; return grouped.Rows; }
            run.Rows = grouped.Rows;
            run.RowsOf = tree;
            run.RowsScope = run.Scope;
            return run.Rows;
        }
        bool defaultOrder = run.Sort == UsageSort.Size && !run.Ascending;
        run.Rows = defaultOrder && run.Presorted is { } sorted && ReferenceEquals(sorted.Tree, tree) && sorted.Scope == run.Scope
            ? sorted.Rows : SortUsageRows(tree.ChildrenOf(run.Scope), run.Sort, run.Ascending);
        run.RowsOf = tree;
        run.RowsScope = run.Scope;
        return run.Rows;
    }

    /// <summary>Whether the scan stopped at the analysis store's memory or entry limit: one issue says so (M-32).</summary>
    private static bool ScanLimited(UsageRun run, AnalysisTree tree)
    {
        if (ReferenceEquals(run.LimitedOf, tree)) return run.Limited;
        run.Limited = tree.Snapshot.Issues.Any(issue => issue.Code == "memory-or-observation-limit");
        run.LimitedOf = tree;
        return run.Limited;
    }

    private sealed record SortedUsageRows(AnalysisTree Tree, string Scope, System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> Rows);

    private sealed record GroupedUsageRows(AnalysisTree Tree, string Scope, UsageGroup Group, UsageSort Sort, bool Ascending,
        System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> Rows)
    {
        internal bool Of(string scope, UsageGroup group, UsageSort sort, bool ascending) =>
            Scope == scope && Group == group && Sort == sort && Ascending == ascending;
    }

    /// <summary>Builds the grouping the last frame asked for off the loop; the frame after it lands shows it.</summary>
    private void GroupUsageOffLoop(UsageRun run, AnalysisTree tree)
    {
        if (!run.GroupWanted || run.GroupBuilding != 0) return;
        run.GroupWanted = false;
        run.GroupBuilding = 1;
        var (scope, group, sort, ascending) = (run.Scope, run.Group, run.Sort, run.Ascending);
        var hold = HoldUsageGroupingForTests;
        _ = Task.Factory.StartNew(() =>
        {
            GroupedUsageRows? built = null;
            try
            {
                hold?.Invoke();
                built = new GroupedUsageRows(tree, scope, group, sort, ascending, GroupUsageRows(tree, scope, group, sort, ascending));
            }
            catch (Exception ex) when (ex is InvalidOperationException or OverflowException or ArgumentException) { }
            // Posted whatever the grouping threw, as RebuildUsage does, so "Grouping the files..." never stays (review round 3,
            // nit 16).
            finally
            {
                _owner.Post(() =>
                {
                    run.GroupBuilding = 0;
                    if (built is not null) run.Grouped = built;
                    if (!_disposed && _usage == run) Changed?.Invoke();
                });
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Largest first, equal values by name, so two scans of the same folder list it the same way (the third review); the
    /// rows that group items (shared hard links, folders' own blocks) sort by their value too (M-30).
    /// </summary>
    private static System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> SortUsageRows(AnalysisTree tree, string scope) =>
        SortUsageRows(tree.ChildrenOf(scope), UsageSort.Size, ascending: false);

    /// <summary>Rows in an order (I-04); equal values keep the name order, so two scans list a folder the same way.</summary>
    private static System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> SortUsageRows(
        IEnumerable<AnalysisTreeItem> items, UsageSort sort, bool ascending)
    {
        IOrderedEnumerable<AnalysisTreeItem> ordered = sort switch
        {
            UsageSort.Name => ascending
                ? items.OrderBy(item => item.Name, StringComparer.Ordinal)
                : items.OrderByDescending(item => item.Name, StringComparer.Ordinal),
            UsageSort.Files => ascending ? items.OrderBy(item => item.Files) : items.OrderByDescending(item => item.Files),
            UsageSort.Modified => ascending
                ? items.OrderBy(item => item.ModifiedUtc ?? DateTimeOffset.MinValue)
                : items.OrderByDescending(item => item.ModifiedUtc ?? DateTimeOffset.MinValue),
            _ => ascending ? items.OrderBy(item => item.Value) : items.OrderByDescending(item => item.Value),
        };
        return [.. ordered.ThenBy(item => item.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The scope's files grouped by extension, type or age (I-04): one row a group, its files' measure and count. The rows
    /// stand for groups, not items, so Enter, G and D do nothing with them.
    /// </summary>
    private static System.Collections.Immutable.ImmutableArray<AnalysisTreeItem> GroupUsageRows(AnalysisTree tree, string scope,
        UsageGroup group, UsageSort sort, bool ascending)
    {
        var groups = new Dictionary<string, (UInt128 Value, ulong Files, DateTimeOffset? Modified)>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var pending = new Stack<string>([scope]);
        while (pending.Count > 0)
            foreach (var item in tree.ChildrenOf(pending.Pop()))
            {
                if (item.Kind == AnalysisKind.Directory && !item.Synthetic) { pending.Push(item.Key); continue; }
                if (item.Kind != AnalysisKind.File || item.Synthetic) continue;
                string name = group switch
                {
                    UsageGroup.Extension => Path.GetExtension(item.Name) is { Length: > 1 } extension
                        ? extension.ToLowerInvariant() : "(no extension)",
                    UsageGroup.Type => item.Family is { Length: > 0 } family ? family : "(other)",
                    _ => item.ModifiedUtc is not { } modified ? "(time unknown)"
                        : (now - modified).TotalDays switch
                        {
                            < 1 => "today", < 7 => "this week", < 31 => "this month", < 365 => "this year",
                            < 3 * 365 => "1 to 3 years", _ => "older than 3 years",
                        },
                };
                var (value, files, latest) = groups.GetValueOrDefault(name);
                groups[name] = (value + item.Value, files + 1,
                    item.ModifiedUtc is { } at && (latest is null || at > latest) ? at : latest);
            }
        var rows = groups.Select(entry => new AnalysisTreeItem("group:" + entry.Key, scope, entry.Key, null, AnalysisKind.Unknown,
            true, true, entry.Value.Value, entry.Value.Value, entry.Value.Files, false, false, "", [], [])
            { ModifiedUtc = entry.Value.Modified });
        return SortUsageRows(rows, sort, ascending);
    }

    /// <summary>Publishes a tree built off the terminal loop, with the rows of the scope shown already sorted (M-32).</summary>
    private static void PublishUsageTree(UsageRun run, AnalysisTree tree)
    {
        string scope = run.Scope;
        if (scope == AnalysisTree.RootKey || !tree.Items.ContainsKey(scope)) scope = UsageTop(tree);
        run.Presorted = new SortedUsageRows(tree, scope, SortUsageRows(tree, scope));
        // A table that shows groups gets them with the tree, here off the loop: a scan's new tree every second is not
        // walked on the terminal loop (review round 2, #12).
        var (group, sort, ascending) = (run.Group, run.Sort, run.Ascending);
        if (group != UsageGroup.None)
            run.Grouped = new GroupedUsageRows(tree, scope, group, sort, ascending, GroupUsageRows(tree, scope, group, sort, ascending));
        run.Tree = tree;
    }

    /// <summary>
    /// The hard links whose bytes a "Shared hard-linked files" row counts once (M-30): their own rows show 0 B, so they are
    /// marked as shared, as ncdu marks them H.
    /// </summary>
    private static HashSet<ulong> SharedMembers(UsageRun run, AnalysisTree tree)
    {
        if (ReferenceEquals(run.SharedOf, tree) && run.Shared is { } known) return known;
        // The name the shared analysis gives the row that counts hard-linked files once.
        var shared = tree.Items.Values.Where(item => item.Synthetic && item.Members.Length > 1 && item.Name == "Shared hard-linked files")
            .SelectMany(item => item.Members).ToHashSet();
        run.Shared = shared;
        run.SharedOf = tree;
        return shared;
    }

    /// <summary>
    /// The issues under the scope shown (M-29): not read, not entered, and how many more the analysis has elsewhere. The
    /// analyzed folder itself counts them all. Under it, the listed issues are counted by where they are; the analysis's
    /// own boundary total may include unlisted ones, which count as elsewhere.
    /// </summary>
    private static (long NotRead, long NotEntered, long Elsewhere) UsageCoverage(UsageRun run, AnalysisTree tree)
    {
        if (ReferenceEquals(run.CoverageOf, tree) && run.CoverageScope == run.Scope) return run.Coverage;
        run.Coverage = CountCoverage(run, tree);
        run.CoverageOf = tree;
        run.CoverageScope = run.Scope;
        return run.Coverage;
    }

    private static (long NotRead, long NotEntered, long Elsewhere) CountCoverage(UsageRun run, AnalysisTree tree)
    {
        var issues = tree.Snapshot.Issues;
        long notRead = issues.LongCount(issue => AnalysisCoverage.BoundaryKind(issue.Code) is null && issue.State != MeasurementState.Excluded);
        long notEntered = (long)Math.Min(tree.BoundaryCount, long.MaxValue);
        if (run.Scope == UsageTop(tree) || tree.Items.GetValueOrDefault(run.Scope)?.NodeId is not { } scope) return (notRead, notEntered, 0);
        long localRead = 0, localEntered = 0;
        foreach (var issue in issues)
        {
            bool boundary = AnalysisCoverage.BoundaryKind(issue.Code) is not null;
            if (!boundary && issue.State == MeasurementState.Excluded || issue.NodeId is not { } id || !IsUnder(run, tree, id, scope)) continue;
            if (boundary) localEntered++;
            else localRead++;
        }
        return (localRead, localEntered, Math.Max(0, notRead + notEntered - localRead - localEntered));
    }

    /// <summary>Whether an observed item is the folder <paramref name="scope"/> or inside it.</summary>
    private static bool IsUnder(UsageRun run, AnalysisTree tree, ulong nodeId, ulong scope)
    {
        if (!ReferenceEquals(run.NodesOf, tree)) { run.Nodes = tree.Snapshot.Nodes.ToDictionary(node => node.Id); run.NodesOf = tree; }
        ulong id = nodeId;
        for (int depth = 0; depth < 4096 && run.Nodes!.TryGetValue(id, out var node); depth++)
        {
            if (id == scope) return true;
            if (node.ParentId == 0) return false;
            id = node.ParentId;
        }
        return false;
    }

    /// <summary>
    /// An item's name as the panels show it: the node's exact text, escaped once; a name that is not text (Unix bytes that
    /// are not UTF-8) keeps the analysis's own spelling (the third review: names were escaped twice).
    /// </summary>
    private static string UsageName(UsageRun run, AnalysisTree tree, AnalysisTreeItem item)
    {
        if (item.Synthetic || item.NodeId is not { } id) return item.Name;
        if (!ReferenceEquals(run.NodesOf, tree)) { run.Nodes = tree.Snapshot.Nodes.ToDictionary(node => node.Id); run.NodesOf = tree; }
        return run.Nodes!.TryGetValue(id, out var node) && AnalysisRawNames.HasLosslessText(node)
            ? TerminalText.Evidence(node.Name) : item.Name;
    }

    /// <summary>
    /// L-26: the panels' ls -F marker for a row: / for a folder and @ for a link, as analyzed; | for a FIFO, = for a socket
    /// and * for an executable file from the item's facts, read off the loop in the panels' batches (no marker until they
    /// land). A marker shows only while the item is still of its analyzed kind.
    /// </summary>
    private string UsageMarker(UsageRun run, AnalysisTree tree, AnalysisTreeItem item)
    {
        if (item.Synthetic) return "";
        if (item.Kind == AnalysisKind.Directory) return "/";
        if (item.Kind == AnalysisKind.Link) return "@";
        if (item.Kind is not (AnalysisKind.File or AnalysisKind.Special) || item.NodeId is not { } id ||
            UsagePath(run, tree, id) is not { } path)
            return "";
        var key = (run.FactsGeneration, path);
        if (!_facts.TryGetValue(key, out var facts))
        {
            if (_factsWanted.Count < 256 && !_factsWanted.Contains(key)) _factsWanted.Add(key);
            return "";
        }
        return facts is null ? ""
            : item.Kind == AnalysisKind.File ? facts.Type == '-' ? facts.Marker : ""
            : facts.Type is 'p' or 's' or 'c' or 'b' ? facts.Marker : "";
    }

    /// <summary>L-26: a folder's own name from its name or path ("/srv/data/" is "data"); a root names itself ("/", "C:\").</summary>
    private static string UsageFolderName(string name)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(name);
        string last = Path.GetFileName(trimmed);
        return last.Length > 0 ? last : trimmed.Length > 0 ? trimmed : name;
    }

    /// <summary>What a problem's code means, in words.</summary>
    private static string ProblemText(string code) => code switch
    {
        "enumeration-unavailable" or "root-enumeration-unavailable" => "could not be listed",
        // I-01: a listing failure names its cause ("could not be listed: access denied").
        _ when AnalysisReadFailure.Reason(code) != AnalysisReadReason.Unknown => "could not be listed: " + AnalysisReadFailure.Describe(code).Reason.ToLowerInvariant(),
        "navigation-link-not-followed" => "a link: not followed",
        "special-entry-not-traversed" => "a FIFO, socket or device: not entered",
        "source-mount-boundary" or "source-volume-boundary" => "another file system: not entered",
        "cloud-directory-not-enumerated" => "a cloud folder: not downloaded to list it",
        "changed-during-observation" or "source-changed-or-boundary" or "allocation-changed-during-observation" or
            "link-count-changed-during-observation" or "extra-data-changed-during-observation" => "changed while it was read",
        "device-not-responding" => "the device did not respond",
        "depth-limit" => "deeper than the depth limit",
        _ => code.Replace('-', ' '),
    };

    /// <summary>
    /// What a person can do about an issue (L-24): for an item that was not read, the advice I-01 words with its cause; for
    /// a boundary the scan stopped at on purpose, what it means.
    /// </summary>
    private static string ProblemAdvice(string code) => AnalysisCoverage.BoundaryKind(code) switch
    {
        AnalysisBoundaryKind.Mount => "Nothing failed: a scan stays on one file system. Open that folder and press D to analyze it.",
        AnalysisBoundaryKind.NavigationLink => "Nothing failed: links are not followed. Analyze the folder it points to on its own.",
        AnalysisBoundaryKind.SpecialEntry => "Nothing failed: a FIFO, socket or device holds no files to count.",
        AnalysisBoundaryKind.CloudDirectory => "Nothing was downloaded to list it. Make it available offline, then read again with R.",
        AnalysisBoundaryKind.FolderExclusion => "Nothing failed: the analysis was told to leave this folder out.",
        AnalysisBoundaryKind { } => "Nothing failed: the scan stops at this boundary on purpose.",
        null => AnalysisReadFailure.Describe(code).Advice,
    };

    /// <summary>The real path of an observed item, rebuilt from exact names only.</summary>
    private static string? UsagePath(UsageRun run, AnalysisTree tree, ulong nodeId)
    {
        if (!ReferenceEquals(run.NodesOf, tree)) { run.Nodes = tree.Snapshot.Nodes.ToDictionary(node => node.Id); run.NodesOf = tree; }
        var names = new Stack<string>();
        for (ulong id = nodeId; ;)
        {
            if (!run.Nodes!.TryGetValue(id, out var node)) return null;
            if (node.ParentId == 0)
            {
                var root = tree.Snapshot.Roots.FirstOrDefault(r => r.Id == node.RootId);
                if (root is null || !Path.IsPathFullyQualified(root.CanonicalLocator)) return null;
                string path = root.CanonicalLocator;
                while (names.TryPop(out string? name)) path = Path.Join(path, name);
                return path;
            }
            if (!AnalysisRawNames.HasLosslessText(node) || node.Name.Length == 0 || node.Name.Contains('/') ||
                OperatingSystem.IsWindows() && node.Name.Contains('\\'))
                return null;
            names.Push(node.Name);
            if (names.Count > 4096) return null;
            id = node.ParentId;
        }
    }

    /// <summary>The table as a key on its focused row saw it: the same analysis, page, scope and focus (review round 4).</summary>
    private Func<bool> UsageAsNow(UsageRun run)
    {
        string scope = run.Scope;
        string? focus = run.FocusKey;
        return () => ReferenceEquals(_usage, run) && VisiblePage == Page.DiskUsage && run.Scope == scope && run.FocusKey == focus;
    }

    private void GoToUsageItem(UsageRun run, AnalysisTree tree, AnalysisTreeItem item, bool pathChecked = false)
    {
        if (item.Synthetic || item.NodeId is not { } id || UsagePath(run, tree, id) is not { } path)
        { _status = "This row names no single item with an exact path; open its folder from the panels."; return; }
        string full = Path.TrimEndingDirectorySeparator(path);
        if (Path.GetDirectoryName(full) is not { Length: > 0 } folder)
        { _status = "The analyzed folder itself is already open in the panel."; return; }
        var location = Location.FileSystem(folder);
        // The folder's refusal stats its path: read off the loop, and G goes when it passes (review round 3, pages #3).
        if (!pathChecked)
        {
            WhenPathAllowed(folder, UsageAsNow(run),
                () => GoToUsageItem(run, tree, item, pathChecked: true));
            return;
        }
        string name = Path.GetFileName(full);
        // The analysis stays open: D comes back to it, so a clean-up does not read everything again (the third review).
        _page = Page.Panels;
        NavigateActive(location, name);
        // The facts that matter lead: a long folder path is cut at the end of the status line.
        StatusEvidence("Focused " + TerminalText.NameEvidence(name) + "; D returns to the analysis. In " + TerminalText.PathEvidence(folder));
    }

    /// <summary>
    /// D in the table (I-04): the focused item's folder opens in the ACTIVE panel with the item focused, and once that listing
    /// settles the bin review opens as F8 opens it there. Closing the review, done or not, returns to the analysis, which was
    /// read before the removal: R reads it again for new totals.
    /// </summary>
    private void DeleteUsageItem(UsageRun run, AnalysisTree tree, AnalysisTreeItem item, bool pathChecked = false)
    {
        if (item.Synthetic || item.NodeId is not { } id || UsagePath(run, tree, id) is not { } path)
        { _status = "This row names no single item with an exact path to remove."; return; }
        string full = Path.TrimEndingDirectorySeparator(path);
        if (Path.GetDirectoryName(full) is not { Length: > 0 } folder)
        { _status = "The analyzed folder itself cannot be removed from here."; return; }
        var location = Location.FileSystem(folder);
        // The folder's refusal stats its path: read off the loop, and D goes when it passes (review round 3, pages #3).
        if (!pathChecked)
        {
            WhenPathAllowed(folder, UsageAsNow(run),
                () => DeleteUsageItem(run, tree, item, pathChecked: true));
            return;
        }
        string name = Path.GetFileName(full);
        _page = Page.Panels;
        NavigateActive(location, name);
        void Open()
        {
            // The row's item alone, whatever the panel has marked (the analysis is usually of the panel's own folder); the
            // review returns to the table, which it marks only once it opens.
            if (Active.TryGetFocused(out var focused) && focused.Name == name)
                OpenDeleteReview(permanent: false, focusedOnly: true, toUsage: true);
            else StatusEvidence(TerminalText.NameEvidence(name) + " is no longer in its folder; nothing was reviewed.");
        }
        if (!WaitForListing(Open)) Open();
    }

    /// <summary>The order's name, for the status line and the column heading.</summary>
    private static string UsageSortText(UsageRun run) => run.Sort switch
    {
        UsageSort.Name => run.Ascending ? "name, A to Z" : "name, Z to A",
        UsageSort.Files => run.Ascending ? "file count, fewest first" : "file count, most first",
        UsageSort.Modified => run.Ascending ? "time, oldest first" : "time, newest first",
        _ => run.Ascending ? "size, smallest first" : "size, largest first",
    };

    private static string MetricName(AnalysisMetric metric) => metric switch
    {
        AnalysisMetric.OnDisk => "on disk (files' blocks; folders' own are not counted)",
        AnalysisMetric.FileSize => "file size",
        AnalysisMetric.UniqueFileSize => "unique file size (hard links once)",
        _ => "files",
    };

    private static string MetricLabel(AnalysisMetric metric) => metric switch
    {
        AnalysisMetric.OnDisk => "on disk",
        AnalysisMetric.FileSize => "file size",
        AnalysisMetric.UniqueFileSize => "unique file size",
        _ => "files",
    };

    private static string UsageValue(AnalysisMetric metric, UInt128 value) => metric == AnalysisMetric.Files
        ? ((ulong)UInt128.Min(value, ulong.MaxValue)).ToString("N0", CultureInfo.InvariantCulture)
        : TerminalText.Bytes((long)UInt128.Min(value, long.MaxValue));

    /// <summary>The analyzed volume's free and total space, from the analysis's own sample of it (L-32).</summary>
    private static string UsageVolumeText(UsageRun run)
    {
        if (run.Session?.VolumeCapacities is not { Count: > 0 } capacities) return "";
        var volume = capacities.Values.First();
        static long Clamp(UInt128 value) => (long)UInt128.Min(value, long.MaxValue);
        return "  ·  " + ShortBytes(Clamp(volume.AvailableBytes)) + " free of " + ShortBytes(Clamp(volume.TotalBytes));
    }

    private void DrawDiskUsage(TerminalFrame frame)
    {
        if (_usage is not { } run) return;
        frame.Put(0, 0, "=^.^=  DISK USAGE  " + TerminalText.PathEvidence(run.Root), true, tone: FrameTone.Accent);
        var progress = run.Progress;
        var tree = run.Tree;
        ulong paths = (ulong)Math.Max(0, progress?.ObservedPaths ?? 0);
        string measure = "  measure: " + MetricLabel(run.Metric);
        string pathCount = paths.ToString("N0", CultureInfo.InvariantCulture);
        if (run.Problem is { } problem)
            frame.Put(1, 0, "Not analyzed: " + TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (run.Session is null && !run.Released)
            frame.Put(1, 0, TerminalText.AsciiOnly ? "Opening the folder for analysis..." :
                "Opening the folder for analysis…", tone: FrameTone.Muted);
        else if (!run.Finished)
            frame.Put(1, 0, (TerminalText.AsciiOnly ? "Scanning... " : "Scanning… ") +
                pathCount + " paths read" + measure + UsageVolumeText(run), limit: _width, tone: FrameTone.Muted);
        else if (tree is null || !ReferenceEquals(run.FinalTree, tree))
            frame.Put(1, 0, (TerminalText.AsciiOnly ? "Summarizing... " : "Summarizing… ") +
                pathCount + " paths read" + measure + UsageVolumeText(run), limit: _width, tone: FrameTone.Muted);
        else
        {
            bool stopped = progress?.Phase is AnalysisPhase.Stopped or AnalysisPhase.Failed;
            // A scan that reached the analysis store's limit is not done, though it finished (M-32): its totals are partial.
            bool limited = tree is not null && ScanLimited(run, tree);
            string took = run.Took is { } t ? $" in {t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s" : "";
            frame.Put(1, 0, (stopped ? $"Stopped after {pathCount} paths; the totals are partial"
                : limited ? $"Scan limit at {pathCount} paths; totals partial"
                : $"Done: {pathCount} paths{took}") + measure + UsageVolumeText(run),
                limit: _width, tone: stopped || limited ? FrameTone.Warning : FrameTone.Success);
        }
        if (tree is null)
        {
            frame.Put(_height - 1, 0, "M Measure  C/Ctrl+C Stop  Esc Panels", tone: FrameTone.Accent);
            return;
        }
        if (run.ShowProblems)
        {
            DrawUsageProblems(frame, run, tree);
            return;
        }
        var rows = UsageRows(run, tree);
        GroupUsageOffLoop(run, tree);
        int focus = UsageFocus(run, rows);
        UInt128 total = tree.ScopeValue(run.Scope);
        var scopeNames = new List<string>();
        for (string key = run.Scope; key != AnalysisTree.RootKey && scopeNames.Count < 64; key = tree.ParentOf(key))
            scopeNames.Insert(0, tree.NameOf(key));
        // L-26: the scope names its folders from the analyzed folder's own name down ("left/projects"), never ".".
        if (scopeNames.Count > 0 && Path.IsPathFullyQualified(scopeNames[0])) scopeNames[0] = UsageFolderName(scopeNames[0]);
        string scope = scopeNames.Count == 0 ? UsageFolderName(run.Root) : string.Join("/", scopeNames);
        // The total and the coverage lead and the path keeps its end, so a deep folder still shows its name (M-28). Each
        // problem once: an item that is a boundary (a mount, a link, a FIFO) is "not entered", never also "not read". The
        // counts are the scope's own, and the rest of the analysis's are counted apart (M-29).
        var (notRead, notEntered, elsewhere) = UsageCoverage(run, tree);
        string coverage = (notRead > 0 ? "  " + UiCount(notRead) + " not read" : "") +
            (notEntered > 0 ? "  " + UiCount(notEntered) + " not entered" : "") +
            (elsewhere > 0 ? "  (+" + UiCount(elsewhere) + " elsewhere)" : "");
        // L-26: the Files measure's total says what it counts ("314 files"); the table's column says it for its rows.
        string lead = UsageValue(run.Metric, total) + (run.Metric != AnalysisMetric.Files ? "" : total == 1 ? " file" : " files") + coverage;
        if (coverage.Length > 0 && _width - TerminalText.Width(lead + "  (I lists them)") - 2 >= 12) lead += "  (I lists them)";
        // The scope row is a path and location line, not a second cursor bar (M-37).
        frame.Put(2, 0, lead + "  " + TerminalText.TailCell(TerminalText.Evidence(scope), Math.Max(4, _width - TerminalText.Width(lead) - 2)),
            limit: _width, role: TerminalRole.Path);
        bool bars = _width >= 64;
        // The bar widens with the terminal (I-04), and from 100 columns each row shows its file count and time.
        int barWidth = Math.Clamp(12 + (_width - 80) / 4, 12, 40);
        bool facts = _width >= 100;
        // L-25: the header and the rows share one format, so each heading ends over its figures and the name's heading starts
        // over the names (the value's column keeps its last cell for the "?" of an unmeasured value).
        string Figures(string cursor, string value, string percent, string items, string modified) =>
            cursor + $"{value,11} {percent,7}" + (facts ? $" {items,9} {modified,10}" : "");
        string Lead(string figures, char flag) => figures + (bars ? new string(' ', barWidth + 2) : "") + $" {flag} ";
        string grouping = run.Group switch
        {
            UsageGroup.Extension => "Extension", UsageGroup.Type => "Type", UsageGroup.Age => "Modified", _ => "Name",
        };
        frame.Put(3, 0, Lead(Figures("  ", (run.Metric == AnalysisMetric.Files ? "Files" : "Size") + " ", "Share", "Items", "Modified"), ' ') +
            grouping + (run.Sort != UsageSort.Size || run.Ascending ? "  (by " + UsageSortText(run) + ")" : ""), role: TerminalRole.ColumnHeader);
        int listTop = 4, page = UsagePageRows;
        // Where the table is longer than its rows, the focused row's position at the header's end (I-13).
        PutListPosition(frame, 3, focus, rows.Length, page);
        if (rows.Length == 0)
            frame.Put(listTop, 0, run.Group != UsageGroup.None && (run.GroupWanted || run.GroupBuilding != 0) ? "Grouping the files…"
                : run.Finished ? "This folder is empty." : "Nothing read here yet.", tone: FrameTone.Muted);
        int first = Math.Clamp(focus - page / 2, 0, Math.Max(0, rows.Length - page));
        for (int i = first; i < Math.Min(rows.Length, first + page); i++)
        {
            var item = rows[i];
            bool selected = i == focus;
            // A click chooses the row; a double click opens it, as Enter does (L-66).
            string clickedKey = item.Key;
            ClickRow(listTop + i - first, () => run.FocusKey = clickedKey,
                () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
            double share = total == 0 ? 0 : (double)item.Value / (double)total;
            string value = UsageValue(run.Metric, item.Value) + (item.Unknown ? "?" : " ");
            string percent = (100 * share).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            // The bar's cells are drawn by the look below: blocks on a track in UTF-8, # on - in ASCII (M-37).
            string name = run.Group != UsageGroup.None ? TerminalText.Evidence(item.Name)
                : item.Synthetic ? "(" + item.Name + ")" : UsageName(run, tree, item) + UsageMarker(run, tree, item);
            string items = item.Kind == AnalysisKind.Directory || run.Group != UsageGroup.None ? item.Files.ToString("N0", CultureInfo.InvariantCulture) : "";
            string modified = item.ModifiedUtc?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
            // A hard link whose bytes the shared row counts is marked H, with the file size it shares (M-30).
            bool shared = !item.Synthetic && item.NodeId is { } member && SharedMembers(run, tree).Contains(member);
            string note = shared ? " (" + (item.LogicalUnknown ? "size unknown" :
                TerminalText.Bytes((long)UInt128.Min(item.LogicalSize, long.MaxValue))) + " shared)" : "";
            string figures = Figures(selected ? "> " : "  ", value, percent, items, modified);
            string rowLead = Lead(figures, shared ? 'H' : ' ');
            // A long name is cut in its middle, keeping its start and its extension (M-67); the shared note stays whole.
            name = TerminalText.NameCell(name, Math.Max(1, _width - TerminalText.Width(rowLead) - TerminalText.Width(note))) + note;
            if (selected) frame.Focus = (0, listTop + i - first); // Where screen readers follow the focus (M-65).
            frame.Put(listTop + i - first, 0, rowLead + name, selected, limit: _width,
                tone: item.Synthetic && run.Group == UsageGroup.None ? FrameTone.Muted : FrameTone.Default);
            if (bars) frame.PutBar(listTop + i - first, TerminalText.Width(figures) + 2, barWidth, share);
            // Folders in the folder role, as in the panels (M-37).
            if (!selected && !item.Synthetic && item.Kind == AnalysisKind.Directory && TerminalText.Width(rowLead) < _width)
                frame.Put(listTop + i - first, TerminalText.Width(rowLead), name, limit: _width - TerminalText.Width(rowLead),
                    role: TerminalRole.Folder);
        }
        if (rows.Length > 0)
        {
            var focused = rows[focus];
            // The focused row's whole name leads (I-04): the table cuts long names in their middle.
            string whole = run.Group != UsageGroup.None ? TerminalText.Evidence(focused.Name)
                : focused.Synthetic ? "" : UsageName(run, tree, focused) + UsageMarker(run, tree, focused);
            string when = focused.ModifiedUtc is { } changed
                ? "  ·  modified " + changed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
            string detail = run.Group != UsageGroup.None
                ? whole + "  ·  " + focused.Files.ToString("N0", CultureInfo.InvariantCulture) + (focused.Files == 1 ? " file" : " files") + when
                : (whole.Length > 0 ? whole + "  ·  " : "") + (focused.Synthetic ? focused.Name
                : focused.Kind == AnalysisKind.Directory ? focused.Files.ToString("N0", CultureInfo.InvariantCulture) +
                    (focused.Files == 1 ? " file inside" : " files inside")
                : focused.LogicalUnknown ? "File size unknown" : "File size " + TerminalText.Bytes((long)UInt128.Min(focused.LogicalSize, long.MaxValue))) + when;
            if (focused.Unknown) detail += "; some values were not measured (unreadable, changed or not supported)";
            frame.Put(_height - 3, 0, detail, limit: _width, tone: FrameTone.Muted);
        }
        if (_status.Length > 0) frame.Put(_height - 2, 0, StatusShown, limit: _width, tone: FrameTone.Muted);
        // The keys that apply, two spaces apart and with the same labels at every width; the least used give way first
        // (L-30). Enter opens only a folder, and Backspace only goes up from below the analyzed folder.
        bool opens = rows.Length > 0 && rows[focus] is { Kind: AnalysisKind.Directory, Synthetic: false } folder && tree.CanExplore(folder.Key);
        bool up = run.Up.Count > 0 || UsageTop(tree) != run.Scope && run.Scope != AnalysisTree.RootKey;
        var keys = new List<(string, int)>();
        if (opens) keys.Add(("Enter Open", 1));
        if (up) keys.Add(("Bksp Up", 2));
        keys.Add(("M Measure", 3));
        // In vi mode G is the end, so Go to is in the palette (M-47).
        if (rows.Length > 0 && run.Group == UsageGroup.None) keys.Add((_viKeys ? ": Go to" : "G Go to", 7));
        if (rows.Length > 0 && run.Group == UsageGroup.None) keys.Add(("D Delete", 8));
        keys.Add(("N/S/F/T Sort", 9));
        keys.Add(("P Group", 9));
        // A kept analysis released its scan, which an export needs (R reads it again first).
        if (run.Finished && !run.Released) keys.Add(("E Export", 8));
        keys.Add(("I Problems", 4));
        // Ctrl+C stops here as C does; on the panels it copies to FileCat's buffer (M-50).
        keys.Add(run.Finished ? ("R Read again", 6) : ("C/Ctrl+C Stop", 5));
        keys.Add(("X Discard", 6));
        if (_keptUsages.Count > 0) keys.Add(($"[ ] {UiCount(_keptUsages.Count + 1)} analyses", 5));
        keys.Add(("Esc Panels", 0));
        frame.Put(_height - 1, 0, KeyPairs(_width, [.. keys]), tone: FrameTone.Accent);
    }

    /// <summary>What was not read or not entered, each with its path and why (I).</summary>
    private void DrawUsageProblems(TerminalFrame frame, UsageRun run, AnalysisTree tree)
    {
        var problems = tree.Snapshot.Issues;
        // E as the table offers it: only once the capture is finished (review round 2, #5). The status row shows here too,
        // so a key refused on these pages says why.
        string export = run.Finished && !run.Released ? "  E Export" : "";
        bool status = _status.Length > 0;
        if (run.ShowProblemDetail && problems.Length > 0)
        {
            run.ProblemIndex = Math.Clamp(run.ProblemIndex, 0, problems.Length - 1);
            var selected = problems[run.ProblemIndex];
            string path = selected.NodeId is { } id && UsagePath(run, tree, id) is { } fullPath
                ? TerminalText.PathEvidence(fullPath) : "(an item whose path is not text)";
            // The reason, what to do about it, and the code the analysis recorded (L-24, with I-01's causes), under a title
            // with its rule, not a second cursor bar (M-37).
            frame.Put(2, 0, $"Issue {UiCount(run.ProblemIndex + 1)} of {UiCount(problems.Length)}", role: TerminalRole.TitleActive);
            DrawDetails(frame, [("Reason  " + ProblemText(selected.Code), FrameTone.Warning),
                ("Path  " + path, FrameTone.Target),
                ("What to do  " + ProblemAdvice(selected.Code), FrameTone.Default),
                ("Recorded as  " + TerminalText.Evidence(selected.Code), FrameTone.Muted)], 4, _height - (status ? 2 : 1));
            if (status) frame.Put(_height - 2, 0, StatusShown, limit: _width, tone: FrameTone.Muted);
            frame.Put(_height - 1, 0, "Up/Down PgUp/PgDn Scroll  I Table" + export + "  Esc Issues", tone: FrameTone.Accent);
            return;
        }
        string count = problems.Length.ToString("N0", CultureInfo.InvariantCulture);
        frame.Put(2, 0, count + (problems.Length == 1 ? " item" : " items") + " not read or not entered" +
            (tree.Snapshot.IssueTotals.Values.Aggregate(0ul, (sum, value) => sum + value) > (ulong)problems.Length ? " (a sample)" : ""),
            limit: _width, role: TerminalRole.TitleActive);
        int top = 4, page = Math.Max(1, _height - (status ? 6 : 5));
        run.ProblemIndex = Math.Clamp(run.ProblemIndex, 0, Math.Max(0, problems.Length - 1));
        int first = Math.Clamp(run.ProblemIndex - page / 2, 0, Math.Max(0, problems.Length - page));
        if (problems.Length == 0) frame.Put(top, 0, "No unread or boundary items in this capture.", tone: FrameTone.Muted);
        for (int i = first; i < Math.Min(problems.Length, first + page); i++)
        {
            var issue = problems[i];
            string where = issue.NodeId is { } id && UsagePath(run, tree, id) is { } path
                ? TerminalText.PathEvidence(path) : "(an item whose path is not text)";
            string why = ProblemText(issue.Code) + ": ";
            bool selected = i == run.ProblemIndex;
            string prefix = selected ? "> " : "  ";
            if (selected) frame.Focus = (0, top + i - first); // M-65.
            frame.Put(top + i - first, 0, prefix + why + TerminalText.TailCell(where,
                Math.Max(10, _width - 1 - prefix.Length - why.Length)), selected, limit: _width,
                tone: AnalysisCoverage.BoundaryKind(issue.Code) is null ? FrameTone.Warning : FrameTone.Muted);
        }
        if (status) frame.Put(_height - 2, 0, StatusShown, limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Up/Down PgUp/PgDn Choose  Enter Full path  I Table" + export + "  Esc Table",
            "Up/Down Pick  Enter Full path  I Table" + export + "  Esc Table"), tone: FrameTone.Accent);
    }

    private void DisposeDiskUsage()
    {
        if (_usage is not { } run) return;
        _usage = null;
        run.Stop.Cancel();
        run.Refresh?.Dispose();
        run.Refresh = null;
        // Disposal stops the scan; the session releases its source once a running native request returns.
        run.Session?.Dispose();
    }
}
