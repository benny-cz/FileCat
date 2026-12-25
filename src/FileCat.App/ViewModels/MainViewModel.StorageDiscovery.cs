using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.App.Messages;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private StorageHistoryBookmark? _storageHistoryAfter;
    private bool _storageRetainedPhase, _storageHistoryAtEnd;
    private CancellationTokenSource? _storageHistoryReading;

    internal void StopStorageHistoryDiscovery()
    {
        _storageHistoryReading?.Cancel(); _storageAccounting?.Stop();
        if (Operations.IsStorageHistoryLoading) Operations.StorageHistoryStatus = StorageDiscoveryMsg.Stopping;
    }

    internal async Task LoadStorageHistoryPageAsync(bool restart = false)
    {
        if (!EditSessionsActive || !Services.Jobs.SupportsStorageHistory || Operations.IsStorageHistoryLoading) return;
        if (restart || _storageHistoryAtEnd)
        {
            _storageHistoryAfter = null; _storageRetainedPhase = _storageHistoryAtEnd = false;
            Operations.ResetStorageRowsOmitted();
        }
        using var stop = _storageHistoryReading = CancellationTokenSource.CreateLinkedTokenSource(Services.Io.StoppingToken);
        Operations.IsStorageHistoryLoading = true;
        Operations.StorageHistoryStatus = StorageDiscoveryMsg.Reading;
        try
        {
            using var interactive = await StorageAccounting.EnterInteractiveAsync(stop.Token);
            if (restart) StorageAccounting.Invalidate(refresh: true);
            // The worker owns and closes its cursor before returning. Only this small detached bookmark crosses
            // the UI wait; a replay opens names only, never old headers or a full candidate array.
            var after = _storageHistoryAfter; bool retained = _storageRetainedPhase;
            var page = await Services.Io.RunOwned(PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), IoPriority.Interactive,
                ct => Services.Jobs.ReadStorageHistoryPage(after, retained, ct), stop.Token);
            if (!retained && !page.More && page.Rows.Length == 0)
            {
                // With no journal row to publish, a separate closed-cursor slice exposes retained reports immediately.
                retained = true; _storageRetainedPhase = true; _storageHistoryAfter = null;
                page = await Services.Io.RunOwned(PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), IoPriority.Interactive,
                    ct => Services.Jobs.ReadStorageHistoryPage(null, true, ct), stop.Token);
            }
            if (!EditSessionsActive || stop.IsCancellationRequested) return;
            foreach (var row in page.Rows)
            {
                if (row.RetainedReview)
                {
                    Operations.AddReviewedRecovery(RecoveryReviewRecord.OfStorage(row.FileName, StorageDiscoveryMsg.RetainedHistoryText,
                        DateTime.MinValue, "Verification required", confirmed: false) with { StorageRetainedLeaf = row.FileName });
                }
                else Operations.AddInterrupted(Services.Jobs.StorageHistoryCandidate(row.FileName).Titled(row.Action is { } action
                    ? StorageDiscoveryMsg.ChangesText(StorageOperationText.Action(action)) : StorageDiscoveryMsg.ChangesNotVerifiedText) with { SourceCount = row.RootCount ?? 0 });
            }
            _storageHistoryAfter = page.Continuation;
            if (!page.More)
            {
                if (!retained) { _storageRetainedPhase = true; _storageHistoryAfter = null; }
                else _storageHistoryAtEnd = true;
            }
            Operations.HasMoreStorageHistory = !_storageHistoryAtEnd || Operations.StorageRowsOmitted;
            Operations.StorageHistoryStatus = Operations.StorageDescriptorCount == 0 && _storageHistoryAtEnd ? string.Empty
                : Fmt.Sentences(StorageDiscoveryMsg.RowsRetainedText(Operations.StorageDescriptorCount, 64), StorageDiscoveryMsg.OpeningVerifiesText,
                    Operations.StorageRowsOmitted ? StorageDiscoveryMsg.OlderRowsRemainText : null);
            if (Operations.StorageDescriptorCount > 0) Operations.IsOpen = true;
            Operations.UpdateSummary();
        }
        catch (OperationCanceledException)
        {
            if (EditSessionsActive)
            {
                Operations.HasMoreStorageHistory = true;
                Operations.StorageHistoryStatus = StorageDiscoveryMsg.Stopped;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _storageAccounting?.Invalidate();
            if (EditSessionsActive)
            {
                Operations.HasMoreStorageHistory = true;
                Operations.StorageHistoryStatus = Fmt.Sentences(StorageDiscoveryMsg.NotFinishedText(ErrorText.ForPeople(ex)), StorageDiscoveryMsg.RefreshRescansText);
            }
        }
        finally
        {
            if (ReferenceEquals(_storageHistoryReading, stop)) _storageHistoryReading = null;
            Operations.IsStorageHistoryLoading = false;
            StartStorageAccounting();
        }
    }
}
