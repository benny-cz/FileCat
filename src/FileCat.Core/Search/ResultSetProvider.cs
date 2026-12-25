using System.Collections.Concurrent;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Search;

/// <summary>A named set of references to items elsewhere, with the query that produced it (plan §11).</summary>
public sealed class ResultSet(string id, string title, LocalizedText provenance)
{
    /// <summary>A set whose origin is described by a finished text.</summary>
    public ResultSet(string id, string title, [DisplayText] string provenance) : this(id, title, LocalizedText.Rendered(provenance)) { }

    private readonly object _lock = new();
    private readonly List<ItemRef> _items = [];
    private readonly Dictionary<ItemRef, string> _relative = new();
    private readonly Dictionary<ItemRef, string> _notes = new();
    private long _rewrites;

    public string Id { get; } = id;
    public string Title { get; set; } = title;
    /// <summary>How the set was produced ("Search *.log in C:\x", "Flat view of D:\y").</summary>
    public LocalizedText Provenance { get; set; } = provenance;
    public bool IsComplete { get; set; }
    public List<string> Issues { get; } = [];
    public event Action? Changed;

    /// <summary>A named working set collected by hand and kept between sessions (P7), rather than one query's results.</summary>
    public bool IsWorkingSet { get; init; }

    /// <summary>
    /// Items show their full folder rather than the one relative to where the search began (Find's results, which may
    /// come from several folders; working sets always do).
    /// </summary>
    public bool FullFolders { get; set; }

    /// <summary>
    /// The items are groups of alike files (Find's duplicates): the list keeps their order and each item's note names
    /// its group.
    /// </summary>
    public bool ShowsGroups { get; set; }

    /// <summary>A short note shown beside an item ("group 3 of 12 · 2 files").</summary>
    public void SetNote(ItemRef item, string note)
    {
        lock (_lock) _notes[item] = note;
    }

    public string? NoteOf(ItemRef item)
    {
        lock (_lock) return _notes.GetValueOrDefault(item);
    }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;

    public int Count
    {
        get
        {
            lock (_lock) return _items.Count;
        }
    }

    public void Add(ItemRef item, string relativeFolder)
    {
        lock (_lock)
        {
            if (_relative.ContainsKey(item)) return;
            _items.Add(item);
            _relative[item] = relativeFolder;
        }
    }

    /// <summary>Adds references not yet in the set, stopping at <paramref name="limit"/> members; returns how many were added.</summary>
    public int AddRange(IEnumerable<(ItemRef Item, string Relative)> items, int limit = int.MaxValue)
    {
        int n = 0;
        lock (_lock)
        {
            foreach (var (item, rel) in items)
            {
                if (_items.Count >= limit) break;
                if (!_relative.TryAdd(item, rel)) continue;
                _items.Add(item);
                n++;
            }
            if (n > 0) ModifiedUtc = DateTime.UtcNow;
        }
        if (n > 0) Changed?.Invoke();
        return n;
    }

    public bool Contains(ItemRef item)
    {
        lock (_lock) return _relative.ContainsKey(item);
    }

    public void NotifyChanged() => Changed?.Invoke();

    public int Remove(IEnumerable<ItemRef> items)
    {
        int n = 0;
        lock (_lock)
        {
            try
            {
                foreach (var i in items)
                {
                    if (!_relative.Remove(i)) continue;
                    _notes.Remove(i);
                    n++;
                }
            }
            finally
            {
                // Compact once instead of scanning and shifting the member list for every selected item.
                // An interrupted selection still leaves all successfully removed references consistent.
                if (n > 0)
                {
                    _items.RemoveAll(i => !_relative.ContainsKey(i));
                    _rewrites++;
                    ModifiedUtc = DateTime.UtcNow;
                }
            }
        }
        Changed?.Invoke();
        return n;
    }

