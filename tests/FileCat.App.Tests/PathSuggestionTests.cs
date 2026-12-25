using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;

namespace FileCat.App.Tests;

/// <summary>Typing a path in a panel's location box suggests the folders that complete it.</summary>
public sealed class PathSuggestionTests
{
    [Fact]
    public void Folders_starting_with_the_typed_name_are_suggested()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-suggest", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (var name in new[] { "alpha", "Alpine", "beta" }) Directory.CreateDirectory(Path.Combine(root, name));
            var hidden = Directory.CreateDirectory(Path.Combine(root, ".hidden"));
            if (OperatingSystem.IsWindows()) hidden.Attributes |= FileAttributes.Hidden;
            File.WriteAllText(Path.Combine(root, "alps.txt"), "a file, not a folder");
            var ct = TestContext.Current.CancellationToken;
            string sep = Path.DirectorySeparatorChar.ToString();

            Assert.Equal([Path.Join(root, "alpha"), Path.Join(root, "Alpine")], PathSuggestions.For(root + sep + "al", includeHidden: false, ct));
            Assert.Equal([Path.Join(root, "alpha"), Path.Join(root, "Alpine"), Path.Join(root, "beta")], PathSuggestions.For(root + sep, includeHidden: false, ct));
            Assert.Contains(Path.Join(root, ".hidden"), PathSuggestions.For(root + sep, includeHidden: true, ct));
            Assert.Empty(PathSuggestions.For(root + sep + "zz", includeHidden: false, ct));
            Assert.Empty(PathSuggestions.For(Path.Join(root, "missing", "al"), includeHidden: false, ct));
            Assert.Empty(PathSuggestions.For("relative" + sep + "al", includeHidden: false, ct));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>The copy dialog checks a typed destination as you type, except on the network, where that can take long.</summary>
    [Fact]
    public void Network_paths_are_told_apart_from_local_ones()
    {
        Assert.True(OperationDialogs.IsNetworkPath(@"\\server\share\folder"));
        Assert.True(OperationDialogs.IsNetworkPath("//server/share"));
        Assert.False(OperationDialogs.IsNetworkPath(Path.GetTempPath()));
    }

