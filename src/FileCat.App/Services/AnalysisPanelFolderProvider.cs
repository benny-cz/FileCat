using System.Runtime.CompilerServices;
using FileCat.Core.Analysis;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>A temporary list of analysis observations with original item references for verified live entries.</summary>
internal sealed class AnalysisPanelFolderProvider : ResourceProvider
{
    internal const string WorkingSetRefusal = "Open the current folder to add its files to a working set.";
    internal const string BookmarkRefusal = "Open a current folder to bookmark it. This read-only analysis listing is temporary.";
    internal const string OfflineRefusal = "This analysis entry has no verified live file or folder.";
    internal const string WriteRefusal = "Open the current folder to change items from Disk Usage results.";

    private readonly object _gate = new();
    private readonly Dictionary<Location, PublishedFolder> _folders = [];
    private readonly ConditionalWeakTable<ItemRef, VerifiedRow> _verified = new();

    public override string Scheme => Schemes.AnalysisFolder;
    public override bool ItemsShareListingParent => false;

    internal PreparedLocation Publish(AnalysisPanelFolder folder)
    {
        if (folder.Entries.Length > AnalysisPanelFolder.MaximumEntries)
            throw new NotSupportedException(AnalysisPanelResults.LimitMessage);

        Location location = new(Scheme, Guid.NewGuid().ToString("N"));
        lock (_gate)
        {
            if (_folders.Count >= AnalysisLimits.Sessions)
                throw new InvalidOperationException("Close a Disk Usage results tab before opening another.");
            _folders.Add(location, new(folder));
        }
        return new(location, new ReadLease(this, location));
    }

    public override Task<PreparedLocation> PrepareNavigationAsync(Location location, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new PreparedLocation(location, Retain(location, out _)));
    }

    public override string GetDisplayPath(Location location) => Find(location)?.Folder.DisplayPath ?? "Analysis listing closed";

    public override string GetDisplayName(Location location) => "Disk Usage results";

    internal string GetBanner(Location location)
    {
        if (Find(location) is not { } published) return "The Disk Usage results are closed.";
        var result = published.Folder;
        string import = result.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? " Imported observations are unverified." : "";
        string sensitive = result.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? " Contains privileged-derived metadata." : "";
        int verified = Volatile.Read(ref published.Verified);
        if (verified < 0 && published.CanVerify) return "Checking the recorded files and folders…";
        int offline = result.Entries.Length - Math.Max(0, verified);
        string status = offline == result.Entries.Length
            ? published.CanVerify ? "No live entries could be verified. Refresh to check again." : "The recorded locations stay offline."
            : "File commands are available for verified entries.";
        if (offline > 0 && offline < result.Entries.Length)
            status += offline == 1 ? " One recorded location is offline." : $" {offline:N0} recorded locations are offline.";
        return status + import + sensitive;
    }

    private PublishedFolder? Find(Location location)
    { lock (_gate) return _folders.GetValueOrDefault(location); }
    public override Location? GetParent(Location location) => null;
    public override Location? GetChildLocation(Location parent, in EntryData entry) =>
        entry.Tag is ItemRef { Kind: EntryKind.Directory, FileSystemPath: { } path } ? Location.FileSystem(path) : null;
    public override ItemRef GetItemRef(Location listing, in EntryData entry) =>
        entry.Tag as ItemRef ?? base.GetItemRef(listing, entry);
    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;
    public override string ExplainUnavailable(Location location, LocationCapabilities capability) => WriteRefusal;

    internal async Task<bool> IsCurrentAsync(Location listing, ItemRef item, CancellationToken cancellation) =>
        _verified.TryGetValue(item, out var row) && row.Listing == listing &&
        await row.Proof.TryVerifyAsync(cancellation).ConfigureAwait(false) is { } current && current.Equals(item);

    public override async Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        using var lease = Retain(location, out var published);
        var entries = published.Folder.Entries;
        var batch = new EntryData[Math.Min(256, entries.Length)];
        int verified = 0;
        for (int start = 0; start < entries.Length; start += batch.Length)
        {
            int count = Math.Min(batch.Length, entries.Length - start);
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = entries[start + i];
                if (row.Tag is AnalysisIndexedAcquisition.PanelTarget proof)
                {
                    var item = await proof.TryVerifyAsync(ct).ConfigureAwait(false);
                    row.Tag = item;
                    if (item is not null)
                    {
                        _verified.Add(item, new(location, proof));
                        row.Flags &= ~EntryFlags.Unavailable;
                        row.Size = item.Size;
                        if (item.Modified > 0) row.Modified = item.Modified;
                        verified++;
                    }
                }
                batch[i] = row;
            }
            sink.AddBatch(batch.AsSpan(0, count));
        }
        Volatile.Write(ref published.Verified, verified);
    }

    private ReadLease Retain(Location location, out PublishedFolder folder)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(location, out var published))
                throw new DirectoryNotFoundException("The read-only analysis folder is no longer open.");
            published.Owners++;
            folder = published;
            return new(this, location);
        }
    }

    private void Release(Location location)
    {
        lock (_gate)
            if (--_folders[location].Owners == 0) _folders.Remove(location);
    }

    private sealed class PublishedFolder(AnalysisPanelFolder folder)
    {
        internal AnalysisPanelFolder Folder { get; } = folder;
        internal bool CanVerify { get; } = folder.Entries.Any(row => row.Tag is AnalysisIndexedAcquisition.PanelTarget);
        internal int Owners = 1;
        internal int Verified = -1;
    }

    private sealed record VerifiedRow(Location Listing, AnalysisIndexedAcquisition.PanelTarget Proof);

    private sealed class ReadLease(AnalysisPanelFolderProvider owner, Location location) : IDisposable
    {
        private AnalysisPanelFolderProvider? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(location);
    }
}
