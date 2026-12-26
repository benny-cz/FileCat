using Avalonia.Threading;
using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>The evidence of storage operations that one process may hold before a new one is refused.</summary>
    private const long ProcessAllowance = 256L * 1024 * 1024;
    private StorageHistoryAccountingRunner? _storageAccounting;
    private StorageHistoryAccountingRunner StorageAccounting
    {
        get
        {
            if (_storageAccounting is not null) return _storageAccounting;
            var runner = _storageAccounting = new(Services.Io, PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), Services.Jobs.AccountStorageHistory);
            runner.Changed += () => Dispatcher.UIThread.Post(UpdateStorageAccounting);
            return runner;
        }
    }

    private void StartStorageAccounting()
    {
        if (EditSessionsActive && Services.Jobs.SupportsStorageHistory) StorageAccounting.Start();
    }

    private void UpdateStorageAccounting()
    {
        if (!EditSessionsActive || _storageAccounting is null) return;
        var state = _storageAccounting.State;
        Operations.IsStorageHistoryAccounting = state.Running;
        Operations.StorageAccounting = state.Result;
        Operations.StorageAccountingStatus = state.Running
            ? state.Stopping ? StorageAccountingMsg.Stopping : StorageAccountingMsg.InProgress
            : state.UserStopped ? StorageAccountingMsg.Stopped
            : state.Error is { } error ? StorageAccountingMsg.NotFinished(error)
            : state is { Result: { } result, ObservedUtc: { } observed }
                ? !result.Complete ? StorageAccountingMsg.Incomplete(result.Problem ?? StorageAccountingMsg.SomeNotVerifiedText)
                : result.Journals + result.Artifacts == 0 ? string.Empty
                : Fmt.Sentences(StorageAccountingMsg.ObservedText(observed.ToLocalTime(),
                        Fmt.List([StorageAccountingMsg.JournalsText(result.Journals), StorageAccountingMsg.PendingHistoriesText(result.PendingHistories)], ListKind.Plain),
                        result.EvidenceBytes, result.ReservedReviewBytes),
                    result.ChargedBytes > ProcessAllowance ? StorageAccountingMsg.AllowanceExceededText(ProcessAllowance) : null)
            : string.Empty;
        if (Services.Jobs.SupportsStorageHistory && !state.Running && !state.Interactive && state.NeedsScan && !state.UserStopped) _storageAccounting.Start();
    }

    private void InvalidateStorageAccounting()
    {
        if (!Services.Jobs.SupportsStorageHistory) return;
        StorageAccounting.Invalidate(); StartStorageAccounting();
    }
}