    /// <summary>Points a member at its new name or place after a rename or move made through the set.</summary>
    public bool Replace(ItemRef old, ItemRef replacement, string? relativeFolder = null)
    {
        lock (_lock)
        {
            int i = _items.IndexOf(old);
            if (i < 0 || !_relative.Remove(old, out var rel)) return false;
            _notes.Remove(old, out var note);
            if (_relative.ContainsKey(replacement))
            {
                _items.RemoveAt(i); // already a member under its new identity
            }
            else
            {
                _items[i] = replacement;
                _relative[replacement] = relativeFolder ?? rel;
                if (note is not null) _notes[replacement] = note;
            }
            _rewrites++;
            ModifiedUtc = DateTime.UtcNow;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Follows many completed moves in one ordered pass; missing or skipped references stay as they were.</summary>
    public int ReplaceRange(IReadOnlyDictionary<ItemRef, (ItemRef Replacement, string? RelativeFolder)> changes)
    {
        if (changes.Count == 0) return 0;
        int followed = 0;
        lock (_lock)
        {
            var stationary = _items.Where(item => !changes.ContainsKey(item)).ToHashSet();
            var items = new List<ItemRef>(_items.Count);
            var relative = new Dictionary<ItemRef, string>(_relative.Count);
            var notes = new Dictionary<ItemRef, string>(_notes.Count);
            foreach (var old in _items)
            {
                bool moving = changes.TryGetValue(old, out var change);
                if (moving) followed++;
                var next = moving ? change.Replacement : old;
                // A moved item already referenced at its destination keeps the existing membership and note.
                if (moving && stationary.Contains(next)) continue;
                // Several moved roots can also converge on one identity; retain one reference.
                if (!relative.TryAdd(next, moving ? change.RelativeFolder ?? _relative[old] : _relative[old])) continue;
                items.Add(next);
                if (_notes.TryGetValue(old, out var note)) notes[next] = note;
            }
            if (followed == 0) return 0;
            _items.Clear(); _items.AddRange(items);
            _relative.Clear(); foreach (var (item, folder) in relative) _relative[item] = folder;
            _notes.Clear(); foreach (var (item, note) in notes) _notes[item] = note;
            _rewrites++;
            ModifiedUtc = DateTime.UtcNow;
        }
        Changed?.Invoke();
        return followed;
    }

    public List<(ItemRef Item, string Relative)> Snapshot()
    {
        lock (_lock) return _items.Select(i => (i, _relative[i])).ToList();
    }

    /// <summary>
    /// How many times the set changed other than by appending (a removal, a replacement, a followed move): a reader may
    /// extend an earlier copy with <see cref="SnapshotFrom"/> only while this stays the same.
    /// </summary>
    public long Rewrites
    {
        get
        {
            lock (_lock) return _rewrites;
        }
    }

    /// <summary>
    /// The members from position <paramref name="start"/> on, with <see cref="Rewrites"/> read in the same lock: a reader
    /// whose copy holds the first <paramref name="start"/> members, taken at that same count of rewrites, has the whole set
    /// once it appends these. The cost is what it returns, not the set's size, so a screen can follow a search that grows
    /// to a million results (M-69).
    /// </summary>
    public (List<(ItemRef Item, string Relative)> Items, long Rewrites) SnapshotFrom(int start)
    {
        lock (_lock)
        {
            start = Math.Clamp(start, 0, _items.Count);
            var items = new List<(ItemRef Item, string Relative)>(_items.Count - start);
            for (int i = start; i < _items.Count; i++) items.Add((_items[i], _relative[_items[i]]));
            return (items, _rewrites);
        }
    }
}

/// <summary>
/// Result sets as panel locations: items are the originals and F3–F8 act on them after revalidation;
/// F7 is unavailable and removing from the set never deletes (plan §7.2, §11). Working sets are result sets kept
/// between sessions; their list is a location of its own.
/// </summary>
public sealed class ResultSetProvider(ProviderRegistry providers, IFileSystemOperations fs) : ResourceProvider, IArchiveOperationContent
{
    [Technical]
    public const string WorkingSetListPath = "working-sets";
    [Technical]
    public const string WorkingSetPath = "working-set";

    private readonly ConcurrentDictionary<string, ResultSet> _sets = new(StringComparer.Ordinal);

    public override string Scheme => Schemes.ResultSet;

    /// <summary>The list of working sets (F7 creates one, Enter opens one).</summary>
    public static Location WorkingSetList { get; } = new(Schemes.ResultSet, WorkingSetListPath);

    public static bool IsWorkingSetList(Location? location) => location is { Scheme: Schemes.ResultSet, Path: WorkingSetListPath };

    public static bool IsWorkingSet(Location? location) => location is { Scheme: Schemes.ResultSet, Path: WorkingSetPath };

    /// <summary>A browsable collection of original-item references, excluding the list of collections.</summary>
    public static bool IsResultSet(Location? location) =>
        location is { Scheme: Schemes.ResultSet } && !IsWorkingSetList(location);

    /// <summary>Working sets and their list outlive the session (tabs and history keep them); other result sets do not.</summary>
    public static bool IsPersistent(Location? location) => IsWorkingSetList(location) || IsWorkingSet(location);

    /// <summary>The working sets, supplied by <see cref="WorkingSets"/>.</summary>
    internal Func<IReadOnlyList<ResultSet>>? WorkingSetsSource { get; set; }

    /// <summary>Creates a set whose origin is described by a finished text.</summary>
    public ResultSet Create(string title, [DisplayText] string provenance) => Create(title, LocalizedText.Rendered(provenance));

    public ResultSet Create(string title, LocalizedText provenance)
    {
        var set = new ResultSet(Guid.NewGuid().ToString("N")[..12], TextDirection.StripIsolates(title), provenance);
        _sets[set.Id] = set;
        return set;
    }

    /// <summary>Registers a private result set when it becomes a browsable location, preserving any streaming producer.</summary>
    public void Adopt(ResultSet set) => _sets[set.Id] = set;

    internal void Forget(ResultSet set) => _sets.TryRemove(set.Id, out _);

    public static Location LocationOf(ResultSet set) => new(Schemes.ResultSet, set.IsWorkingSet ? WorkingSetPath : string.Empty, session: set.Id);

    public ResultSet? Get(Location location) => location.Session is { } id && _sets.TryGetValue(id, out var s) ? s : null;

    public int Remove(Location location, IEnumerable<ItemRef> items) => Get(location)?.Remove(items) ?? 0;

    public override string GetDisplayPath(Location location)
    {
        if (IsWorkingSetList(location)) return SearchMsg.WorkingSets;
        if (IsWorkingSet(location)) return Get(location) is { } w ? TextDirection.StripIsolates(SearchMsg.WorkingSetTitle(w.Title)) : SearchMsg.WorkingSetDeleted;
        return Get(location) is { } s ? TextDirection.StripIsolates(SearchMsg.ResultsTitle(s.Title)) : SearchMsg.ResultsClosed;
    }

    public override string GetDisplayName(Location location) =>
        IsWorkingSetList(location) ? SearchMsg.WorkingSets : Get(location)?.Title ?? (IsWorkingSet(location) ? SearchMsg.WorkingSet : SearchMsg.Results);

    public override Location? GetParent(Location location) => IsWorkingSet(location) ? WorkingSetList : null;

    public override string? GetNameInParent(Location location) => IsWorkingSet(location) ? Get(location)?.Title : null;

    [return: Technical]
    public override string GetDeviceKey(Location location) => "results";

    public override LocationCapabilities GetCapabilities(Location location) =>
        IsWorkingSetList(location)
            ? LocationCapabilities.Enumerate
            : LocationCapabilities.Enumerate | LocationCapabilities.ReferenceContainer | LocationCapabilities.ReadContent |
              LocationCapabilities.Delete | LocationCapabilities.Recycle | LocationCapabilities.Rename | LocationCapabilities.MoveSource | LocationCapabilities.ExternalEdit;

    public override LocalizedText ExplainUnavailable(Location location, LocationCapabilities capability)
    {
        if (IsWorkingSetList(location)) return SearchMsg.ThisListWorkingSetsF7CreatesText();
        if (IsWorkingSet(location) && capability is LocationCapabilities.CreateDirectory or LocationCapabilities.CreateFile or LocationCapabilities.TransferTarget)
            return SearchMsg.WorkingSetHoldsReferencesToItemsText();
        return capability is LocationCapabilities.CreateDirectory or LocationCapabilities.CreateFile or LocationCapabilities.TransferTarget
            ? SearchMsg.ResultSetHoldsReferencesToItemsText
            : base.ExplainUnavailable(location, capability);
    }

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        if (IsWorkingSetList(location))
        {
            var sets = WorkingSetsSource?.Invoke() ?? [];
            if (sets.Count > 0)
                sink.AddBatch(sets.Select(s => new EntryData(s.Title, EntryKind.Directory, -1, s.ModifiedUtc.Ticks) { Tag = new WorkingSetTag(s.Id, s.Count) }).ToArray());
            return Task.CompletedTask;
        }
        var set = Get(location) ?? throw Fault.New<DirectoryNotFoundException>(IsWorkingSet(location) ? SearchMsg.ThisWorkingSetDeletedText : SearchMsg.ThisResultSetClosedText);
        var batch = new List<EntryData>(256);
        var folders = new Dictionary<Location, string>();
        foreach (var (item, rel) in set.Snapshot())
        {
            ct.ThrowIfCancellationRequested();
            // Revalidate originals: vanished items stay visible as unavailable instead of disappearing silently.
            var info = item.FileSystemPath is { } p ? fs.TryGetInfo(p) : null;
            string? folder = null;
            if ((set.IsWorkingSet || set.FullFolders) && !folders.TryGetValue(item.Parent, out folder))
                folders[item.Parent] = folder = providers.TryGet(item.Parent.Scheme, out var owner) && owner is not null ? owner.GetDisplayPath(item.Parent) : item.Parent.ToString();
            var e = new EntryData(item.Name, item.Kind, info?.Size ?? item.Size, info?.ModifiedUtc.Ticks ?? item.Modified)
            {
                Tag = new ResultTag(item.Parent, rel, item.Kind)
                {
                    Folder = folder, Ordinal = item.Ordinal, Note = set.NoteOf(item),
                    ReferenceSize = item.Size,
                    ReferenceModified = item.Modified,
                },
                Attributes = info is null ? 0 : (uint)info.Attributes,
                Flags = info is null && item.FileSystemPath is not null ? EntryFlags.Unavailable : info is null ? item.Flags : LocalFileSystemProvider.MapFlags(info.Attributes),
            };
            if (info is not null && info.IsDirectory) e.Size = -1;
            if (info is not null)
                e.NativeReparseTag = item.RetainReparseTag(info.IsDirectory ? EntryKind.Directory : EntryKind.File, e.Attributes, e.Size, e.Modified);
            batch.Add(e);
            if (batch.Count == 256)
            {
                sink.AddBatch(batch.ToArray());
                batch.Clear();
            }
        }
        if (batch.Count > 0) sink.AddBatch(batch.ToArray());
        return Task.CompletedTask;
    }

    public override ItemRef GetItemRef(Location listing, in EntryData entry) =>
        entry.Tag is ResultTag r
            ? new ItemRef(r.Parent, entry.Name, entry.Kind, r.ReferenceSize ?? entry.Size, r.ReferenceModified ?? entry.Modified) { RelativeFolder = r.RelativeFolder, Flags = entry.Flags, Ordinal = r.Ordinal, NativeReparseTag = entry.NativeReparseTag, NativeAttributes = entry.Attributes }
            : base.GetItemRef(listing, entry);

    public override bool ItemsShareListingParent => false;

    public override Location? GetChildLocation(Location parent, in EntryData entry)
    {
        if (entry.Tag is WorkingSetTag w) return new Location(Schemes.ResultSet, WorkingSetPath, session: w.Id);
        if (entry.Tag is not ResultTag r) return null;
        return providers.For(r.Parent).GetChildLocation(r.Parent, entry);
    }

    public override IContentSource? OpenContent(ItemRef item) => providers.For(item.Parent).OpenContent(item);

    IContentSource? IArchiveOperationContent.OpenForOperation(ItemRef item, ArchiveReadOperation operation, ContentOutputKind? output,
        out OutputEfsObservation? provenance) =>
        ArchiveReadOperation.OpenContent(providers.For(item.Parent), item, operation, output, out provenance);
}
