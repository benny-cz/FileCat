using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private async Task ReplaceSavedAsync(Guid previous, AnalysisSnapshotLease revision)
        {
            try
            {
                await using var captured = await WithInventoryProgress(DiskUsageWindowMsg.PreparingReplacementInventory, token => Model.PrepareSavedReplacementAsync(previous, revision, token));
                if (_disposed || !await SavedAnalysisReplacementDialog.ConfirmAsync(_window._dialogs, captured.Review, Model.SavedDirectory ?? ""))
                { Model.SetStatus(DiskUsageWindowMsg.ExistingSavedAnalysisKept); return; }
                if (_disposed || !_window.IsVisible) return;
                var result = await WithInventoryProgress(DiskUsageWindowMsg.ReplacingNamedAnalysis, token => captured.ReplaceAsync(token));
                if (result.Receipt is { } receipt) Model.RememberReplacement(revision, receipt);
                Model.SetStatus(result.Detail);
            }
            catch (OwnedAnalysisReplacementException error)
            {
                _actualWork.RecordUnconfirmedClose(error);
                if (error.Outcome.Receipt is { } receipt) Model.RememberReplacement(revision, receipt);
                Model.SetStatus(error.Outcome.Detail);
            }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageWindowMsg.NamedReplacementCanceled); }
            catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error))
            { _actualWork.RecordUnconfirmedClose(error); Model.SetStatus(DiskUsageWindowMsg.ReplacementCloseUnconfirmed); }
            catch (Exception error) when (InventoryError(error))
            { Model.SetStatus(DiskUsageWindowMsg.ReplacementNotCompleted(ErrorText.ForPeople(error))); }
        }
        private async Task RecoverSavedAsync(Guid operation)
        {
            try
            {
                await using var captured = await WithInventoryProgress(DiskUsageWindowMsg.InspectingPendingReplacement, token => Model.PrepareSavedRecoveryAsync(operation, token));
                if (_disposed) return;
                var decision = await SavedAnalysisRecoveryDialog.ReviewAsync(_window._dialogs, captured.Review, Model.SavedDirectory ?? "");
                if (_disposed || decision is not { } chosen) { Model.SetStatus(DiskUsageWindowMsg.ReplacementLeftPending); return; }
                var result = await WithInventoryProgress(DiskUsageWindowMsg.RecoveringNamedAnalysis, token => captured.ApplyAsync(chosen.Action, chosen.Name, token));
                Model.SetStatus(result.Detail);
            }
            catch (OwnedAnalysisRecoveryException error) { _actualWork.RecordUnconfirmedClose(error); Model.SetStatus(error.Outcome.Detail); }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageWindowMsg.RecoveryCanceled); }
            catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error))
            { _actualWork.RecordUnconfirmedClose(error); Model.SetStatus(DiskUsageWindowMsg.RecoveryCloseUnconfirmed); }
            catch (Exception error) when (InventoryError(error)) { Model.SetStatus(DiskUsageWindowMsg.RecoveryUnavailable(ErrorText.ForPeople(error))); }
        }
    }
    private sealed partial class IndexedSessionView
    {
        private async Task ReplaceInventoryAsync(Guid previous, AnalysisDatasetLease source, AnalysisSavedView view, CancellationTokenSource cancel)
        {
            try
            {
                await using var captured = await InventoryProgressAsync(DiskUsageWindowMsg.PreparingReplacementInventory, token =>
                    AnalysisOwnedStoreAccess.PrepareReplacementAsync(_services!, previous, source, view, _actualWork, null, token), cancel);
                var closer = new ViewModels.DialogCloser(); _inventoryCloser = closer;
                if (_disposed || !await SavedAnalysisReplacementDialog.ConfirmAsync(_window._dialogs, captured.Review, _services!.Paths.AnalysisSnapshotsDirectory, closer))
                { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ExistingSavedAnalysisKept; return; }
                if (_disposed || !_window.IsVisible) return;
                var result = await InventoryProgressAsync(DiskUsageWindowMsg.ReplacingNamedAnalysis, token => captured.ReplaceAsync(token), cancel);
                if (result.Receipt is { } receipt) { _revisionSaved = true; _savedInventoryId = receipt.InventoryId; _savedInventoryName = receipt.Name; }
                if (!_disposed) PersistenceStatus = result.Detail;
            }
            catch (OwnedAnalysisReplacementException error)
            {
                RememberViewCloseFailure(error);
                if (error.Outcome.Receipt is { } receipt) { _revisionSaved = true; _savedInventoryId = receipt.InventoryId; _savedInventoryName = receipt.Name; }
                if (!_disposed) PersistenceStatus = error.Outcome.Detail;
            }
            catch (OperationCanceledException) { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.NamedReplacementCanceled; }
            catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error))
            { RememberViewCloseFailure(error); if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ReplacementCloseUnconfirmed; }
            catch (Exception error) when (Expected(error))
            { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ReplacementNotCompleted(ErrorText.ForPeople(error)); }
        }
        private async Task RecoverSavedAsync(Guid operation, CancellationTokenSource cancel)
        {
            try
            {
                await using var captured = await InventoryProgressAsync(DiskUsageWindowMsg.InspectingPendingReplacement, token => AnalysisOwnedStoreAccess.PrepareRecoveryAsync(_services!, operation, _actualWork, token), cancel);
                if (_disposed) return;
                var decision = await SavedAnalysisRecoveryDialog.ReviewAsync(_window._dialogs, captured.Review, _services!.Paths.AnalysisSnapshotsDirectory,
                    () => _inventoryCloser = new ViewModels.DialogCloser());
                if (_disposed || decision is not { } chosen) { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ReplacementLeftPending; return; }
                var result = await InventoryProgressAsync(DiskUsageWindowMsg.RecoveringNamedAnalysis, token => captured.ApplyAsync(chosen.Action, chosen.Name, token), cancel);
                if (!_disposed) PersistenceStatus = result.Detail;
            }
            catch (OwnedAnalysisRecoveryException error) { RememberViewCloseFailure(error); if (!_disposed) PersistenceStatus = error.Outcome.Detail; }
            catch (OperationCanceledException) { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.RecoveryCanceled; }
            catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error))
            { RememberViewCloseFailure(error); if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.RecoveryCloseUnconfirmed; }
            catch (Exception error) when (Expected(error)) { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.RecoveryUnavailable(ErrorText.ForPeople(error)); }
        }
    }
}
