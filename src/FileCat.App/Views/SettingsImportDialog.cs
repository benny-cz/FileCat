using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.State;

namespace FileCat.App.Views;

internal static class SettingsImportDialog
{
    private static readonly DialogBehavior Modal = new() { DismissOnBackdrop = false, AlignTop = true };
    private enum InputChoice { File, Folder }

    internal static Button CreateButton(Func<ImportSource, Button, Task> select)
    {
        var flyout = new MenuFlyout();
        var button = new DropDownButton { Content = "Import settings", Flyout = flyout };
        foreach (var source in Enum.GetValues<ImportSource>())
        {
            var item = new MenuItem { Header = $"Import from {SourceLabel(source)}…" };
            item.Click += async (_, _) => await select(source, button);
            flyout.Items.Add(item);
        }
        return button;
    }

    internal static async Task<ImportSaveResult?> ShowAsync(MainViewModel vm, ImportSource source, Button owner, Func<bool> hasDraftChanges)
    {
        if (vm.ImportReadOnly || TopLevel.GetTopLevel(owner) is not { } top) return null;
        string title = "Import from " + SourceLabel(source);
        var body = new StackPanel { Spacing = 8, Children = { Text(SourceInstructions(source)) } };
        ComboBox? encoding = null;
        (string Label, int? CodePage)[] encodings =
        [
            ("System default", null), ("Central European (1250)", 1250), ("Western European (1252)", 1252),
            ("Cyrillic (1251)", 1251), ("Greek (1253)", 1253), ("Turkish (1254)", 1254),
            ("Hebrew (1255)", 1255), ("Arabic (1256)", 1256), ("Baltic (1257)", 1257),
            ("Vietnamese (1258)", 1258), ("Thai (874)", 874), ("Japanese (932)", 932),
            ("Simplified Chinese (936)", 936), ("Korean (949)", 949), ("Traditional Chinese (950)", 950),
            ("UTF-8", 65001),
        ];
        if (source is ImportSource.TotalCommander or ImportSource.Salamander)
        {
            body.Children.Add(Text("Encoding for legacy files without a Unicode marker"));
            encoding = new ComboBox { ItemsSource = encodings.Select(entry => entry.Label).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(encoding, "Legacy text encoding");
            body.Children.Add(encoding);
        }
        var actions = new List<DialogButton> { new("Cancel", false, IsCancel: true) };
        if (source == ImportSource.DoubleCommander) actions.Add(new("Choose profile folder…", InputChoice.Folder));
        actions.Add(new("Choose file…", InputChoice.File, IsDefault: true));
        if (await vm.Dialogs.ShowCustomAsync(title, body, actions, behavior: Modal) is not InputChoice choice) return null;

        string? path;
        try
        {
            var storage = top.StorageProvider;
            IStorageItem? item = choice == InputChoice.Folder
                ? (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose Double Commander profile folder" })).FirstOrDefault()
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
            await vm.Dialogs.AlertAsync(title, "Could not open the picker. " + Formatters.SafeName(ex.Message));
            return null;
        }
        if (!ReferenceEquals(TopLevel.GetTopLevel(owner), top)) return null;
        if (path is null || !Path.IsPathFullyQualified(path))
        {
            await vm.Dialogs.AlertAsync(title, "Choose a file or folder accessible through this computer’s file system.");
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
            string message = ex is XmlException ? "The XML export could not be read. Check the file format and choose it again."
                : ex is DecoderFallbackException ? "The text could not be decoded. Check the export’s encoding."
                : Formatters.SafeName(ex.Message);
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
        var sourceLabel = SourceLabel(source);
        var workspaces = new List<WorkspaceChoice>();
        if (review.Workspaces.Count > 0)
        {
            body.Children.Add(Heading("New saved workspaces"));
            body.Children.Add(Text("FileCat checks imported folders when you open the workspace.", "muted"));
            var names = vm.SuggestedImportNames(review.Workspaces, sourceLabel);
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
            body.Children.Add(Heading("Bookmarks"));
            var merge = MainViewModel.MergeImportedBookmarks(vm.Services.History.Bookmarks, review.Bookmarks);
            bool canSave = !vm.Services.HistoryReadOnly && merge.Additions.Count > 0;
            bookmarks = new CheckBox { Content = $"Add {Count(merge.Additions.Count, "bookmark")}", IsChecked = canSave, IsEnabled = canSave };
            body.Children.Add(bookmarks);
            if (vm.Services.HistoryReadOnly) body.Children.Add(Text("The bookmark store is read-only.", "muted"));
            if (merge.Duplicates > 0) body.Children.Add(Text($"{Count(merge.Duplicates, "duplicate")} already present or repeated in the source.", "muted"));
            if (merge.Unnumbered > 0)
                body.Children.Add(Text($"{Count(merge.Unnumbered, "bookmark")} will be added without a number because their slots are occupied.", "muted"));
            if (merge.Additions.Count > 0)
                body.Children.Add(new Expander { Header = "Review bookmarks", Content = Rows(merge.Additions.Select(BookmarkRow), "Imported bookmarks") });
        }
        var preferences = new Dictionary<ImportedPreference, CheckBox>();
        if (review.Preferences.Count > 0)
        {
            body.Children.Add(Heading("Preferences"));
            foreach (var (key, value) in review.Preferences)
            {
                bool current = SettingsImport.CurrentPreference(vm.Services.Settings, key);
                string label = SettingsImport.PreferenceLabel(key);
                if (current == value)
                {
                    body.Children.Add(Text($"{label} is already {OnOff(value)}.", "muted"));
                    continue;
                }
                var check = new CheckBox { Content = $"{label} ({OnOff(current)} → {OnOff(value)})" };
                preferences.Add(key, check);
                body.Children.Add(check);
            }
        }
        if (!review.HasItems) body.Children.Add(Text("No compatible tabs, bookmarks, or preferences were found."));
        if (review.Notes.Count > 0)
        {
            body.Children.Add(Heading("Import notes"));
            foreach (string note in review.Notes) body.Children.Add(Text(note, "muted"));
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
                string? problem = MainViewModel.WorkspaceNameProblem(name);
                if (problem is null && taken.Add(name)) continue;
                error.Text = problem ?? "Choose a different name for each workspace. This name is already in use.";
                item.ShowName();
                return false;
            }
            error.Text = string.Empty;
            return true;
        }

        var answer = await vm.Dialogs.ShowCustomAsync("Review " + sourceLabel + " import", body,
            [new("Cancel", false, IsCancel: true), new("Import", true, IsDefault: true) { Validate = Validate }],
            canConfirm: CanImport, resizable: true, pinnedReview: error, behavior: Modal);
        if (answer is not true) return null;
        var changes = preferences.Where(pair => pair.Value.IsChecked == true)
            .ToDictionary(pair => pair.Key, pair => review.Preferences[pair.Key]);
        if (changes.Count > 0 && hasDraftChanges() && !await vm.Dialogs.ConfirmAsync(
            "Apply imported preferences?",
            "Applying these preferences closes Settings and discards its unsaved draft.",
            confirmText: "Discard draft and import", cancelText: "Keep editing"))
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
            Children = { Text($"Saved {Count(result.Workspaces.Count, "workspace")}, {Count(result.Bookmarks, "bookmark")}, " +
                $"and {Count(result.Preferences, "preference change")}.") },
        };
        if (result.DuplicateBookmarks > 0) body.Children.Add(Text($"Skipped {Count(result.DuplicateBookmarks, "duplicate bookmark")}."));
        if (result.UnnumberedBookmarks > 0) body.Children.Add(Text($"Added {Count(result.UnnumberedBookmarks, "bookmark")} without a number."));
        foreach (string error in result.Errors) body.Children.Add(Text(error, "error"));
        var buttons = new List<DialogButton> { new("Close", false, IsDefault: true, IsCancel: true) };
        ComboBox? saved = null;
        if (result.Workspaces.Count > 0)
        {
            saved = new ComboBox { ItemsSource = result.Workspaces.Select(Formatters.SafeName).ToList(), SelectedIndex = 0 };
            AutomationProperties.SetName(saved, "Imported workspace to open");
            body.Children.Add(saved);
            buttons.Add(new("Open imported workspace", true));
        }
        if (await vm.Dialogs.ShowCustomAsync("Import results", body, buttons, behavior: Modal) is true &&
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
            _include = new CheckBox { Content = $"{Formatters.SafeName(workspace.State.Name)} ({Count(count, "tab")})", IsChecked = true };
            Name = new TextBox { Text = suggestedName, MaxLength = 100 };
            AutomationProperties.SetName(Name, "Saved workspace name");
            var details = new StackPanel { Spacing = 5, Children = { Text("Saved workspace name"), Name } };
            if (workspace.Order != ImportedPanelOrder.Known)
            {
                bool single = workspace.Order == ImportedPanelOrder.SingleSideUnknown;
                _side = new ComboBox
                {
                    ItemsSource = single ? new[] { "Single panel", "Left panel", "Right panel" } : ["Left panel", "Right panel"],
                    SelectedIndex = 0,
                };
                AutomationProperties.SetName(_side, single ? "Place exported tabs in" : "Place the first exported group in");
                details.Children.Add(Text(AutomationProperties.GetName(_side)!));
                details.Children.Add(_side);
            }
            var tabs = Rows(TabRows(Arrangement()), "Imported tabs");
            details.Children.Add(tabs);
            if (_side is not null) _side.SelectionChanged += (_, _) => tabs.ItemsSource = TabRows(Arrangement()).ToList();
            _details = new Expander { Header = "Workspace name and tabs", IsExpanded = expanded, Content = details };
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

    private static IEnumerable<string> TabRows(WorkspaceState state)
    {
        for (int p = 0; p < state.Panels.Count; p++)
        {
            var panel = state.Panels[p];
            string side = state.Panels.Count == 1 ? "Panel" : state.Layout == "Rows" ? p == 0 ? "Top" : "Bottom" : p == 0 ? "Left" : "Right";
            for (int i = 0; i < panel.Tabs.Count; i++)
            {
                var tab = panel.Tabs[i];
                string selected = i == panel.ActiveTab ? (panel.Id == state.ActivePanelId ? " · focused tab" : " · selected tab") : "";
                string folder = tab.Location is { IsFileSystem: true } location ? Formatters.SafeName(location.Path) : "Computer";
                string name = tab.CustomName is { } caption ? Formatters.SafeName(caption) + " · " : "";
                string locked = tab.Locked ? tab.ReturnToRoot ? " · root lock" : " · navigation lock" : "";
                yield return $"{side} · {name}{folder}{selected}{locked}";
            }
        }
    }

    private static string BookmarkRow(BookmarkEntry item) =>
        (item.Slot is int slot ? $"Ctrl+{slot} · " : "") + Formatters.SafeName(item.Name) + " · " + Formatters.SafeName(item.Location!.Path);

    private static ListBox Rows(IEnumerable<string> rows, string name)
    {
        var list = new ListBox { ItemsSource = rows.ToList(), MaxHeight = 210, Margin = new Thickness(0, 3) };
        AutomationProperties.SetName(list, name);
        return list;
    }

    private static TextBlock Text(string text, string? style = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (style is not null) block.Classes.Add(style);
        return block;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };
    private static string OnOff(bool value) => value ? "On" : "Off";
    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static string SourceLabel(ImportSource source) => source switch
    {
        ImportSource.TotalCommander => "Total Commander",
        ImportSource.DoubleCommander => "Double Commander",
        ImportSource.Salamander => "Salamander",
        ImportSource.FarManager => "Far Manager",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static string SourceInstructions(ImportSource source) => source switch
    {
        ImportSource.TotalCommander => "Choose the INI shown in Help → About Total Commander, a saved .tab file, or the INI containing a separate directory hotlist.",
        ImportSource.DoubleCommander => "Choose the profile folder shown in Configuration → Options → Configuration, doublecmd.xml, or a saved tab set or hotlist.",
        ImportSource.Salamander => "In Altap Salamander 4.0, use Options → Export Configuration. Save the current state when prompted, then choose the exported .reg file here.",
        ImportSource.FarManager => "In Far Manager 3, save setup with Shift+F9. Run Far.exe -export <file.farconfig> and choose the export here. Include the local profile to import the starting folders.",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static IReadOnlyList<string> FilePatterns(ImportSource source) => source switch
    {
        ImportSource.TotalCommander => ["*.ini", "*.tab"],
        ImportSource.DoubleCommander => ["*.xml", "*.tab", "*.hotlist"],
        ImportSource.Salamander => ["*.reg"],
        ImportSource.FarManager => ["*.farconfig"],
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}
