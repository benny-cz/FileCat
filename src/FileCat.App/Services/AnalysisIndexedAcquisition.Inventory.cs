using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal sealed partial class AnalysisIndexedAcquisition
{
    internal async Task<AnalysisCatalogSnapshot> ReadCatalogAsync(CancellationToken cancellation = default)
    {
        IDisposable actual;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_close is not null, this);
            if (_session is not null || _importStarted) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.ThisPreparationAlreadyOwnsAcquisitionInventoryText);
            actual = _imports.Enter(); _importStarted = true;
        }
        using (actual)
        {
            if (MemoryPreparationNotice is not null || _profile == Guid.Empty || Profile is null) throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.SecurePrivateProfileStorageRequiredToText);
            return await AnalysisIo.Run(_services.Io, PathUtil.GetDeviceKey(_privatePaths[0]), token =>
            {
                CheckPreparation(0, token); var directory = OpenDirectory(_privatePaths[0]);
                try { RequireSamePrivateRoot(directory, _protection[0] ?? throw Fault.New<IOException>(DiskUsageServicesMsg.PreparedPrivateProfileUnavailableText)); }
                catch { DisposePreparedOnWorker(directory); throw; }
                AnalysisCatalogSnapshot? result = null;
                try
                {
                    using var store = new AnalysisPrivateInventoryStore(directory);
                    result = new AnalysisSavedCatalog(store).Read(token); return result;
                }
                catch { result?.Dispose(); throw; }
            }, cancellation).ConfigureAwait(false);
        }
    }
    internal async Task<AnalysisInventoryReceipt> SaveInventoryAsync(AnalysisDatasetLease source, string name, AnalysisSavedView view,
        CancellationToken cancellation = default)
    {
        IDisposable actual;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_close is not null, this);
            if (_session is not null || _importStarted) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.ThisPreparationAlreadyOwnsAcquisitionInventoryText);
            actual = _imports.Enter(); _importStarted = true;
        }
        using (actual)
        {
            if (AnalysisAdmission.Refusal() is { } refusal) throw Fault.New<InvalidOperationException>(refusal);
            if (MemoryPreparationNotice is not null || _profile == Guid.Empty || Profile is null)
                throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.SecurePrivateProfileStorageRequiredToSaveText);
            return await source.SaveNamedAsync(name, Guid.NewGuid(), view, PathUtil.GetDeviceKey(_privatePaths[0]), () =>
            {
                CheckPreparation(0, cancellation); var directory = OpenDirectory(_privatePaths[0]);
                try { RequireSamePrivateRoot(directory, _protection[0] ?? throw Fault.New<IOException>(DiskUsageServicesMsg.PreparedPrivateProfileUnavailableText)); return directory; }
                catch { DisposePreparedOnWorker(directory); throw; }
            }, cancellation).ConfigureAwait(false);
        }
    }
    internal Task<AnalysisIndexedInventory> LoadInventoryAsync(string name, AnalysisSavedEntry? reviewedEntry = null,
        CancellationToken cancellation = default) => LoadInventoryCoreAsync(name, reviewedEntry, false, cancellation);
    internal Task<AnalysisIndexedInventory> LoadHistoryInventoryAsync(AnalysisSavedEntry reviewedEntry,
        CancellationToken cancellation) => LoadInventoryCoreAsync(reviewedEntry.Name, reviewedEntry, true, cancellation);
    private async Task<AnalysisIndexedInventory> LoadInventoryCoreAsync(string name, AnalysisSavedEntry? reviewedEntry,
        bool history, CancellationToken cancellation)
    {
        IDisposable actualWork;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_close is not null, this);
            if (_session is not null || _importStarted) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.ThisIndexedPreparationAlreadyOwnsAcquisitionText);
            actualWork = _imports.Enter(); _importStarted = true;
        }
        using (actualWork)
        {
            if (AnalysisAdmission.Refusal() is { } refusal) throw Fault.New<InvalidOperationException>(refusal);
            if (!_indexedStorage || MemoryPreparationNotice is not null || _profile == Guid.Empty || Profile is null)
                throw Fault.New<NotSupportedException>(DiskUsageServicesMsg.SecurePrivateScratchProfileCapacityStorageText);
            int input = history ? 2 : 0;
            var devices = new AnalysisIoDevices(PathUtil.GetDeviceKey(_privatePaths[1]), PathUtil.GetDeviceKey(_privatePaths[0]));
            return await AnalysisIndexedInventory.LoadPrivateAsync(_services.Io, devices, PathUtil.GetDeviceKey(_privatePaths[input]), name,
                () =>
                {
                    CheckPreparation(0, cancellation); CheckPreparation(1, cancellation);
                    return Interlocked.Exchange(ref _scratch, null) ?? throw Fault.New<IOException>(DiskUsageServicesMsg.PrivateScratchOwnershipHasAlreadyTransferredText);
                }, OpenProfileQuota,
                () =>
                    {
                        CheckPreparation(input, cancellation);
                        var directory = OpenDirectory(_privatePaths[input]);
                        try { RequireSamePrivateRoot(directory, _protection[input] ?? throw Fault.New<IOException>(DiskUsageServicesMsg.PreparedPrivateInventoryBoundaryUnavailableText)); return directory; }
                        catch { DisposePreparedOnWorker(directory); throw; }
                    }, reviewedEntry, cancellation).ConfigureAwait(false);
        }
    }
}
