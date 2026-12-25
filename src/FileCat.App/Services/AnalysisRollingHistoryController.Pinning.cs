using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal sealed record AnalysisHistoryPinResult(AnalysisInventoryReceipt? Receipt, LocalizedText Detail);
internal sealed class AnalysisHistoryPinException : IOException
{
    private AnalysisHistoryPinException(AnalysisInventoryReceipt receipt, LocalizedText text, Exception inner) : base(text.ToString(), inner)
    { Receipt = receipt; Fault.Attach(this, text); }
    internal AnalysisHistoryPinException(AnalysisInventoryReceipt receipt, Exception inner) : this(receipt, DiskUsageServicesMsg.NamedCopyPublishedCleanupUnconfirmedText, inner) { }
    internal AnalysisInventoryReceipt Receipt { get; }
}

internal sealed partial class AnalysisRollingHistoryController
{
    internal async Task<AnalysisHistoryPinResult> PinHistoryAsync(AnalysisHistoryRow row, string name, IDialogService dialogs, CancellationToken cancellation)
    {
        AnalysisPrivateInventoryStore.ValidateName(name); ArgumentNullException.ThrowIfNull(dialogs);
        AnalysisHistoryOpenSource? source = null; AnalysisDatasetLease? retained = null;
        AnalysisInventoryReceipt? receipt = null; Exception? failure = null; bool kept = false;
        try
        {
            source = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.PreparingCompleteHistoryCopy, dialogs, token => OpenHistoryAsync(row, token), cancellation).ConfigureAwait(true);
            retained = await source.AcquireAsync(cancellation).ConfigureAwait(true);
            var existing = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.CheckingNamedDestination, dialogs, token => AnalysisOwnedStoreAccess.FindReplacementTargetAsync(services, name, token), cancellation).ConfigureAwait(true);
            if (existing is not null)
            {
                await using var owner = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.OpeningNamedStore, dialogs, token => AnalysisOwnedStoreAccess.OpenAsync(services, token), cancellation).ConfigureAwait(true);
                await using var review = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.PreparingNamedReplacement, dialogs, token => owner.PrepareReplacementAsync(existing.InventoryId, retained, source.Entry.View, token), cancellation).ConfigureAwait(true);
                if (await SavedAnalysisReplacementDialog.ConfirmAsync(dialogs, review, services.Paths.AnalysisSnapshotsDirectory).ConfigureAwait(true))
                {
                    var outcome = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.SavingNamedReplacement, dialogs, token => owner.ReplaceAsync(review, token), cancellation).ConfigureAwait(true);
                    receipt = outcome.Receipt;
                    if (receipt is null) throw Fault.New<IOException>(outcome.Detail);
                    await services.AnalysisSavedReferences.RemovedAsync(existing.InventoryId, existing.Name, false).ConfigureAwait(true);
                }
                else { await owner.KeepExistingAsync(review).ConfigureAwait(true); kept = true; }
            }
            else
            {
                await using var owner = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.OpeningNamedStore, dialogs, token => AnalysisOwnedStoreAccess.OpenAsync(services, token), cancellation).ConfigureAwait(true);
                receipt = await AnalysisHistoryBrowser.ProgressAsync(DiskUsageServicesMsg.SavingIndependentNamedCopy, dialogs, token => owner.SaveCopyNewAsync(retained, name, source.Entry.View, token), cancellation).ConfigureAwait(true);
            }
        }
        catch (Exception error)
        {
            failure = error;
            if (error is AnalysisCatalogUpdateException catalog) receipt = catalog.Receipt;
            else if (error is OwnedAnalysisReplacementException replacement)
            {
                receipt = replacement.Outcome.Receipt;
                if (replacement.Outcome.State != OwnedAnalysisReplacementState.Kept)
                    await services.AnalysisSavedReferences.RemovedAsync(replacement.Outcome.PreviousId, replacement.Outcome.Name, false).ConfigureAwait(true);
            }
        }
        finally
        {
            try { if (retained is not null) await retained.DisposeAsync().ConfigureAwait(true); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { if (source is not null) await source.DisposeAsync().ConfigureAwait(true); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
        if (failure is not null)
        {
            RecordHistoryFailure(failure);
            if (receipt is not null) throw new AnalysisHistoryPinException(receipt, failure);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return new(receipt, kept ? DiskUsageServicesMsg.ExistingNamedAnalysisKeptNoNamedText
            : DiskUsageServicesMsg.IndependentNamedCopySavedRollingRetentionText);
    }
}
