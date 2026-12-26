using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Views;
using FileCat.App.Services;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.Core.Selection;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task CreateFileListAsync()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { } root) return;
        long navigation = tab.NavigationGeneration;
        var options = await FileListDialog.ShowAsync(this, tab);
        if (options is null) return;
        if (tab.Listing.IsDisposed || tab.NavigationGeneration != navigation || !root.Equals(tab.Location))
        {
            Notify(FileListMsg.FolderChangedText, true);
            return;
        }
        ItemRef[]? selected = null;
        if (options.SelectedOnly)
        {
            var captured = tab.Listing.GetSelection();
            try { selected = [.. captured]; }
            finally { ItemSources.Release(captured); }
            if (selected.Length == 0) { Notify(FileListMsg.SelectFirstText); return; }
        }
        var rule = options.Rule;
        Task<string> Generate(CancellationToken token) => FileListExport.GenerateAsync(Services.Providers, root, selected, rule, token);

        if (options.Destination == FileListDestination.Viewer)
        {
            new ReportWindow(FileListMsg.WindowTitleText, Services.Providers.Display(root), Generate, Services.Jobs).Show();
            return;
        }

        string? outputPath = null;
        try
        {
            if (options.Destination == FileListDestination.TextFile)
            {
                var top = View.TopLevel;
                if (top is null) throw Fault.New<InvalidOperationException>(FileListMsg.SaveDialogUnavailableText);
                var picked = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = FileListMsg.SaveTitle,
                    SuggestedFileName = FileListMsg.FileName(".txt"),
                    DefaultExtension = "txt",
                    FileTypeChoices = [new FilePickerFileType(FileListMsg.TextFiles) { Patterns = ["*.txt"] }],
                });
                if (picked is null) return;
                outputPath = picked.TryGetLocalPath() ?? throw Fault.New<NotSupportedException>(FileListMsg.ChooseLocalText);
                if (File.Exists(outputPath) && !await Dialogs.ConfirmAsync(FileListMsg.ReplaceTitle,
                    FileListMsg.ReplaceQuestion(PathValue.Local(outputPath)), FileListMsg.ReplaceFile)) return;
            }
            Notify(FileListMsg.CreatingText);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            string text = await Task.Run(() => Generate(timeout.Token), timeout.Token);
            if (options.Destination == FileListDestination.Clipboard)
            {
                if (View.Clipboard is null) throw Fault.New<NotSupportedException>(FileListMsg.ClipboardUnavailableText);
                await TextClipboard.SetExactAsync(View.Clipboard, text);
                Notify(FileListMsg.LinesCopiedText(text.Count(c => c == '\n')));
                return;
            }
            if (outputPath is null) throw Fault.New<InvalidOperationException>(FileListMsg.DestinationMissingText);
            await AdvancedTextFileExchange.WriteUtf8AtomicAsync(outputPath, text, timeout.Token, Services.Jobs);
            Notify(FileListMsg.SavedText(PathValue.Local(outputPath)));
        }
        catch (OperationCanceledException) { Notify(FileListMsg.TimedOutText, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or NotSupportedException or InvalidOperationException)
        {
            AppLog.Error("Create file list failed", ex);
            Notify(FileListMsg.FailedText(ErrorText.ForPeople(ex)), true);
        }
    }
}
