using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>The command search finds and runs commands by what people call them (plan §4.4, UX-010).</summary>
public sealed class CommandSearchTests
{
    private static readonly IReadOnlyList<CommandSearch.Entry> Entries = DefaultEntries();

    private static IReadOnlyList<CommandSearch.Entry> DefaultEntries()
    {
        var registry = CommandRegistry.CreateDefault();
        var keymap = new Keymap(registry, new Dictionary<string, string[]>());
        return registry.All.Select(d => new CommandSearch.Entry(d.Id, d.Title, d.Category.DisplayName(), keymap.GetGestureText(d.Id),
            MainMenuModel.PathOf(d.Id), Loc.Keywords(d.Keywords))).ToList();
    }

    private static string? First(string query, params string[] recent) => CommandSearch.Rank(query, Entries, recent).FirstOrDefault()?.Id;

    [Theory]
    [InlineData("file recovery", CommandIds.FindDeleted)]
    [InlineData("undelete", CommandIds.FindDeleted)]
    [InlineData("restore deleted", CommandIds.FindDeleted)]
    [InlineData("recovry", CommandIds.FindDeleted)] // misspelled
    [InlineData("new folder", CommandIds.MakeDirectory)]
    [InlineData("mkdir", CommandIds.MakeDirectory)]
    [InlineData("zip", CommandIds.Pack)]
    [InlineData("compres", CommandIds.StorageAttributes)] // the newly available title outranks Pack's keyword
    [InlineData("NTFS", CommandIds.StorageAttributes)]
    [InlineData("uncompress", CommandIds.StorageAttributes)]
    [InlineData("encryption", CommandIds.EfsProtection)] // the owner looked for "NTFS encryption" (18 December 2026)
    [InlineData("NTFS encryption", CommandIds.EfsProtection)]
    [InlineData("decryption", CommandIds.EfsProtection)]
    [InlineData("encrypt", CommandIds.EfsProtection)]
    [InlineData("encryption key", CommandIds.EfsFileBackup)]
    [InlineData("open with the system", CommandIds.OpenWithSystem)] // articles between words are ignored (Fedora, 18 December 2026)
    [InlineData("show the hidden files", CommandIds.ToggleHidden)]
    [InlineData("disk usage", CommandIds.DiskSpace)]
    [InlineData("disk space", CommandIds.DiskSpace)]
    [InlineData("analyze disk space", CommandIds.DiskSpace)]
    [InlineData("settings", CommandIds.Settings)]
    [InlineData("preferences", CommandIds.Settings)]
    [InlineData("files find", CommandIds.FindFiles)] // words in any order; the closer title wins
    [InlineData("alt f7", CommandIds.FindFiles)] // by shortcut
    [InlineData("show hidden", CommandIds.ToggleHidden)]
    [InlineData("dark mode", CommandIds.ThemePick)]
    [InlineData("symlink", CommandIds.CreateLink)]
    [InlineData("sha256", CommandIds.Checksum)]
    [InlineData("keyboard resize", CommandIds.ResizePanel)]
    [InlineData("copy ancestor", CommandIds.AncestorMenu)]
    [InlineData("change shortcut", CommandIds.ChangeShortcut)]
    [InlineData("edit shortcut", CommandIds.ChangeShortcut)]
    [InlineData("remap key", CommandIds.ChangeShortcut)]
    [InlineData("unmark all", CommandIds.MarkNone)] // RC rehearsal 2026-12-18: the app's own word found nothing
    [InlineData("clear marks", CommandIds.MarkNone)]
    [InlineData("deselect all", CommandIds.MarkNone)]
    [InlineData("mark all", CommandIds.MarkAll)]
    [InlineData("invert marks", CommandIds.MarkInvert)]
    [InlineData("unmark by mask", CommandIds.MarkUnselectMask)]
    public void Finds_commands_by_title_synonym_misspelling_and_shortcut(string query, string expected)
    {
        Assert.Equal(expected, First(query));
    }

    [Fact]
    public void Every_word_must_match_and_menu_paths_count()
    {
        Assert.Empty(CommandSearch.Rank("xyzzy", Entries, []));
        Assert.Empty(CommandSearch.Rank("zip xyzzy", Entries, []));
        // "registry" is the File › Registry submenu of the export command.
        Assert.Equal("File › Registry", MainMenuModel.PathOf(CommandIds.RegistryExport));
        Assert.Equal("Panels › Arrange", MainMenuModel.PathOf(CommandIds.ResizePanel));
        Assert.Equal("Navigate", MainMenuModel.PathOf(CommandIds.AncestorMenu));
        Assert.Contains(CommandSearch.Rank("registry export", Entries, []), e => e.Id == CommandIds.RegistryExport);
        Assert.Null(MainMenuModel.PathOf(CommandIds.BookmarkGoPrefix + "1"));
    }

