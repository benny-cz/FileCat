using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.State;
using FileCat.Tests;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class SettingsImportTests
{
    [AvaloniaFact]
    public async Task Settings_offers_all_four_import_sources()
    {
        using var access = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var showing = SettingsDialog.ShowAsync(vm);
            var card = Card(window);
            var import = card.GetVisualDescendants().OfType<DropDownButton>().Single(button => Equals(button.Content, "Import settings"));
            Assert.Collection(Assert.IsType<MenuFlyout>(import.Flyout).Items.OfType<MenuItem>(),
                item => Assert.Equal("Import from Total Commander…", item.Header),
                item => Assert.Equal("Import from Double Commander…", item.Header),
                item => Assert.Equal("Import from Salamander…", item.Header),
                item => Assert.Equal("Import from Far Manager…", item.Header));
            if (OperatingSystem.IsWindows())
                Assert.Contains(card.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, SettingsMsg.CopyBetweenSessions));
            Click(card, "Cancel");
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData("backdrop")]
    [InlineData("dialog")]
    [InlineData("button")]
    public async Task Settings_import_menu_dismisses_without_selecting_a_source(string target)
    {
        using var access = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var showing = SettingsDialog.ShowAsync(vm);
            var card = Card(window);
            var import = card.GetVisualDescendants().OfType<DropDownButton>()
                .Single(button => Equals(button.Content, "Import settings"));
            var menu = Assert.IsType<MenuFlyout>(import.Flyout);
            var search = card.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Search settings");
            var buttonCenter = import.TranslatePoint(new Point(import.Bounds.Width / 2, import.Bounds.Height / 2), window)!.Value;
            var outsideMenu = target switch
            {
                "button" => buttonCenter,
                "dialog" => search.TranslatePoint(new Point(search.Bounds.Width - 10, search.Bounds.Height / 2), window)!.Value,
                _ => new Point(5, 5),
            };

            ClickAt(buttonCenter);
            Assert.True(menu.IsOpen);
            ClickAt(outsideMenu);
            Assert.False(menu.IsOpen);
            Assert.False(showing.IsCompleted);
            Assert.Same(card, Card(window));

            ClickAt(buttonCenter);
            Assert.True(menu.IsOpen);
            Assert.True(OverlayDialogService.IsInCardOrPopup(Assert.IsAssignableFrom<Visual>(menu.Popup.Child), card));
            ClickAt(buttonCenter);
            Assert.False(menu.IsOpen);
            Click(card, "Cancel");
            await showing.WaitAsync(TimeSpan.FromSeconds(5));

            void ClickAt(Point point)
            {
                window.CaptureRenderedFrame();
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Review_cancels_then_saves_a_named_workspace_merges_bookmarks_and_applies_opt_in_preferences()
    {
        using var access = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string left = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string right = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            var existing = new BookmarkEntry { Name = "Existing", Location = Location.FileSystem(left), Slot = 3 };
            services.History.Bookmarks.Add(existing);
            var review = new ImportReview();
            review.AddWorkspace("Imported tabs",
                new PanelState { Tabs = [new TabState { Location = Location.FileSystem(left), CustomName = "Projekty" }] },
                new PanelState { Tabs = [new TabState { Location = Location.FileSystem(right) }] },
                activeRight: false, order: ImportedPanelOrder.FirstSideUnknown);
            review.AddBookmark(left, "Existing", slot: 1);
            review.AddBookmark(right, "Added", slot: 3);
            bool toolbar = services.Settings.ShowToolbar;
            bool commandLine = services.Settings.ShowCommandLine;
            review.Preference(ImportedPreference.Toolbar, !toolbar);
            review.Preference(ImportedPreference.CommandLine, !commandLine);

            var initial = vm.Workspace.ActivePanel;
            var canceled = SettingsImportDialog.ReviewAsync(vm, ImportSource.TotalCommander, "export.tab", review, () => false);
            Click(Card(window), "Cancel");
            Assert.Null(await canceled.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Empty(vm.NamedWorkspaces());
            Assert.Same(existing, Assert.Single(services.History.Bookmarks));
            Assert.Equal(toolbar, services.Settings.ShowToolbar);

            var accepted = SettingsImportDialog.ReviewAsync(vm, ImportSource.TotalCommander, "export.tab", review, () => false);
            var card = Card(window);
            card.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Place the first exported group in").SelectedIndex = 1;
            var name = card.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Saved workspace name");
            name.Text = "Czech project";
            card.GetVisualDescendants().OfType<CheckBox>()
                .Single(box => (box.Content as string)?.StartsWith("Show toolbar", StringComparison.Ordinal) == true).IsChecked = true;
            Click(card, "Import");

            var saved = Assert.IsType<ImportSaveResult>(await accepted.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(saved.Errors);
            Assert.Equal("Czech project", Assert.Single(saved.Workspaces));
            Assert.Equal(1, saved.Bookmarks);
            Assert.Equal(1, saved.DuplicateBookmarks);
            Assert.Equal(1, saved.UnnumberedBookmarks);
            Assert.Equal(1, saved.Preferences);
            Assert.Same(initial, vm.Workspace.ActivePanel);
            Assert.Equal(!toolbar, services.Settings.ShowToolbar);
            Assert.Equal(commandLine, services.Settings.ShowCommandLine);
            var persisted = JsonSerializer.Deserialize(File.ReadAllBytes(services.Paths.HistoryFile), StateJsonContext.Default.HistoryState)!;
            Assert.Equal(new int?[] { 3, null }, persisted.Bookmarks.Select(item => item.Slot));
            Assert.Equal("Added", persisted.Bookmarks[1].Name);
            var persistedSettings = JsonSerializer.Deserialize(File.ReadAllBytes(services.Paths.SettingsFile), StateJsonContext.Default.AppSettings)!;
            Assert.Equal(!toolbar, persistedSettings.ShowToolbar);
            Assert.Equal(commandLine, persistedSettings.ShowCommandLine);

            var done = SettingsImportDialog.ShowResultAsync(vm, saved);
            Click(Card(window), "Open imported workspace");
            await done.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(right, vm.Workspace.Panels[0].ActiveTab!.Location!.Path);
            Assert.Equal("Projekty", vm.Workspace.Panels[1].ActiveTab!.CustomName);
            Assert.Same(vm.Workspace.Panels[1], vm.Workspace.ActivePanel);
            Assert.True(vm.CanRestorePreviousWorkspace);
            Assert.Equal("Czech project (2)", Assert.Single(vm.SuggestedImportNames(
                [new ImportedWorkspace(new WorkspaceState { Name = "Czech project" }, ImportedPanelOrder.Known)], "Total Commander")));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Failed_bookmark_write_rolls_back_the_merge_and_reports_the_saved_workspace()
    {
        using var access = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            Directory.CreateDirectory(services.Paths.HistoryFile);
            var prior = services.History.Bookmarks;
            var folder = Location.FileSystem(Path.Combine(root, "files"));
            var workspace = new WorkspaceState { Name = "Work", Panels = [new PanelState { Tabs = [new TabState { Location = folder }] }] };
            var result = await vm.SaveSettingsImportAsync(new ImportSelection([workspace],
                [new BookmarkEntry { Name = "Folder", Location = folder, Slot = 1 }], new Dictionary<ImportedPreference, bool>()));
            Assert.Equal("Work", Assert.Single(result.Workspaces));
            Assert.StartsWith("Could not save bookmarks.", Assert.Single(result.Errors));
            Assert.Same(prior, services.History.Bookmarks);
            Assert.Empty(prior);
            Assert.Equal(0, result.Bookmarks);
            Assert.Equal("Work", Assert.Single(vm.NamedWorkspaces()));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Renamed_tab_keeps_its_label_when_navigated_duplicated_moved_reopened_and_restored()
    {
        using var access = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var left = vm.Workspace.Panels[0];
            var right = vm.Workspace.Panels[1];
            vm.Workspace.Activate(left);
            var tab = left.ActiveTab!;
            var folder = Location.FileSystem(Directory.CreateDirectory(Path.Combine(root, "next")).FullName);
            var rename = vm.RenameTabAsync(tab);
            var card = Card(window);
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "Work";
            Click(card, "Save");
            await rename.WaitAsync(TimeSpan.FromSeconds(5));
            tab.Navigate(folder);
            Assert.Equal("Work", tab.TabHeader);
            Assert.Contains(folder.Path, tab.TabTooltip);

            vm.Execute(CommandIds.DuplicateTab);
            var duplicate = left.ActiveTab!;
            Assert.NotSame(tab, duplicate);
            Assert.Equal("Work", duplicate.CustomName);
            Assert.NotEqual(tab.TabHeader, duplicate.TabHeader);
            vm.Workspace.MoveTabToPanel(duplicate, right);
            right.CloseTab(duplicate);
            vm.Workspace.ReopenClosed();
            Assert.Equal("Work", right.ActiveTab!.CustomName);

            var bytes = JsonSerializer.SerializeToUtf8Bytes(vm.Workspace.ToState(null), StateJsonContext.Default.WorkspaceState);
            vm.Workspace.LoadState(JsonSerializer.Deserialize(bytes, StateJsonContext.Default.WorkspaceState));
            var restored = vm.Workspace.Panels[1].ActiveTab!;
            Assert.Equal("Work", restored.CustomName);
            var reset = vm.RenameTabAsync(restored);
            card = Card(window);
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = " ";
            Click(card, "Save");
            await reset.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(restored.CustomName);
            Assert.Equal(restored.Title, restored.TabHeader);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static DialogCard Card(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return Assert.Single(window.GetVisualDescendants().OfType<DialogCard>());
    }

    private static void Click(DialogCard card, string label) =>
        card.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
