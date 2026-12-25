using System.Runtime.CompilerServices;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>A temporary list of analysis observations with original item references for verified live entries.</summary>
internal sealed class AnalysisPanelFolderProvider : ResourceProvider
{
    internal static LocalizedText WorkingSetRefusal => DiskUsageServicesMsg.OpenFolderToUseWorkingSetText;
    internal static LocalizedText BookmarkRefusal => DiskUsageServicesMsg.OpenFolderToBookmarkText;
    internal static LocalizedText OfflineRefusal => DiskUsageServicesMsg.EntryHasNoVerifiedFileText;
    internal static LocalizedText WriteRefusal => DiskUsageServicesMsg.OpenFolderToChangeItemsText;

    private readonly object _gate = new();
    private readonly Dictionary<Location, PublishedFolder> _folders = [];
    private readonly ConditionalWeakTable<ItemRef, VerifiedRow> _verified = new();

    public override string Scheme => Schemes.AnalysisFolder;
    public override bool ItemsShareListingParent => false;

    internal PreparedLocation Publish(AnalysisPanelFolder folder)
    {
        if (folder.Entries.Length > AnalysisPanelFolder.MaximumEntries)
            throw Fault.New<NotSupportedException>(AnalysisPanelResults.LimitMessage);

        Location location = new(Scheme, Guid.NewGuid().ToString("N"));
        lock (_gate)
        {
            if (_folders.Count >= AnalysisLimits.Sessions)
                throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.CloseDiskUsageResultsTabBeforeText);
            _folders.Add(location, new(folder));
        }
        return new(location, new ReadLease(this, location));
    }

    public override Task<PreparedLocation> PrepareNavigationAsync(Location location, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new PreparedLocation(location, Retain(location, out _)));
    }

    public override string GetDisplayPath(Location location) => Find(location)?.Folder.DisplayPath ?? DiskUsageServicesMsg.ListingClosed;

    public override string GetDisplayName(Location location) => DiskUsageServicesMsg.DiskUsageResults;

    internal LocalizedText GetBanner(Location location)
    {
        if (Find(location) is not { } published) return DiskUsageServicesMsg.ResultsClosedText;
        var result = published.Folder;
        int verified = Volatile.Read(ref published.Verified);
        if (verified < 0 && published.CanVerify) return DiskUsageServicesMsg.CheckingRecordedFilesText;
        int offline = result.Entries.Length - Math.Max(0, verified);
        return Fmt.Sentences(offline == result.Entries.Length
                ? published.CanVerify ? DiskUsageServicesMsg.NoLiveEntriesVerifiedText : DiskUsageServicesMsg.RecordedLocationsStayOfflineText
                : DiskUsageServicesMsg.FileCommandsAvailableText,
            offline < 1 || offline == result.Entries.Length ? null : offline == 1 ? DiskUsageServicesMsg.OneRecordedLocationOfflineText
                : DiskUsageServicesMsg.RecordedLocationsOfflineText(offline),
            result.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? DiskUsageServicesMsg.ImportedUnverifiedText : null,
            result.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageServicesMsg.ContainsPrivilegedMetadataText : null);
    }

    private PublishedFolder? Find(Location location)
    { lock (_gate) return _folders.GetValueOrDefault(location); }
    public override Location? GetParent(Location location) => null;
    public override Location? GetChildLocation(Location parent, in EntryData entry) =>
        entry.Tag is ItemRef { Kind: EntryKind.Directory, FileSystemPath: { } path } ? Location.FileSystem(path) : null;
    public override ItemRef GetItemRef(Location listing, in EntryData entry) =>
        entry.Tag as ItemRef ?? base.GetItemRef(listing, entry);
    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;
    public override LocalizedText ExplainUnavailable(Location location, LocationCapabilities capability) => WriteRefusal;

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
                throw Fault.New<DirectoryNotFoundException>(DiskUsageServicesMsg.ReadOnlyAnalysisFolderNoLongerText);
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
