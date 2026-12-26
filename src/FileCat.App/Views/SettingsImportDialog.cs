using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

internal static class SettingsImportDialog
{
    private static readonly DialogBehavior Modal = new() { DismissOnBackdrop = false, AlignTop = true };
    private enum InputChoice { File, Folder }

    internal static Button CreateButton(Func<ImportSource, Button, Task> select)
    {
        var flyout = new MenuFlyout();
        var button = new DropDownButton { Content = SettingsMsg.ImportSettings, Flyout = flyout };
        foreach (var source in Enum.GetValues<ImportSource>())
        {
            var item = new MenuItem { Header = SettingsMsg.ImportFrom(source) };
            item.Click += async (_, _) => await select(source, button);
            flyout.Items.Add(item);
        }
        return button;
    }

    internal static async Task<ImportSaveResult?> ShowAsync(MainViewModel vm, ImportSource source, Button owner, Func<bool> hasDraftChanges)
    {
        if (vm.ImportReadOnly || TopLevel.GetTopLevel(owner) is not { } top) return null;
        string title = SettingsMsg.ImportFromTitle(source);
        var body = new StackPanel { Spacing = 8, Children = { Text(SettingsMsg.ImportInstructions(source)) } };
        ComboBox? encoding = null;
        // l10n: technical (UTF-8 is the name of an encoding in every language)
        (LocalizedText Label, int? CodePage)[] encodings =
        [
            (SettingsMsg.CodePageSystemText, null), (SettingsMsg.CodePage1250Text, 1250), (SettingsMsg.CodePage1252Text, 1252),
            (SettingsMsg.CodePage1251Text, 1251), (SettingsMsg.CodePage1253Text, 1253), (SettingsMsg.CodePage1254Text, 1254),
            (SettingsMsg.CodePage1255Text, 1255), (SettingsMsg.CodePage1256Text, 1256), (SettingsMsg.CodePage1257Text, 1257),
            (SettingsMsg.CodePage1258Text, 1258), (SettingsMsg.CodePage874Text, 874), (SettingsMsg.CodePage932Text, 932),
            (SettingsMsg.CodePage936Text, 936), (SettingsMsg.CodePage949Text, 949), (SettingsMsg.CodePage950Text, 950),
            (LocalizedText.Of(MessageArg.Code("UTF-8")), 65001),
        ];
        if (source is ImportSource.TotalCommander or ImportSource.Salamander)
        {
            body.Children.Add(Text(SettingsMsg.LegacyEncodingLabel));
            encoding = new ComboBox { ItemsSource = encodings.Select(entry => entry.Label.ToString()).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(encoding, SettingsMsg.LegacyEncodingBox);
            body.Children.Add(encoding);
        }
        var actions = new List<DialogButton> { new(DialogContractsMsg.Cancel, false, IsCancel: true) };
        if (source == ImportSource.DoubleCommander) actions.Add(new(SettingsMsg.ChooseProfileFolder, InputChoice.Folder));
        actions.Add(new(SettingsMsg.ChooseImportFile, InputChoice.File, IsDefault: true));
        if (await vm.Dialogs.ShowCustomAsync(title, body, actions, behavior: Modal) is not InputChoice choice) return null;

        string? path;
        try
        {
            var storage = top.StorageProvider;
            IStorageItem? item = choice == InputChoice.Folder
                ? (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = SettingsMsg.ChooseProfileFolderTitle })).FirstOrDefault()
                : (await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title,
                    FileTypeFilter = [new FilePickerFileType(SourceLabel(source)) { Patterns = FilePatterns(source) }, FilePickerFileTypes.All],
                })).FirstOrDefault();
            if (item is null) return null;
            path = item.TryGetLocalPath();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await vm.Dialogs.AlertAsync(title, SettingsMsg.ImportPickerFailed(ErrorText.ForPeople(ex)));
            return null;
        }
        if (!ReferenceEquals(TopLevel.GetTopLevel(owner), top)) return null;
        if (path is null || !Path.IsPathFullyQualified(path))
        {
            await vm.Dialogs.AlertAsync(title, SettingsMsg.ChooseLocalImport);
            return null;
        }

        ImportReview review;
        try
        {
            int? codePage = encoding is { SelectedIndex: >= 0 } ? encodings[encoding.SelectedIndex].CodePage : null;
            review = await Task.Run(() => SettingsImport.Read(source, path, choice == InputChoice.Folder, codePage));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or DecoderFallbackException)
        {
            if (!ReferenceEquals(TopLevel.GetTopLevel(owner), top)) return null;
            var message = ex is XmlException ? SettingsMsg.XmlExportUnreadableText
                : ex is DecoderFallbackException ? SettingsMsg.ExportNotDecodedText
                : ErrorText.ForPeople(ex);
            await vm.Dialogs.AlertAsync(title, message);
            return null;
        }
        if (!ReferenceEquals(TopLevel.GetTopLevel(owner), top)) return null;
        return await ReviewAsync(vm, source, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), review, hasDraftChanges);
    }

    internal static async Task<ImportSaveResult?> ReviewAsync(MainViewModel vm, ImportSource source, string fileName,
        ImportReview review, Func<bool> hasDraftChanges)
    {
        var body = new StackPanel { Spacing = 8, Children = { Text(Formatters.SafeName(fileName), "muted") } };
        var workspaces = new List<WorkspaceChoice>();
        if (review.Workspaces.Count > 0)
        {
            body.Children.Add(Heading(SettingsMsg.ImportedWorkspacesHeading));
            body.Children.Add(Text(SettingsMsg.ImportedFoldersNote, "muted"));
            var names = vm.SuggestedImportNames(review.Workspaces, SourceLabel(source));
            for (int i = 0; i < review.Workspaces.Count; i++)
            {
                var entry = new WorkspaceChoice(review.Workspaces[i], names[i], expanded: review.Workspaces.Count == 1);
                workspaces.Add(entry);
                body.Children.Add(entry.View);
            }
        }
        CheckBox? bookmarks = null;
        if (review.Bookmarks.Count > 0)
        {
            body.Children.Add(Heading(SettingsMsg.BookmarksHeading));
            var merge = MainViewModel.MergeImportedBookmarks(vm.Services.History.Bookmarks, review.Bookmarks);
            bool canSave = !vm.Services.HistoryReadOnly && merge.Additions.Count > 0;
            bookmarks = new CheckBox { Content = SettingsMsg.AddBookmarks(merge.Additions.Count), IsChecked = canSave, IsEnabled = canSave };
            body.Children.Add(bookmarks);
            if (vm.Services.HistoryReadOnly) body.Children.Add(Text(SettingsMsg.BookmarksReadOnly, "muted"));
            if (merge.Duplicates > 0) body.Children.Add(Text(SettingsMsg.DuplicateBookmarksFound(merge.Duplicates), "muted"));
            if (merge.Unnumbered > 0) body.Children.Add(Text(SettingsMsg.UnnumberedBookmarksFound(merge.Unnumbered), "muted"));
            if (merge.Additions.Count > 0)
                body.Children.Add(new Expander
                {
                    Header = SettingsMsg.ReviewBookmarks, Content = Rows(merge.Additions.Select(BookmarkRow), SettingsMsg.ImportedBookmarksName),
                });
        }
        var preferences = new Dictionary<ImportedPreference, CheckBox>();
        if (review.Preferences.Count > 0)
        {
            body.Children.Add(Heading(SettingsMsg.PreferencesHeading));
            foreach (var (key, value) in review.Preferences)
            {
                bool current = SettingsImport.CurrentPreference(vm.Services.Settings, key);
                var label = SettingsImport.PreferenceLabel(key);
                var state = value ? SwitchState.On : SwitchState.Off;
                if (current == value)
                {
                    body.Children.Add(Text(SettingsMsg.PreferenceUnchanged(state, label), "muted"));
                    continue;
                }
                var check = new CheckBox { Content = SettingsMsg.PreferenceChange(state, label) };
                preferences.Add(key, check);
                body.Children.Add(check);
            }
        }
        if (!review.HasItems) body.Children.Add(Text(SettingsMsg.NothingToImport));
        if (review.Notes.Count > 0)
        {
            body.Children.Add(Heading(SettingsMsg.ImportNotesHeading));
            foreach (var note in review.Notes) body.Children.Add(Text(note, "muted"));
        }

        var error = Text(string.Empty, "error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        bool CanImport() => !vm.ImportReadOnly && (workspaces.Any(item => item.Included) || bookmarks?.IsChecked == true ||
            preferences.Values.Any(check => check.IsChecked == true));
        bool Validate()
        {
            var taken = vm.NamedWorkspaces().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in workspaces.Where(item => item.Included))
            {
                string name = item.Name.Text ?? string.Empty;
                var problem = MainViewModel.WorkspaceNameProblem(name);
                if (problem is null && taken.Add(name)) continue;
                error.Text = problem ?? SettingsMsg.WorkspaceNameTakenText;
                item.ShowName();
                return false;
            }
            error.Text = string.Empty;
            return true;
        }

        var answer = await vm.Dialogs.ShowCustomAsync(SettingsMsg.ReviewImportTitle(source), body,
            [new(DialogContractsMsg.Cancel, false, IsCancel: true), new(SettingsMsg.ImportNow, true, IsDefault: true) { Validate = Validate }],
            canConfirm: CanImport, resizable: true, pinnedReview: error, behavior: Modal);
        if (answer is not true) return null;
        var changes = preferences.Where(pair => pair.Value.IsChecked == true)
            .ToDictionary(pair => pair.Key, pair => review.Preferences[pair.Key]);
        if (changes.Count > 0 && hasDraftChanges() && !await vm.Dialogs.ConfirmAsync(
            SettingsMsg.ApplyPreferencesTitle, SettingsMsg.ApplyPreferencesQuestion,
            confirmText: SettingsMsg.DiscardDraftAndImport, cancelText: DialogContractsMsg.KeepEditing))
            return null;
        return await vm.SaveSettingsImportAsync(new ImportSelection(
            workspaces.Where(item => item.Included).Select(item => item.Arrangement()).ToList(),
            bookmarks?.IsChecked == true ? review.Bookmarks : [], changes));
    }

    internal static async Task ShowResultAsync(MainViewModel vm, ImportSaveResult result)
    {
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Text(SettingsMsg.ImportSaved(Fmt.List(
                [
                    SettingsMsg.SavedWorkspaceCountText(result.Workspaces.Count), SettingsMsg.SavedBookmarkCountText(result.Bookmarks),
                    SettingsMsg.SavedPreferenceCountText(result.Preferences),
                ], ListKind.And))),
            },
        };
        if (result.DuplicateBookmarks > 0) body.Children.Add(Text(SettingsMsg.SkippedDuplicateBookmarks(result.DuplicateBookmarks)));
        if (result.UnnumberedBookmarks > 0) body.Children.Add(Text(SettingsMsg.AddedUnnumberedBookmarks(result.UnnumberedBookmarks)));
        foreach (var error in result.Errors) body.Children.Add(Text(error, "error"));
        var buttons = new List<DialogButton> { new(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true) };
        ComboBox? saved = null;
        if (result.Workspaces.Count > 0)
        {
            saved = new ComboBox { ItemsSource = result.Workspaces.Select(Formatters.SafeName).ToList(), SelectedIndex = 0 };
            AutomationProperties.SetName(saved, SettingsMsg.WorkspaceToOpen);
            body.Children.Add(saved);
            buttons.Add(new(SettingsMsg.OpenImportedWorkspace, true));
        }
        if (await vm.Dialogs.ShowCustomAsync(SettingsMsg.ImportResultsTitle, body, buttons, behavior: Modal) is true &&
            saved?.SelectedIndex is int index && index >= 0)
            await vm.OpenNamedWorkspaceAsync(result.Workspaces[index]);
    }

    private sealed class WorkspaceChoice
    {
        private readonly ImportedWorkspace _workspace;
        private readonly CheckBox _include;
        private readonly ComboBox? _side;
        private readonly Expander _details;
        internal StackPanel View { get; }
        internal TextBox Name { get; }
        internal bool Included => _include.IsChecked == true;

        internal WorkspaceChoice(ImportedWorkspace workspace, string suggestedName, bool expanded)
        {
            _workspace = workspace;
            int count = workspace.State.Panels.Sum(panel => panel.Tabs.Count(tab => tab.Location?.IsFileSystem == true));
            _include = new CheckBox { Content = SettingsMsg.WorkspaceWithTabs(workspace.State.Name, count), IsChecked = true };
            Name = new TextBox { Text = suggestedName, MaxLength = 100 };
            AutomationProperties.SetName(Name, SettingsMsg.WorkspaceNameBox);
            var details = new StackPanel { Spacing = 5, Children = { Text(SettingsMsg.WorkspaceNameField), Name } };
            if (workspace.Order != ImportedPanelOrder.Known)
            {
                bool single = workspace.Order == ImportedPanelOrder.SingleSideUnknown;
                _side = new ComboBox
                {
                    ItemsSource = single ? new[] { SettingsMsg.SinglePanelChoice, SettingsMsg.LeftPanelChoice, SettingsMsg.RightPanelChoice }
                        : [SettingsMsg.LeftPanelChoice, SettingsMsg.RightPanelChoice],
                    SelectedIndex = 0,
                };
                AutomationProperties.SetName(_side, single ? SettingsMsg.PlaceTabsBox : SettingsMsg.PlaceFirstGroupBox);
                details.Children.Add(Text(single ? SettingsMsg.PlaceTabsField : SettingsMsg.PlaceFirstGroupField));
                details.Children.Add(_side);
            }
            var tabs = Rows(TabRows(Arrangement()), SettingsMsg.ImportedTabsName);
            details.Children.Add(tabs);
            if (_side is not null) _side.SelectionChanged += (_, _) => tabs.ItemsSource = Shown(TabRows(Arrangement()));
            _details = new Expander { Header = SettingsMsg.WorkspaceDetails, IsExpanded = expanded, Content = details };
            _include.IsCheckedChanged += (_, _) => _details.IsEnabled = Included;
            View = new StackPanel { Spacing = 3, Children = { _include, _details } };
        }

        internal void ShowName()
        {
            _details.IsExpanded = true;
            Name.Focus();
        }

        internal WorkspaceState Arrangement()
        {
            bool? right = _workspace.Order == ImportedPanelOrder.SingleSideUnknown && _side?.SelectedIndex == 0
                ? null : _side?.SelectedIndex == (_workspace.Order == ImportedPanelOrder.SingleSideUnknown ? 2 : 1);
            return _workspace.Arrange(Name.Text ?? string.Empty, right);
        }
    }

    private static IEnumerable<LocalizedText> TabRows(WorkspaceState state)
    {
        for (int p = 0; p < state.Panels.Count; p++)
        {
            var panel = state.Panels[p];
            var place = state.Panels.Count == 1 ? PanelPlace.Only
                : state.Layout == "Rows" ? p == 0 ? PanelPlace.Top : PanelPlace.Bottom : p == 0 ? PanelPlace.Left : PanelPlace.Right;
            for (int i = 0; i < panel.Tabs.Count; i++)
            {
                var tab = panel.Tabs[i];
                yield return Fmt.Parts(
                    SettingsMsg.ImportedPanelPlaceText(place),
                    tab.CustomName is { } caption ? DialogText.WholeName(caption) : null,
                    tab.Location is { IsFileSystem: true } location ? DialogText.WholePath(location.Path) : SettingsMsg.ComputerPlaceText,
                    i != panel.ActiveTab ? null : panel.Id == state.ActivePanelId ? SettingsMsg.FocusedTabText : SettingsMsg.SelectedTabText,
                    !tab.Locked ? null : tab.ReturnToRoot ? SettingsMsg.RootLockText : SettingsMsg.NavigationLockText);
            }
        }
    }

    private static LocalizedText BookmarkRow(BookmarkEntry item) => Fmt.Parts(
        item.Slot is int slot ? LocalizedText.Of(MessageArg.Key(new KeyChord("D" + slot, KeyMods.Ctrl))) : null,
        DialogText.WholeName(item.Name), DialogText.WholePath(item.Location!.Path));

    private static List<string> Shown(IEnumerable<LocalizedText> rows) => [.. rows.Select(row => row.ToString())];

    private static ListBox Rows(IEnumerable<LocalizedText> rows, [DisplayText] string name)
    {
        var list = new ListBox { ItemsSource = Shown(rows), MaxHeight = 210, Margin = new Thickness(0, 3) };
        AutomationProperties.SetName(list, name);
        return list;
    }

    private static TextBlock Text([DisplayText] string text, [Technical] string? style = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (style is not null) block.Classes.Add(style);
        return block;
    }

    private static TextBlock Heading([DisplayText] string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };

    /// <summary>The name of the program, which is the same in every language.</summary>
    [return: Technical]
    private static string SourceLabel(ImportSource source) => source switch
    {
        ImportSource.TotalCommander => "Total Commander",
        ImportSource.DoubleCommander => "Double Commander",
        ImportSource.Salamander => "Salamander",
        ImportSource.FarManager => "Far Manager",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };


    [return: Technical]
    private static IReadOnlyList<string> FilePatterns(ImportSource source) => source switch
    {
        ImportSource.TotalCommander => ["*.ini", "*.tab"],
        ImportSource.DoubleCommander => ["*.xml", "*.tab", "*.hotlist"],
        ImportSource.Salamander => ["*.reg"],
        ImportSource.FarManager => ["*.farconfig"],
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}