    /// <summary>F5's destination box suggests folders too; choosing one fills it in and does not start the copy.</summary>
    [AvaloniaFact]
    public async Task The_copy_destination_suggests_folders_and_choosing_one_only_fills_it_in()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string files = Path.Combine(root, "files");
            Directory.CreateDirectory(Path.Combine(files, "alpha"));
            var listing = vm.ActiveTab!.Listing;
            for (int i = 0; i < 250 && !(listing.State == Core.Listing.ListingState.Complete && listing.VisibleCount == 4); i++) await Task.Delay(20, ct);
            Assert.True(listing.FocusName("a.txt"));
            vm.Execute(Core.Commands.CommandIds.Copy);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !dialogs.IsOpen; i++) await Task.Delay(20, ct);
            window.UpdateLayout(); // Realize the modal's scrollable body before querying the destination.
            var dest = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Destination");
            for (int i = 0; i < 100 && !dest.IsFocused; i++) await Task.Delay(20, ct);
            Assert.True(dest.IsFocused);

            dest.Text = Path.Combine(files, "al");
            var popup = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(p => p.PlacementTarget == dest);
            for (int i = 0; i < 250 && !popup.IsOpen; i++) await Task.Delay(20, ct);
            Assert.True(popup.IsOpen);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(Path.Combine(files, "alpha"), dest.Text);
            Assert.True(dialogs.IsOpen); // Enter chose the folder; a second Enter starts
            Assert.Empty(services.Jobs.Jobs);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            for (int i = 0; i < 250 && dialogs.IsOpen; i++) await Task.Delay(20, ct);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    /// <summary>
    /// GUI audit 2026-12-17: choosing the source panel in F5 filled the box and then opened its subfolders as suggestions
    /// over the choices; Tab, which completes while the list is shown, replaced the chosen folder with its first
    /// subfolder and enabled Copy. A chosen or recalled folder is not typed text, and in a destination Tab after a
    /// complete folder moves on.
    /// </summary>
    [AvaloniaFact]
    public async Task A_chosen_panel_destination_opens_no_suggestions_and_Tab_keeps_it()
    {
        Assert.SkipUnless(DesktopReleaseFeatures.DestinationPanelReview, "Use an H staging build.");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string files = Path.Combine(root, "files");
            Directory.CreateDirectory(Path.Combine(files, "sub"));
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            Directory.CreateDirectory(Path.Combine(other, "inner"));
            string recalled = Directory.CreateDirectory(Path.Combine(root, "recalled")).FullName;
            Directory.CreateDirectory(Path.Combine(recalled, "older"));
            AppServices.RememberText(services.History.CopyDestinations, recalled + Path.DirectorySeparatorChar);
            var source = vm.Workspace.Panels[0];
            var targetPanel = vm.Workspace.Panels[1];
            targetPanel.ActiveTab!.Navigate(Core.Resources.Location.FileSystem(target));
            vm.Workspace.SetTarget(source, targetPanel);
            vm.Workspace.Activate(source);
            var listing = source.ActiveTab!.Listing;
            for (int i = 0; i < 250 && !(listing.State == Core.Listing.ListingState.Complete && listing.FocusName("a.txt")); i++) await Task.Delay(20, ct);
            Assert.True(listing.FocusName("a.txt"));
            var operation = vm.ExecuteAsync(Core.Commands.CommandIds.Copy);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !dialogs.IsOpen; i++) await Task.Delay(20, ct);
            window.UpdateLayout();
            var dest = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Destination");
            var popup = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(p => p.PlacementTarget == dest);
            var sourceChoice = window.GetVisualDescendants().OfType<Button>().Single(b =>
                AutomationProperties.GetName(b)?.StartsWith($"Source panel {source.Number}  ", StringComparison.Ordinal) == true);

            // The access key (Alt+1 for panel 1) chooses it and leaves the keyboard in the field, not on the dialog.
            Assert.InRange(source.Number, 1, 9);
            var digit = (Key)((int)Key.D0 + source.Number);
            var physical = (PhysicalKey)((int)PhysicalKey.Digit0 + source.Number);
            string digitText = source.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            window.KeyPress(digit, RawInputModifiers.Alt, physical, digitText);
            window.KeyRelease(digit, RawInputModifiers.Alt, physical, digitText);
            window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
            string chosen = files + Path.DirectorySeparatorChar;
            for (int i = 0; i < 50 && !dest.IsFocused; i++) await Task.Delay(20, ct);
            Assert.Equal(chosen, dest.Text);
            Assert.True(dest.IsFocused, "After Alt+digit the keyboard is on " + window.FocusManager?.GetFocusedElement());

            // Typed text gets suggestions; choosing the panel again puts its folder back with none open over the choices.
            string typed = other + Path.DirectorySeparatorChar;
            dest.Text = typed;
            for (int i = 0; i < 250 && !popup.IsOpen; i++) await Task.Delay(20, ct);
            Assert.True(popup.IsOpen);
            sourceChoice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(chosen, dest.Text);
            Assert.True(dest.IsFocused);
            await Task.Delay(600, ct); // longer than the suggestion debounce and a local folder lookup
            Assert.False(popup.IsOpen, "A chosen panel folder opened suggestions.");
            Assert.Equal(PanelDestinationChoices.SelectedHelp, AutomationProperties.GetHelpText(sourceChoice));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(chosen, dest.Text);
            Assert.False(dest.IsFocused);

            // A destination recalled from history (Up) is placed the same way.
            dest.Focus();
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Assert.Equal(recalled + Path.DirectorySeparatorChar, dest.Text);
            await Task.Delay(600, ct);
            Assert.False(popup.IsOpen, "A recalled destination opened suggestions.");

            // After a complete typed folder Tab moves on instead of taking its subfolder.
            dest.Text = typed;
            for (int i = 0; i < 250 && !popup.IsOpen; i++) await Task.Delay(20, ct);
            Assert.True(popup.IsOpen);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(typed, dest.Text);
            Assert.False(popup.IsOpen);
            Assert.False(dest.IsFocused);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await operation.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Empty(services.Jobs.Jobs);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(files, "sub")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(other, "inner")));
        }
        finally
        {
            ((OverlayDialogService)vm.Dialogs).CancelAll();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Typing_a_path_suggests_its_folders_Tab_completes_and_Enter_goes()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string files = Path.Combine(root, "files");
            Directory.CreateDirectory(Path.Combine(files, "alpha", "inner"));
            Directory.CreateDirectory(Path.Combine(files, "alpine"));
            var panel = vm.Workspace.Panels[0];
            vm.Workspace.Activate(panel);
            var view = window.GetVisualDescendants().OfType<PanelView>().First(v => ReferenceEquals(v.DataContext, panel));
            var box = view.GetVisualDescendants().OfType<TextBox>().First(t => AutomationProperties.GetName(t) == "Location");
            // The window puts the keyboard in the active list when it opens; then the location box takes it.
            for (int i = 0; i < 250 && window.FocusManager?.GetFocusedElement() is not FileCat.App.Controls.FileListControl; i++) await Task.Delay(20, ct);
            await Task.Delay(100, ct);
            view.FocusPathBox();
            for (int i = 0; i < 100 && !box.IsFocused; i++) await Task.Delay(20, ct);
            Assert.True(box.IsFocused);

            box.Text = Path.Combine(files, "al");
            for (int i = 0; i < 250 && view.PathSuggestionsShown.Count != 2; i++) await Task.Delay(20, ct);
            Assert.Equal([Path.Combine(files, "alpha"), Path.Combine(files, "alpine")], view.PathSuggestionsShown);

            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); // the first: alpha
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(Path.Combine(files, "alpha") + Path.DirectorySeparatorChar, box.Text);
            Assert.True(box.IsFocused); // Tab completed instead of leaving the box
            for (int i = 0; i < 250 && view.PathSuggestionsShown.Count != 1; i++) await Task.Delay(20, ct);
            Assert.Equal([Path.Combine(files, "alpha", "inner")], view.PathSuggestionsShown);

            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            for (int i = 0; i < 250 && panel.ActiveTab?.Location?.Path != Path.Combine(files, "alpha", "inner"); i++) await Task.Delay(20, ct);
            Assert.Equal(Path.Combine(files, "alpha", "inner"), panel.ActiveTab?.Location?.Path);
            Assert.Empty(view.PathSuggestionsShown);

            // A click on a suggestion chooses it too (the press leaves the keyboard in the box, so the list stays open).
            view.FocusPathBox();
            for (int i = 0; i < 100 && !box.IsFocused; i++) await Task.Delay(20, ct);
            box.Text = Path.Combine(files, "alp");
            for (int i = 0; i < 250 && view.PathSuggestionsShown.Count != 2; i++) await Task.Delay(20, ct);
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Folder suggestions" && l.IsEffectivelyVisible);
            for (int i = 0; i < 100 && list.ContainerFromIndex(1) is not ListBoxItem { Bounds.Height: > 0 }; i++) await Task.Delay(20, ct);
            var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1)); // alpine
            Avalonia.Point Center() => item.TranslatePoint(new Avalonia.Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            // The popup settles under the box first.
            var point = Center();
            for (int i = 0; i < 50; i++)
            {
                await Task.Delay(20, ct);
                if (Center() == point) break;
                point = Center();
            }
            window.MouseDown(point, MouseButton.Left);
            Assert.True(box.IsFocused);
            window.MouseUp(point, MouseButton.Left);
            for (int i = 0; i < 250 && panel.ActiveTab?.Location?.Path != Path.Combine(files, "alpine"); i++) await Task.Delay(20, ct);
            Assert.Equal(Path.Combine(files, "alpine"), panel.ActiveTab?.Location?.Path);

            // Tab after a complete folder goes on into its first subfolder: a location box drills down (only a
            // transfer's destination keeps a complete folder and lets Tab move on).
            view.FocusPathBox();
            for (int i = 0; i < 100 && !box.IsFocused; i++) await Task.Delay(20, ct);
            box.Text = Path.Combine(files, "alpha") + Path.DirectorySeparatorChar;
            for (int i = 0; i < 250 && view.PathSuggestionsShown.Count != 1; i++) await Task.Delay(20, ct);
            Assert.Equal([Path.Combine(files, "alpha", "inner")], view.PathSuggestionsShown);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(Path.Combine(files, "alpha", "inner") + Path.DirectorySeparatorChar, box.Text);
            Assert.True(box.IsFocused);
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }
}
