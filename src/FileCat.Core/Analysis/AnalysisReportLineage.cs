using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>Per-producer, bounded directory-prefix cache over retained captured metadata only.</summary>
internal sealed class AnalysisReportLineage
{
    private readonly IReadOnlyList<RootBinding> _roots;
    private readonly Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> _read;
    internal AnalysisReportLineage(AnalysisDatasetLease source) : this(source.Descriptor, source.ReadPathAsync) { }
    internal AnalysisReportLineage(AnalysisDatasetDescriptor descriptor, Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read)
        : this(descriptor.Roots, read) { }
    internal AnalysisReportLineage(IReadOnlyList<RootBinding> roots, Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read)
    { _roots = roots; _read = read; }
    internal const long BudgetBytes = 2L * 1024 * 1024;
    internal const int MaximumEntries = 2048;
    /// <summary>What stands in the place of a location that is longer than a report holds.</summary>
    internal static LocalizedText TooLong => AnalysisMsg.DisplayedLocationTooLongText;
    /// <param name="Location">Null when it is too long.</param>
    private sealed record Entry(ulong Id, string Root, string? Location, bool RootPrefix, long Bytes);
    private readonly Dictionary<ulong, LinkedListNode<Entry>> _cache = new();
    private readonly LinkedList<Entry> _order = new();
    internal long CachedBytes { get; private set; }
    internal int CachedEntries => _cache.Count;
    internal long MetadataReads { get; private set; }

    /// <summary>The location as it is shown; null when it is longer than a report holds.</summary>
    internal async Task<string?> ResolveAsync(AnalysisPathMetadata path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Find(path.Id, path.RootId) is { } ready) return ready.Location;
        var root = _roots.Single(value => value.Id == path.RootId);
        var pending = new List<(ulong Id, string Name, bool Directory)>();
        var current = path; int characters = 0, depth = 0;
        string? prefix; bool rootPrefix;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (current.RootId != path.RootId) throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedReportLineageChangedRootsText);
            if (Find(current.Id, path.RootId) is { } cached) { prefix = cached.Location; rootPrefix = cached.RootPrefix; break; }
            if (current.ParentId == 0)
            {
                prefix = AnalysisNames.Display(root.DisplayLocator, 4096); rootPrefix = true;
                if (current.Kind == AnalysisKind.Directory) Remember(current.Id, path.RootId, prefix, true);
                break;
            }
            if (depth++ >= AnalysisLimits.Depth) throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedReportLineageExceedsItsDepthText);
            string name = AnalysisNames.DisplayName(current); characters = checked(characters + name.Length + 1);
            if (characters > AnalysisLimits.LocatorBytes)
            {
                if (path.Kind == AnalysisKind.Directory) Remember(path.Id, path.RootId, null);
                return null;
            }
            pending.Add((current.Id, name, current.Kind == AnalysisKind.Directory));
            if (Find(current.ParentId, path.RootId) is { } parent) { prefix = parent.Location; rootPrefix = parent.RootPrefix; break; }
            MetadataReads++; current = await _read(current.ParentId, cancellation).ConfigureAwait(false);
        }
        bool windows = root.NameRules == AnalysisNameRules.Windows;
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            cancellation.ThrowIfCancellationRequested(); var item = pending[i];
            if (prefix is not null)
            {
                string parent = rootPrefix ? windows ? prefix.TrimEnd('/', '\\') : prefix.TrimEnd('/') : prefix;
                prefix = (long)parent.Length + item.Name.Length + 1 > AnalysisLimits.LocatorBytes ? null : parent + (windows ? "\\" : "/") + item.Name;
            }
            rootPrefix = false;
            if (item.Directory) Remember(item.Id, path.RootId, prefix);
        }
        return prefix;
    }
    private Entry? Find(ulong id, string root)
    {
        if (!_cache.TryGetValue(id, out var node)) return null;
        if (node.Value.Root != root) throw Fault.New<InvalidDataException>(AnalysisMsg.CapturedReportLineageChangedRootsText);
        _order.Remove(node); _order.AddFirst(node); return node.Value;
    }
    private void Remember(ulong id, string root, string? location, bool rootPrefix = false)
    {
        long bytes = checked(192L + root.Length * 2L + (location?.Length ?? 0) * 2L);
        if (bytes > BudgetBytes) return;
        if (_cache.Remove(id, out var prior)) { _order.Remove(prior); CachedBytes -= prior.Value.Bytes; }
        while (_order.Last is { } last && (_cache.Count >= MaximumEntries || bytes > BudgetBytes - CachedBytes))
        { _cache.Remove(last.Value.Id); _order.RemoveLast(); CachedBytes -= last.Value.Bytes; }
        var node = _order.AddFirst(new Entry(id, root, location, rootPrefix, bytes)); _cache.Add(id, node); CachedBytes += bytes;
    }
    internal void Clear() { _cache.Clear(); _order.Clear(); CachedBytes = 0; }
}
