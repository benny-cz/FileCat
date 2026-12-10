using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

/// <summary>Owns one analysis tab. Observations, displayed projection and selection never become action authority.</summary>
public sealed partial class DiskSpaceViewModel : IDisposable
{
    private readonly AppServices? _services;
    private readonly TimeZoneInfo? _zone;
    private readonly Func<string, IAnalysisBackend> _prepareSource = Prepare;
    private CancellationTokenSource? _preparationCancel;
    private string? _preparationDevice;
    private AnalysisSession? _session;
    private AnalysisSnapshotLease? _lease;
    private AnalysisSnapshot? _observation;
    /// <summary>The observations this view shows or was opened with, before their tree is built (L-04 names the tab by them).</summary>
    internal AnalysisSnapshot? Observation => _observation;
    private AnalysisSnapshotLease? _capturedOwner;
    private CancellationTokenSource? _projectionCancel;
    private sealed record PendingProjection(AnalysisTree Tree, TableTree Order, AnalysisSnapshotLease? Lease, string Scope,
        AnalysisTableSort Sort, bool Descending, string PublishedScope, string? Focus, int Generation, AnalysisSavedView View);
    private PendingProjection? _pending;
    private AnalysisSavedView? _publishedView;
    private bool _disposed, _building, _rebuildRequested;
    private int _generation, _interaction;
    private readonly List<IAnalysisBackend> _prepared = [];
    private ImmutableArray<string> _preparedInput = [];
    public AnalysisSelectionState Selection { get; } = new();
    public AnalysisTree? Tree { get; private set; }
    public ImmutableArray<AnalysisTreeItem> Rows { get; private set; } = [];
    public AnalysisMetric Metric { get; set; } = AnalysisMetric.OnDisk;
    public string Chart { get; set; } = "Treemap";
    public AnalysisColorDimension ColorDimension { get; set; } = AnalysisColorDimension.FileType;
    private AnalysisGroupingDimension _grouping;
    public AnalysisGroupingDimension Grouping
    {
        get => _grouping;
        set { if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value)); if (_grouping != value) ForgetExpanded(); _grouping = value; _hierarchyTarget = null; }
    }
    public AnalysisComponentPreset Components { get; set; }
    public string Query { get; set; } = "";
    public string? RootFilter { get; set; }
    public bool CaseSensitive { get; set; }
    public bool ShowUnknownFilterResults { get; set; }
    public string Status { get; private set; } = "Choose locations. Standard analysis reads metadata, not file contents.";
    public string? FilterError { get; private set; }
    public string? ResolvedTargets { get; private set; }
    public string? AcquisitionNotice { get; private set; }
    public bool Dirty { get; private set; }
    public bool IsPreparing { get; private set; }
    public AnalysisPhase Phase { get; private set; } = AnalysisPhase.Ready;
    public ulong SourceCloseFailures { get; private set; }
    public bool Running => Phase is AnalysisPhase.Scanning or AnalysisPhase.Pausing or AnalysisPhase.Paused or AnalysisPhase.Refreshing;
    public bool HasTemporaryWork => !_disposed && (Comparison is not null && ComparisonHasTemporaryWork || IsPreparing || Running || HasDeferredSelection || _prepared.Count > 0 || Selection.Marks.Count > 0 || Selection.Basket.Count > 0 ||
        !DisplayedRevisionSaved && (_savedCopyLost || _session is not null || _observation is { Origin: AnalysisOrigin.LiveSession, Persistence: AnalysisPersistence.Temporary }));
    public event Action? Changed;
    public DiskSpaceViewModel(AppServices services) : this(services, Prepare) { }
    internal DiskSpaceViewModel(AppServices services, bool indexedStorage) : this(services, Prepare, indexedStorage) { }
    internal DiskSpaceViewModel(AppServices services, Func<string, IAnalysisBackend> prepare, bool indexedStorage = false)
    { _services = services; services.AnalysisSavedReferences.Track(this); _zone = TimeZoneInfo.Local; _prepareSource = prepare; _indexedStorage = indexedStorage; }
    public DiskSpaceViewModel(AnalysisSnapshot observations)
    {
        _observation = observations;
        // The recorded phase is historical data. Opening an inventory never starts or resumes its old scan.
        Phase = observations.Phase is AnalysisPhase.Ready or AnalysisPhase.Scanning or AnalysisPhase.Pausing or AnalysisPhase.Paused or AnalysisPhase.Refreshing
            ? AnalysisPhase.Stopped : observations.Phase;
        try { _zone = TimeZoneInfo.FindSystemTimeZoneById(observations.Identity.TimeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { _zone = null; }
        AcquisitionNotice = PrivateBoundaryNotice(observations);
        Status = "Observation view. Current filesystem actions require an explicit live source binding.";
    }
    // Transfers one captured-data owner, not source/backend authority. The store's shared memory
    // reservation remains held through this view, its publications and any canceled actual workers.
    internal DiskSpaceViewModel(AnalysisSnapshotLease observations, AppServices? services, bool memoryFallback) : this(observations.Snapshot)
    {
        _capturedOwner = observations; _services = services;
        services?.AnalysisSavedReferences.Track(this);
        _privateStorageUnavailable = observations.Snapshot.Identity.HostProfileIdentity is null;
        if (memoryFallback)
        {
            AcquisitionNotice = "Secure scratch is unavailable. This analysis uses bounded memory." + (AcquisitionNotice is { } notice ? " " + notice : "");
            Status = "Memory analysis. Current filesystem actions require a fresh live source binding.";
        }
        if (observations.Snapshot.Identity.HostProfileIdentity is not { HasHostContext: true })
            ContinuityNotice = "Host/profile continuity is unknown. Comparison uses recorded paths.";
    }
    private static IAnalysisBackend Prepare(string path) => OperatingSystem.IsWindows()
        ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path) : new UnixAnalysisBackend(path);
    /// <summary>L-19: whether captured locations are the typed ones, as Start would bind them (a bare drive is its root).</summary>
    internal static bool SameLocations(IReadOnlyList<RootBinding> bound, IReadOnlyList<string> typed)
    {
        if (bound.Count == 0 || bound.Count != typed.Count) return false;
        try { return bound.Zip(typed).All(pair => SameLocator(pair.First.CanonicalLocator, Path.GetFullPath(TypedRoot(pair.Second)))); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
    private static bool SameLocator(string a, string b)
    {
        if (a.StartsWith("\\\\?\\", StringComparison.Ordinal)) a = a[4..];
        return a.TrimEnd(Path.DirectorySeparatorChar).Equals(b.TrimEnd(Path.DirectorySeparatorChar), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
    private void UpdateProgress(AnalysisProgress progress)
    {
        if (_disposed || IsRescanning || _capturedPreviewNotice is not null) return;
        Phase = progress.Phase; Dirty = true; TrackScanProgress(progress); _previewLimited |= progress.PreviewLimited;
        SourceCloseFailures = progress.SourceCloseFailures;
        string brief = FastNtfsInUse ? progress.Phase switch
        {
            AnalysisPhase.Failed => "Fast NTFS scan could not finish. Standard analysis is available in a new tab.",
            AnalysisPhase.Stopped when progress.NtfsAuthorizationDeclined => "Fast NTFS authorization was declined. Use standard analysis or request fresh approval in a new tab.",
            AnalysisPhase.Stopped => "Fast NTFS scan stopped. Standard analysis is available in a new tab.",
            AnalysisPhase.Scanning when progress.WaitingForNtfsAuthorization => "Waiting for Fast NTFS authorization. You can stop the scan.",
            AnalysisPhase.Pausing when progress.NtfsDiscoveryRecords is not null => "Waiting for the Fast NTFS helper to confirm it has paused.",
            AnalysisPhase.Paused when progress.NtfsDiscoveryRecords is { } count => $"Fast NTFS helper paused · {count:N0} discovery records.",
            _ when progress.NtfsDiscoveryRecords is { } records => $"Reading approved NTFS metadata · {records:N0} discovery records.",
            _ => $"Fast NTFS · {PhaseLabel(progress.Phase)} · {progress.ObservedPaths:N0} observed paths · {progress.Issues:N0} issues. Coverage is partial."
        } : PhaseLabel(progress.Phase) + " · " + $"{progress.Issues:N0} " + (progress.Issues == 1 ? "issue" : "issues") + (_scanStarted ? "" :
            $" · {progress.ObservedPaths:N0} " + (progress.ObservedPaths == 1 ? "path" : "paths") + " read");
        SetStatus(brief +
            (progress.MemoryFallback ? " · low-memory mode: the scan stops with partial results if memory runs out" : "") +
            (SourceCloseFailures == 0 ? "" : $" Source cleanup reported {SourceCloseFailures:N0} " + (SourceCloseFailures == 1 ? "failure" : "failures") + "; close was not retried."));
    }
    public void PauseOrResume() { var active = _rescanSession ?? _session; if (Phase == AnalysisPhase.Paused || Phase == AnalysisPhase.Pausing) active?.Resume(); else active?.Pause(); }
    public void Stop()
    {
        if (_preparationCancel is { } preparation)
        {
            preparation.Cancel(); SetStatus("Stopping location binding. Waiting for its native request to return…");
        }
        (_rescanSession ?? _session)?.Stop();
    }
    public void SetStatus(string text) { if (_disposed) return; Status = text; Changed?.Invoke(); }
    public async Task RebuildAsync(bool force = false, CancellationToken cancellation = default)
    {
        if (_disposed || Comparison is not null) return;
        if (_building) { if (force) { _rebuildRequested = true; _projectionCancel?.Cancel(); } return; }
        // While the recorded result takes over this preview, the displayed revision stays as it is; the view catches up after.
        if (_viewHolds > 0) { _rebuildRequested |= force; Dirty |= force; return; }
        if (!force && !Dirty && Tree is not null) return;
        using var actualWork = _actualWork.Enter();
        _building = true; Dirty = false;
        int generation = ++_generation;
        _projectionCancel?.Cancel(); _projectionCancel?.Dispose(); _projectionCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = _projectionCancel.Token;
        string query = Query, scope = Selection.Scope; var metric = Metric; bool sensitive = CaseSensitive; string? root = RootFilter;
        var sort = Sort; bool descending = SortDescending; var expanded = _expanded;
        var grouping = Grouping; var previousGrouping = Tree?.GroupingDimension; var hierarchyTarget = _hierarchyTarget;
        // M-14: a live scan applies the panel filter once it finishes; a tab that rescans into a new tab keeps showing its
        // previous complete result, so its filter stays applied.
        string? panelFilter = Running && !IsRescanning ? null : PanelFilter;
        if (string.IsNullOrWhiteSpace(query) && root is null && panelFilter is null) ShowUnknownFilterResults = false;
        bool showUnknown = ShowUnknownFilterResults;
        AnalysisSnapshotLease? nextLease = null;
        TableTree? nextOrder = null;
        try
        {
            var built = await Task.Run<(AnalysisTree Tree, TableTree Order, string Scope)?>(() =>
            {
                nextLease = _session?.AcquireSnapshot() ?? _inventory?.Retain() ?? _capturedOwner?.Retain();
                var s = nextLease?.Snapshot ?? _observation;
                if (s is null) return null;
                var capturedView = new AnalysisSavedView(metric, Chart, query, root, scope, sensitive, showUnknown, sort, descending)
                { Grouping = grouping, RootDisplayIds = _rootDisplayIds, PanelFilter = panelFilter };
                var tree = BuildCapturedTree(s, capturedView, _zone, token);
                string effectiveScope = ProjectionScope(tree, scope, previousGrouping, hierarchyTarget);
                nextOrder = BuildTable(tree, effectiveScope, expanded, sort, descending, token);
                return (Tree: tree, Order: nextOrder, Scope: effectiveScope);
            }, token);
            if (_disposed || token.IsCancellationRequested || generation != _generation || built is null) { nextLease?.Dispose(); nextOrder?.Dispose(); return; }
            // I-03: folders opened or closed while the projection was built show as they are now. Published with the open
            // folders of the build's start, a table closed them until their rows were ordered again, and the selection inside
            // them, with the keys moving it, fell back to their folders' level meanwhile.
            while (scope != Selection.Scope || !ReferenceEquals(expanded, _expanded))
            {
                scope = Selection.Scope; expanded = _expanded; string requestedScope = ProjectionScope(built.Value.Tree, scope, previousGrouping, hierarchyTarget);
                nextOrder?.Dispose(); nextOrder = null;
                nextOrder = await Task.Run(() => BuildTable(built.Value.Tree, requestedScope, expanded, sort, descending, token), token);
                built = (built.Value.Tree, nextOrder, requestedScope);
            }
            if (_disposed || token.IsCancellationRequested || Sort != sort || SortDescending != descending || Grouping != grouping) { nextLease?.Dispose(); nextOrder?.Dispose(); return; }
            FilterError = null;
            var view = new AnalysisSavedView(metric, Chart, query, root, built.Value.Scope, sensitive, showUnknown, sort, descending)
            { Grouping = grouping, ColorDimension = ColorDimension, RootDisplayIds = _rootDisplayIds, PanelFilter = panelFilter };
            if (_interaction > 0)
            {
                _pending?.Lease?.Dispose(); _pending?.Order.Dispose(); _pending = new(built.Value.Tree, built.Value.Order, nextLease, scope, sort, descending,
                    built.Value.Scope, HierarchyFocus(built.Value.Tree, hierarchyTarget), generation, view); nextLease = null; nextOrder = null;
                SetStatus("New results available. The current interaction keeps its original targets.");
            }
            else
            {
                var publishedLease = nextLease; nextLease = null; nextOrder = null;
                Publish(built.Value.Tree, built.Value.Order, publishedLease, built.Value.Scope, HierarchyFocus(built.Value.Tree, hierarchyTarget), view);
            }
        }
        catch (OperationCanceledException) { nextLease?.Dispose(); nextOrder?.Dispose(); }
        catch (ObjectDisposedException) when (_disposed || token.IsCancellationRequested) { nextLease?.Dispose(); nextOrder?.Dispose(); }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidDataException or ArgumentOutOfRangeException)
        { nextLease?.Dispose(); nextOrder?.Dispose(); FilterError = "Filter not applied. " + AnalysisNames.Display(ex.Message, 240); Changed?.Invoke(); }
        catch (InvalidOperationException ex)
        { nextLease?.Dispose(); nextOrder?.Dispose(); SetStatus("View not applied. " + AnalysisNames.Display(ex.Message, 240)); }
        finally
        {
            _building = false;
            var idle = _buildIdle; _buildIdle = null; idle?.TrySetResult();
            if (_rebuildRequested && !_disposed && _viewHolds == 0) { _rebuildRequested = false; await RebuildAsync(true, cancellation); }
        }
    }
    private void Publish(AnalysisTree tree, TableTree order, AnalysisSnapshotLease? lease, string scope, string? focus, AnalysisSavedView view)
    {
        try { Selection.BindIdentity(tree.Snapshot.Identity); }
        catch { lease?.Dispose(); order.Dispose(); throw; }
        if (_session is not null)
            AcquisitionNotice = (IsIndexedRuntimePreview ? "This view displays the bounded preview." :
                _acquisition?.MemoryPreparationNotice ?? "This analysis uses bounded memory. It stops with partial results if the memory limit is reached.") +
                (PrivateBoundaryNotice(tree.Snapshot) is { } notice ? " " + notice : "");
        if (Tree is not null && Tree.GroupingDimension != tree.GroupingDimension) Selection.ResetNavigation(scope);
        // M-02: the synthetic root of one folder shows as that folder; the same level, so focus and history stay.
        else if (Selection.Scope == AnalysisTree.RootKey && scope == SingleRootFolder(tree)) Selection.ReplaceScope(scope);
        else if (Selection.Scope != scope) Selection.ResetNavigation(scope);
        if (focus is not null) Selection.SetFocus(focus);
        if (tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy && _hierarchyTarget is not null)
        {
            Status = focus is null ? "The selected entry is absent from this captured revision. Showing the captured top level." : "Showing the entry in its captured folder. The live location was not opened.";
            _hierarchyTarget = null;
        }
        RebindTableRangeOrder(tree, order);
        var old = _lease; var oldOrder = _orderedRows; _lease = lease; _orderedRows = order; Tree = tree; Rows = order.Rows; _observation = tree.Snapshot;
        _publishedView = view;
        try { Changed?.Invoke(); } finally { old?.Dispose(); oldOrder?.Dispose(); }
        AfterTablePublished();
    }
    private int _viewHolds;
    private TaskCompletionSource? _buildIdle;

    /// <summary>
    /// Holds this view's rebuilds, after the one in flight has finished, until the result is disposed. Opening the recorded
    /// result hands this preview's displayed revision to a new tab; a rebuild running at that moment made the handoff
    /// fail with "Finish the current view update", although nothing the user did was in the way.
    /// </summary>
    internal async Task<IDisposable> HoldViewUpdatesAsync(CancellationToken cancellation)
    {
        _viewHolds++;
        var hold = new ViewHold(this);
        try { while (_building) await (_buildIdle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(cancellation); }
        catch { hold.Dispose(); throw; }
        return hold;
    }
    private sealed class ViewHold(DiskSpaceViewModel model) : IDisposable
    {
        private DiskSpaceViewModel? _model = model;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _model, null) is not { } owner || --owner._viewHolds > 0 || owner._disposed) return;
            if (owner._rebuildRequested) { owner._rebuildRequested = false; _ = owner.RebuildAsync(true); }
        }
    }
    public void Interaction(bool start)
    {
        _interaction = Math.Max(0, _interaction + (start ? 1 : -1));
        if (_interaction == 0 && _pending is { } pending)
        {
            _pending = null;
            if (pending.Generation == _generation && pending.Scope == Selection.Scope && pending.Sort == Sort && pending.Descending == SortDescending && pending.Tree.GroupingDimension == Grouping)
                Publish(pending.Tree, pending.Order, pending.Lease, pending.PublishedScope, pending.Focus, pending.View);
            else { pending.Lease?.Dispose(); pending.Order.Dispose(); _ = RebuildAsync(true); }
        }
    }
    public void Focus(string key, bool toggleMark = false, bool open = false)
    {
        SetTableAnchor(key);
        Selection.SetFocus(key);
        if (toggleMark && Tree?.Items.GetValueOrDefault(key)?.NodeId is { } id)
        { try { Selection.ToggleMark(id); } catch (InvalidOperationException ex) { SetStatus(ex.Message); } }
        if (open && Tree is { } tree && tree.CanExplore(key))
        { NavigateRows(key, () => Selection.Navigate(key)); }
        else if (open && Tree is { GroupingDimension: not AnalysisGroupingDimension.FolderHierarchy } grouped && grouped.Items.GetValueOrDefault(key) is { NodeId: not null, Kind: AnalysisKind.Directory })
        { _ = ShowFocusedInHierarchyAsync(); }
        Changed?.Invoke();
    }
    // M-02: a single folder is the top; Up there stays.
    public void Parent()
    {
        if (Tree is not { } tree || Selection.Scope == SingleRootFolder(tree)) return;
        string parent = tree.ParentOf(Selection.Scope); NavigateRows(parent, () => Selection.Navigate(parent));
    }
    public void Back() { if (Selection.BackScope is { } scope) NavigateRows(scope, Selection.Back); else _rowOrderCancel?.Cancel(); }
    public void Forward() { if (Selection.ForwardScope is { } scope) NavigateRows(scope, Selection.Forward); else _rowOrderCancel?.Cancel(); }
    private async void NavigateRows(string scope, Action commit)
    {
        _rowOrderCancel?.Cancel();
        var tree = Tree; string previousScope = Selection.Scope; var sort = Sort; bool descending = SortDescending; var expanded = _expanded;
        if (_disposed || tree is null || scope == previousScope) return;
        if (!tree.Items.ContainsKey(scope) && !scope.StartsWith("other:", StringComparison.Ordinal))
        { SetStatus("That captured location is no longer present in this revision."); return; }
        // Navigation can outlive the tab while its actual CPU worker unwinds cancellation.
        AnalysisSnapshotLease? retained = null;
        IDisposable? actualWork = null;
        var cancellation = new CancellationTokenSource(); _rowOrderCancel = cancellation;
        TableTree? order = null;
        // Keep chart/table/breadcrumb/history on one published scope until actual admission
        // succeeds. Incoming scan revisions stay pending during this CPU interaction.
        Interaction(true);
        try
        {
            actualWork = _actualWork.Enter();
            retained = _lease?.Retain();
            while (true)
            {
                order = await Task.Run(() => BuildTable(tree, scope, expanded, sort, descending, cancellation.Token), cancellation.Token);
                if (_disposed || cancellation.IsCancellationRequested || Tree != tree || Selection.Scope != previousScope) return;
                if (Sort == sort && SortDescending == descending) break;
                order.Dispose(); order = null; sort = Sort; descending = SortDescending;
            }
            commit();
            var previous = _orderedRows; _orderedRows = order; Rows = order.Rows; order = null;
            if (_publishedView is { } shown) _publishedView = shown with { Sort = sort, SortDescending = descending };
            try { SetStatus("Viewing captured location: " + AnalysisNames.Display(tree.NameOf(scope), 120) + "."); } finally { previous?.Dispose(); }
            AfterTablePublished();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or InvalidOperationException)
        { SetStatus("This scope could not be displayed: " + AnalysisNames.Display(ex.Message, 240)); }
        finally
        {
            order?.Dispose(); if (ReferenceEquals(_rowOrderCancel, cancellation)) _rowOrderCancel = null;
            try { cancellation.Dispose(); Interaction(false); }
            finally { retained?.Dispose(); actualWork?.Dispose(); }
        }
    }
    public void ToggleFocusedMark() { if (Selection.Focus is { } key) Focus(key, toggleMark: true); }
    public void MarkCurrentMembers()
    {
        if (Tree is not { } tree) return;
        try { Selection.MarkCaptured(tree.CaptureMembers(Selection.Focus ?? Selection.Scope)); Changed?.Invoke(); }
        catch (InvalidOperationException ex) { SetStatus(ex.Message); }
    }
    public void StageSelection()
    {
        var ids = Selection.Marks;
        if (ids.Count == 0 && Tree?.Items.GetValueOrDefault(Selection.Focus ?? "")?.NodeId is { } id) ids = ids.Add(id);
        try { Selection.StageCaptured(ids); Changed?.Invoke(); }
        catch (InvalidOperationException ex) { SetStatus(ex.Message); }
    }
    public string? FocusedPath() => FocusedClipboardPath().Path;

    internal (string? Path, string Refusal) FocusedClipboardPath()
    {
        if (Tree is not { } tree || tree.Items.GetValueOrDefault(Selection.Focus ?? "")?.CapturedNode is not { } node)
            return (null, "Choose a captured entry with a literal path.");
        return AnalysisClipboardPath.Format(tree.Snapshot.Roots.First(root => root.Id == node.RootId), ClipboardAncestry(tree, node));
    }
    public string FocusedDisplayPath() => FocusedDisplayPath(out _);

    internal string FocusedDisplayPath(out string? boundary)
    {
        boundary = null;
        if (Tree is not { } tree || tree.Items.GetValueOrDefault(Selection.Focus ?? "")?.CapturedNode is not { } node) return "Accounting group";
        boundary = node.IssueCodes.Select(DescribeBoundary).FirstOrDefault(description => description is not null);
        var root = tree.Snapshot.Roots.First(r => r.Id == node.RootId);
        var (path, refusal) = AnalysisClipboardPath.Format(root, ClipboardAncestry(tree, node));
        return path is not null ? WithoutLongPathPrefix(AnalysisNames.DisplayPath(path, root.NameRules)) : refusal;
    }

    private static IEnumerable<AnalysisClipboardPath.Part> ClipboardAncestry(AnalysisTree tree, AnalysisNode node)
    {
        var current = node;
        while (true)
        {
            yield return new(current.Name, current.NameEncoding, current.RawName, current.ParentId == 0);
            if (current.ParentId == 0 || tree.Items.GetValueOrDefault(AnalysisTree.Key(current.ParentId))?.CapturedNode is not { } parent)
                yield break;
            current = parent;
        }
    }
    internal static string? DescribeBoundary(string code) => code switch
    {
        AnalysisFolderExclusions.IssueCode => "This folder and its contents were skipped under the captured folder exclusion rules.",
        "private-analysis-state-excluded" => "The scan excluded FileCat’s private analysis state.",
        "source-mount-boundary" or "source-volume-boundary" => "The scan stopped at this filesystem boundary.",
        "cloud-directory-not-enumerated" => "The scan recorded this cloud directory as a boundary and skipped its contents.",
        _ => null
    };
    public static string RelativePath(AnalysisNode node, IReadOnlyDictionary<ulong, AnalysisNode> nodes)
    {
        var names = new Stack<string>(); int depth = 0;
        while (node.ParentId != 0)
        {
            if (++depth > AnalysisLimits.Depth) throw new InvalidDataException("Invalid observation ancestry.");
            names.Push(node.Name); node = nodes[node.ParentId];
        }
        return string.Join('/', names);
    }
    public static string StatusText(AnalysisTreeItem item) => !item.IncludedByPolicy ? "Excluded by policy"
        : item.MetadataState != MeasurementState.Known ? MetadataLabel(item.MetadataState)
        : item.IsFilterContext ? "Alias context"
        : item.IsNonFileLeaf ? item.Kind == AnalysisKind.Link ? "Link not followed" : "Special entry not traversed"
        : item.IdentityUnverified > 0 ? "Identity unverified" : item.Unknown ? "Partial" : item.SharedElsewhere ? "Shared links" : item.Synthetic ? "Group" : "Observed";
    internal const string SharedHierarchyExplanation =
        "When several names refer to one file, the chart counts its measured amount once at their common parent in this analysis. Removing one name can leave the file reachable through its other names.";

    internal static string MetricTitle(AnalysisMetric metric) => metric switch
    {
        AnalysisMetric.FileSize => "File size",
        AnalysisMetric.UniqueFileSize => "Unique file size",
        AnalysisMetric.OnDisk => "On disk — reported",
        _ => "Files"
    };

    internal static string InspectorMeasurements(AnalysisTreeItem item, AnalysisMetric metric)
    {
        if (!item.IncludedByPolicy) return "Excluded by policy";
        var (coverage, amount, details) = InspectorReading(item, metric);
        return (coverage.Length == 0 ? "" : coverage + "\n") + amount + "\n" + details;
    }

    internal static (string Coverage, string Amount, string Details) InspectorReading(AnalysisTreeItem item, AnalysisMetric metric)
    {
        string value = ValueText(item, metric);
        bool shared = item.Synthetic && item.Key.StartsWith("shared:", StringComparison.Ordinal);
        if (shared && value != "Unknown" && metric is AnalysisMetric.OnDisk or AnalysisMetric.UniqueFileSize)
            value += " counted once here";
        string logical = LogicalText(item);
        string fileSize = item.ReferenceLogical is { } references
            ? $"File size across {references.Files:N0} matching {(references.Files == 1 ? "path" : "paths")}: " +
                (references.UnknownFiles != 0 && references.KnownBytes == 0 ? "Unknown" :
                    Bytes(references.KnownBytes) + (references.UnknownFiles == 0 ? "" : " known (partial)")) + "\n"
            : metric == AnalysisMetric.FileSize && value == logical ? "" : "File size: " + logical + "\n";
        string coverage = item.Kind == AnalysisKind.Directory && item.NamespaceIncomplete
            ? item.MetadataState == MeasurementState.Failed && item.Files == 0
                ? "Folder contents were not read. Its size is unknown."
                : "Some folder contents were not observed."
            : "";
        return (coverage, $"{MetricTitle(metric)}: {value}", fileSize + $"File paths: {FilePathsText(item)}" +
            (EntryExplanation(item) is { } explanation ? "\n" + explanation : ""));
    }

    internal static string InspectorExactMeasurements(AnalysisTreeItem item, AnalysisMetric metric) =>
        $"{MetricTitle(metric)}: {ValueText(item, metric, true)}\nFile size: {LogicalText(item, true)}";

    public static string? EntryExplanation(AnalysisTreeItem item) => item.Synthetic && item.Key.StartsWith("shared:", StringComparison.Ordinal)
        ? SharedHierarchyExplanation
        : item.IsFilterContext
        ? "Nonmatching hard-link alias context. It explains the shared charge location and contributes no extra matches, logical bytes or files to this filtered view. Mark matching files excludes this context entry."
        : !item.IsNonFileLeaf ? null : item.Kind == AnalysisKind.Link
        ? "Navigation link. Its target was not followed or measured. It contributes no file size, allocation or regular-file count to this analysis."
        : "Special entry. The scan did not traverse it or open it for content. It contributes no file size, allocation or regular-file count to this analysis.";
    public static string LogicalText(AnalysisTreeItem item, bool exact = false) => !item.IncludedByPolicy ? "Excluded"
        : item.IsFilterContext ? "Not a match"
        : item.IsNonFileLeaf ? "Not measured"
        : item.ReferenceLogical is { } references ? (references.UnknownFiles != 0 && references.KnownBytes == 0 ? "Unknown" :
            (exact ? references.KnownBytes.ToString(CultureInfo.InvariantCulture) + " bytes" : Bytes(references.KnownBytes)) + (references.UnknownFiles != 0 ? " known" : "")) + " (references)"
        : item.LogicalUnknown && item.LogicalSize == 0 ? "Unknown"
        : (exact ? item.LogicalSize.ToString(CultureInfo.InvariantCulture) + " bytes" : Bytes(item.LogicalSize)) + (item.LogicalUnknown ? " known" : "");
    /// <summary>
    /// M-19: the file count as a row's accessible name reads it. Review round 1, #17: only a count takes the unit ("12
    /// files", "1 file", "12 file references"); a value that is no count keeps the label first, as "file size" does
    /// ("files Excluded", "files Not counted"), where appending the unit read "Excluded files".
    /// </summary>
    internal static string FilesPhrase(AnalysisTreeItem item)
    {
        static string Count(ulong count, string one, string many) => count.ToString("N0", CultureInfo.CurrentCulture) + " " + (count == 1 ? one : many);
        if (!item.IncludedByPolicy || item.IsNonFileLeaf) return "files " + FilePathsText(item);
        if (item.ReferenceLogical is { } references) return Count(references.Files, "file reference", "file references");
        return Count(item.Files, "file", "files") + (item.NamespaceIncomplete ? " observed (coverage partial)" : "");
    }
    public static string FilePathsText(AnalysisTreeItem item) => !item.IncludedByPolicy ? "Excluded" : item.IsNonFileLeaf ? "Not counted"
        : item.ReferenceLogical is { } references ? references.Files.ToString("N0", CultureInfo.CurrentCulture) + " references"
        : item.Files.ToString("N0", CultureInfo.CurrentCulture) + (item.NamespaceIncomplete ? " observed (coverage partial)" : "");
    public static string ValueText(AnalysisTreeItem item, AnalysisMetric metric, bool exact = false) => !item.IncludedByPolicy ? "Excluded"
        : item.IsFilterContext ? "Context — not a match"
        : item.IsNonFileLeaf ? metric == AnalysisMetric.Files ? "Not counted" : "Not measured"
        : item.SharedElsewhere && item.Value == 0 ? item.ChargeLocation ?? "Shared at ancestor"
        : item.Unknown && item.Value == 0 ? "Unknown" : metric == AnalysisMetric.Files ? item.Value.ToString(exact ? "0" : "N0", exact ? CultureInfo.InvariantCulture : CultureInfo.CurrentCulture)
        : (exact ? item.Value.ToString(CultureInfo.InvariantCulture) + " bytes" : Bytes(item.Value)) +
        (item.IdentityUnverified > 0 && metric == AnalysisMetric.OnDisk ? " · unverified" : item.Unknown ? " known" : "");
    public string ScopeSummary
    {
        get
        {
            var (amount, details) = ScopeReading(compact: false);
            return details.Length == 0 ? amount : amount + " · " + details;
        }
    }

    internal (string Amount, string Details) ScopeReading(bool compact)
    {
        // M-03: a plain reading in the user's culture ("94,4 MiB on disk · 2 335 files · some sizes unknown"); the
        // qualifiers it drops are in the tooltips and Coverage details.
        if (Tree is not { } tree) return ("No measurements yet", "");
        var metric = tree.Projection.Metric;
        if (metric == AnalysisMetric.OnDisk && !tree.Projection.Totals.CompatibleBasis)
            return ("No combined size on disk: the locations measure allocation differently", "");
        string scope = Selection.Scope;
        UInt128 value = tree.ScopeValue(scope);
        var item = tree.Items.GetValueOrDefault(scope);
        string amount = metric == AnalysisMetric.Files
            ? value.ToString("N0", CultureInfo.CurrentCulture) + (value == 1 ? " file" : " files")
            : Bytes(value) + " " + MeasureNoun(metric);
        var details = new[]
        {
            item is null || metric == AnalysisMetric.Files ? null : item.ReferenceLogical is not null ? FilePathsText(item) :
                item.Files.ToString("N0", CultureInfo.CurrentCulture) + (item.Files == 1 ? " file" : " files"),
            item is not null && item.IdentityUnverified > 0 ? IdentityNote(item.IdentityUnverified, metric) : null,
            tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy ? null : AnalysisGroupingRules.Title(tree.GroupingDimension),
            item?.Unknown == true ? "some sizes unknown" : null
        };
        return (amount, string.Join(" · ", details.OfType<string>()));
    }
    /// <summary>
    /// M-03: what the reading says of bytes from files whose identity is not verified: left out of unique size, counted
    /// in the other measures. Both views' readings say it the same way (review round 3, n2).
    /// </summary>
    internal static string IdentityNote(UInt128 unverified, AnalysisMetric metric) => metric == AnalysisMetric.UniqueFileSize
        ? Bytes(unverified) + " left out: identity not verified" : Bytes(unverified) + " from files whose identity is not verified";
    /// <summary>
    /// M-03: a Windows path as people write it, without the long-path prefix: \\?\C:\… shows as C:\… and \\?\UNC\server\…
    /// as \\server\…. Copied paths keep the prefix, which opens them reliably.
    /// </summary>
    internal static string WithoutLongPathPrefix(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..] :
        path.Length >= 6 && path.StartsWith(@"\\?\", StringComparison.Ordinal) && char.IsAsciiLetter(path[4]) && path[5] == ':' ? path[4..] : path;
    /// <summary>M-03: the measure after an amount, in plain words ("4,1 MiB on disk").</summary>
    public static string MeasureNoun(AnalysisMetric metric) => metric switch
    { AnalysisMetric.FileSize => "in files", AnalysisMetric.UniqueFileSize => "in unique files", AnalysisMetric.OnDisk => "on disk", _ => "files" };
    /// <summary>M-03: the table's value column, named after the measure it shows.</summary>
    public static string MeasureHeading(AnalysisMetric metric) => metric switch
    { AnalysisMetric.FileSize => "Size", AnalysisMetric.UniqueFileSize => "Unique size", AnalysisMetric.OnDisk => "On disk", _ => "File count" };
    /// <summary>
    /// L-20: a recorded time as Disk usage shows it everywhere: local time, with its offset from UTC
    /// ("09.12.2026 21:48 (+01:00)"), never UTC on one surface and local time on another.
    /// </summary>
    internal static string LocalTime(DateTimeOffset when)
    {
        var local = when.ToLocalTime();
        return local.ToString("g", CultureInfo.CurrentCulture) + " (" + local.ToString("zzz", CultureInfo.InvariantCulture) + ")";
    }
    /// <summary>L-20: an observation interval in local time ("09.12.2026 21:48 – 21:49 (+01:00)").</summary>
    internal static string LocalInterval(DateTimeOffset start, DateTimeOffset end)
    {
        DateTimeOffset from = start.ToLocalTime(), to = end.ToLocalTime();
        return from.ToString("g", CultureInfo.CurrentCulture) + " – " + to.ToString(from.Date == to.Date ? "t" : "g", CultureInfo.CurrentCulture) +
            " (" + to.ToString("zzz", CultureInfo.InvariantCulture) + ")";
    }
    /// <summary>L-20: the time in a default filename, in invariant ISO digits whatever the calendar ("2026-12-09 214800").</summary>
    internal static string FileStamp(DateTime local) => local.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);

    /// <summary>
    /// L-10: one way to write an amount of a measure on every surface: bytes in binary units ("1,2 MiB"), the Files measure as
    /// a count of paths. <see cref="ExactAmount"/> gives the exact figure for tooltips and details.
    /// </summary>
    public static string Amount(UInt128 value, AnalysisMetric metric) => metric == AnalysisMetric.Files
        ? value.ToString("N0", CultureInfo.CurrentCulture) + (value == 1 ? " path" : " paths") : Bytes(value);
    /// <summary>L-10: the exact amount ("1,234,567 bytes"), where the rounded one is shown.</summary>
    public static string ExactAmount(UInt128 value, AnalysisMetric metric) => metric == AnalysisMetric.Files
        ? Amount(value, metric) : ExactBytes(value);
    /// <summary>L-10: an exact byte count in words ("1 byte", "1,234,567 bytes").</summary>
    public static string ExactBytes(UInt128 bytes) => bytes.ToString("N0", CultureInfo.CurrentCulture) + (bytes == 1 ? " byte" : " bytes");
    public static string Bytes(UInt128 bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB", "ZiB", "YiB"];
        double value = (double)bytes; int at = 0;
        while (value >= 1024 && at < units.Length - 1) { value /= 1024; at++; }
        return value.ToString(at == 0 ? "N0" : "N1", CultureInfo.CurrentCulture) + " " + units[at];
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; ++_generation;
        _services?.AnalysisSavedReferences.Untrack(this);
        var actualWork = _actualWork.CloseAsync();
        _preparationCancel?.Cancel();
        _selectionLifetime.Cancel(); _markCountCancel?.Cancel();
        RetireDeferredRequest();
        _countTree = null; _countMarks = null; _countScope = null; _countRows = []; _countAgain = false; MarkVisibility = null;
        _projectionCancel?.Cancel(); _projectionCancel?.Dispose(); _rescanSession?.Stop(); _session?.Stop(); _lease?.Dispose(); _pending?.Lease?.Dispose();
        _inventory?.Dispose();
        _capturedOwner?.Dispose(); _capturedOwner = null;
        _comparisonReady = false; _restoredComparisonQuery?.Dispose(); _restoredComparisonQuery = null;
        Comparison?.Dispose(); Comparison = null; _comparisonPrevious?.Dispose(); _comparisonPrevious = null; _comparisonCurrent?.Dispose(); _comparisonCurrent = null;
        _rowOrderCancel?.Cancel(); _tableCancel?.Cancel(); _orderedRows?.Dispose(); _pending?.Order.Dispose();
        _rangeBaseline = _rangePublishedMarks = null; _rangeOrderOwner = null; _tableAnchor = null;
        Tree = null; Rows = []; _observation = null; _pending = null; _publishedView = null; Changed = null;
        CloseCompletion = CloseAcquisitionAsync(CloseSelectionWorkAsync(actualWork));
    }
    private sealed class LatestProgress(IUiDispatcher ui, Action<AnalysisProgress> consume) : IProgress<AnalysisProgress>
    {
        private readonly object _sync = new(); private AnalysisProgress? _latest; private bool _queued;
        public void Report(AnalysisProgress value)
        {
            lock (_sync) { _latest = value; if (_queued) return; _queued = true; }
            ui.Post(() => { AnalysisProgress? latest; lock (_sync) { latest = _latest; _queued = false; } if (latest is not null) consume(latest); });
        }
    }
}
