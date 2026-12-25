using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>Toolbar, key bar, and search use the same current command admission.</summary>
public sealed class ToolbarAvailabilityTests
{
    private static Button Button(MainWindow window, string id) => window.GetVisualDescendants().OfType<Button>()
        .Single(b => b.Classes.Contains("toolbar") && Equals(b.Tag, id));

    private static void Matches(MainViewModel vm, MainWindow window, string id)
    {
        Dispatcher.UIThread.RunJobs();
        var button = Button(window, id);
        var availability = vm.GetAvailability(id);
        Assert.Equal(availability.Enabled, button.IsEnabled);
        var palette = vm.CommandSearchEntries().Single(e => e.Id == id);
        Assert.Equal(availability.Enabled, palette.Enabled);
        Assert.Equal(availability.Reason, palette.Reason);
        if (!availability.Enabled)
        {
            string reason = Assert.IsType<LocalizedText>(availability.Reason).ToString();
            Assert.Contains(reason, AutomationProperties.GetHelpText(button));
            var wrapper = Assert.IsType<Border>(button.GetVisualParent());
            Assert.Contains(reason, Assert.IsType<RichTip>(ToolTip.GetTip(wrapper)).Text);
        }
    }

    /// <summary>A tooltip names a key as the menus do. Its stored name ("Back") is for files.</summary>
    [AvaloniaFact]
    public void Tooltips_name_the_keys_as_the_menus_do()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            services.Settings.KeyBindings[CommandIds.Parent] = ["Back"];
            services.ReloadKeymap();
            vm.View.ReloadChrome();
            Dispatcher.UIThread.RunJobs();
            var button = Button(window, CommandIds.Parent);
            string tip = Assert.IsType<RichTip>(ToolTip.GetTip(button)).Text;
            Assert.StartsWith($"{services.Commands.Get(CommandIds.Parent)!.Title} (Backspace)", tip, StringComparison.Ordinal);
            Assert.DoesNotContain("(Back)", tip);
            Assert.Equal(tip, AutomationProperties.GetHelpText(button));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>A description that names a command's key names the one that the person has given it, and the default without a window.</summary>
    [AvaloniaFact]
    public void Descriptions_name_the_key_that_a_command_has_now()
    {
        var description = CommandRegistry.CreateDefault().Get(CommandIds.ChooseTarget)!.Description!;
        Assert.StartsWith("Where F5 and F6 copy and move to", description);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            services.Settings.KeyBindings[CommandIds.Copy] = ["Ctrl+Shift+H"];
            services.ReloadKeymap();
            Assert.StartsWith("Where Ctrl+Shift+H and F6 copy and move to", description);
            Assert.StartsWith("Where Ctrl+Shift+H and F6 copy and move to", vm.CommandSearchEntries().Single(e => e.Id == CommandIds.ChooseTarget).Description);
        }
        finally { AccessibilityTests.Close(services, window, root); }
        Assert.StartsWith("Where F5 and F6 copy and move to", description);
    }

    [AvaloniaFact]
    public async Task Back_and_forward_follow_the_active_tabs_history()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var panel = vm.Workspace.ActivePanel!;
            var first = panel.ActiveTab!;
            Assert.True(first.CanGoBack); // The window opened the test folder from This PC.
            Matches(vm, window, CommandIds.Back);
            first.GoBack();
            for (int i = 0; i < 250 && !first.CanGoForward; i++)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Matches(vm, window, CommandIds.Forward);

            var second = panel.OpenTab(Location.FileSystem(Path.Combine(root, "files")));
            Assert.False(second.CanGoBack);
            Matches(vm, window, CommandIds.Back);
            Assert.False(Button(window, CommandIds.Back).IsEnabled);
            panel.ActiveTab = first;
            Matches(vm, window, CommandIds.Forward);
            Assert.True(Button(window, CommandIds.Forward).IsEnabled);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Item_and_provider_changes_update_toolbar_with_a_discoverable_reason()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            for (int i = 0; i < 250 && !(listing.State == ListingState.Complete && listing.VisibleCount == 3); i++)
                await Task.Delay(20, ct);
            Assert.Equal(ListingState.Complete, listing.State);

            listing.SetFocus(0); // Parent is not a file operation source.
            Dispatcher.UIThread.RunJobs();
            Matches(vm, window, CommandIds.Copy);
            Assert.False(Button(window, CommandIds.Copy).IsEnabled);
            Assert.False(vm.KeyBar[4].IsEnabled);

            listing.SetFocus(1);
            Dispatcher.UIThread.RunJobs();
            Matches(vm, window, CommandIds.Copy);
            Matches(vm, window, CommandIds.Move);
            Matches(vm, window, CommandIds.Delete);
            Assert.True(Button(window, CommandIds.Copy).IsEnabled);
            Assert.True(vm.KeyBar[4].IsEnabled);

            vm.ActiveTab.Navigate(new Location(Schemes.Computer, string.Empty));
            for (int i = 0; i < 250 && !(listing.State == ListingState.Complete && listing.VisibleCount > 0); i++)
                await Task.Delay(20, ct);
            Assert.Equal(ListingState.Complete, listing.State);
            listing.SetFocus(0);
            Dispatcher.UIThread.RunJobs();
            Matches(vm, window, CommandIds.Delete);
            Assert.False(Button(window, CommandIds.Delete).IsEnabled);
            Assert.False(vm.KeyBar[7].IsEnabled);
            Assert.Contains("Drives are not deleted", vm.GetAvailability(CommandIds.Delete).Reason);
            await vm.ExecuteAsync(CommandIds.Delete); // Admission is checked again when a stale command is invoked.
            Assert.Contains("Drives are not deleted", vm.Notification);
            Assert.True(File.Exists(Path.Combine(root, "files", "a.txt")));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }
}
