using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Search;

namespace FileCat.App.Tests;

/// <summary>Find (Alt+F7) in a window of its own, as in Salamander (plan §11, SEARCH-002).</summary>
[Collection("Shared theme state")]
public sealed class FindWindowTests
{
    private static T Field<T>(FindWindow find, string name) where T : Control =>
        Assert.IsType<T>(typeof(FindWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(find));

    private static async Task WaitFor(Func<bool> condition, CancellationToken ct)
    {
        for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, ct);
    }

    private static async Task<FindWindow> OpenFindAsync(ViewModels.MainViewModel vm, CancellationToken ct)
    {
        var listing = vm.ActiveTab!.Listing;
        await WaitFor(() => listing.State == Core.Listing.ListingState.Complete && listing.VisibleCount >= 3, ct);
        vm.Execute(CommandIds.FindFiles);
        await WaitFor(() => FindWindow.OpenWindows.Count == 1, ct);
        var find = Assert.Single(FindWindow.OpenWindows);
        find.Activate();
        return find;
    }

    /// <summary>Types a name mask and searches with Enter (or a refining chord).</summary>
    private static async Task SearchAsync(FindWindow find, string names, CancellationToken ct, Key key = Key.Enter, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        find.NamesBox.Focus();
        find.NamesBox.Text = names;
        find.KeyPress(key, modifiers, key == Key.Enter ? PhysicalKey.Enter : Enum.Parse<PhysicalKey>(key.ToString()), null);
        await Task.Delay(50, ct);
        await WaitFor(() => find.IsIdle, ct);
    }

    private static void CloseAll()
    {
        foreach (var w in FindWindow.OpenWindows.ToList()) w.Close();
    }