    [Fact]
    public void User_facing_panel_and_global_commands_have_a_menu_route()
    {
        var infrastructure = new HashSet<string>(StringComparer.Ordinal)
        {
            CommandIds.Menu, // F10 focuses the menu bar itself.
            CommandIds.Language, // It opens Settings, which has a route, on the row for the language.
        };
        var missing = CommandRegistry.CreateDefault().All
            .Where(c => c.Context is CommandContext.Panel or CommandContext.Global && !infrastructure.Contains(c.Id))
            // Dynamic bookmark slots live in Navigate → Bookmarks, rather than twenty-four top-level menu rows.
            .Where(c => !c.Id.StartsWith(CommandIds.BookmarkGoPrefix, StringComparison.Ordinal) &&
                        !c.Id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal) &&
                        !c.Id.StartsWith(CommandIds.BookmarkTargetPrefix, StringComparison.Ordinal))
            .Where(c => MainMenuModel.PathOf(c.Id) is null)
            .Select(c => c.Title).ToArray();
        Assert.Empty(missing);
        Assert.Equal("Commands", MainMenuModel.PathOf(CommandIds.CreateFileList));
    }

    [Fact]
    public void Nothing_typed_lists_recent_commands_and_recent_use_breaks_ties()
    {
        Assert.Equal(new[] { CommandIds.Settings, CommandIds.Pack },
            CommandSearch.Rank("", Entries, [CommandIds.Settings, "no.such.command", CommandIds.Pack]).Select(e => e.Id));
        Assert.Empty(CommandSearch.Rank("  ", Entries, []));
        Assert.Equal(Entries.Count, CommandSearch.Rank("", Entries, [CommandIds.Pack], int.MaxValue, allWhenEmpty: true).Count);
        Assert.Equal(CommandIds.Pack, CommandSearch.Rank("", Entries, [CommandIds.Pack], int.MaxValue, allWhenEmpty: true)[0].Id);
        // "compare" matches both comparisons equally; the one used last comes first.
        Assert.Equal(CommandIds.CompareFiles, First("compare", CommandIds.CompareFiles));
        Assert.Equal(CommandIds.CompareDirectories, First("compare", CommandIds.CompareDirectories));
    }

    [AvaloniaFact]
    public async Task Change_shortcut_search_opens_the_shortcut_editor()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var box = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Search commands");
            Assert.True(window.FocusCommandSearch());
            await WaitFor(() => box.IsFocused, ct);
            box.Text = "change shortcut";
            await WaitFor(() => window.CommandSearch.Selected is not null, ct);
            Assert.Equal(CommandIds.ChangeShortcut, window.CommandSearch.Selected?.Id);
            Assert.Contains("Enter opens shortcut editor", window.CommandSearch.Hint);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen);
            Assert.False(window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Run command")).IsVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.Contains("Select a command and press Enter or F2 to change its shortcut", StringComparison.Ordinal) == true);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.StartsWith("Step 1 of 2 · Choose a command to remap.", StringComparison.Ordinal) == true);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(),
                b => Equals(b.Content, "Next: set shortcut…") && b.IsVisible);
            var commands = window.GetVisualDescendants().OfType<ListBox>()
                .Single(l => AutomationProperties.GetName(l) == "Commands and current shortcuts");
            Assert.DoesNotContain(commands.ItemsSource!.Cast<KeyboardHelpEntry>(), e => e.Id == CommandIds.ChangeShortcut);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen, ct);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public void Every_applicable_menu_command_can_be_found_by_its_name()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var entries = vm.CommandSearchEntries();
            static IEnumerable<string> Ids(IEnumerable<object> items)
            {
                foreach (var item in items)
                {
                    if (item is MainMenuModel.Submenu submenu)
                    {
                        foreach (var id in Ids(submenu.Items)) yield return id;
                    }
                    else if (item is string id && id != "-") yield return id;
                }
            }

            foreach (var id in MainMenuModel.Layout.SelectMany(menu => Ids(menu.Items)).Distinct())
            {
                if (!MainMenuModel.IsPlatformApplicable(id) || !vm.AdvertisesEfsCommand(id)) continue;
                if (id.StartsWith(CommandIds.ColumnProfilePrefix, StringComparison.Ordinal)
                    && int.TryParse(id.AsSpan(CommandIds.ColumnProfilePrefix.Length), out int profile)
                    && profile >= services.Columns.Count) continue;
                var matches = entries.Where(e => e.Id == id).ToList();
                Assert.True(matches.Count == 1, $"Menu command {id} has {matches.Count} search entries.");
                var entry = matches[0];
                // The path has the headers' words: no access key of the menu or of its submenu stands in it.
                Assert.DoesNotContain('_', Assert.IsType<string>(entry.MenuPath));
                Assert.Contains(CommandSearch.Rank(entry.Title, entries, [], int.MaxValue), e => e.Id == id);
            }
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public void Disk_usage_uses_the_same_visible_command_in_Tools_and_search()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var tools = window.MainMenu.Items.OfType<MenuItem>().Single(menu => Equals(menu.Header, "_Tools"));
            var item = tools.Items.OfType<MenuItem>().Single(command => Equals(command.Tag, CommandIds.DiskSpace));
            var match = CommandSearch.Rank("disk usage", vm.CommandSearchEntries(), []).First();
            Assert.Equal(CommandIds.DiskSpace, match.Id);
            Assert.Equal("Tools", match.MenuPath);
            Assert.Equal("Disk usage…", match.Title);
            Assert.Equal(match.Title, item.Header);
            // L-06: the menu shows the command's default chord.
            Assert.Equal(new KeyChord("D", KeyMods.Alt | KeyMods.Shift), MenuKeyText.GetChord(item));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Keyboard_reference_finds_the_change_shortcut_command()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            vm.Execute(CommandIds.Help);
            await WaitFor(() => dialogs.IsOpen, ct);
            window.UpdateLayout();
            var search = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Search keyboard reference");
            search.Text = "change shortcut";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var list = window.GetVisualDescendants().OfType<ListBox>()
                .Single(l => AutomationProperties.GetName(l) == "Commands and current shortcuts");
            await WaitFor(() => list.ItemsSource?.Cast<KeyboardHelpEntry>()
                .Any(e => e.Id == CommandIds.ChangeShortcut) == true, ct);
            Assert.Equal(CommandIds.ChangeShortcut, Assert.Single(list.ItemsSource!.Cast<KeyboardHelpEntry>()).Id);
            var choose = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Choose a command…"));
            choose.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.StartsWith("Step 1 of 2 · Choose a command to remap.", StringComparison.Ordinal) == true), ct);
            var targets = window.GetVisualDescendants().OfType<ListBox>()
                .Single(l => AutomationProperties.GetName(l) == "Commands and current shortcuts");
            Assert.DoesNotContain(targets.ItemsSource!.Cast<KeyboardHelpEntry>(), e => e.Id == CommandIds.ChangeShortcut);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen, ct);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Ctrl_Shift_P_searches_Enter_runs_and_the_command_is_remembered()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Search commands");
            await WaitFor(() => window.FocusManager?.GetFocusedElement() is FileListControl, ct);
            Assert.True(box.IsVisible);

            window.KeyPress(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, "P");
            await WaitFor(() => box.IsFocused, ct);
            Assert.True(box.IsFocused);
            Assert.Empty(window.CommandSearch.Shown); // nothing used yet
            Assert.Contains("Type what you want to do", window.CommandSearch.Hint);

            Type(window, "file recovery");
            Assert.Equal(CommandIds.FindDeleted, window.CommandSearch.Selected?.Id);
            Type(window, " qqq"); // every word must match
            Assert.Empty(window.CommandSearch.Shown);
            Assert.Contains("No command matches", window.CommandSearch.Hint);

            box.Text = "";
            Type(window, "settings");
            Assert.Equal(CommandIds.Settings, window.CommandSearch.Selected?.Id);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen, "Enter ran Settings");
            Assert.Equal("", box.Text);
            Assert.Equal(CommandIds.Settings, services.History.RecentCommands[0]);
            // This command-search test only needs to close Settings. A read-only settings store
            // presents Close instead of Cancel; SettingsDialogTests covers editable rollback.
            await WaitFor(() => window.GetVisualDescendants().OfType<Button>()
                .Any(button => Equals(button.Content, "Cancel") || Equals(button.Content, "Close")), ct);
            window.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, services.SettingsReadOnly ? "Close" : "Cancel"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !dialogs.IsOpen, ct);

            // Next time, with nothing typed, it is listed first.
            Assert.True(window.FocusCommandSearch());
            Assert.Equal(CommandIds.Settings, window.CommandSearch.Shown.FirstOrDefault()?.Id);

            // Down chooses; Esc returns to the panel and forgets the text.
            Type(window, "compare");
            var second = window.CommandSearch.Shown[1].Id;
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal(second, window.CommandSearch.Selected?.Id);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => window.FocusManager?.GetFocusedElement() is FileListControl, ct);
            Assert.IsType<FileListControl>(window.FocusManager?.GetFocusedElement());
            Assert.Empty(window.CommandSearch.Shown);
            Assert.Equal("", box.Text);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Marked_review_from_command_search_releases_the_search_before_the_modal_takes_focus()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var listing = vm.ActiveTab!.Listing;
            await WaitFor(() => listing.State == FileCat.Core.Listing.ListingState.Complete, ct);
            listing.MarkNames(["a.txt"], true);
            Assert.Equal(1, listing.MarkedCount);

            var search = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Search commands");
            Assert.True(window.FocusCommandSearch());
            Type(window, "review marked items");
            Assert.Equal(CommandIds.ReviewMarks, window.CommandSearch.Selected?.Id);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            window.UpdateLayout();
            var review = window.GetVisualDescendants().OfType<ListBox>()
                .Single(t => AutomationProperties.GetName(t) == "Marked items on this page");
            await WaitFor(() => window.FocusManager?.GetFocusedElement() is Visual focused &&
                (ReferenceEquals(focused, review) || review.IsVisualAncestorOf(focused)), ct);
            Assert.False(search.IsFocused);
            Assert.False(search.IsVisible);
            Assert.Equal(string.Empty, search.Text);
            Assert.Equal(1, listing.MarkedCount);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen, ct);
            Assert.True(search.IsVisible);
            Assert.Equal(1, listing.MarkedCount);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Search_rows_say_why_a_command_is_unavailable_and_F2_changes_its_shortcut()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var listing = vm.ActiveTab!.Listing;
            await WaitFor(() => listing.State == Core.Listing.ListingState.Complete && listing.VisibleCount == 3, ct);
            listing.FocusName("a.txt");
            Assert.True(window.FocusCommandSearch());

            // Remove from set applies only to search results: the row says so, and Enter shows why instead of running it.
            Type(window, "remove from set");
            var entry = window.CommandSearch.Selected;
            Assert.Equal(CommandIds.RemoveFromSet, entry?.Id);
            Assert.False(entry!.Enabled);
            Assert.Contains("unavailable here", CommandSearch.Detail(entry));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(entry.Reason, vm.Notification);
            Assert.DoesNotContain(CommandIds.RemoveFromSet, services.History.RecentCommands);

            // F2 in the search changes the chosen command's shortcut (it does not rename the focused file).
            Assert.True(window.FocusCommandSearch());
            Type(window, "zip");
            Assert.Equal(CommandIds.Pack, window.CommandSearch.Selected?.Id);
            window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<FileListControl>(), l => l.IsRenaming);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen && window.CommandSearch.Shown.Count > 0, ct);
            // Back in the search where it was.
            var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Search commands");
            Assert.True(box.IsFocused);
            Assert.Equal("zip", box.Text);
            Assert.Equal(CommandIds.Pack, window.CommandSearch.Selected?.Id);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task No_results_Help_opens_keyboard_reference_and_restores_the_search()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var box = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Search commands");
            Assert.True(window.FocusCommandSearch());
            Type(window, "no matching command xyzzy");
            Assert.Empty(window.CommandSearch.Shown);
            Assert.Contains("Keyboard reference (F1)", window.CommandSearch.Hint);
            var button = window.GetVisualDescendants().OfType<Button>()
                .Single(b => AutomationProperties.GetName(b) == "Open all commands and keyboard shortcuts");
            Assert.True(button.IsVisible);
            Assert.True(button.Focusable);

            window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen);
            Assert.Empty(services.History.RecentCommands);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen && box.IsFocused, ct);
            Assert.Equal("no matching command xyzzy", box.Text);
            Assert.Empty(window.CommandSearch.Shown);
            Assert.Contains("Keyboard reference (F1)", window.CommandSearch.Hint);
            button.Focus();
            Assert.True(button.IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen, "the named button opens Help from the keyboard");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen && box.IsFocused, ct);
            Assert.Equal("no matching command xyzzy", box.Text);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Remapped_Help_dispatches_from_search_and_preserves_the_selected_result()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            services.Settings.KeyBindings[CommandIds.Help] = ["Ctrl+Shift+H"];
            services.ReloadKeymap();
            var box = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "Search commands");
            Assert.True(window.FocusCommandSearch());
            Type(window, "xyzzy");
            Assert.Contains("Keyboard reference (Ctrl+Shift+H)", window.CommandSearch.Hint);
            Assert.DoesNotContain("(F1)", window.CommandSearch.Hint);
            window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
            Assert.False(dialogs.IsOpen);
            Assert.Equal("xyzzy", box.Text);
            box.Text = "compare";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(window.CommandSearch.Shown.Count > 1);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            var selected = window.CommandSearch.Selected?.Id;
            Assert.NotNull(selected);
            window.KeyPress(Key.H, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.H, null);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen && box.IsFocused, ct);
            Assert.Equal("compare", box.Text);
            Assert.Equal(selected, window.CommandSearch.Selected?.Id);
            Assert.Empty(services.History.RecentCommands);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_click_on_a_result_runs_it_and_the_press_leaves_the_keyboard_in_the_box()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Search commands");
            await WaitFor(() => window.FocusManager?.GetFocusedElement() is FileListControl, ct);
            Assert.True(window.FocusCommandSearch());
            Type(window, "settings");
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Commands found");
            await WaitFor(() => list.ContainerFromIndex(0) is ListBoxItem { Bounds.Height: > 0 }, ct);
            var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Assert.Equal(window.CommandSearch.Selected?.Title,
                ControlAutomationPeer.CreatePeerForElement(item).GetName());
            Point Center() => item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            // The popup settles under the box first.
            var point = Center();
            for (int i = 0; i < 50; i++)
            {
                await Task.Delay(20, ct);
                if (Center() == point) break;
                point = Center();
            }
            window.MouseDown(point, MouseButton.Left);
            Assert.True(box.IsFocused, "the press leaves the keyboard in the box, so the list stays open");
            Assert.NotEmpty(window.CommandSearch.Shown);
            window.MouseUp(point, MouseButton.Left);
            await WaitFor(() => dialogs.IsOpen, ct);
            Assert.True(dialogs.IsOpen, "the click ran Settings");
            Assert.Equal(CommandIds.Settings, services.History.RecentCommands[0]);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen, ct);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Inspection_search_result_exposes_only_the_current_unavailable_reason()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            await WaitFor(() => tab.Listing.State == Core.Listing.ListingState.Complete, ct);
            tab.Listing.FocusName("..");

            async Task<string?> SearchHelp(string query, string command)
            {
                Assert.True(window.FocusCommandSearch());
                Type(window, query);
                var list = window.GetVisualDescendants().OfType<ListBox>()
                    .Single(l => AutomationProperties.GetName(l) == "Commands found");
                await WaitFor(() => list.ContainerFromIndex(0) is ListBoxItem
                    { Content: CommandSearch.Entry entry } && entry.Id == command, ct);
                var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                var help = ControlAutomationPeer.CreatePeerForElement(item).GetHelpText();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                return help;
            }

            var unavailable = vm.GetAvailability(CommandIds.FileRecord);
            Assert.False(unavailable.Enabled);
            Assert.NotNull(unavailable.Reason);
            Assert.Equal(unavailable.Reason, await SearchHelp("file-system details", CommandIds.FileRecord));
            Assert.True(vm.GetAvailability(CommandIds.Settings).Enabled);
            Assert.True(string.IsNullOrEmpty(await SearchHelp("settings", CommandIds.Settings)));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task The_palette_dialog_is_the_same_search()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            _ = vm.ShowPaletteAsync();
            await WaitFor(() => dialogs.IsOpen, ct);
            window.UpdateLayout(); // Realize the modal's scrollable body before querying the palette filter.
            var filter = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Filter Search commands");
            filter.Text = "undelete";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // TextChanged is deferred; retire the already-realized unfiltered rows.
            window.UpdateLayout();
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Search commands");
            await WaitFor(() => list.ContainerFromIndex(0) is not null, ct);
            var firstTitle = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<TextBlock>().First().Text;
            Assert.StartsWith("Recover deleted files", firstTitle);
            filter.Text = "change shortcut";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await WaitFor(() => list.ContainerFromIndex(0)?.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault()?.Text?.StartsWith("Change shortcut", StringComparison.Ordinal) == true, ct);
            Assert.StartsWith("Change shortcut", list.ContainerFromIndex(0)!
                .GetVisualDescendants().OfType<TextBlock>().First().Text);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !dialogs.IsOpen, ct);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    /// <summary>
    /// Types as a keyboard does: a key goes down before its text arrives (the window swallows the text of a key that ran
    /// a command, such as the P of Ctrl+Shift+P, until the next key goes down).
    /// </summary>
    private static void Type(Window window, string text)
    {
        window.KeyPress(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
        window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
        window.KeyTextInput(text);
    }

    private static async Task WaitFor(Func<bool> condition, CancellationToken ct)
    {
        for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, ct);
    }
}
