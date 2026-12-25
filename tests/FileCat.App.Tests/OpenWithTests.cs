using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Platform;

namespace FileCat.App.Tests;

public sealed class OpenWithTests
{
    private static readonly FileIdentity Identity = new(7, "fixture");

    [AvaloniaFact]
    public async Task The_context_menu_uses_the_invoked_local_row()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var tab = vm.ActiveTab!;
            var listing = tab.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.FocusName("a.txt"));
            int clicked = listing.FindStoreIndex("b.txt");
            var target = MainViewModel.OpenWithTarget(tab, clicked);
            Assert.Equal("b.txt", target?.Name);
            Assert.Equal(Path.Join(root, "files", "b.txt"), target?.FileSystemPath);
            Assert.Equal("a.txt", MainViewModel.OpenWithTarget(tab)?.Name);
            Assert.Null(MainViewModel.OpenWithTarget(tab, int.MaxValue));

            var item = ContextMenuFactory.OpenWithItem(vm, target);
            bool supported = (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && !services.Shell.IsElevated;
            Assert.Equal(supported, item is not null);
            var menu = ContextMenuFactory.Build(vm);
            Assert.Equal(supported, menu.Items.OfType<MenuItem>().Any(command => Equals(command.Header, "Open with…")));
            if (item is not null && !OperatingSystem.IsWindows())
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "b.txt"));
                Click(window, "Cancel");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task The_chooser_returns_the_selected_app_identity_and_supports_other_installed_apps()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var lookup = new TaskCompletionSource<FileApplicationChoices>(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = OpenWithDialog.ChooseAsync(vm.Dialogs, null, "owned file.txt", () => lookup.Task);
            Assert.False(FindButton(window, "Open").IsEnabled);
            lookup.SetResult(new(Identity, [new("default.desktop", "Editor", true)], [new("other.desktop", "Editor")]));
            await Until(() => FindButton(window, "Open").IsEnabled);

            await Until(() => window.GetVisualDescendants().OfType<CheckBox>()
                .Any(box => Equals(box.Content, "Show other installed apps")));
            var showOther = window.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Show other installed apps"));
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationProperties.GetName(box) == "Applications");
            showOther.IsChecked = true;
            await Until(() => list.Items.Count == 2);
            list.SelectedIndex = 1;
            Click(window, "Open");
            Assert.Equal(new OpenWithDialog.Choice(Identity, "other.desktop"), await result);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task The_chooser_can_be_cancelled_before_lookup_finishes()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var lookup = new TaskCompletionSource<FileApplicationChoices>(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = OpenWithDialog.ChooseAsync(vm.Dialogs, null, "owned file.txt", () => lookup.Task);
            Click(window, "Cancel");
            Assert.Null(await result);
            lookup.SetResult(new(Identity, [new("late.desktop", "A late app")], []));
            Assert.False(vm.Dialogs.IsOpen);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static Button FindButton(Window window, string name) => window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, name));
    private static void Click(Window window, string name) => FindButton(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Until(Func<bool> ready)
    {
        for (int i = 0; i < 200 && !ready(); i++) await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.True(ready());
    }
}
