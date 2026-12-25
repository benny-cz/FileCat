using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Threading;

namespace FileCat.Core.Analysis;

/// <summary>Private captured-data details. Inspection grants no source or maintenance authority.</summary>
public sealed record OwnedAnalysisInventoryDetails(Guid ProfileId, Guid CatalogId, AnalysisSavedEntry Entry,
    long Bytes, DateTimeOffset StartedUtc, DateTimeOffset ObservedUtc, AnalysisTaint Taint, string Sha256, ulong Records);

/// <summary>
/// An application-prepared private-store capability. Selection uses generated catalog identity,
/// never an imported path. Native ownership spans every queued read and its actual close.
/// </summary>
public sealed partial class OwnedAnalysisStore : IAsyncDisposable
{
    private readonly DeviceIoScheduler _io;
    private readonly AnalysisIoDevices _device;
    private readonly AnalysisOwnedDatasetIo<Contents> _owned;
    public Guid ProfileId { get; }
    private OwnedAnalysisStore(Contents contents, DeviceIoScheduler io, AnalysisIoDevices device)
    { ProfileId = contents.Profile; _io = io; _device = device; _owned = new(contents, io, device); }

    /// <summary>The factory must prepare the application's private directory; inventory data cannot supply it.</summary>
    public static async Task<OwnedAnalysisStore> OpenAsync(DeviceIoScheduler io, string device,
        Func<AnalysisPrivateDirectory> prepareDirectory, CancellationToken cancellation = default)
        => await OpenCoreAsync(io, device, prepareDirectory, rolling: false, cancellation).ConfigureAwait(false);

    internal static Task<OwnedAnalysisStore> OpenRollingAsync(DeviceIoScheduler io, string device,
        Func<AnalysisPrivateDirectory> prepareDirectory, CancellationToken cancellation = default) =>
        OpenCoreAsync(io, device, prepareDirectory, rolling: true, cancellation);

    internal static Task<OwnedAnalysisStore> OpenRollingReviewAsync(DeviceIoScheduler io, string device,
        Func<AnalysisPrivateDirectory> prepareDirectory, CancellationToken cancellation = default) =>
        OpenCoreAsync(io, device, prepareDirectory, rolling: true, cancellation, reviewUnindexed: true);

    private static async Task<OwnedAnalysisStore> OpenCoreAsync(DeviceIoScheduler io, string device,
        Func<AnalysisPrivateDirectory> prepareDirectory, bool rolling, CancellationToken cancellation, bool reviewUnindexed = false)
    {
        ArgumentNullException.ThrowIfNull(io); ArgumentNullException.ThrowIfNull(prepareDirectory);
        var devices = new AnalysisIoDevices(device); var data = new Contents { Rolling = rolling };
        try
        {
            await AnalysisIo.Run(io, devices, token =>
            {
                data.Store = new(prepareDirectory());
                using (var catalog = new AnalysisSavedCatalog(data.Store).Read(token))
                    if (rolling) ValidateRollingShape(data.Store, catalog, allowedIncoming: null, token, reviewUnindexed: reviewUnindexed);
                data.Profile = new AnalysisPrivateProfileState(data.Store).LoadOrCreate(token);
                return true;
            }, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested(); return new(data, io, devices);
        }
        catch { await AnalysisIo.ReleaseScratchAsync(io, devices, data).ConfigureAwait(false); throw; }
    }

    public Task<AnalysisCatalogSnapshot> ReadCatalogAsync(CancellationToken cancellation = default) =>
        _owned.RunAsync((data, token) => { RequireProfile(data, token); return new AnalysisSavedCatalog(data.Store!).Read(token); }, cancellation);

    public Task<OwnedAnalysisInventoryDetails> InspectAsync(Guid inventoryId, CancellationToken cancellation = default)
    {
        if (inventoryId == Guid.Empty) throw Fault.Attach(new ArgumentException(Analysis2Msg.GeneratedSavedInventoryIdentityRequired, nameof(inventoryId)), Analysis2Msg.GeneratedSavedInventoryIdentityRequiredText);
        return _owned.UseAsync<OwnedAnalysisInventoryDetails>(async data =>
        {
            AnalysisPrivateInventoryStore.DatasetRead? input = null;
            try
            {
                var selected = await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token);
                    using var catalog = new AnalysisSavedCatalog(data.Store!).Read(token);
                    var entry = catalog.Entries.Concat(catalog.PendingDeletions.Select(p => p.Entry)).SingleOrDefault(e => e.InventoryId == inventoryId)
                        ?? throw Fault.New<FileNotFoundException>(Analysis2Msg.ThatSavedInventoryAbsentFromCurrentText);
                    input = AnalysisPrivateInventoryStore.BeginDatasetRead(data.Store!.BorrowDirectory(), entry.Name, token);
                    if (input.Stream.Length != entry.Bytes) throw Fault.New<InvalidDataException>(Analysis2Msg.SavedInventorySizeNoLongerMatchesText);
                    return (Catalog: catalog.CatalogId!.Value, Entry: entry);
                }, cancellation).ConfigureAwait(false);
                var inspected = await AnalysisInventoryFormat.InspectContainerAsync(input!, _io, _device, cancellation).ConfigureAwait(false);
                if (inspected.Id != inventoryId || inspected.Coverage != selected.Entry.Coverage || inspected.Taint != selected.Entry.Taint)
                    throw Fault.New<InvalidDataException>(Analysis2Msg.SavedInventoryIdentityProvenanceNoLongerText);
                await AnalysisIo.Run(_io, _device, token =>
                {
                    input!.Verify(); RequireProfile(data, token);
                    using var current = new AnalysisSavedCatalog(data.Store!).Read(token);
                    if (current.CatalogId != selected.Catalog || !current.Entries.Concat(current.PendingDeletions.Select(p => p.Entry)).Contains(selected.Entry))
                        throw Fault.New<InvalidDataException>(Analysis2Msg.SavedInventoryCatalogChangedDuringInspectionText);
                    return true;
                }, cancellation).ConfigureAwait(false);
                return new(ProfileId, selected.Catalog, selected.Entry, inspected.Bytes, inspected.Started, inspected.Observed,
                    AnalysisPrivacy.Imported(inspected.Taint), inspected.Sha256, inspected.Records);
            }
            finally { if (input is not null) await AnalysisIo.ReleaseScratchAsync(_io, _device, input).ConfigureAwait(false); }
        });
    }

    private static void RequireProfile(Contents data, CancellationToken cancellation)
    {
        if (new AnalysisPrivateProfileState(data.Store!).ReadExisting(cancellation) != data.Profile)
            throw Fault.New<InvalidDataException>(Analysis2Msg.PrivateProfileIdentityChangedExistingDataText);
    }
    private sealed class Contents : IAnalysisScratchOwned
    {
        internal AnalysisPrivateInventoryStore? Store;
        internal Guid Profile;
        internal bool Rolling;
        public void Dispose() => Interlocked.Exchange(ref Store, null)?.Dispose();
    }
    public ValueTask DisposeAsync() => _owned.DisposeAsync();
}