    [AvaloniaFact]
    public async Task Open_Find_menu_updates_its_icons_without_losing_results_or_command_state()
    {
        string previous = ThemeManager.RequestedName;
        var styles = ThemeAudit.ProductStyles();
        Avalonia.Application.Current!.Styles.Add(styles);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            ThemeManager.Apply("ClassicDark");
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "*.txt", ct);
            var listing = find.ResultsTab!.Listing;
            await WaitFor(() => listing.VisibleCount == 2, ct);
            Assert.Equal(2, listing.VisibleCount);
            listing.SetFocus(1);
            listing.SetMark(1, true);
            var files = find.FindMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "_Files"));
            var open = files.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Open"));
            var icon = Assert.IsType<Image>(open.Icon);
            files.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(icon.IsAttachedToVisualTree());
            Assert.True(open.IsEnabled);
            Assert.True(open.Focus(NavigationMethod.Tab));
            Assert.Same(CommandIcons.Get(CommandIds.Open), icon.Source);
            var classicDrawing = icon.Source;

            ThemeManager.Apply("Terminal");
            Dispatcher.UIThread.RunJobs();
            Assert.Same(icon, open.Icon);
            Assert.Same(CommandIcons.Get(CommandIds.Open), icon.Source);
            Assert.NotSame(classicDrawing, icon.Source);
            Assert.True(files.IsSubMenuOpen);
            Assert.True(open.IsFocused);
            Assert.True(open.IsEnabled);
            Assert.Equal("*.txt", find.NamesBox.Text);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order());
            Assert.Equal(1, listing.FocusedIndex);
            Assert.True(listing.IsVisibleMarked(1));

            find.Close();
            Dispatcher.UIThread.RunJobs();
            var detached = icon.Source;
            Assert.False(icon.IsAttachedToVisualTree());
            ThemeManager.Apply("HighContrast");
            Assert.Same(detached, icon.Source);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
            Avalonia.Application.Current.Styles.Remove(styles);
            ThemeManager.Apply(previous);
        }
    }

    [AvaloniaFact]
    public async Task Alt_F7_opens_a_window_that_finds_items_and_Space_shows_one_in_the_panel()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            Assert.Contains("Open Find", vm.GetAvailability(CommandIds.FindSubtract).Reason);
            var find = await OpenFindAsync(vm, ct);
            Assert.Empty(AccessibilityTests.Unnamed(find));
            // A word without wildcards finds the names that contain it.
            await SearchAsync(find, "b", ct);
            Assert.Equal(["b.txt"], find.Found);
            Assert.Contains("Finished", find.Status);
            Assert.Equal(["b"], services.History.SearchNames.Take(1));

            var results = find.ResultsTab!.Listing;
            await WaitFor(() => results.VisibleCount == 1, ct);
            find.List.Focus();
            results.SetFocus(0);
            find.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            var panel = vm.Workspace.ActiveTab!.Listing;
            await WaitFor(() => panel.TryGetFocused(out var f) && f.Name == "b.txt", ct);
            Assert.True(panel.TryGetFocused(out var focused) && focused.Name == "b.txt");

            // Esc with no search running closes the window.
            find.Activate();
            find.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => FindWindow.OpenWindows.Count == 0, ct);
            Assert.Empty(FindWindow.OpenWindows);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task A_new_search_keeps_removes_or_adds_found_items()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            File.WriteAllText(Path.Combine(root, "files", "c.log"), "log");
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "*.txt", ct);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order());
            await SearchAsync(find, "a", ct, Key.I, RawInputModifiers.Control); // keep only those found again
            Assert.Equal(["a.txt"], find.Found);
            await SearchAsync(find, "*.log", ct, Key.W, RawInputModifiers.Control); // add the new finds
            Assert.Equal(["a.txt", "c.log"], find.Found.Order());
            await SearchAsync(find, "a.txt", ct, Key.S, RawInputModifiers.Control); // remove those found again
            Assert.Equal(["c.log"], find.Found);
            await SearchAsync(find, "*", ct); // a plain search starts over
            Assert.Equal(["a.txt", "b.txt", "c.log"], find.Found.Order());
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Remapped_and_unbound_Find_shortcuts_update_dispatch_menus_and_intro_text()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "*.txt", ct);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order());
            services.Settings.KeyBindings[CommandIds.FindSubtract] = ["Ctrl+Shift+S"];
            services.Settings.KeyBindings[CommandIds.FindAppend] = [];
            vm.ApplySettings();

            Assert.Contains("Ctrl+Shift+S", find.IntroText);
            Assert.DoesNotContain("Ctrl+W", find.IntroText);
            var findMenu = find.FindMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "F_ind");
            var remove = findMenu.ItemsSource!.Cast<Control>().OfType<MenuItem>()
                .Single(item => item.Header as string == "Remove items found again");
            Assert.Equal("Ctrl+Shift+S", MenuKeyText.GetText(remove));

            find.NamesBox.Text = "a";
            find.List.Focus();
            find.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order());
            find.NamesBox.Focus();
            find.KeyPress(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.S, null);
            await WaitFor(() => find.IsIdle, ct);
            Assert.Equal(["b.txt"], find.Found);

            find.OpenAdvanced();
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            find.KeyPress(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.S, null);
            Assert.True(find.Dialogs.IsOpen);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Native_text_editing_wins_in_criteria_while_the_same_chord_runs_Find_on_results()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            services.Settings.KeyBindings[CommandIds.FindSubtract] = ["Ctrl+C"];
            services.ReloadKeymap();
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "*.txt", ct);
            find.NamesBox.Text = "a";
            find.NamesBox.Focus();
            find.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order());

            find.List.Focus();
            find.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            await WaitFor(() => find.IsIdle, ct);
            Assert.Equal(["b.txt"], find.Found);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Path_suggestion_Enter_chooses_the_folder_before_Find_dispatch()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string folder = Directory.CreateDirectory(Path.Combine(root, "files", "suggested-folder")).FullName;
            var find = await OpenFindAsync(vm, ct);
            find.LookInBox.Focus();
            find.LookInBox.Text = Path.Combine(root, "files", "suggested-");
            await WaitFor(() => find.CompletionSuggestionCount > 0, ct);
            Assert.True(find.CompletionSuggestionCount > 0);
            find.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Null(find.Session);
            Assert.Equal(folder, find.Criteria.LookIn);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Panel_commands_act_on_found_items_and_ask_in_the_Find_window()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var mainDialogs = (OverlayDialogService)vm.Dialogs;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "a.txt", ct);
            var results = find.ResultsTab!.Listing;
            await WaitFor(() => results.VisibleCount == 1, ct);
            find.List.Focus();
            results.SetFocus(0);

            // F5 asks where to copy in this window; the panels stay free.
            find.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            Assert.True(find.Dialogs.IsOpen);
            Assert.False(mainDialogs.IsOpen);
            find.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await WaitFor(() => !find.Dialogs.IsOpen, ct);
            Assert.Single(FindWindow.OpenWindows); // Esc closed the dialog, not the window

            // Shift+F8 deletes the original file after asking here.
            string original = Path.Combine(root, "files", "a.txt");
            find.List.Focus();
            find.KeyPress(Key.F8, RawInputModifiers.Shift, PhysicalKey.F8, null);
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            Assert.True(find.Dialogs.IsOpen);
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            for (int i = 0; i < 500 && File.Exists(original); i++)
            {
                // An antivirus scan may hold the new file a moment: the job asks, and Retry (Enter) tries again.
                if (mainDialogs.IsOpen) window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await Task.Delay(20, ct);
            }
            Assert.False(File.Exists(original));
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task A_replaced_find_result_refuses_copy_before_showing_a_stale_review()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "a.txt", ct);
            var listing = find.ResultsTab!.Listing;
            await WaitFor(() => listing.VisibleCount == 1, ct);
            string original = Path.Combine(root, "files", "a.txt");
            File.Move(original, Path.Combine(root, "files", "retired.txt"));
            File.WriteAllText(original, "replacement source with a different size");
            find.List.Focus();
            listing.SetFocus(0);
            find.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await WaitFor(() => vm.RecentNotifications.Any(n => n.Message.Contains("changed since it was listed", StringComparison.Ordinal)), ct);
            Assert.False(find.Dialogs.IsOpen);
            Assert.Contains(vm.RecentNotifications, n => n.IsError && n.Message.Contains("Search or refresh", StringComparison.Ordinal));
            Assert.Equal("replacement source with a different size", File.ReadAllText(original));
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task The_log_lists_ignored_folders_and_shows_one_in_the_active_panel()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string skipped = Path.Combine(root, "files", "cache");
            Directory.CreateDirectory(skipped);
            File.WriteAllText(Path.Combine(skipped, "x.txt"), "x");
            // A search reports folders as the disk spells them (the temporary folder may be written otherwise).
            skipped = Core.FileSystem.PathUtil.WithDiskCase(skipped);
            services.Settings.SearchIgnoredFolders.Add(new IgnoredFolderEntry { Folder = "cache" });
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "*.txt", ct);
            Assert.Equal(["a.txt", "b.txt"], find.Found.Order()); // nothing from the ignored folder
            var entry = Assert.Single(find.Session!.Log);
            Assert.Equal(SearchLogKind.Ignored, entry.Kind);
            Assert.Contains("1 not searched", find.Status);

            find.OpenLog();
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var panel = vm.Workspace.ActiveTab!;
            await WaitFor(() => panel.Location?.Path == skipped, ct);
            Assert.Equal(skipped, panel.Location?.Path);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Zero_results_show_the_actual_criteria_and_scope_with_an_edit_action()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "no-file-has-this-name", ct);
            find.Width = find.MinWidth;
            find.UpdateLayout();

            Assert.Empty(find.Found);
            Assert.Equal("No matches", find.EmptyResultHeadline);
            Assert.Contains("no-file-has-this-name", find.EmptyResultExplanation);
            Assert.Contains("Criteria and scope:", find.EmptyResultExplanation);
            Assert.Contains("No matches", find.Status);
            var completion = find.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => AutomationProperties.GetName(t) == "Find completion");
            Assert.Equal(Avalonia.Media.TextTrimming.None, completion.TextTrimming);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, completion.TextWrapping);
            var edit = find.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == "Edit criteria");
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(find.NamesBox.IsFocused);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Zero_results_with_exclusions_offer_the_log_from_the_empty_view()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            Directory.CreateDirectory(Path.Combine(root, "files", "cache"));
            services.Settings.SearchLogOnErrors = false;
            services.Settings.SearchIgnoredFolders.Add(new IgnoredFolderEntry { Folder = "cache" });
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "no-file-has-this-name", ct);

            Assert.Equal("No matches outside exclusions", find.EmptyResultHeadline);
            Assert.Contains("1 not searched (1 ignored)", find.Status);
            find.Width = find.MinWidth;
            find.Height = find.MinHeight;
            find.UpdateLayout();
            foreach (var control in new Control[]
            {
                Field<Button>(find, "_find"), Field<TextBlock>(find, "_status"),
                Field<TextBlock>(find, "_qualifications"), Field<Button>(find, "_logButton"),
                Field<TextBlock>(find, "_emptyHeadline"),
            })
            {
                var top = control.TranslatePoint(new Avalonia.Point(0, 0), find);
                Assert.NotNull(top);
                Assert.True(top.Value.Y >= 0 && top.Value.Y + control.Bounds.Height <= find.ClientSize.Height + 1,
                    $"{control.GetType().Name} is outside the {find.ClientSize.Height}-DIP Find viewport: {top.Value.Y} + {control.Bounds.Height}.");
            }
            var review = find.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == "Review search log");
            Assert.True(review.IsVisible);
            Assert.True(review.Focus());
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            Assert.True(find.Dialogs.IsOpen);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Hiding_the_last_found_item_updates_the_empty_result_explanation()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "b", ct);
            await WaitFor(() => find.ResultsTab!.Listing.VisibleCount == 1, ct);
            find.List.Focus();
            find.ResultsTab!.Listing.SetFocus(0);
            find.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);

            Assert.Empty(find.Found);
            Assert.Equal("No results in the list", find.EmptyResultHeadline);
            Assert.Contains("Matches were found", find.EmptyResultExplanation);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Advanced_criteria_show_in_one_line_and_narrow_the_search()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            File.WriteAllBytes(Path.Combine(root, "files", "big.bin"), new byte[3000]);
            Directory.CreateDirectory(Path.Combine(root, "files", "sub"));
            var find = await OpenFindAsync(vm, ct);
            Assert.Equal("none", find.AdvancedSummary);
            find.OpenAdvanced();
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            find.UpdateLayout(); // Realize the modal's scrollable body before auditing and editing its fields.
            Assert.Empty(AccessibilityTests.Unnamed(find));
            var boxes = find.GetVisualDescendants().OfType<CheckBox>().ToList();
            boxes.Single(b => b.Content as string == "Folder").IsChecked = false; // files only
            find.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Size at least").Text = "2";
            find.GetVisualDescendants().OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Unit of the size at least").SelectedIndex = 1; // KB
            find.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "OK").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !find.Dialogs.IsOpen, ct);
            Assert.Equal("files only · at least 2 KB", find.AdvancedSummary);
            await SearchAsync(find, "*", ct);
            Assert.Equal(["big.bin"], find.Found);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task A_saved_search_can_load_whenever_Find_opens_and_the_ignore_list_is_edited_in_place()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            find.NamesBox.Text = "*.log";
            find.OpenSaveSearch();
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            find.UpdateLayout();
            var name = find.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b)?.StartsWith("Name for these criteria", StringComparison.Ordinal) == true);
            await WaitFor(() => name.IsFocused, ct);
            name.Text = "Logs";
            find.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content as string == "Load it whenever Find opens").IsChecked = true;
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitFor(() => !find.Dialogs.IsOpen, ct);
            var saved = Assert.Single(services.Settings.SavedSearches);
            Assert.Equal("Logs", saved.Name);
            Assert.True(saved.LoadOnOpen);
            Assert.Equal("*.log", saved.Criteria.Names);

            find.OpenIgnoredFolders();
            await WaitFor(() => find.Dialogs.IsOpen, ct);
            find.UpdateLayout();
            var add = find.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Folder to skip");
            add.Text = "node_modules";
            add.Focus();
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // adds; the dialog stays
            Assert.True(find.Dialogs.IsOpen);
            find.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "OK").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !find.Dialogs.IsOpen, ct);
            Assert.Equal(["node_modules"], services.Settings.SearchIgnoredFolders.Select(f => f.Folder));

            find.Close();
            await WaitFor(() => FindWindow.OpenWindows.Count == 0, ct);
            var again = await OpenFindAsync(vm, ct);
            Assert.Equal("*.log", again.NamesBox.Text);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Duplicates_are_listed_in_groups_and_all_but_one_copy_can_be_selected()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string files = Path.Combine(root, "files");
            Directory.CreateDirectory(Path.Combine(files, "one"));
            Directory.CreateDirectory(Path.Combine(files, "two"));
            File.WriteAllText(Path.Combine(files, "one", "a.txt"), "alpha"); // same as a.txt
            File.WriteAllText(Path.Combine(files, "two", "copy.txt"), "alpha");
            File.WriteAllText(Path.Combine(files, "two", "other.txt"), "alpah"); // same size, other content
            var find = await OpenFindAsync(vm, ct);
            find.NamesBox.Text = "*.txt";
            find.OpenDuplicates();
            await WaitFor(() => find.GetVisualDescendants().OfType<CheckBox>().Any(c => c.Content as string == "Same content" && c.IsFocused), ct);
            find.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // same size and content
            await WaitFor(() => find.Groups.Count > 0, ct);
            var group = Assert.Single(find.Groups);
            Assert.Equal(["a.txt", "a.txt", "copy.txt"], group.Select(i => i.Name).Order());
            Assert.Equal(Controls.ColumnProfiles.Duplicates, find.ResultsTab!.Columns);
            var listing = find.ResultsTab.Listing;
            await WaitFor(() => listing.VisibleCount == 3, ct);
            Assert.Equal(3, listing.VisibleCount); // only the duplicates

            find.SelectDuplicateCopies();
            Assert.Equal(2, listing.GetSelection().Count);
            Assert.Contains("2 extra copies", find.Message);

            // The Folder column sorts by folder.
            find.ResultsTab.SortByMetadata(Controls.ColumnSpec.FolderSortKey);
            await Task.Delay(100, ct);
            var folders = Enumerable.Range(0, listing.VisibleCount).Select(r => find.ResultsTab.GetFolderText(listing.GetVisible(r))).ToList();
            Assert.Equal(folders.Order(StringComparer.CurrentCulture), folders);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Inside_archives_finds_member_names_and_Space_shows_one_in_its_archive()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string zip = Path.Combine(root, "files", "docs.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("inner/readme.txt").Open())) writer.Write("readme");
                using (var writer = new StreamWriter(archive.CreateEntry("top.md").Open())) writer.Write("top");
            }
            var find = await OpenFindAsync(vm, ct);
            await SearchAsync(find, "readme", ct);
            Assert.Empty(find.Found); // archives are files like any other

            find.SetInsideArchives(true);
            await SearchAsync(find, "readme", ct);
            Assert.Equal(["readme.txt"], find.Found);
            var results = find.ResultsTab!.Listing;
            await WaitFor(() => results.VisibleCount == 1, ct);
            Assert.Contains("docs.zip", find.ResultsTab.GetFolderText(results.GetVisible(0)));

            // Space shows it in the active panel, inside the archive.
            find.List.Focus();
            results.SetFocus(0);
            find.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            var panel = vm.Workspace.ActiveTab!;
            await WaitFor(() => panel.Listing.TryGetFocused(out var f) && f.Name == "readme.txt", ct);
            Assert.True(panel.Listing.TryGetFocused(out var focused) && focused.Name == "readme.txt");
            Assert.NotEqual(Core.Resources.Schemes.FileSystem, panel.Location?.Scheme);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Content_query_with_inside_archives_explains_that_archive_member_bytes_are_not_searched()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string scope = Path.Combine(root, "files", "archive-search");
            Directory.CreateDirectory(scope);
            string zip = Path.Combine(scope, "evidence.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("proof.txt").Open()))
                writer.Write("owned beta");

            var find = await OpenFindAsync(vm, ct);
            find.LookInBox.Text = scope;
            var notice = Field<TextBlock>(find, "_archiveContentNotice");
            Assert.False(notice.IsVisible);
            find.SetInsideArchives(true);
            find.SetContent("owned beta", hex: false);
            await WaitFor(() => notice.IsVisible, ct);
            Assert.True(notice.IsVisible);
            Assert.Equal("Archive content search limitation", AutomationProperties.GetName(notice));

            await SearchAsync(find, "*.txt", ct);
            Assert.Empty(find.Found);
            Assert.Equal("No matches", find.EmptyResultHeadline);
            Assert.True(notice.IsVisible);
            Assert.Contains("archive member names and contents are not searched", notice.Text);
            find.Width = find.MinWidth;
            find.Height = find.MinHeight;
            find.UpdateLayout();
            var noticeTop = notice.TranslatePoint(new Avalonia.Point(0, 0), find);
            Assert.NotNull(noticeTop);
            Assert.True(noticeTop.Value.Y >= 0 && noticeTop.Value.Y + notice.Bounds.Height <= find.ClientSize.Height + 1);

            find.SetContent(string.Empty, hex: false);
            await WaitFor(() => !notice.IsVisible, ct);
            Assert.False(notice.IsVisible);
            await SearchAsync(find, "*.txt", ct);
            Assert.Equal(["proof.txt"], find.Found);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Hex_criteria_that_cannot_work_say_why_in_the_window()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var find = await OpenFindAsync(vm, ct);
            find.SetContent("4G", hex: true);
            await SearchAsync(find, "*", ct);
            Assert.Contains("not a hex digit", find.Error);
            Assert.Null(find.Session);
            find.SetContent("\"alpha\"", hex: true);
            await SearchAsync(find, "*", ct);
            Assert.Equal(["a.txt"], find.Found); // a.txt holds "alpha"
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Unicode_finds_text_a_program_keeps_in_UTF16_and_Hex_turns_it_off()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            // A program's resources: its text in UTF-16, with zeros around.
            var program = new byte[4096];
            System.Text.Encoding.Unicode.GetBytes("Setup Wizard").CopyTo(program, 1024);
            File.WriteAllBytes(Path.Combine(root, "files", "setup.exe"), program);
            var find = await OpenFindAsync(vm, ct);
            find.SetContent("setup wizard", hex: false);
            await SearchAsync(find, "*", ct);
            Assert.Empty(find.Found);
            find.SetContent("setup wizard", hex: false, unicode: true);
            await SearchAsync(find, "*", ct);
            Assert.Equal(["setup.exe"], find.Found);
            // Hex takes the text as bytes: Unicode has nothing to add and is off.
            find.SetContent("\"alpha\"", hex: true, unicode: true);
            await WaitFor(() => !find.UnicodeAvailable, ct);
            Assert.False(find.UnicodeAvailable);
            await SearchAsync(find, "*", ct);
            Assert.Equal(["a.txt"], find.Found);
        }
        finally
        {
            CloseAll();
            AccessibilityTests.Close(services, window, root);
        }
    }
}
