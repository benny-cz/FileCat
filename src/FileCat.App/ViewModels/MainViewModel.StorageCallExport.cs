using Avalonia.Platform.Storage;
using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Threading;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using System.Globalization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    internal async Task SaveStorageCallsAsync(string leaf, StorageJournalPrefix prefix, CancellationToken cancellationToken)
    {
        if (!EditSessionsActive || View.TopLevel is not { } top || !Services.Jobs.SupportsStorageHistory) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Services.Io.StoppingToken);
        try
        {
            using var picked = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = StorageCallExportMsg.SaveTitle,
                SuggestedFileName = StorageCallExportMsg.FileName(prefix.JobId.ToString("N"), prefix.Sequence.ToString("D", CultureInfo.InvariantCulture), ".fcj"),
                DefaultExtension = "fcj",
                ShowOverwritePrompt = false, FileTypeChoices = [new FilePickerFileType(StorageHistoryMsg.EvidenceFiles) { Patterns = ["*.fcj"] }],
            });
            stop.Token.ThrowIfCancellationRequested();
            if (picked is null) return;
            if (picked.TryGetLocalPath() is not { } destination) { Notify(StorageCallExportMsg.ChooseLocalFileText); return; }
            var result = await ExportStorageCallsAsync(leaf, prefix, destination, stop.Token);
            if (EditSessionsActive) Notify(Fmt.Sentences(
                StorageCallExportMsg.SavedText(prefix.Sequence, PathValue.Local(result.Destination)), result.Warning));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        { if (EditSessionsActive) Notify(StorageCallExportMsg.NotCompleteText(ErrorText.ForPeople(error)), true); }
    }

    internal async Task<StorageExportResult> ExportStorageCallsAsync(string leaf, StorageJournalPrefix prefix, string destination, CancellationToken ct)
    {
        if (!EditSessionsActive || Services.Io.IsStopped) throw Fault.New<IOException>(StorageCallExportMsg.SessionClosedText);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, Services.Io.StoppingToken);
        using var interactive = await StorageAccounting.EnterInteractiveAsync(stop.Token);
        return await Services.Io.RunOwned(PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), IoPriority.Interactive,
            token => Services.Jobs.ExportStorageCalls(leaf, prefix, destination, token), stop.Token);
    }
}
