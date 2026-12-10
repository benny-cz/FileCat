using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.FileSystem;
using FileCat.Core.Platform;

namespace FileCat.App.Views;

internal static class OpenWithDialog
{
    internal sealed record Choice(FileIdentity File, string ApplicationId);
    private sealed record AppRow(FileApplication Application, string Label);

    internal static async Task<Choice?> ChooseAsync(IDialogService dialogs, TopLevel? owner, string name,
        Func<Task<FileApplicationChoices>> find)
    {
        var apps = new ListBox
        {
            MaxHeight = 320, MinHeight = 100,
            ItemTemplate = new FuncDataTemplate<AppRow>((row, _) => new TextBlock { Text = row?.Label, TextWrapping = TextWrapping.Wrap }),
        };
        AutomationProperties.SetName(apps, "Applications");
        var status = new TextBlock { Text = "Looking for applications…", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var showOther = new CheckBox { Content = "Show other installed apps", IsVisible = false };
        var body = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, status, apps, showOther },
        };
        var closer = new DialogCloser();
        FileApplicationChoices? choices = null;
        bool closed = false;
        bool canBrowse = OperatingSystem.IsMacOS() && owner?.StorageProvider.CanOpen == true;
        var buttons = new List<DialogButton> { new("Cancel", "cancel", IsCancel: true) };
        if (canBrowse) buttons.Add(new DialogButton("Choose another app…", "browse") { IsAvailable = () => choices is not null });
        buttons.Add(new DialogButton("Open", "open", IsDefault: true));
        bool CanOpen() => choices is not null && apps.SelectedItem is AppRow;

        apps.SelectionChanged += (_, _) => closer.Requery();
        showOther.IsCheckedChanged += (_, _) => ShowApps();
        apps.DoubleTapped += (_, args) =>
        {
            if (CanOpen() && args.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
                closer.Close("open");
        };

        var answer = dialogs.ShowCustomAsync("Open with…", body, buttons, apps, canConfirm: CanOpen, closer: closer);
        _ = LoadAsync();
        object? action;
        try { action = await answer; }
        finally { closed = true; }
        if (choices is null) return null;
        if (action is "open" && apps.SelectedItem is AppRow selection) return new Choice(choices.File, selection.Application.Id);
        if (action is not "browse" || owner is null) return null;

        var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an application", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Applications") { AppleUniformTypeIdentifiers = ["com.apple.application-bundle"], Patterns = ["*.app"] }],
        });
        return picked.Count == 1 && picked[0].TryGetLocalPath() is { } path ? new Choice(choices.File, path) : null;

        async Task LoadAsync()
        {
            try
            {
                var result = await find();
                if (closed) return;
                choices = result;
                showOther.IsVisible = result.Other.Count != 0;
                showOther.IsChecked = result.Recommended.Count == 0 && result.Other.Count != 0;
                ShowApps();
            }
            catch (Exception ex)
            {
                if (!closed) status.Text = "Could not find applications. " + Formatters.SafeName(ex.Message);
            }
        }

        void ShowApps()
        {
            if (choices is null) return;
            var previous = (apps.SelectedItem as AppRow)?.Application.Id;
            var visible = showOther.IsChecked == true ? choices.Recommended.Concat(choices.Other) : choices.Recommended;
            var rows = visible.Select(app => new AppRow(app, Formatters.SafeName(app.Name))).ToArray();
            var repeatedNames = rows.GroupBy(row => row.Label, StringComparer.CurrentCultureIgnoreCase)
                .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                string label = repeatedNames.Contains(row.Label) ? $"{row.Label} ({Formatters.SafeName(row.Application.Id)})" : row.Label;
                if (row.Application.IsDefault) label += " (system default)";
                rows[i] = row with { Label = label };
            }
            apps.ItemsSource = rows;
            apps.SelectedItem = rows.FirstOrDefault(row => row.Application.Id == previous) ?? rows.FirstOrDefault();
            status.IsVisible = choices.Recommended.Count == 0;
            status.Text = choices.Other.Count != 0 || canBrowse ? "No apps are registered for this file type. You can try another app."
                : "No apps are available for this file type.";
            closer.Requery();
        }
    }
}
