using System.Diagnostics;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.Threading;

namespace FileCat.Core.Listing;

public enum ListingState
{
    Empty,
    Loading,
    Complete,
    Failed,
}

[Flags]
public enum ListingChange
{
    None = 0,
    /// <summary>A different store/location: rows, marks, and focus all changed.</summary>
    Reset = 1,
    Rows = 2,
    Marks = 4,
    Focus = 8,
    State = 16,
    /// <summary>Rows/focus were rebuilt by a background refresh, not an explicit cursor move.</summary>
    RefreshRows = 32,
    /// <summary>The current refresh has finished publishing its rows.</summary>
    RefreshComplete = 64,
}

/// <summary>The marked items: how many, of which kind, and their size.</summary>
/// <param name="Bytes">The marked files' sizes and the sizes counted for marked folders.</param>
/// <param name="UnsizedDirectories">Marked folders whose size is not counted (yet): <see cref="Bytes"/> leaves them out.</param>
/// <param name="LowerBoundDirectories">Counted folders with inaccessible subtrees: their subtotal is included in <see cref="Bytes"/>.</param>
public readonly record struct MarkStats(int Count, int Files, int Directories, long Bytes, int HiddenByFilter, bool SizesIncomplete, int UnsizedDirectories = 0, int LowerBoundDirectories = 0);

/// <summary>
/// One tab's listing: streaming enumeration into an <see cref="EntryStore"/>, background sorting and
/// filtering, and identity-based focus and marks (plan §4.3, §6.3, §10).
/// All public members are UI-thread affine. Every enumeration has a generation; results from an older
/// generation never touch the current one (AI-03).
/// </summary>
public sealed class ListingModel : IDisposable
{
    private static readonly TimeSpan RefreshSwapDelay = TimeSpan.FromMilliseconds(400);

    private readonly ProviderRegistry _providers;
    private readonly DeviceIoScheduler _io;
    private readonly IUiDispatcher _ui;
    private readonly string? _scratchDirectory;
    private readonly long _listingMemoryBudgetBytes;
    private readonly IndexMemoryBudget _indexBudget;

    private EntryStore _store = new();
    private int[] _visible = [];
    private DiskView? _diskView;
    private readonly List<Task> _retirements = [];
    private int[] _positions = [];
    private MarkSet _marks = new();
    private MarkStats? _statsCache;
    private int _appliedCount;
    private Pipeline? _pipeline;
    private Pipeline? _pendingRefresh;
    private StagedNavigation? _stagedNavigation;
    /// <summary>A refresh was asked for while one was under way: it runs when that one has finished.</summary>
    private bool _refreshAgain;
    private bool _refreshQueued;
    /// <summary>The pipeline that began as a refresh and has not finished yet (it becomes the main one when it swaps in).</summary>
    private Pipeline? _refreshing;
    private int _generation;
    private int _specVersion;
    private int _orderingVersion;
    private long _metadataCaptures, _metadataCapturedRows;
    private SortSpec _sort = new();
    private Mask? _filter;
    private NameMatch? _quickNameFilter;
    private bool _showHidden = true;
    private int _focusStore = -1;
    private int _focusVisibleHint;
    /// <summary>The user (or a requested name) placed the cursor; until then it stays on the first row while entries stream in.</summary>
    private bool _focusAnchored;
    private string? _pendingFocusName;
    private EntryKind? _pendingFocusKind;
    private ItemRef? _pendingVisitFocus;
    private ItemRef? _pendingVisitTop;
    public int VisitTopStoreIndex { get; private set; } = -1;
    private Dictionary<EntryKind, HashSet<string>>? _pendingMarks;
    private (HashSet<ItemRef> Items, HashSet<string> Names)? _pendingIdentityMarks;
    private ItemRef? _pendingIdentityFocus;
    /// <summary>
    /// Folder sizes computed here (Space), by name, with the folder's own time then. A refresh (a change the folder
    /// watcher saw, Ctrl+R) carries each over while that time is unchanged; a change in the folder makes it stale.
    /// </summary>
    private Dictionary<string, (long Size, long Modified, bool LowerBound)> _computedSizes = new(StringComparer.Ordinal);
    private Dictionary<string, (long Size, long Modified, bool LowerBound)>? _pendingSizes;
    /// <summary>A pending size measured while its folder was being listed again: it applies whatever the folder's time.</summary>
    private const long MeasuredDuringRefresh = long.MinValue;
    /// <summary>Entries are still arriving (a load, or a refresh after it replaced the rows) and names may not be found yet.</summary>
    private bool _awaitingEntries;
    private readonly List<string> _issues = [];
    private readonly List<string> _notes = [];
    private bool _disposed;

    public ListingModel(ProviderRegistry providers, DeviceIoScheduler io, IUiDispatcher ui,
        string? scratchDirectory = null, long listingMemoryBudgetBytes = 96L * 1024 * 1024,
        IndexMemoryBudget? indexBudget = null)
    {
        _providers = providers;
        _io = io;
        _ui = ui;
        _scratchDirectory = scratchDirectory;
        _listingMemoryBudgetBytes = listingMemoryBudgetBytes;
        _indexBudget = indexBudget ?? IndexMemoryBudget.Shared;
    }

    public event EventHandler<ListingChange>? Changed;

    /// <summary>The current navigation's provider read. Callers can hold a path lease until this read ends.</summary>
    public Task CurrentEnumeration => _pipeline?.LoadTask ?? Task.CompletedTask;
    /// <summary>UI-thread transition before enumeration or ordering of a new store starts, including refreshes.</summary>
    public event Action<Location, EntryStore>? PreparingStore;

