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
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.App.Messages;

namespace FileCat.App.Views;

internal static class OpenWithDialog
{
    internal sealed record Choice(FileIdentity File, string ApplicationId);
    private sealed record AppRow(FileApplication Application, LocalizedText Label);

    internal static async Task<Choice?> ChooseAsync(IDialogService dialogs, TopLevel? owner, string name,
        Func<Task<FileApplicationChoices>> find)
    {
        var apps = new ListBox
        {
            MaxHeight = 320, MinHeight = 100,
            ItemTemplate = new FuncDataTemplate<AppRow>((row, _) => new TextBlock { Text = row?.Label, TextWrapping = TextWrapping.Wrap }),
        };
        AutomationProperties.SetName(apps, DialogsMsg.OpenWithApplications);
        var status = new TextBlock { Text = DialogsMsg.OpenWithSearching, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var showOther = new CheckBox { Content = DialogsMsg.OpenWithShowOther, IsVisible = false };
        var body = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = DialogText.WholeName(name), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, status, apps, showOther },
        };
        var closer = new DialogCloser();
        FileApplicationChoices? choices = null;
        bool closed = false;
        bool canBrowse = OperatingSystem.IsMacOS() && owner?.StorageProvider.CanOpen == true;
        var buttons = new List<DialogButton> { new(DialogContractsMsg.Cancel, "cancel", IsCancel: true) };
        if (canBrowse) buttons.Add(new DialogButton(DialogsMsg.OpenWithChooseAnother, "browse") { IsAvailable = () => choices is not null });
        buttons.Add(new DialogButton(DialogsMsg.OpenWithOpen, "open", IsDefault: true));
        bool CanOpen() => choices is not null && apps.SelectedItem is AppRow;

        apps.SelectionChanged += (_, _) => closer.Requery();
        showOther.IsCheckedChanged += (_, _) => ShowApps();
        apps.DoubleTapped += (_, args) =>
        {
            if (CanOpen() && args.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
                closer.Close("open");
        };

        var answer = dialogs.ShowCustomAsync(DialogsMsg.OpenWithTitle, body, buttons, apps, canConfirm: CanOpen, closer: closer);
        _ = LoadAsync();
        object? action;
        try { action = await answer; }
        finally { closed = true; }
        if (choices is null) return null;
        if (action is "open" && apps.SelectedItem is AppRow selection) return new Choice(choices.File, selection.Application.Id);
        if (action is not "browse" || owner is null) return null;

        var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = DialogsMsg.OpenWithChooseTitle, AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(DialogsMsg.ApplicationFiles) { AppleUniformTypeIdentifiers = ["com.apple.application-bundle"], Patterns = ["*.app"] }],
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
                if (!closed) status.Text = DialogsMsg.OpenWithFailed(ErrorText.ForPeople(ex));
            }
        }

        void ShowApps()
        {
            if (choices is null) return;
            var previous = (apps.SelectedItem as AppRow)?.Application.Id;
            var visible = (showOther.IsChecked == true ? choices.Recommended.Concat(choices.Other) : choices.Recommended).ToArray();
            var repeatedNames = visible.GroupBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var rows = visible.Select(app =>
            {
                var label = repeatedNames.Contains(app.Name) ? DialogsMsg.OpenWithSameNameText(app.Name, app.Id) : DialogText.WholeName(app.Name);
                return new AppRow(app, app.IsDefault ? DialogsMsg.OpenWithDefaultText(label) : label);
            }).ToArray();
            apps.ItemsSource = rows;
            apps.SelectedItem = rows.FirstOrDefault(row => row.Application.Id == previous) ?? rows.FirstOrDefault();
            status.IsVisible = choices.Recommended.Count == 0;
            status.Text = choices.Other.Count != 0 || canBrowse ? DialogsMsg.OpenWithTryAnother : DialogsMsg.OpenWithNone;
            closer.Requery();
        }
    }
}
