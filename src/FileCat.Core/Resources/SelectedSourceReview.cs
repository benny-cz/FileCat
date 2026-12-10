namespace FileCat.Core.Resources;

/// <summary>
/// Re-observes selected provider rows at job start. This is listing evidence; providers must still
/// bind and check the underlying content when they open each item.
/// </summary>
public static class SelectedSourceReview
{
    public static bool Matches(ResourceProvider provider, IReadOnlyList<ItemRef> items, CancellationToken ct)
    {
        foreach (var group in items.GroupBy(item => item.Parent))
        {
            ct.ThrowIfCancellationRequested();
            var roots = group.ToArray();
            var expected = roots.Distinct().ToDictionary(item => item);
            if (expected.Count != roots.Length) return false;
            var sink = new MatchSink(provider, group.Key, expected);
            provider.EnumerateAsync(group.Key, sink, ct).GetAwaiter().GetResult();
            if (sink.Issue || sink.Found != expected.Count) return false;
        }
        return true;
    }

    private sealed class MatchSink(ResourceProvider provider, Location parent, Dictionary<ItemRef, ItemRef> expected)
        : IEnumerationSink
    {
        private readonly HashSet<ItemRef> _found = [];
        public int Found => _found.Count;
        public bool Issue { get; private set; }
        public bool Whole => true;

        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (ref readonly var entry in entries)
            {
                var current = provider.GetItemRef(parent, entry);
                if (!expected.TryGetValue(current, out var selected)) continue;
                if (selected.Size >= 0 && current.Size != selected.Size ||
                    selected.Modified != 0 && current.Modified != selected.Modified ||
                    selected.ArchiveSourceToken is not null && current.ArchiveSourceToken != selected.ArchiveSourceToken ||
                    selected.ArchiveSourceIdentity is not null && current.ArchiveSourceIdentity != selected.ArchiveSourceIdentity ||
                    selected.ProviderSourceIdentity is not null && current.ProviderSourceIdentity != selected.ProviderSourceIdentity ||
                    current.Flags != selected.Flags || !_found.Add(current))
                    Issue = true;
            }
        }

        public void ReportIssue(string message) => Issue = true;
    }
}