    public Location? Location { get; private set; }
    public ResourceProvider? Provider { get; private set; }
    public ListingState State { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Why the location could not be listed (<see cref="Error"/> says it in words), or null.</summary>
    public Exception? LoadError { get; private set; }
    public IReadOnlyList<string> Issues => _issues;
    public IReadOnlyList<string> Notes => _notes;
    public HiddenData.HiddenInventory? SupplementaryInventory { get; private set; }
    public bool IncludeSupplementaryEaValues { get; private set; }

    /// <summary>
    /// Whether a Linux folder's listing reads each item's birth time for Created (one more call per item): set while the
    /// list shows or sorts by Created. Turned on, the location is read again (quietly, its rows staying meanwhile) so that
    /// the items shown get theirs. Other providers and systems list creation times anyway.
    /// </summary>
    public bool IncludeBirthTimes
    {
        get => _includeBirthTimes;
        set
        {
            if (_includeBirthTimes == value) return;
            _includeBirthTimes = value;
            // Posted: the list's own handlers may be what turned it on (a sort by Created), mid-notification.
            if (value && OperatingSystem.IsLinux())
                _ui.Post(() =>
                {
                    // Not when the latest read already asks for them (a load started after it was turned on).
                    if (_includeBirthTimes && Provider is FileSystem.LocalFileSystemProvider && Location is not null &&
                        (_refreshing ?? _pipeline) is not { IncludeBirthTimes: true }) Refresh();
                });
        }
    }
    private bool _includeBirthTimes;

    public void AdmitSupplementaryEaQuery()
    {
        if (Location?.Scheme != Schemes.HiddenData || _disposed) return;
        IncludeSupplementaryEaValues = true;
        Refresh();
    }

    /// <summary>Only part of the location is shown: its listing broke off on an error or was stopped (<see cref="Issues"/> says which).</summary>
    public bool IsPartial { get; private set; }

    /// <summary>
    /// Every entry of the location is listed: its load ended whole, and no refresh is still adding rows to the view it took
    /// over (one still running behind the shown rows leaves them as they were).
    /// </summary>
    public bool IsWhole => State == ListingState.Complete && !IsPartial && (_refreshing is null || _pendingRefresh is not null);

    /// <summary>Why the last reread failed (its rows were kept), or null; the folder may have gone, say.</summary>
    public Exception? LastRefreshError { get; private set; }
    public bool HasParentRow { get; private set; }
    public int Generation => _generation;
    /// <summary>Explicit mark edits. Automatic restoration during a same-location refresh does not advance it.</summary>
    public long MarkRevision { get; private set; }
    /// <summary>The newest requested view revision, including sorts, filters, and visibility changes.</summary>
    public int ViewSpecVersion => _specVersion;
    /// <summary>The view revision whose rows are currently shown.</summary>
    public int AppliedViewSpecVersion { get; private set; }
    public MetadataOrderCoverage? AppliedMetadataCoverage { get; private set; }
    public long MetadataCaptures => Interlocked.Read(ref _metadataCaptures);
    public long MetadataCapturedRows => Interlocked.Read(ref _metadataCapturedRows);
    public EntryStore Store => _store;
    public int VisibleCount => _diskView?.Count ?? _visible.Length;
    public bool HasExternalIndex => _diskView is not null;
    public long ExternalIndexBytes => (_diskView?.Bytes ?? 0) + (_pipeline?.ExternalSortBytes ?? 0) + (_pendingRefresh?.ExternalSortBytes ?? 0);
    public int TotalCount => Math.Max(0, _appliedCount - (HasParentRow ? 1 : 0));
    public DateTime? CompletedAtUtc { get; private set; }
    public TimeSpan LastLoadDuration { get; private set; }
    // A refresh remains unsettled after its first partial-row swap and while a requested follow-up is queued.
    public bool IsRefreshing => _refreshing is not null || _refreshQueued;

    /// <summary>Closed with its tab: nothing may read it any more.</summary>
    public bool IsDisposed => _disposed;
    /// <summary>Completes after cancelled listing workers close their scratch files.</summary>
    public Task Retirement => Task.WhenAll(_retirements.ToArray());

    private void TrackRetirement(Task task)
    {
        _retirements.RemoveAll(previous => previous.IsCompletedSuccessfully);
        _retirements.Add(task);
    }

    /// <summary>What the provider says a long load or refresh is doing, or null.</summary>
    public string? LoadingProgress => State == ListingState.Loading || IsRefreshing ? (_pendingRefresh ?? _pipeline)?.Progress : null;

    /// <summary>Metadata sort keys (set by the view layer); used only when sorting by a metadata field.</summary>
    public MetadataKeyProvider? MetadataKeys { get; set; }
    public Func<EntryStore, int, string, CancellationToken, MetadataOrderSnapshot>? CaptureMetadataOrder { get; set; }

    /// <summary>Re-sorts with current keys, e.g. after an explicit metadata analysis completed.</summary>
    public void Resort() { _orderingVersion++; PushSpec(); }

    /// <summary>Selections with more items than this are captured as a <see cref="SelectionSnapshot"/>.</summary>
    public int SnapshotThreshold { get; set; } = 4096;

    /// <summary>Items of the last operation started from this listing (restore selection, Num /).</summary>
    private IReadOnlyList<ItemRef>? _lastOperation;

    public bool HasLastOperation => _lastOperation is not null;

    public void RememberOperation(IReadOnlyList<ItemRef> items) => _lastOperation = items.Count > 0 ? items : null;

    public SortSpec Sort
    {
        get => _sort;
        set
        {
            if (_sort == value) return;
            _sort = value;
            _orderingVersion++;
            PushSpec();
        }
    }

    public Mask? Filter
    {
        get => _filter;
        set
        {
            if (ReferenceEquals(_filter, value)) return;
            _filter = value is { IsMatchAll: true } ? null : value;
            PushSpec();
        }
    }

    /// <summary>A transient name projection for the current tab's quick search; never persisted as a mask.</summary>
    public NameMatch? QuickNameFilter
    {
        get => _quickNameFilter;
        set
        {
            if (ReferenceEquals(_quickNameFilter, value)) return;
            _quickNameFilter = value;
            PushSpec();
        }
    }

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (_showHidden == value) return;
            _showHidden = value;
            PushSpec();
        }
    }

    // ---- Row access ------------------------------------------------------------------------------------

    private int VisibleAt(int index) => _diskView?.GetStoreIndex(index) ?? _visible[index];
    private IEnumerable<int> EnumerateVisible() => _diskView?.Enumerate() ?? _visible;

    public int GetStoreIndex(int visibleIndex) => VisibleAt(visibleIndex);

    public EntryData GetVisible(int visibleIndex) => _store[VisibleAt(visibleIndex)];

    /// <summary>Visible position of a store index, or -1 when filtered out or not yet applied.</summary>
    public int GetVisibleIndex(int storeIndex) =>
        _diskView?.GetVisibleIndex(storeIndex) ??
        ((uint)storeIndex < (uint)_positions.Length ? _positions[storeIndex] : -1);

    public ItemRef GetItemRef(int storeIndex) => Provider!.GetItemRef(Location!, _store[storeIndex]);

    // Store entries never change identity, so a found index stays valid for the store's lifetime. Sizing progress
    // looks the same name up many times a second.
    private readonly Dictionary<string, int> _nameIndex = new(StringComparer.Ordinal);
    private EntryStore? _nameIndexStore;

    public int FindStoreIndex(string name)
    {
        if (!ReferenceEquals(_nameIndexStore, _store))
        {
            _nameIndex.Clear();
            _nameIndexStore = _store;
        }
        if (_nameIndex.TryGetValue(name, out int known) && known < _appliedCount) return known;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        for (int i = 0; i < _appliedCount; i++)
        {
            var e = scan[i];
            if (e.Kind == EntryKind.Parent || !e.Name.SequenceEqual(name)) continue;
            if (_nameIndex.Count >= 256) _nameIndex.Clear();
            _nameIndex[name] = i;
            return i;
        }
        return -1;
    }

    /// <summary>The one entry whose name differs from <paramref name="name"/> only in letter case; -1 when none or several do.</summary>
    public int FindStoreIndexIgnoringCase(string name)
    {
        int found = -1;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        for (int i = 0; i < _appliedCount; i++)
        {
            var e = scan[i];
            if (e.Kind == EntryKind.Parent || !e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    /// <summary>Tests a name in place (spilled listings are searched without building strings).</summary>
    public delegate bool NameMatch(ReadOnlySpan<char> name);

    /// <summary>
    /// The first visible row from <paramref name="start"/> onward (wrapping, in either direction) whose name matches,
    /// or -1. The parent row never matches.
    /// </summary>
    public int FindVisible(int start, bool forward, NameMatch match)
    {
        int count = VisibleCount;
        if (count == 0) return -1;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        for (int n = 0; n < count; n++)
        {
            int row = forward ? (start + n) % count : ((start - n) % count + count) % count;
            if (row < 0) row += count;
            var e = scan[VisibleAt(row)];
            if (e.Kind != EntryKind.Parent && match(e.Name)) return row;
        }
        return -1;
    }

    /// <summary>
    /// A search in one immutable display order. Check <see cref="IsCurrent"/> on the UI thread immediately before
    /// using <see cref="Row"/>: a refresh, filter, sort, navigation or disposal makes the answer stale.
    /// </summary>
    public sealed class VisibleSearchResult
    {
        private readonly ListingModel _owner;
        private readonly EntryStore _store;
        private readonly int[] _visible;
        private readonly DiskView? _external;
        private readonly int _specVersion;

        internal VisibleSearchResult(ListingModel owner, EntryStore store, int[] visible, DiskView? external,
            int specVersion, int row)
        {
            _owner = owner;
            _store = store;
            _visible = visible;
            _external = external;
            _specVersion = specVersion;
            Row = row;
        }

        public int Row { get; }
        public bool IsCurrent => !_owner._disposed && ReferenceEquals(_owner._store, _store) &&
            ReferenceEquals(_owner._visible, _visible) && ReferenceEquals(_owner._diskView, _external) &&
            _owner._specVersion == _specVersion;
    }

    /// <summary>
    /// Starts on the UI thread, then searches captured rows on a worker without copying the listing or building
    /// strings. Store and external-index leases survive navigation; cancellation is checked every 128 names.
    /// </summary>
    public Task<VisibleSearchResult> FindVisibleAsync(int start, bool forward, NameMatch match, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var store = _store;
        var visible = _visible;
        var external = _diskView;
        int applied = _appliedCount, count = VisibleCount, version = _specVersion;
        var storeLease = store.Lease();
        IDisposable? viewLease;
        try { viewLease = external?.Lease(); }
        catch { storeLease.Dispose(); throw; }
        return Task.Run(() =>
        {
            using (storeLease)
            using (viewLease)
            {
                ct.ThrowIfCancellationRequested();
                int found = -1;
                using var scan = new EntryStore.Scan(store, applied);
                int row = count == 0 ? 0 : start % count;
                if (row < 0) row += count;
                for (int n = 0; n < count; n++)
                {
                    if ((n & 127) == 0) ct.ThrowIfCancellationRequested();
                    var e = scan[external?.GetStoreIndex(row) ?? visible[row]];
                    if (e.Kind != EntryKind.Parent && match(e.Name)) { found = row; break; }
                    row = forward ? (row + 1 == count ? 0 : row + 1) : (row == 0 ? count - 1 : row - 1);
                }
                ct.ThrowIfCancellationRequested();
                return new VisibleSearchResult(this, store, visible, external, version, found);
            }
        });
    }

    // ---- Focus -----------------------------------------------------------------------------------------

    public int FocusedIndex => _focusStore >= 0 ? Math.Max(GetVisibleIndex(_focusStore), -1) : -1;

    public int FocusedStoreIndex => _focusStore;

    public bool TryGetFocused(out EntryData entry)
    {
        int vi = FocusedIndex;
        if (vi >= 0)
        {
            entry = GetVisible(vi);
            return true;
        }
        entry = default;
        return false;
    }

    public void SetFocus(int visibleIndex)
    {
        if (VisibleCount == 0) return;
        visibleIndex = Math.Clamp(visibleIndex, 0, VisibleCount - 1);
        int store = VisibleAt(visibleIndex);
        _pendingFocusName = null;
        _pendingFocusKind = null;
        _pendingIdentityFocus = null;
        CancelVisitViewport();
        _focusAnchored = true;
        if (store == _focusStore) return;
        _focusStore = store;
        _focusVisibleHint = visibleIndex;
        Raise(ListingChange.Focus);
    }

    public bool FocusName(string name)
    {
        int si = FindStoreIndex(name);
        if (si < 0 || GetVisibleIndex(si) < 0) return false;
        SetFocus(GetVisibleIndex(si));
        return true;
    }

    /// <summary>
    /// Focus the exact result after an asynchronous load. Archive members can share a name; their provider item
    /// identity (including the occurrence ordinal) must survive navigation from a search result.
    /// </summary>
    public void FocusItem(ItemRef item)
    {
        if (Location != item.Parent) throw new ArgumentException("The item does not belong to this listing.", nameof(item));
        _pendingFocusName = null;
        _pendingFocusKind = null;
        _pendingIdentityFocus = item;
    }

    /// <summary>A user scroll takes precedence over the pending history viewport.</summary>
    public void CancelVisitViewport()
    {
        _pendingVisitFocus = null;
        _pendingVisitTop = null;
        VisitTopStoreIndex = -1;
    }

    // ---- Loading -----------------------------------------------------------------------------------------

    /// <summary>Navigates to a location. Marks are cleared; <paramref name="focusName"/> is focused when it arrives.</summary>
    public void Load(Location location, string? focusName = null) => Load(location, focusName, null, null, null);

    /// <summary>Starts a history read while leaving the current listing usable. The caller owns admission and cancellation.</summary>
    public (Task Ready, Task Enumeration) StageNavigation(Location location)
    {
        CancelStagedNavigation();
        var provider = _providers.For(location);
        bool hasParent = provider.GetParent(location) is not null;
        var store = CreateStore(location);
        try
        {
            if (hasParent) store.Append(new EntryData("..", EntryKind.Parent));
            var pipeline = StartPipeline(location, provider, store, isRefresh: false);
            var stage = _stagedNavigation = new StagedNavigation(pipeline, hasParent);
            return (stage.Ready.Task, pipeline.LoadTask!);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    public void CancelStagedNavigation()
    {
        if (_stagedNavigation is not { } stage) return;
        _stagedNavigation = null;
        stage.Latest?.External?.Dispose();
        stage.Pipeline.Retire();
        stage.Ready.TrySetCanceled();
    }

    public void LoadStagedNavigation(Location location, ItemRef? focus, ItemRef? top)
    {
        if (_stagedNavigation is not { Latest: { } result } stage || stage.Pipeline.Location != location)
            throw new InvalidOperationException("The requested navigation listing is not ready.");
        _stagedNavigation = null;
        Load(location, null, stage, focus, top);
        if (ReferenceEquals(_pipeline, stage.Pipeline))
            ApplyResult(stage.Pipeline, result with { Completion = result.Done });
        else
            result.External?.Dispose();
    }

    private void Load(Location location, string? focusName, StagedNavigation? stage, ItemRef? visitFocus, ItemRef? visitTop)
    {
        // A closed tab's listing stays closed: work that finishes after it (a connection, a search) must not start reading
        // a folder for nobody (release issue I88's kind).
        if (_disposed) return;
        // First: a location nothing can list leaves the listing as it was, not its store released under it.
        var provider = _providers.For(location);
        if (Location != location) { IncludeSupplementaryEaValues = false; SupplementaryInventory = null; }
        CancelPipelines();
        Location = location;
        Provider = provider;
        _store = stage?.Pipeline.Store ?? CreateStore(location);
        HasParentRow = stage?.HasParent ?? provider.GetParent(location) is not null;
        if (stage is null && HasParentRow) _store.Append(new EntryData("..", EntryKind.Parent));
        _visible = HasParentRow ? [0] : [];
        _positions = HasParentRow ? [0] : [];
        _appliedCount = HasParentRow ? 1 : 0;
        _marks = new MarkSet();
        _statsCache = null;
        _issues.Clear();
        _notes.Clear();
        IsPartial = false;
        LastRefreshError = null;
        _focusStore = HasParentRow ? 0 : -1;
        _focusVisibleHint = 0;
        _focusAnchored = HasParentRow && visitFocus?.Kind == EntryKind.Parent;
        _pendingFocusName = focusName;
        _pendingFocusKind = null;
        _pendingVisitFocus = visitFocus?.Kind == EntryKind.Parent ? null : visitFocus;
        _pendingVisitTop = visitTop?.Kind == EntryKind.Parent ? null : visitTop;
        VisitTopStoreIndex = HasParentRow && visitTop?.Kind == EntryKind.Parent ? 0 : -1;
        _pendingMarks = null;
        _pendingIdentityMarks = null;
        _pendingIdentityFocus = null;
        _computedSizes = new(StringComparer.Ordinal);
        _pendingSizes = null;
        _awaitingEntries = true;
        _lastOperation = null;
        Error = null;
        LoadError = null;
        State = ListingState.Loading;
        CompletedAtUtc = null;
        _pipeline = stage?.Pipeline ?? StartPipeline(location, provider, _store, isRefresh: false);
        Raise(ListingChange.Reset | ListingChange.State);
    }

    /// <summary>
    /// Re-enumerates the current location. The old rows stay visible until the new enumeration finishes
    /// (or briefly stalls); marks and focus transfer to equivalent entries in the new listing.
    /// </summary>
    public void Refresh()
    {
        if (Location is null || Provider is null || _disposed) return;
        if (_refreshQueued) return; // the queued pass will observe the latest contents
        if (_refreshing is not null)
        {
            // A refresh may already have swapped in partial rows, leaving _pendingRefresh null while its pipeline
            // still runs. Queue one follow-up instead of allowing overlapping generations to replace one another.
            _refreshAgain = true;
            return;
        }
        if (State == ListingState.Loading && _pendingRefresh is null)
        {
            if (RefreshUsesItemIdentity)
            {
                var selection = CaptureIdentitySelection();
                Load(Location);
                SetPendingIdentitySelection(selection);
                return;
            }
            // Loading again keeps the name still awaited (going up focuses the folder just left), or the row the user moved to.
            Load(Location, _pendingFocusName ?? (_focusAnchored && TryGetFocused(out var f) && f.Kind != EntryKind.Parent ? f.Name : null));
            return;
        }
        var store = CreateStore(Location);
        if (HasParentRow) store.Append(new EntryData("..", EntryKind.Parent));
        _pendingRefresh = _refreshing = StartPipeline(Location, Provider, store, isRefresh: true);
        Raise(ListingChange.State);
    }

    /// <summary>After a refresh has finished (or failed): the one asked for meanwhile, if any.</summary>
    private void RefreshFinished(Pipeline p)
    {
        if (!ReferenceEquals(p, _refreshing)) return;
        _refreshing = null;
        // Consumers waiting for a settled review saw the completion event while this pass was still active.
        if (!_refreshAgain)
        {
            Raise(ListingChange.State);
            return;
        }
        _refreshAgain = false;
        _refreshQueued = true;
        // Only for the listing it was asked for: a navigation meanwhile loads its own location afresh.
        var current = _pipeline;
        _ui.Post(() =>
        {
            if (!ReferenceEquals(current, _pipeline) || !_refreshQueued) return;
            _refreshQueued = false;
            Refresh();
        });
    }

    public void CancelLoading()
    {
        if (State != ListingState.Loading && !IsRefreshing) return;
        _pipeline?.Cts.Cancel();
        _pendingRefresh?.Retire();
        _pendingRefresh = null;
        _refreshing = null;
        _refreshAgain = false;
        _refreshQueued = false;
        if (State == ListingState.Loading)
        {
            State = ListingState.Complete;
            IsPartial = true;
            _issues.Add("Listing was stopped before it finished; only part of this location is shown.");
        }
        Raise(ListingChange.State);
    }

    private EntryStore CreateStore(Location location) =>
        _scratchDirectory is not null
            ? new EntryStore(_scratchDirectory, _listingMemoryBudgetBytes)
            : new EntryStore();

    private Pipeline StartPipeline(Location location, ResourceProvider provider, EntryStore store, bool isRefresh)
    {
        PreparingStore?.Invoke(location, store);
        var p = new Pipeline(++_generation, location, provider, store, isRefresh, CurrentSpec(), _ui, this);
        var device = provider.GetDeviceKey(location);
        void Enumerate(CancellationToken ct)
        {
            provider.EnumerateAsync(location, p.Sink, ct).GetAwaiter().GetResult();
        }
        p.LoadTask = location.Scheme == Schemes.HiddenData ? ReadSupplementaryAsync() : _io.Run(device, IoPriority.Interactive, Enumerate, p.Cts.Token);
        async Task ReadSupplementaryAsync()
        {
            await Records.FileObservationRequests.RunOwned(_io, device, IoPriority.Interactive,
                ct => { Enumerate(ct); return true; }, p.Cts.Token).ConfigureAwait(false);
        }
        p.LoadTask.ContinueWith(t =>
        {
            p.LoadError = t.IsFaulted ? t.Exception!.GetBaseException() : null;
            p.LoadCanceled = t.IsCanceled;
            p.LoadDone = true;
            p.Signal();
        }, TaskScheduler.Default);
        p.Run();
        return p;
    }

    private void CancelPipelines()
    {
        CancelStagedNavigation();
        if (_pipeline is null) _store.Dispose();
        _diskView?.Dispose();
        _diskView = null;
        _pipeline?.Retire();
        _pendingRefresh?.Retire();
        _pipeline = null;
        _pendingRefresh = null;
        // A new load reads the location afresh: nothing is owed to the requests made before it.
        _refreshing = null;
        _refreshAgain = false;
        _refreshQueued = false;
    }

    private ViewSpec CurrentSpec() => new(_sort, _filter, _showHidden, _quickNameFilter, _specVersion, _orderingVersion);

    private void PushSpec()
    {
        _specVersion++;
        var spec = CurrentSpec();
        _pipeline?.UpdateSpec(spec);
        _pendingRefresh?.UpdateSpec(spec);
        _stagedNavigation?.Pipeline.UpdateSpec(spec);
    }

    // ---- Pipeline results (UI thread) --------------------------------------------------------------------

    private void OnPipelineResult(Pipeline p, PipelineResult r)
    {
        if (_disposed) { r.External?.Dispose(); return; }
        if (!r.ProgressOnly && !r.PreserveCurrent && r.SpecVersion != _specVersion)
        { r.External?.Dispose(); return; }
        if (r.ProgressOnly)
        {
            if (ReferenceEquals(p, _pipeline) || ReferenceEquals(p, _pendingRefresh)) Raise(ListingChange.State);
            return;
        }
        if (_stagedNavigation is { } stage && ReferenceEquals(p, stage.Pipeline))
        {
            if (stage.Latest is null && (r.PreserveCurrent || r.Canceled || r.Done && r.Error is not null &&
                    r.Count <= (stage.HasParent ? 1 : 0)))
            {
                stage.Ready.TrySetException(r.Error ?? new OperationCanceledException());
                r.External?.Dispose();
                CancelStagedNavigation();
            }
            else if (r.PreserveCurrent || !r.Done && r.Count <= (stage.HasParent ? 1 : 0))
                r.External?.Dispose();
            else
            {
                stage.Latest?.External?.Dispose();
                stage.Latest = r;
                stage.Ready.TrySetResult();
            }
            return;
        }
        if (ReferenceEquals(p, _pendingRefresh))
        {
            // Keep the previous complete view while a refresh has fewer visible rows than it. Otherwise
            // its temporary short list clamps the scrollbar to the focused row (often the top) on every
            // filesystem notification. The old view stays interactive until enough rows arrive or the
            // enumeration completes with a genuinely shorter result.
            int refreshedVisible = r.External?.Count ?? r.Visible.Length;
            if (!r.Done && (Stopwatch.GetElapsedTime(p.StartedTimestamp) < RefreshSwapDelay ||
                refreshedVisible < VisibleCount))
            {
                r.External?.Dispose();
                return;
            }
            if (r.Done && r.Error is not null)
            {
                // Refresh failed: keep the old rows and report instead of replacing them with an error view.
                _pendingRefresh = null;
                r.External?.Dispose();
                p.Retire();
                _issues.Add($"Refresh failed: {r.Error.Message}");
                LastRefreshError = r.Error;
                Raise(ListingChange.State);
                RefreshFinished(p);
                return;
            }
            SwapToRefresh(p);
        }
        if (!ReferenceEquals(p, _pipeline)) { r.External?.Dispose(); return; }
        if (r.PreserveCurrent)
        {
            r.External?.Dispose();
            _issues.Add($"Could not update listing view: {DescribeError(r.Error!)}");
            Raise(ListingChange.State | (ReferenceEquals(p, _refreshing) && r.Done
                ? ListingChange.RefreshRows | ListingChange.RefreshComplete : ListingChange.None));
            if (r.Done) RefreshFinished(p);
            return;
        }
        ApplyResult(p, r);
        if (r.Done) RefreshFinished(p);
    }

    private void SwapToRefresh(Pipeline p)
    {
        CancelVisitViewport();
        bool useItemIdentity = RefreshUsesItemIdentity;
        var identitySelection = useItemIdentity ? CaptureIdentitySelection() : default;
        Dictionary<EntryKind, HashSet<string>>? marked = null;
        if (!useItemIdentity && _marks.Count > 0)
        {
            // A name and kind are sufficient when entries share the listing's parent.
            marked = new();
            using var scan = new EntryStore.Scan(_store, _appliedCount, _marks.Count);
            foreach (int i in _marks.Enumerate())
            {
                if (i < _appliedCount)
                {
                    var entry = scan[i];
                    if (!marked.TryGetValue(entry.Kind, out var names)) marked[entry.Kind] = names = new HashSet<string>(StringComparer.Ordinal);
                    names.Add(entry.Name.ToString());
                }
            }
        }
        string? focusName = null;
        EntryKind? focusKind = null;
        if (!useItemIdentity && _focusAnchored && _focusStore >= 0 && _focusStore < _appliedCount)
        {
            var focused = _store[_focusStore];
            focusName = focused.Name;
            focusKind = focused.Kind;
        }
        _pipeline?.Retire();
        _pipeline = p;
        _pendingRefresh = null;
        _store = p.Store;
        _diskView?.Dispose();
        _diskView = null;
        _visible = [];
        _positions = [];
        _marks = new MarkSet();
        _statsCache = null;
        _appliedCount = 0;
        _issues.Clear();
        _notes.Clear();
        IsPartial = false;
        LastRefreshError = null;
        _pendingMarks = marked;
        SetPendingIdentitySelection(identitySelection);
        _pendingSizes = _computedSizes.Count > 0 ? _computedSizes : null;
        _computedSizes = new(StringComparer.Ordinal);
        _awaitingEntries = true;
        _pendingFocusName = focusName;
        _pendingFocusKind = focusKind;
        _focusStore = -1;
    }

    private bool RefreshUsesItemIdentity => Location?.Scheme is Schemes.HiddenData or Schemes.ResultSet;

    private (HashSet<ItemRef>? Marks, ItemRef? Focus) CaptureIdentitySelection()
    {
        var marked = _pendingIdentityMarks is { } pending ? new HashSet<ItemRef>(pending.Items) : [];
        foreach (int i in _marks.Enumerate())
            if (i < _appliedCount && _store[i].Kind != EntryKind.Parent) marked.Add(GetItemRef(i));
        var focused = _pendingIdentityFocus;
        if (focused is null && _focusAnchored && _focusStore >= 0 && _focusStore < _appliedCount)
        {
            var entry = _store[_focusStore];
            focused = entry.Kind == EntryKind.Parent ? new ItemRef(Location!, entry.Name, EntryKind.Parent) : GetItemRef(_focusStore);
        }
        return (marked.Count > 0 ? marked : null, focused);
    }

    private void SetPendingIdentitySelection((HashSet<ItemRef>? Marks, ItemRef? Focus) selection)
    {
        _pendingIdentityMarks = selection.Marks is { } marks
            ? (marks, marks.Select(item => item.Name).ToHashSet(StringComparer.Ordinal)) : null;
        _pendingIdentityFocus = selection.Focus;
    }

    private void ApplyResult(Pipeline p, PipelineResult r)
    {
        SupplementaryInventory = p.SupplementaryInventory;
        int oldFocusVisible = FocusedIndex >= 0 ? FocusedIndex : _focusVisibleHint;
        int previousCount = _appliedCount;
        _diskView?.Dispose();
        _diskView = r.External;
        _visible = r.Visible;
        _appliedCount = r.Count;
        AppliedViewSpecVersion = r.SpecVersion;
        AppliedMetadataCoverage = r.MetadataCoverage;
        _positions = r.External is null && _visible.Length > 0 ? BuildPositions(_visible, r.Count) : [];
        if (r.External is not null) p.ReleaseIndexReservation();
        var change = ListingChange.Rows;
        if (ReferenceEquals(p, _refreshing))
        {
            change |= ListingChange.RefreshRows;
            if (r.Done) change |= ListingChange.RefreshComplete;
        }

        // Resolve names that were waiting for their entry to arrive.
        List<(int Index, long Size, bool LowerBound)>? sized = null;
        if (_pendingMarks is not null || _pendingFocusName is not null || _pendingSizes is not null ||
            _pendingIdentityMarks is not null || _pendingIdentityFocus is not null ||
            _pendingVisitFocus is not null || _pendingVisitTop is not null)
        {
            using var scan = new EntryStore.Scan(_store, r.Count, r.Count - previousCount);
            for (int i = previousCount; i < r.Count; i++)
            {
                var e = scan[i];
                if (e.Kind == EntryKind.Parent)
                {
                    if (_pendingIdentityFocus?.Kind == EntryKind.Parent)
                    {
                        _focusStore = i;
                        _pendingIdentityFocus = null;
                        _focusAnchored = true;
                        change |= ListingChange.Focus;
                    }
                    continue;
                }
                // Compare names before materializing an original reference for a candidate row.
                bool mayRestoreMark = _pendingIdentityMarks is { } marks && marks.Names.GetAlternateLookup<ReadOnlySpan<char>>().Contains(e.Name);
                bool mayRestoreFocus = _pendingIdentityFocus is { } focus && focus.Kind == e.Kind && e.Name.SequenceEqual(focus.Name);
                if (mayRestoreMark || mayRestoreFocus)
                {
                    var reference = GetItemRef(i);
                    if (mayRestoreMark && _pendingIdentityMarks is { } pending && pending.Items.Remove(reference))
                    {
                        _marks.Set(i, true);
                        if (pending.Items.Count == 0) _pendingIdentityMarks = null;
                        change |= ListingChange.Marks;
                    }
                    if (mayRestoreFocus && _pendingIdentityFocus!.Equals(reference))
                    {
                        _focusStore = i;
                        _pendingIdentityFocus = null;
                        _focusAnchored = true;
                        change |= ListingChange.Focus;
                    }
                }
                if (_pendingVisitFocus is not null && VisitItemMatches(_pendingVisitFocus, i, e) && GetVisibleIndex(i) >= 0)
                {
                    _focusStore = i;
                    _pendingVisitFocus = null;
                    _focusAnchored = true;
                    change |= ListingChange.Focus;
                }
                if (_pendingVisitTop is not null && VisitItemMatches(_pendingVisitTop, i, e))
                {
                    VisitTopStoreIndex = i;
                    _pendingVisitTop = null;
                }
                // A folder whose own time is unchanged keeps the size computed for it before the refresh.
                if (_pendingSizes is not null && e.Kind == EntryKind.Directory && _pendingSizes.GetAlternateLookup<ReadOnlySpan<char>>().Remove(e.Name, out _, out var kept))
                {
                    if (kept.Modified == e.Modified || kept.Modified == MeasuredDuringRefresh) (sized ??= []).Add((i, kept.Size, kept.LowerBound));
                }
                if (RemovePendingMark(e.Kind, e.Name))
                {
                    _marks.Set(i, true);
                    change |= ListingChange.Marks;
                }
                if (_pendingFocusName is not null && (_pendingFocusKind is null || _pendingFocusKind == e.Kind) && e.Name.SequenceEqual(_pendingFocusName))
                {
                    _focusStore = i;
                    _pendingFocusName = null;
                    _pendingFocusKind = null;
                    _focusAnchored = true;
                    change |= ListingChange.Focus;
                }
            }
        }
        if (sized is not null)
        {
            foreach (var (index, size, lowerBound) in sized)
            {
                var entry = _store[index];
                entry.Size = size;
                entry.Flags |= EntryFlags.SizeComputed;
                if (lowerBound) entry.Flags |= EntryFlags.SizeLowerBound;
                _store.Update(index, entry);
                _computedSizes[entry.Name] = (size, entry.Modified, lowerBound);
            }
            change |= ListingChange.Rows;
        }

        if (!_focusAnchored && _pendingFocusName is null && _pendingIdentityFocus is null)
        {
            // Entries stream in and re-sort: an untouched cursor stays on the first row, not on whichever entry
            // happened to be first in the first batch.
            if (VisibleCount > 0 && VisibleAt(0) != _focusStore)
            {
                _focusStore = VisibleAt(0);
                change |= ListingChange.Focus;
            }
        }
        else if (_focusStore < 0 || GetVisibleIndex(_focusStore) < 0)
        {
            // Fall back to the previous position; a pending focus name may still move focus when it arrives.
            if (VisibleCount > 0)
            {
                int vi = Math.Clamp(oldFocusVisible, 0, VisibleCount - 1);
                _focusStore = VisibleAt(vi);
                change |= ListingChange.Focus;
            }
        }
        _focusVisibleHint = Math.Max(0, FocusedIndex);
        _statsCache = null;

        if (r.Completion)
        {
            if (_pendingIdentityFocus is not null)
            {
                // The focused reference disappeared. A same-name row can refer to a different item.
                _focusStore = HasParentRow ? 0 : -1;
                _focusVisibleHint = 0;
                _focusAnchored = true;
                change |= ListingChange.Focus;
            }
            p.CompletionApplied = true;
            _pendingMarks = null;
            _pendingIdentityMarks = null;
            _pendingIdentityFocus = null;
            _pendingVisitFocus = null;
            _pendingVisitTop = null;
            _pendingSizes = null;
            _awaitingEntries = false;
            _pendingFocusName = null;
            _pendingFocusKind = null;
            LastLoadDuration = Stopwatch.GetElapsedTime(p.StartedTimestamp);
            Diagnostics.FileCatEventSource.Log.ListingCompleted(TotalCount, LastLoadDuration.TotalMilliseconds);
            foreach (var issue in p.DrainIssues()) _issues.Add(issue);
            _notes.AddRange(p.DrainNotes());
            if (r.Error is not null)
            {
                Error = DescribeError(r.Error);
                LoadError = r.Error;
                State = VisibleCount > (HasParentRow ? 1 : 0) ? ListingState.Complete : ListingState.Failed;
                IsPartial = State == ListingState.Complete;
                if (IsPartial) _issues.Add($"Listing incomplete: {Error}");
            }
            else if (r.Canceled)
            {
                State = ListingState.Complete;
                IsPartial = true;
                _issues.Add("Listing was stopped before it finished; only part of this location is shown.");
            }
            else
            {
                State = ListingState.Complete;
            }
            CompletedAtUtc = DateTime.UtcNow;
            change |= ListingChange.State;
        }
        Raise(change);
    }

    private bool VisitItemMatches(ItemRef anchor, int index, in EntryView entry) =>
        Location is { IsFileSystem: true } && anchor.Parent == Location
            ? anchor.Kind == entry.Kind && entry.Name.SequenceEqual(anchor.Name)
            : anchor.Equals(GetItemRef(index));

    private bool RemovePendingMark(EntryKind kind, ReadOnlySpan<char> name) =>
        _pendingMarks is not null && _pendingMarks.TryGetValue(kind, out var names) &&
        names.GetAlternateLookup<ReadOnlySpan<char>>().Remove(name);

    private static int[] BuildPositions(int[] visible, int count)
    {
        var pos = new int[count];
        Array.Fill(pos, -1);
        for (int i = 0; i < visible.Length; i++) pos[visible[i]] = i;
        return pos;
    }

    public static string DescribeError(Exception ex) => ex switch
    {
        // The reason a refusal gives is kept ("Reading /dev/sdb was not authorized: …", "Access to the path … is denied."):
        // only .NET's bare default says nothing.
        UnauthorizedAccessException { Message: var m } when m.Length > 0 && m != new UnauthorizedAccessException().Message => m,
        UnauthorizedAccessException => "Access is denied.",
        DirectoryNotFoundException => "The location does not exist or is no longer available.",
        FileNotFoundException => "The location does not exist.",
        PathTooLongException => "The path is too long.",
        IOException io => io.Message,
        _ => ex.Message,
    };

    // ---- Marks ---------------------------------------------------------------------------------------------

    public bool IsMarked(int storeIndex) => _marks.Get(storeIndex);

    public bool IsVisibleMarked(int visibleIndex) => _marks.Get(VisibleAt(visibleIndex));

    public int MarkedCount => _marks.Count;

    /// <summary>
    /// Complete marks, including hidden marks, in bounded pages of store identities. Unlike GetSelection this
    /// never substitutes the focused item. The caller must retire its cursor when Store changes.
    /// </summary>
    public int CopyMarkedStoreIndices(int afterStoreIndex, Span<int> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _marks.CopyAfter(afterStoreIndex, destination);
    }

    /// <summary>Changes a real mark even when filtering hides the item; the index belongs to the current Store.</summary>
    public void SetStoreMark(int storeIndex, bool value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)storeIndex >= (uint)_appliedCount || _store[storeIndex].Kind == EntryKind.Parent) return;
        if (_marks.Set(storeIndex, value)) MarksChanged();
    }

    /// <summary>Selects exactly one real item with one notification, preserving its store identity during the change.</summary>
    public void SelectStoreMark(int storeIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)storeIndex >= (uint)_appliedCount || _store[storeIndex].Kind == EntryKind.Parent) return;
        if (_marks.Count == 1 && _marks.Get(storeIndex)) return;
        _marks.Clear();
        _marks.Set(storeIndex, true);
        MarksChanged();
    }

    public void ToggleMark(int visibleIndex) => SetMark(visibleIndex, !IsVisibleMarked(visibleIndex));

    public void SetMark(int visibleIndex, bool value)
    {
        if ((uint)visibleIndex >= (uint)VisibleCount) return;
        int si = VisibleAt(visibleIndex);
        if (_store[si].Kind == EntryKind.Parent) return;
        if (_marks.Set(si, value)) MarksChanged();
    }

    public void SetMarkRange(int fromVisible, int toVisible, bool value)
    {
        if (VisibleCount == 0) return;
        int a = Math.Clamp(Math.Min(fromVisible, toVisible), 0, VisibleCount - 1);
        int b = Math.Clamp(Math.Max(fromVisible, toVisible), 0, VisibleCount - 1);
        bool changed = false;
        using var scan = new EntryStore.Scan(_store, _appliedCount, b - a + 1);
        for (int i = a; i <= b; i++)
        {
            int si = VisibleAt(i);
            if (scan[si].Kind != EntryKind.Parent) changed |= _marks.Set(si, value);
        }
        if (changed) MarksChanged();
    }

    /// <summary>Marks every visible item (the enumerated scope only while loading is incomplete).</summary>
    public void MarkAll(bool value, bool includeDirectories = true) =>
        ApplyToVisible(e => includeDirectories || !e.IsContainer, value);

    public void UnmarkEverything()
    {
        if (_marks.Count == 0) return;
        _marks.Clear();
        MarksChanged();
    }

    public void InvertMarks(bool includeDirectories)
    {
        bool changed = false;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        foreach (int si in EnumerateVisible())
        {
            var e = scan[si];
            if (e.Kind == EntryKind.Parent || !includeDirectories && e.IsContainer) continue;
            changed |= _marks.Set(si, !_marks.Get(si));
        }
        if (changed) MarksChanged();
    }

    public int MarkByMask(Mask mask, bool value, bool includeDirectories)
    {
        int affected = 0;
        bool changed = false;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        foreach (int si in EnumerateVisible())
        {
            var e = scan[si];
            if (e.Kind == EntryKind.Parent) continue;
            bool isDir = e.IsContainer;
            if (isDir && !includeDirectories && !MaskTargetsDirectories(mask)) continue;
            if (!mask.IsMatch(e.Name, isDir)) continue;
            affected++;
            changed |= _marks.Set(si, value);
        }
        if (changed) MarksChanged();
        return affected;
    }

    private static bool MaskTargetsDirectories(Mask mask) => mask.Text.TrimEnd().EndsWith('\\') || mask.Text.TrimEnd().EndsWith('/');

    public void MarkSameExtension(bool value)
    {
        if (!TryGetFocused(out var f) || f.IsContainer) return;
        var ext = NameParts.GetExtension(f.Name);
        ApplyToVisible(e => !e.IsContainer && NameParts.GetExtension(e.Name).Equals(ext, StringComparison.OrdinalIgnoreCase), value);
    }

    public void MarkSameName(bool value)
    {
        if (!TryGetFocused(out var f)) return;
        var stem = f.IsContainer ? f.Name : NameParts.GetStem(f.Name);
        ApplyToVisible(e => (e.IsContainer ? e.Name : NameParts.GetStem(e.Name)).Equals(stem, StringComparison.OrdinalIgnoreCase), value);
    }

    /// <summary>Marks or unmarks the entries with exactly these names (compare results).</summary>
    public void MarkNames(IEnumerable<string> names, bool value)
    {
        var set = names is HashSet<string> h && h.Comparer.Equals(StringComparer.Ordinal) ? h : new HashSet<string>(names, StringComparer.Ordinal);
        if (set.Count == 0) return;
        var lookup = set.GetAlternateLookup<ReadOnlySpan<char>>();
        bool changed = false;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        for (int i = 0; i < _appliedCount; i++)
        {
            var e = scan[i];
            if (e.Kind != EntryKind.Parent && lookup.Contains(e.Name)) changed |= _marks.Set(i, value);
        }
        if (changed) MarksChanged();
    }

    /// <summary>Restores the set used by the previous operation (Num /). False when it is no longer available.</summary>
    public bool RestoreSelection()
    {
        if (_lastOperation is not { } items) return false;
        try
        {
            MarkItems(items, Enumerable.Range(0, items.Count), true);
            return true;
        }
        catch (ObjectDisposedException)
        {
            // A captured selection of an earlier generation was released; its names are gone with it.
            _lastOperation = null;
            return false;
        }
    }

    /// <summary>
    /// Marks or unmarks the items at <paramref name="positions"/> of an operation's sources (for example the roots
    /// a job completed). A capture of the current generation maps by store index; otherwise items match by identity.
    /// </summary>
    public void MarkItems(IReadOnlyList<ItemRef> sources, IEnumerable<int> positions, bool value)
    {
        bool changed = false;
        if (sources is SelectionSnapshot s && ReferenceEquals(s.Store, _store))
        {
            foreach (int p in positions)
            {
                int si = s.GetStoreIndex(p);
                if (si < _appliedCount) changed |= _marks.Set(si, value);
            }
        }
        else if (Provider is { } provider && Location is { } location)
        {
            // Names first: an entry is compared by full identity only when its name is wanted, so the scan builds no
            // item per entry. A snapshot of one folder listing supplies its names through bulk reads of its store,
            // and in a file-system folder the name is the identity.
            var names = new HashSet<string>(StringComparer.Ordinal);
            HashSet<ItemRef>? wanted = null;
            if (sources is SelectionSnapshot { CommonParent: { } parent } snapshot && location.IsFileSystem)
            {
                if (!parent.Equals(location)) return;
                snapshot.CopyNames(positions, names);
            }
            else
            {
                wanted = [];
                foreach (int p in positions)
                {
                    var item = sources[p];
                    wanted.Add(item);
                    names.Add(item.Name);
                }
            }
            if (names.Count == 0) return;
            var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
            // Unmarking only needs to look at marked entries.
            IEnumerable<int> candidates = value ? Enumerable.Range(0, _appliedCount) : _marks.Enumerate().Where(i => i < _appliedCount).ToList();
            using var scan = new EntryStore.Scan(_store, _appliedCount, value ? _appliedCount : _marks.Count);
            foreach (int si in candidates)
            {
                var e = scan[si];
                if (e.Kind == EntryKind.Parent || !lookup.Contains(e.Name)) continue;
                if (wanted is null || wanted.Contains(provider.GetItemRef(location, _store[si]))) changed |= _marks.Set(si, value);
            }
        }
        if (changed) MarksChanged();
    }

    /// <summary>Completes a verified operation's unmark even if a refresh is restoring marks from the earlier listing.</summary>
    internal void UnmarkCapturedResults(IReadOnlyList<ItemRef> sources, IReadOnlyList<int> positions)
    {
        bool removed = false;
        foreach (int position in positions)
        {
            var item = sources[position];
            if (Location is { IsFileSystem: true } location && item.Parent == location)
                removed |= RemovePendingMark(item.Kind, item.Name);
            else if (_pendingIdentityMarks is { } pending && pending.Items.Remove(item))
            {
                removed = true;
                if (pending.Items.Count == 0) _pendingIdentityMarks = null;
            }
        }

        long revision = MarkRevision;
        MarkItems(sources, positions, false);
        if (removed && revision == MarkRevision) MarksChanged();
    }

    public void UnmarkHidden()
    {
        bool changed = false;
        foreach (int si in _marks.Enumerate().ToList())
        {
            if (GetVisibleIndex(si) < 0) changed |= _marks.Set(si, false);
        }
        if (changed) MarksChanged();
    }

    private delegate bool EntryPredicate(EntryView e);

    private void ApplyToVisible(EntryPredicate predicate, bool value)
    {
        bool changed = false;
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        foreach (int si in EnumerateVisible())
        {
            var e = scan[si];
            if (e.Kind == EntryKind.Parent || !predicate(e)) continue;
            changed |= _marks.Set(si, value);
        }
        if (changed) MarksChanged();
    }

    private void MarksChanged()
    {
        MarkRevision++;
        _statsCache = null;
        Raise(ListingChange.Marks);
    }

    public MarkStats GetMarkStats()
    {
        if (_statsCache is { } cached) return cached;
        int files = 0, dirs = 0, hidden = 0, unsized = 0, lowerBound = 0;
        long bytes = 0;
        using var scan = new EntryStore.Scan(_store, _appliedCount, _marks.Count);
        foreach (int si in _marks.Enumerate())
        {
            if (si >= _appliedCount) continue;
            var e = scan[si];
            if (e.IsContainer)
            {
                dirs++;
                // Only a counted size: a folder entry's own (4096 bytes from some servers) is not its contents'.
                if (e.Has(EntryFlags.SizeComputed) && e.Size >= 0)
                {
                    bytes += e.Size;
                    if (e.Has(EntryFlags.SizeLowerBound)) lowerBound++;
                }
                else unsized++;
            }
            else
            {
                files++;
                if (e.Size > 0) bytes += e.Size;
            }
            if (GetVisibleIndex(si) < 0) hidden++;
        }
        var stats = new MarkStats(files + dirs, files, dirs, bytes, hidden, unsized > 0 || lowerBound > 0, unsized, lowerBound);
        _statsCache = stats;
        return stats;
    }

    /// <summary>Store indices of the marked folders whose size is not counted, links apart (never followed).</summary>
    public List<int> MarkedUnsizedFolders()
    {
        var found = new List<int>();
        using var scan = new EntryStore.Scan(_store, _appliedCount, _marks.Count);
        foreach (int si in _marks.Enumerate())
        {
            if (si >= _appliedCount) continue;
            var e = scan[si];
            if (e.Kind == EntryKind.Directory && !e.Has(EntryFlags.Link) && (e.Has(EntryFlags.SizeLowerBound) || !(e.Has(EntryFlags.SizeComputed) && e.Size >= 0))) found.Add(si);
        }
        return found;
    }

    /// <summary>
    /// The files the listing shows (not folders or ".."), in display order, captured as a large selection is: one integer
    /// each here, the items made where they are used. Null without a location; the caller releases it when done with it.
    /// </summary>
    public SelectionSnapshot? CaptureShownFiles()
    {
        if (Provider is null || Location is null) return null;
        var indices = new List<int>();
        using var scan = new EntryStore.Scan(_store, _appliedCount);
        foreach (int si in EnumerateVisible())
            if (si < _appliedCount && scan[si].Kind == EntryKind.File) indices.Add(si);
        return new SelectionSnapshot(Provider, Location, _store, [.. indices]);
    }

    /// <summary>
    /// Marked items in display order (hidden marked items last), or the focused item when none are marked. A transient
    /// quick-search projection never supplies hidden marks implicitly. Large selections come back as a
    /// <see cref="SelectionSnapshot"/> that the caller releases when done with it.
    /// </summary>
    public IReadOnlyList<ItemRef> GetSelection(bool includeHiddenMarks = true, bool includeQuickSearchHiddenMarks = false)
    {
        if (Provider is null || Location is null) return [];
        if (_quickNameFilter is not null && AppliedViewSpecVersion != ViewSpecVersion && !includeQuickSearchHiddenMarks)
            return []; // The visible rows still represent the previous query; wait before choosing an implicit target.
        if (_quickNameFilter is not null && !includeQuickSearchHiddenMarks) includeHiddenMarks = false;
        if (_marks.Count > 0)
        {
            var indices = new int[_marks.Count];
            var seen = new ulong[(Math.Max(_appliedCount, _store.Count) + 63) >> 6];
            int n = 0;
            foreach (int si in EnumerateVisible())
            {
                if (!_marks.Get(si) || n == indices.Length) continue;
                indices[n++] = si;
                seen[si >> 6] |= 1UL << (si & 63);
            }
            if (includeHiddenMarks)
            {
                foreach (int si in _marks.Enumerate())
                {
                    if (si < _appliedCount && n < indices.Length && (seen[si >> 6] & (1UL << (si & 63))) == 0) indices[n++] = si;
                }
            }
            // Hidden marks stay marked, but a visible focused row remains actionable without pulling those marks into
            // an unreviewed command. An empty projected panel still has no implicit target.
            if (n == 0 && _quickNameFilter is not null && TryGetFocused(out var focus) && focus.Kind != EntryKind.Parent)
                return [GetItemRef(_focusStore)];
            if (n > SnapshotThreshold) return new SelectionSnapshot(Provider, Location, _store, n == indices.Length ? indices : indices[..n]);
            var list = new List<ItemRef>(n);
            for (int i = 0; i < n; i++) list.Add(GetItemRef(indices[i]));
            return list;
        }
        if (TryGetFocused(out var f) && f.Kind != EntryKind.Parent) return [GetItemRef(_focusStore)];
        return [];
    }

    public bool HasMarks => _marks.Count > 0;

    /// <summary>Captures visible and hidden roots together, with the visible subset as a prefix in display order.</summary>
    public (SelectionSnapshot Roots, int VisibleRoots)? CaptureTransferRoots()
    {
        if (_disposed || Provider is null || Location is null) return null;
        if (!HasMarks)
        {
            if (!TryGetFocused(out var item) || item.Kind == EntryKind.Parent) return null;
            return (new SelectionSnapshot(Provider, Location, _store, [_focusStore]), 1);
        }

        int[] indices = new int[_marks.Count];
        int visible = 0;
        int hidden = indices.Length;
        if (_marks.Count <= 64)
        {
            // Sparse marks may be far apart on an external index. Look up their positions directly.
            var positions = new int[indices.Length];
            foreach (int index in _marks.Enumerate())
            {
                if (index >= _appliedCount) continue;
                int position = GetVisibleIndex(index);
                if (position < 0) indices[--hidden] = index;
                else
                {
                    positions[visible] = position;
                    indices[visible++] = index;
                }
            }
            Array.Sort(positions, indices, 0, visible);
        }
        else
        {
            var seen = new MarkSet();
            foreach (int index in EnumerateVisible())
                if (_marks.Get(index))
                {
                    indices[visible++] = index;
                    seen.Set(index, true);
                }
            foreach (int index in _marks.Enumerate())
                if (index < _appliedCount && !seen.Get(index)) indices[--hidden] = index;
        }
        int hiddenCount = indices.Length - hidden;
        Array.Reverse(indices, hidden, hiddenCount);
        Array.Copy(indices, hidden, indices, visible, hiddenCount);
        int count = visible + hiddenCount;
        return (new SelectionSnapshot(Provider, Location, _store, count == indices.Length ? indices : indices[..count]), visible);
    }

    /// <summary>
    /// The focused item alone as a frozen root, whatever is marked: for a command about one row (a disk usage row's
    /// removal, I-04). Null when nothing but the parent row is focused.
    /// </summary>
    public (SelectionSnapshot Roots, int VisibleRoots)? CaptureFocusedRoot()
    {
        if (_disposed || Provider is null || Location is null) return null;
        if (!TryGetFocused(out var item) || item.Kind == EntryKind.Parent) return null;
        return (new SelectionSnapshot(Provider, Location, _store, [_focusStore]), 1);
    }

    /// <summary>A frozen root projection. Its caller owns the selection until it is transferred to a draft.</summary>
    public sealed class TransferRootCapture : IDisposable
    {
        private readonly ListingModel _owner;
        private readonly EntryStore _store;
        private readonly int[] _visible;
        private readonly DiskView? _external;
        private readonly int _appliedCount;
        private SelectionSnapshot? _roots;

        internal TransferRootCapture(ListingModel owner, SelectionSnapshot roots, int visibleRoots,
            Location location, EntryStore store, int[] visible, DiskView? external, int appliedCount,
            int generation, long markRevision, int appliedView, int focusedStore)
        {
            _owner = owner;
            _roots = roots;
            VisibleRoots = visibleRoots;
            Location = location;
            _store = store;
            _visible = visible;
            _external = external;
            _appliedCount = appliedCount;
            Generation = generation;
            MarkRevision = markRevision;
            AppliedView = appliedView;
            FocusedStore = focusedStore;
        }

        public int VisibleRoots { get; }
        public Location Location { get; }
        public int Generation { get; }
        public long MarkRevision { get; }
        public int AppliedView { get; }
        public int FocusedStore { get; }
        public bool IsCurrent => !_owner._disposed && _owner.Location == Location &&
            _owner._generation == Generation && _owner.MarkRevision == MarkRevision &&
            _owner.AppliedViewSpecVersion == AppliedView && _owner._appliedCount == _appliedCount &&
            ReferenceEquals(_owner._store, _store) && ReferenceEquals(_owner._visible, _visible) &&
            ReferenceEquals(_owner._diskView, _external) &&
            (FocusedStore < 0 || _owner._focusStore == FocusedStore);

        public SelectionSnapshot TakeRoots() => Interlocked.Exchange(ref _roots, null) ??
            throw new ObjectDisposedException(nameof(TransferRootCapture));

        public void Dispose() => Interlocked.Exchange(ref _roots, null)?.Release();
    }

    /// <summary>
    /// The common sparse selection stays synchronous. Dense marks freeze their bits, store and visible order on the
    /// owner, then project the ordered roots on a worker. The caller must check IsCurrent on the owner before use.
    /// </summary>
    public Task<TransferRootCapture?> CaptureTransferRootsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (Provider is null || Location is null) return Task.FromResult<TransferRootCapture?>(null);
        var provider = Provider;
        var location = Location;
        var store = _store;
        var visible = _visible;
        var external = _diskView;
        int applied = _appliedCount, generation = _generation, view = AppliedViewSpecVersion;
        long markRevision = MarkRevision;
        int focus = _marks.Count == 0 ? _focusStore : -1;
        if (_marks.Count <= 64)
        {
            var selection = CaptureTransferRoots();
            return Task.FromResult(selection is null ? null : new TransferRootCapture(this, selection.Value.Roots,
                selection.Value.VisibleRoots, location, store, visible, external, applied,
                generation, markRevision, view, focus));
        }
        var marks = _marks.Snapshot();
        var storeLease = store.Lease();
        IDisposable? viewLease;
        try { viewLease = external?.Lease(); }
        catch { storeLease.Dispose(); throw; }
        return Task.Run<TransferRootCapture?>(() =>
        {
            using (storeLease)
            using (viewLease)
            {
                ct.ThrowIfCancellationRequested();
                int[] indices = new int[marks.Count];
                var seen = new MarkSet();
                int count = 0, visibleCount = 0, scanned = 0;
                foreach (int index in external?.Enumerate() ?? visible)
                {
                    if ((scanned++ & 4095) == 0) ct.ThrowIfCancellationRequested();
                    if (index >= applied || !marks.Get(index)) continue;
                    indices[count++] = index;
                    visibleCount++;
                    seen.Set(index, true);
                }
                foreach (int index in marks.Enumerate())
                {
                    if ((scanned++ & 4095) == 0) ct.ThrowIfCancellationRequested();
                    if (index < applied && !seen.Get(index)) indices[count++] = index;
                }
                ct.ThrowIfCancellationRequested();
                var roots = new SelectionSnapshot(provider, location, store,
                    count == indices.Length ? indices : indices[..count]);
                return new TransferRootCapture(this, roots, visibleCount, location, store, visible, external,
                    applied, generation, markRevision, view, focus);
            }
        });
    }

    // ---- Entry updates -----------------------------------------------------------------------------------

    /// <summary>Records an explicitly computed directory size (Space) and re-sorts when sorting by size.</summary>
    /// <param name="folderModified">
    /// The folder's modification time when the counting began, read from the file system: a refresh keeps the size while
    /// the folder still has that time. Without it the time the listing shows is used, which can be one taken while the
    /// folder was still being written (release issue I32: the size then vanished at the next refresh although current).
    /// </param>
    public void SetComputedSize(string name, long bytes, bool complete, long? folderModified = null, bool lowerBound = false)
    {
        int si = FindStoreIndex(name);
        if (si < 0)
        {
            // Measured while the folder is being listed again and before its row came back: the size waits for it.
            if (_awaitingEntries && complete && bytes >= 0) (_pendingSizes ??= new(StringComparer.Ordinal))[name] = (bytes, folderModified ?? MeasuredDuringRefresh, lowerBound);
            return;
        }
        var e = _store[si];
        e.Size = bytes;
        e.Flags = complete ? e.Flags | EntryFlags.SizeComputed : e.Flags & ~EntryFlags.SizeComputed;
        e.Flags = complete && lowerBound ? e.Flags | EntryFlags.SizeLowerBound : e.Flags & ~EntryFlags.SizeLowerBound;
        _store.Update(si, e);
        if (complete && e.Kind == EntryKind.Directory && bytes >= 0) _computedSizes[e.Name] = (bytes, folderModified ?? e.Modified, lowerBound);
        else _computedSizes.Remove(e.Name);
        _statsCache = null;
        if (_sort.Field == SortField.Size && complete) PushSpec();
        Raise(ListingChange.Rows | ListingChange.Marks);
    }

    private void Raise(ListingChange change)
    {
        if (change != ListingChange.None) Changed?.Invoke(this, change);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPipelines();
        // A closed tab can remain referenced by queued work or controls. Retire its materialized rows and
        // selection state as well as the pipeline's reservation; separately leased snapshots keep their store.
        _visible = [];
        _positions = [];
        _marks = new MarkSet();
        _computedSizes = new(StringComparer.Ordinal);
        _pendingMarks = null;
        _pendingIdentityMarks = null;
        _pendingIdentityFocus = null;
        _pendingSizes = null;
        _pendingFocusName = null;
        _pendingFocusKind = null;
        CancelVisitViewport();
        _lastOperation = null; // Borrowed selection: drop our reference without releasing another owner's lease.
        _statsCache = null;
        _nameIndex.Clear();
        _nameIndexStore = null;
        _issues.Clear();
        _notes.Clear();
        LastRefreshError = null;
        Error = null;
        LoadError = null;
        _awaitingEntries = false;
        _appliedCount = 0;
        _focusStore = -1;
        _focusVisibleHint = 0;
    }

    // ---- Background pipeline -------------------------------------------------------------------------------

    private sealed record ViewSpec(SortSpec Sort, Mask? Filter, bool ShowHidden, NameMatch? QuickNameFilter,
        int Version, int OrderingVersion);

    /// <param name="Completion">True exactly once per pipeline: the first result after enumeration ended.</param>
    private sealed record PipelineResult(int[] Visible, int Count, bool Done, Exception? Error, bool Canceled, bool Completion = false, DiskView? External = null, bool PreserveCurrent = false, bool ProgressOnly = false, int SpecVersion = 0, MetadataOrderCoverage? MetadataCoverage = null);

    private sealed class StagedNavigation(Pipeline pipeline, bool hasParent)
    {
        public Pipeline Pipeline { get; } = pipeline;
        public bool HasParent { get; } = hasParent;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PipelineResult? Latest { get; set; }
    }

    private sealed class Pipeline
    {
        private readonly IUiDispatcher _ui;
        private readonly ListingModel _owner;
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
        private readonly object _issueLock = new();
        private readonly object _resultLock = new();
        private PipelineResult? _queuedResult;
        private bool _resultPosted;
        private readonly List<string> _issues = [];
        private readonly List<string> _notes = [];
        private volatile ViewSpec _spec;
        private long _externalSortBytes;

        public Pipeline(int generation, Location location, ResourceProvider provider, EntryStore store, bool isRefresh,
            ViewSpec spec, IUiDispatcher ui, ListingModel owner)
        {
            Generation = generation;
            Location = location;
            Provider = provider;
            Store = store;
            IsRefresh = isRefresh;
            _spec = spec;
            _ui = ui;
            _owner = owner;
            Sink = new StoreSink(this);
            IncludeEaValues = owner.IncludeSupplementaryEaValues;
            IncludeBirthTimes = owner.IncludeBirthTimes;
            StartedTimestamp = Stopwatch.GetTimestamp();
        }

        public int Generation { get; }
        public Location Location { get; }
        public ResourceProvider Provider { get; }
        public EntryStore Store { get; }
        public bool IsRefresh { get; }
        public CancellationTokenSource Cts { get; } = new();
        public IEnumerationSink Sink { get; }
        public bool IncludeEaValues { get; }
        public bool IncludeBirthTimes { get; }
        public volatile HiddenData.HiddenInventory? SupplementaryInventory;
        public long StartedTimestamp { get; }
        public Task? LoadTask { get; set; }
        public Task? WorkTask { get; private set; }
        public volatile bool LoadDone;
        public volatile bool LoadCanceled;
        public volatile bool CompletionApplied;
        public Exception? LoadError;
        public long ExternalSortBytes => Interlocked.Read(ref _externalSortBytes);

        /// <summary>The provider's latest word on a long load (<see cref="IEnumerationSink.ReportProgress"/>).</summary>
        public volatile string? Progress;
        private string? _publishedProgress;

        public void Signal()
        {
            try { _signal.Release(); }
            catch (ObjectDisposedException) { }
        }

        public void UpdateSpec(ViewSpec spec)
        {
            _spec = spec;
            Signal();
        }

        public void AddIssue(string issue)
        {
            lock (_issueLock)
            {
                if (_issues.Count < 200) _issues.Add(issue);
            }
        }

        public List<string> DrainIssues()
        {
            lock (_issueLock)
            {
                var copy = _issues.ToList();
                _issues.Clear();
                return copy;
            }
        }

        public void AddNote(string note)
        {
            lock (_issueLock) _notes.Add(note);
        }

        public List<string> DrainNotes()
        {
            lock (_issueLock)
            {
                var copy = _notes.ToList();
                _notes.Clear();
                return copy;
            }
        }

        public void Run() => WorkTask = Task.Run(LoopAsync);

        public void ReleaseIndexReservation() => _owner._indexBudget.Release(this);

        public void Retire()
        {
            Cts.Cancel();
            var cleanup = Task.WhenAll(LoadTask ?? Task.CompletedTask, WorkTask ?? Task.CompletedTask)
                .ContinueWith(_ =>
                {
                    lock (_resultLock)
                    {
                        _queuedResult?.External?.Dispose();
                        _queuedResult = null;
                    }
                    ReleaseIndexReservation();
                    Store.Dispose();
                    Cts.Dispose();
                    _signal.Dispose();
                }, TaskScheduler.Default);
            _owner.TrackRetirement(cleanup);
        }

        private async Task LoopAsync()
        {
            var ct = Cts.Token;
            int sortedCount = Store.Count > 0 && Store[0].Kind == EntryKind.Parent ? 1 : 0;
            int firstIndex = sortedCount;
            int[] sorted = [];
            ViewSpec? applied = null;
            bool doneAnnounced = false;
            bool first = true;
            bool externalMode = false;
            DiskIntIndex? externalSorted = null;
            SortSpec? externalSort = null;
            MetadataOrderSnapshot? metadataOrder = null;
            int metadataVersion = -1;
            int lastProgressCount = sortedCount;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    bool loading = !LoadDone;
                    if (loading) await _signal.WaitAsync(first ? 30 : 120, ct).ConfigureAwait(false);
                    else if (doneAnnounced) await _signal.WaitAsync(ct).ConfigureAwait(false);
                    first = false;
                    if (!LoadDone && Progress is { } progress && !ReferenceEquals(progress, _publishedProgress))
                    {
                        _publishedProgress = progress;
                        Publish(new PipelineResult([], Store.Count, false, null, false, ProgressOnly: true));
                    }

                    var spec = _spec;
                    bool done = LoadDone;
                    int n = Store.Count;
                    bool newOrder = metadataVersion != spec.OrderingVersion;
                    if (newOrder)
                    {
                        metadataOrder?.Dispose();
                        metadataOrder = null;
                        if (spec.Sort.Field == SortField.Metadata && spec.Sort.MetadataId is { } id)
                        {
                            metadataOrder = _owner.CaptureMetadataOrder?.Invoke(Store, n, id, ct)
                                ?? MetadataOrderSnapshot.Capture(Store, n, id, _owner.MetadataKeys, _owner._indexBudget, ct);
                            Interlocked.Increment(ref _owner._metadataCaptures);
                            Interlocked.Add(ref _owner._metadataCapturedRows, metadataOrder.Count);
                        }
                        metadataVersion = spec.OrderingVersion;
                    }
                    var metadataKeys = metadataOrder?.Keys;
                    if (!externalMode && !_owner._indexBudget.TryReserve(this, 40L * n))
                    {
                        if (_owner._scratchDirectory is null)
                            throw new IOException("A private scratch directory is required for large listing indexes.");
                        externalMode = true;
                        sorted = [];
                    }
                    if (externalMode)
                    {
                        if (!done)
                        {
                            if (n - lastProgressCount >= Math.Max(4096, n / 8))
                            {
                                lastProgressCount = n;
                                Publish(new PipelineResult([], n, false, null, false, ProgressOnly: true));
                            }
                            continue;
                        }
                        if (doneAnnounced && applied?.Version == spec.Version) continue;
                        if (n > lastProgressCount)
                        {
                            lastProgressCount = n;
                            Publish(new PipelineResult([], n, false, null, false, ProgressOnly: true));
                        }
                        if (externalSorted is null || externalSort != spec.Sort ||
                            (spec.Sort.Field == SortField.Size && applied?.Version != spec.Version) || newOrder)
                        {
                            externalSorted?.Dispose();
                            Interlocked.Exchange(ref _externalSortBytes, 0);
                            externalSorted = ExternalViewBuilder.Sort(Store, n, spec.Sort,
                                metadataKeys, _owner._scratchDirectory!, ct, metadataFrozen: true);
                            externalSort = spec.Sort;
                            Interlocked.Exchange(ref _externalSortBytes, externalSorted.Bytes);
                        }
                        var external = ExternalViewBuilder.BuildView(Store, n, externalSorted, spec.Filter,
                            spec.ShowHidden, _owner._scratchDirectory!, ct, spec.QuickNameFilter);
                        if (_spec.Version != spec.Version)
                        {
                            external.Dispose();
                            continue;
                        }
                        bool completion = !CompletionApplied;
                        sortedCount = n;
                        applied = spec;
                        doneAnnounced = true;
                        Publish(new PipelineResult([], n, true, LoadError, LoadCanceled, completion, external, SpecVersion: spec.Version, MetadataCoverage: metadataOrder?.Coverage));
                        continue;
                    }
                    // Geometric batches keep streaming merges and position rebuilds near O(n log n). The first
                    // real rows must appear even when an empty/parent-only view was published before they arrived.
                    if (!done && applied is not null && applied.Version == spec.Version &&
                        (n == sortedCount || sortedCount > firstIndex && n - sortedCount < Math.Max(64, sortedCount / 2))) continue;
                    using var comparer = EntrySorter.CreateComparer(Store, spec.Sort, metadataKeys, n, metadataFrozen: true);
                    var cmp = comparer.Comparison;
                    bool changed = false;
                    if (applied is null || applied.Sort != spec.Sort || newOrder)
                    {
                        sorted = Range(firstIndex, n);
                        if (spec.Sort.Field != SortField.None) StableSort.Sort(sorted, cmp);
                        changed = true;
                    }
                    else if (n > sortedCount)
                    {
                        var added = Range(sortedCount, n);
                        if (spec.Sort.Field != SortField.None)
                        {
                            StableSort.Sort(added, cmp);
                            sorted = StableSort.Merge(sorted, added, cmp);
                        }
                        else
                        {
                            sorted = [.. sorted, .. added];
                        }
                        changed = true;
                    }
                    else if (applied.Version != spec.Version)
                    {
                        changed = true;
                        // A size re-sort request arrives as a version bump with the same sort.
                        if (spec.Sort.Field == SortField.Size)
                        {
                            sorted = (int[])sorted.Clone(); // UI may still hold the previous array.
                            StableSort.Sort(sorted, cmp);
                        }
                    }
                    sortedCount = n;
                    bool announceDone = done && !CompletionApplied;
                    if (!changed && !announceDone) continue;

                    if (_spec.Version != spec.Version) { applied = spec; continue; }
                    var visible = BuildVisible(sorted, spec, firstIndex == 1);
                    var result = new PipelineResult(visible, n, done, done ? LoadError : null, done && LoadCanceled, announceDone, SpecVersion: spec.Version, MetadataCoverage: metadataOrder?.Coverage);
                    applied = spec;
                    if (announceDone) doneAnnounced = true;
                    Publish(result);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Publish(new PipelineResult([], sortedCount, true, ex, false, !CompletionApplied,
                    PreserveCurrent: doneAnnounced, SpecVersion: _spec.Version));
            }
            finally
            {
                externalSorted?.Dispose();
                metadataOrder?.Dispose();
                Interlocked.Exchange(ref _externalSortBytes, 0);
            }
        }

        private void Publish(PipelineResult result)
        {
            lock (_resultLock)
            {
                // Rows waiting for the UI carry the progress along; a progress note never displaces them.
                if (result.ProgressOnly && _queuedResult is { ProgressOnly: false }) return;
                if (_queuedResult is { Completion: true } && !result.Completion)
                    result = result with { Completion = true };
                _queuedResult?.External?.Dispose();
                _queuedResult = result;
                if (_resultPosted) return;
                _resultPosted = true;
            }
            _ui.Post(() =>
            {
                PipelineResult? latest;
                lock (_resultLock)
                {
                    latest = _queuedResult;
                    _queuedResult = null;
                    _resultPosted = false;
                }
                if (latest is not null) _owner.OnPipelineResult(this, latest);
            });
        }

        private int[] BuildVisible(int[] sorted, ViewSpec spec, bool hasParent)
        {
            if (spec.Filter is null && spec.ShowHidden && spec.QuickNameFilter is null)
            {
                if (!hasParent) return sorted;
                var all = new int[sorted.Length + 1];
                all[0] = 0;
                Array.Copy(sorted, 0, all, 1, sorted.Length);
                return all;
            }
            var list = new List<int>(sorted.Length + 1);
            if (hasParent && spec.QuickNameFilter is null) list.Add(0);
            int limit = 0;
            foreach (int si in sorted) limit = Math.Max(limit, si + 1);
            using var reader = Store.OpenSpillReader(limit);
            foreach (int si in sorted)
            {
                bool keep = reader is not null
                    ? ExternalViewBuilder.Passes(reader.Get(si), spec.Filter, spec.ShowHidden, spec.QuickNameFilter)
                    : ExternalViewBuilder.Passes(new EntryView(Store[si]), spec.Filter, spec.ShowHidden, spec.QuickNameFilter);
                if (keep) list.Add(si);
            }
            return list.ToArray();
        }

        private static int[] Range(int from, int to)
        {
            var r = new int[Math.Max(0, to - from)];
            for (int i = 0; i < r.Length; i++) r[i] = from + i;
            return r;
        }

        private sealed class StoreSink(Pipeline owner) : IEnumerationSink
        {
            public bool IncludeSupplementaryEaValues => owner.IncludeEaValues;
            public bool IncludeBirthTimes => owner.IncludeBirthTimes;
            public void ReportSupplementaryInventory(HiddenData.HiddenInventory inventory)
            {
                owner.Cts.Token.ThrowIfCancellationRequested();
                owner.SupplementaryInventory = inventory;
                owner.Signal();
            }
            public bool Shown => true;

            // Until this pipeline retires (another location, a refresh that replaced it, the tab closing): retiring cancels it.
            public void WhileShown(IDisposable work)
            {
                try { owner.Cts.Token.Register(work.Dispose); }
                catch (ObjectDisposedException) { work.Dispose(); }
            }

            public void AddBatch(ReadOnlySpan<EntryData> entries)
            {
                owner.Cts.Token.ThrowIfCancellationRequested();
                int before = owner.Store.Count;
                owner.Store.Append(entries);
                if (before < 64 || (before >> 12) != (owner.Store.Count >> 12)) owner.Signal();
            }

            public void ReportIssue(string message) => owner.AddIssue(message);
            public void ReportNote(string message) => owner.AddNote(message);

            public void ReportProgress(string text)
            {
                owner.Progress = text;
                owner.Signal();
            }
        }
    }
}
