using System.Collections;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Listing;

/// <summary>
/// A captured selection (AI-07) that materializes item references on demand. It records one store index per
/// item and leases the listing's append-only store, so capturing a million marked items costs one integer per
/// item and the UI thread never builds a million objects. Entry identity in a store never changes, so later
/// refreshes or navigation cannot retarget the capture. The creator releases it when the consumer is done;
/// an unreleased snapshot only delays deletion of spill files until it is collected.
/// </summary>
public sealed class SelectionSnapshot : IReadOnlyList<ItemRef>
{
    private readonly ResourceProvider _provider;
    private readonly Location _location;
    private readonly int[] _indices;
    private IDisposable? _lease;

    internal SelectionSnapshot(ResourceProvider provider, Location location, EntryStore store, int[] indices)
        : this(provider, location, store, indices, indices.Length)
    { }

    private SelectionSnapshot(ResourceProvider provider, Location location, EntryStore store, int[] indices, int count)
    {
        _provider = provider;
        _location = location;
        Store = store;
        _indices = indices;
        Count = count;
        _lease = store.Lease();
    }

    /// <summary>The store the indices refer to (compared by reference to map outcomes back to marks).</summary>
    public EntryStore Store { get; }

    public int Count { get; }

    /// <summary>Retains the first <paramref name="count"/> captured roots with an independent store lease.</summary>
    public SelectionSnapshot Retain(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Count);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _lease) is null, this);
        return new SelectionSnapshot(_provider, _location, Store, _indices, count);
    }

    /// <summary>Retains the offered positions, in review order, with an independent store lease.</summary>
    public SelectionSnapshot RetainPositions(IReadOnlyList<int> positions)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _lease) is null, this);
        var indices = new int[positions.Count];
        for (int i = 0; i < indices.Length; i++) indices[i] = GetStoreIndex(positions[i]);
        return new SelectionSnapshot(_provider, _location, Store, indices);
    }

    /// <summary>The one parent every item has, when known without enumerating (a plain folder listing).</summary>
    public Location? CommonParent => _provider.ItemsShareListingParent ? _location : null;

    public ItemRef this[int index]
    {
        get
        {
            if (Volatile.Read(ref _lease) is null) throw Fault.Attach(new ObjectDisposedException(nameof(SelectionSnapshot), ListingMsg.CapturedSelectionReleased), ListingMsg.CapturedSelectionReleasedText);
            return _provider.GetItemRef(_location, Store[GetStoreIndex(index)]);
        }
    }

    public int GetStoreIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        return _indices[index];
    }

    /// <summary>
    /// Writes the full path of every item, one per line, with bulk reads of the store. False when the items do not
    /// share one file-system folder or a name contains a line break (the list would not be exact).
    /// </summary>
    internal bool TryWritePaths(TextWriter writer)
    {
        if (Volatile.Read(ref _lease) is null || CommonParent is not { IsFileSystem: true } parent) return false;
        var folder = Path.EndsInDirectorySeparator(parent.Path) ? parent.Path : parent.Path + Path.DirectorySeparatorChar;
        using var scan = new EntryStore.Scan(Store, Store.Count);
        foreach (int si in _indices.AsSpan(0, Count))
        {
            var name = scan[si].Name;
            if (name.IndexOfAny('\r', '\n') >= 0) return false;
            writer.Write(folder);
            writer.Write(name);
            writer.WriteLine();
        }
        return true;
    }

    /// <summary>Adds the names at <paramref name="positions"/> with bulk reads of the store (no item per name).</summary>
    internal void CopyNames(IEnumerable<int> positions, ISet<string> names)
    {
        if (Volatile.Read(ref _lease) is null) throw Fault.Attach(new ObjectDisposedException(nameof(SelectionSnapshot), ListingMsg.CapturedSelectionReleased), ListingMsg.CapturedSelectionReleasedText);
        using var scan = new EntryStore.Scan(Store, Store.Count, positions is IReadOnlyCollection<int> c ? c.Count : int.MaxValue);
        foreach (int p in positions) names.Add(scan[GetStoreIndex(p)].Name.ToString());
    }

    /// <summary>Allows the store to be discarded. Indices stay readable for mapping outcomes.</summary>
    public void Release() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    public IEnumerator<ItemRef> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Helpers that avoid enumerating huge captured selections when a cheaper answer exists.</summary>
public static class ItemSources
{
    /// <summary>
    /// Distinct parents of <paramref name="items"/>, or null when there are more than <paramref name="limit"/>.
    /// A snapshot of a plain listing answers without enumerating.
    /// </summary>
    public static IReadOnlyCollection<Location>? Parents(IReadOnlyList<ItemRef> items, int limit = int.MaxValue)
    {
        if (items is SelectionSnapshot { CommonParent: { } common }) return items.Count == 0 ? [] : [common];
        var parents = new HashSet<Location>();
        foreach (var item in items)
        {
            if (parents.Add(item.Parent) && parents.Count > limit) return null;
        }
        return parents;
    }

    /// <summary>Releases a captured selection (no-op for ordinary lists).</summary>
    public static void Release(IReadOnlyList<ItemRef>? items) => (items as SelectionSnapshot)?.Release();
}
