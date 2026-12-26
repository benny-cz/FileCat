using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>File exchange for Settings' advanced text. Imported text stays in the dialog draft until OK.</summary>
internal static class AdvancedTextFileExchange
{
    internal const int MaxBytes = 8 << 20;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void AddTo(StackPanel panel, TextBox raw, DefinitionList list, JobManager? jobs = null)
    {
        var import = new Button { Content = DialogsMsg.ImportDefinitions(list) };
        var export = new Button { Content = DialogsMsg.ExportDefinitions(list) };
        var status = new TextBlock { Classes = { "small", "muted" }, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, StatusId(list));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        void Report([DisplayText] string message) { status.Text = message; status.IsVisible = true; }

        import.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(import) is not { } owner) return;
            try
            {
                var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = DialogsMsg.ImportDefinitionsTitle(list), AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType(FileListMsg.TextFiles) { Patterns = ["*.txt"] }],
                });
                if (picked.Count == 0 || !ReferenceEquals(TopLevel.GetTopLevel(import), owner)) return;
                if (picked[0].TryGetLocalPath() is not { } path)
                {
                    Report(DialogsMsg.ChooseLocalDefinitions);
                    return;
                }
                string text = await ReadUtf8Async(path);
                if (!ReferenceEquals(TopLevel.GetTopLevel(import), owner)) return;
                raw.Text = text;
                Report(DialogsMsg.DefinitionsImported(list));
                raw.Focus();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Report(DialogsMsg.CouldNotImportDefinitions(ErrorText.ForPeople(ex)));
            }
        };
        export.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(export) is not { } owner) return;
            try
            {
                string text = raw.Text ?? string.Empty;
                if (Utf8.GetByteCount(text) > MaxBytes)
                {
                    Report(DialogsMsg.DefinitionsTooLarge(MaxBytes));
                    return;
                }
                var picked = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = DialogsMsg.ExportDefinitionsTitle(list),
                    SuggestedFileName = DialogsMsg.DefinitionsFileName(list, ".txt"), DefaultExtension = "txt",
                    FileTypeChoices = [new FilePickerFileType(FileListMsg.TextFiles) { Patterns = ["*.txt"] }],
                });
                if (picked is null || !ReferenceEquals(TopLevel.GetTopLevel(export), owner)) return;
                if (picked.TryGetLocalPath() is not { } path)
                {
                    Report(DialogsMsg.ChooseLocalExport);
                    return;
                }
                if (File.Exists(path))
                {
                    if (OperatingSystem.IsLinux())
                    {
                        Report(DialogsMsg.LinuxExportKeepsFiles);
                        return;
                    }
                    if (owner.DataContext is not MainViewModel vm ||
                        !await vm.Dialogs.ConfirmAsync(DialogsMsg.ReplaceDefinitionsTitle,
                            DialogsMsg.ReplaceDefinitionsQuestion(list, PathValue.Local(path)), DialogsMsg.ReplaceDefinitions)) return;
                    if (!ReferenceEquals(TopLevel.GetTopLevel(export), owner)) return;
                }
                await WriteUtf8AtomicAsync(path, text, jobs: jobs);
                if (ReferenceEquals(TopLevel.GetTopLevel(export), owner))
                    Report(DialogsMsg.DefinitionsExported(list, PathValue.Local(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Report(DialogsMsg.CouldNotExportDefinitions(ErrorText.ForPeople(ex)));
            }
        };
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { import, export },
        });
        panel.Children.Add(status);
    }

    /// <summary>What a tool for tests or accessibility finds the status line by.</summary>
    [return: Technical]
    private static string StatusId(DefinitionList list) => list switch
    {
        DefinitionList.Association => "association text file status",
        DefinitionList.Command => "command text file status",
        _ => "filter text file status",
    };

    internal static async Task<string> ReadUtf8Async(string path, CancellationToken cancellation = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxBytes) throw Fault.New<InvalidDataException>(DialogsMsg.DefinitionsFileTooLargeText(MaxBytes));
        var bytes = new byte[MaxBytes + 1];
        int count = 0;
        while (count < bytes.Length)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(count), cancellation);
            if (read == 0) break;
            count += read;
        }
        if (count > MaxBytes) throw Fault.New<InvalidDataException>(DialogsMsg.DefinitionsFileTooLargeText(MaxBytes));
        int offset = count >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Utf8.GetString(bytes, offset, count - offset);
    }

    internal static async Task WriteUtf8AtomicAsync(string path, string text, CancellationToken cancellation = default,
        JobManager? jobs = null)
    {
        byte[] bytes = Utf8.GetBytes(text);
        if (bytes.Length > MaxBytes) throw Fault.New<InvalidDataException>(DialogsMsg.DefinitionsTooLargeText(MaxBytes));
        cancellation.ThrowIfCancellationRequested();
        using var owner = jobs?.BeginDirectMutation();
        owner?.Verify();
        string target = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            // File lists and Settings text can replace an existing file. A clear temporary file
            // must not silently replace a Windows EFS destination.
            await Task.Run(() => FileCat.Platform.Windows.WindowsMetadataReportOutput.Save(target, text, () => { },
                cancellation, includeBom: false, atomicOutput: true), cancellation);
            owner?.Verify();
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            await Task.Run(() => LinuxReviewedTextOutput.SaveNewBytes(target, bytes,
                () => owner?.Verify(), () => { }, cancellation), cancellation);
            owner?.Verify();
            return;
        }
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, cancellation);
            cancellation.ThrowIfCancellationRequested();
            owner?.Verify();
            File.Move(temp, target, true);
            owner?.Verify();
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
