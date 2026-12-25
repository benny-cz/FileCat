using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Commands;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>Esc closes ordinary dialogs and secondary windows (UX-011), wherever the keyboard is.</summary>
public sealed class EscAuditTests
{
    /// <summary>
    /// Commands that open an overlay dialog, a prompt, or a chooser with a.txt focused (Ctrl+Shift+P goes to the search
    /// box in the menu bar, whose Esc CommandSearchTests covers).
    /// </summary>
    private static readonly string[] DialogCommands =
    [
        CommandIds.Help, CommandIds.LocationMenuSource, CommandIds.Bookmarks, CommandIds.TabList,
        // Settings deliberately reviews an implicit dismissal; SettingsDialogTests covers that policy.
        CommandIds.ThemePick, CommandIds.About, CommandIds.Copy, CommandIds.Move, CommandIds.MakeDirectory,
        CommandIds.EditNew, CommandIds.MarkSelectMask, CommandIds.BulkRename, CommandIds.CreateLink,
        CommandIds.Checksum, CommandIds.ApplyCommand, CommandIds.SftpConnect, CommandIds.Attributes, CommandIds.CompareDirectories,
        CommandIds.Pack, CommandIds.DeletePermanent, CommandIds.StorageAttributes,
    ];

    [AvaloniaFact]
    public async Task Esc_closes_every_dialog_even_with_the_keyboard_outside_it()
    {
        // A compression adapter lets NTFS compression open its review (or its refusal of a non-Windows original).
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(storageTransforms: new StorageCommandIntegrationTests.Adapter());
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var listing = vm.ActiveTab!.Listing;
            for (int i = 0; i < 250 && !(listing.State == Core.Listing.ListingState.Complete && listing.VisibleCount == 3); i++) await Task.Delay(20, ct);
            for (int i = 0; i < 250 && window.FocusManager?.GetFocusedElement() is not FileCat.App.Controls.FileListControl; i++) await Task.Delay(20, ct);
            var failures = new List<string>();
            foreach (var command in DialogCommands)
            {
                foreach (bool keyboardOutside in new[] { false, true })
                {
                    listing.FocusName("a.txt");
                    vm.Execute(command);
                    for (int i = 0; i < 150 && !dialogs.IsOpen; i++) await Task.Delay(20, ct);
                    if (!dialogs.IsOpen)
                    {
                        failures.Add($"{command}: no dialog opened");
                        break;
                    }
                    await Task.Delay(60, ct); // the dialog's own focus has arrived
                    if (keyboardOutside) window.ActiveList?.Focus();
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    for (int i = 0; i < 100 && dialogs.IsOpen; i++) await Task.Delay(20, ct);
                    if (dialogs.IsOpen)
                    {
                        failures.Add($"{command}: still open after Esc{(keyboardOutside ? " with the keyboard outside it" : "")}");
                        // Close whatever is open before the next command.
                        for (int n = 0; n < 5 && dialogs.IsOpen; n++)
                        {
                            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                            await Task.Delay(50, ct);
                        }
                    }
                }
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Esc_cancels_the_actionable_storage_review_and_returns_focus_to_the_file_list(bool keyboardOutside)
    {
        var adapter = new StorageCommandIntegrationTests.Adapter();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(storageTransforms: adapter);
        Task? running = null;
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            var set = services.ResultSets.Create("Reviewed roots", "fixture"); set.FullFolders = true;
            set.Add(new(Location.FileSystem(@"C:\captured"), "original", Core.Resources.EntryKind.File), ""); set.IsComplete = true;
            tab.Navigate(Core.Search.ResultSetProvider.LocationOf(set));
            for (int i = 0; i < 250 && !(tab.Listing.State == Core.Listing.ListingState.Complete && tab.Listing.TotalCount == 1); i++) await Task.Delay(20, ct);
            tab.Listing.FocusName("original");
            var list = Assert.IsType<FileCat.App.Controls.FileListControl>(window.ActiveList);
            Assert.True(list.Focus());
            running = vm.ExecuteAsync(CommandIds.StorageAttributes);
            Avalonia.Controls.RadioButton? compress = null;
            for (int i = 0; i < 250 && compress is null; i++)
            {
                await Task.Delay(20, ct);
                compress = window.GetVisualDescendants().OfType<Avalonia.Controls.RadioButton>()
                    .FirstOrDefault(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Compress");
            }
            Assert.NotNull(compress);
            compress.IsChecked = true;
            Avalonia.Controls.Button Primary() => window.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .Single(button => button is not Avalonia.Controls.RadioButton && button.Content as string == "Compress");
            for (int i = 0; i < 250 && !Primary().IsEnabled; i++) await Task.Delay(20, ct);
            Assert.True(Primary().IsEnabled); // an actionable review, past the initial inspection
            // The dialog moves the keyboard into itself after it renders. A loaded 4-processor VM took longer than the 60 ms this
            // once waited (native run of 2026-11-23), so wait for the focus to leave the list, as the other waits here do.
            for (int i = 0; i < 250 && window.FocusManager?.GetFocusedElement() is null or FileCat.App.Controls.FileListControl; i++) await Task.Delay(20, ct);
            Assert.IsNotType<FileCat.App.Controls.FileListControl>(window.FocusManager?.GetFocusedElement());
            // With the keyboard outside, Esc must still cancel the review rather than reach the list's own handling.
            if (keyboardOutside) list.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await running.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.False(vm.Dialogs.IsOpen);
            Assert.Empty(services.Jobs.Jobs); Assert.Equal(0, vm.StorageOriginCount);
            Assert.Equal(1, Assert.Single(adapter.Pins).Disposals);
            for (int i = 0; i < 100 && !ReferenceEquals(window.FocusManager?.GetFocusedElement(), list); i++) await Task.Delay(20, ct);
            Assert.Same(list, window.FocusManager?.GetFocusedElement());
            Assert.Equal("original", tab.Listing.TryGetFocused(out var focused) ? focused.Name : null);
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll(); if (running is not null) await running;
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Esc_closes_the_viewer_the_hex_editor_and_comparisons()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            for (int i = 0; i < 250 && !(listing.State == Core.Listing.ListingState.Complete && listing.VisibleCount == 3); i++) await Task.Delay(20, ct);

            async Task EscCloses<T>(Func<IReadOnlyList<T>> open, string what) where T : Avalonia.Controls.Window
            {
                for (int i = 0; i < 250 && open().Count == 0; i++) await Task.Delay(20, ct);
                var shown = Assert.Single(open());
                shown.Activate();
                await Task.Delay(100, ct);
                shown.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                for (int i = 0; i < 100 && open().Count > 0; i++) await Task.Delay(20, ct);
                Assert.True(open().Count == 0, what + " stayed open after Esc; focused element: " +
                    (shown.FocusManager?.GetFocusedElement()?.GetType().Name ?? "(none)"));
            }

            listing.FocusName("a.txt");
            vm.Execute(CommandIds.View);
            await EscCloses(() => ViewerWindow.OpenWindows, "The viewer");

            listing.FocusName("a.txt");
            vm.Execute(CommandIds.HexEdit);
            await EscCloses(() => HexEditorWindow.OpenWindows, "The hex editor");

            vm.Execute(CommandIds.MarkAll);
            vm.Execute(CommandIds.CompareFiles);
            await EscCloses(() => CompareWindow.OpenWindows, "The file comparison");
            vm.Execute(CommandIds.MarkNone);

            // Find is a window of its own; Esc closes it when no search runs.
            vm.Execute(CommandIds.FindFiles);
            await EscCloses(() => FindWindow.OpenWindows, "The Find window");
        }
        finally
        {
            foreach (var w in ViewerWindow.OpenWindows.ToList()) w.Close();
            foreach (var w in HexEditorWindow.OpenWindows.ToList()) w.Close();
            foreach (var w in CompareWindow.OpenWindows.ToList()) w.Close();
            foreach (var w in FindWindow.OpenWindows.ToList()) w.Close();
            AccessibilityTests.Close(services, window, root);
        }
    }

    /// <summary>
    /// RC rehearsal 2026-12-18 (Ubuntu 24.04): with the Find window's Files menu open over its results, one Esc closed
    /// the menu and the window. The window's keys run in the tunnel phase, before the menu's. Esc now closes the open
    /// menu first, as in the main window; with the menu closed, Esc closes the window as before.
    /// </summary>
    [AvaloniaFact]
    public async Task Esc_closes_the_Find_windows_open_menu_before_the_window()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            vm.Execute(CommandIds.FindFiles);
            for (int i = 0; i < 250 && FindWindow.OpenWindows.Count == 0; i++) await Task.Delay(20, ct);
            var find = Assert.Single(FindWindow.OpenWindows);
            find.Activate();
            await Task.Delay(100, ct);
            var files = find.GetVisualDescendants().OfType<Avalonia.Controls.MenuItem>().First(item => Equals(item.Header, "_Files"));
            var at = Avalonia.VisualExtensions.TranslatePoint(files, new Avalonia.Point(files.Bounds.Width / 2, files.Bounds.Height / 2), find)!.Value;
            find.MouseDown(at, MouseButton.Left);
            find.MouseUp(at, MouseButton.Left);
            for (int i = 0; i < 50 && !files.IsSubMenuOpen; i++) await Task.Delay(20, ct);
            Assert.True(files.IsSubMenuOpen, "The Files menu did not open.");

            find.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Task.Delay(200, ct);
            Assert.False(files.IsSubMenuOpen);
            Assert.Contains(find, FindWindow.OpenWindows);

            // Out of the menu, Esc closes the window as before (at most one more Esc leaves the menu bar).
            for (int k = 0; k < 3 && FindWindow.OpenWindows.Contains(find); k++)
            {
                find.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                for (int i = 0; i < 25 && FindWindow.OpenWindows.Contains(find); i++) await Task.Delay(20, ct);
            }
            Assert.DoesNotContain(find, FindWindow.OpenWindows);
        }
        finally
        {
            foreach (var w in FindWindow.OpenWindows.ToList()) w.Close();
            AccessibilityTests.Close(services, window, root);
        }
    }
}
