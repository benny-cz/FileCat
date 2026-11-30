using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Views;
using FileCat.Core.Listing;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class NavigationHiddenTests
{
    [AvaloniaFact]
    public async Task Tilde_opens_local_home_from_key_symbol_or_composed_text_even_during_quick_search()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            string folder = Path.Combine(root, "files");
            string home = FileCat.App.ViewModels.WorkspaceViewModel.DefaultLocation().Path;
            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition());
            }
            await Until(() => tab.Listing.State == ListingState.Complete);
            window.ActiveList!.Focus();
            tab.QuickSearchType("a");
            Assert.True(tab.IsQuickSearchActive);

            // The physical key varies with keyboard layout; the produced ~ is what matters.
            window.KeyPress(Key.OemTilde, RawInputModifiers.Shift, PhysicalKey.Digit1, "~");
            window.KeyTextInput("~");
            await Until(() => tab.Location?.Path == home);
            Assert.False(tab.IsQuickSearchActive);

            tab.Navigate(Location.FileSystem(folder));
            await Until(() => tab.Location?.Path == folder && tab.Listing.State == ListingState.Complete);
            window.ActiveList!.Focus();
            window.KeyTextInput("~"); // Dead-key composition can have no usable key-down symbol.
            await Until(() => tab.Location?.Path == home);

            tab.Navigate(Location.FileSystem(folder));
            await Until(() => tab.Location?.Path == folder);
            vm.View.FocusPathBox();
            window.KeyTextInput("~");
            Assert.Equal(folder, tab.Location?.Path); // A path field retains ordinary text editing.
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Ctrl_period_and_behavior_setting_toggle_hidden_items_in_the_panel()
    {
        string hiddenName = OperatingSystem.IsWindows() ? "secret.txt" : ".secret.txt";
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(prepareFiles: folder =>
        {
            string path = Path.Combine(folder, hiddenName);
            File.WriteAllText(path, "secret");
            if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Hidden);
        });
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition());
            }
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 4);
            window.ActiveList!.Focus();
            window.KeyPress(Key.OemPeriod, RawInputModifiers.Control, PhysicalKey.Digit1, null);
            await Until(() => !services.Settings.ShowHidden && listing.VisibleCount == 3);
            Assert.DoesNotContain(hiddenName, Enumerable.Range(0, listing.VisibleCount).Select(i => listing.GetVisible(i).Name));

            var showing = SettingsDialog.ShowAsync(vm);
            await Until(() => window.GetVisualDescendants().OfType<DialogCard>().Any());
            window.UpdateLayout();
            var card = window.GetVisualDescendants().OfType<DialogCard>().Single();
            var tabs = card.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedIndex = 1; // Behavior
            window.UpdateLayout();
            var hidden = card.GetVisualDescendants().OfType<CheckBox>()
                .Single(box => Equals(box.Content, "Show hidden files and folders"));
            Assert.False(hidden.IsChecked);
            hidden.IsChecked = true;
            card.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await showing.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await Until(() => services.Settings.ShowHidden && listing.VisibleCount == 4);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }
}
