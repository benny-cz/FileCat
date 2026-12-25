using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>FileCat's Flatpak: what works there without the system's programs and accounts, and the reason for what does not.</summary>
public sealed class FlatpakAppTests
{
    private static readonly string[] Off =
    [
        CommandIds.OpenTerminal, CommandIds.CommandLineFocus, CommandIds.CommandHistory, CommandIds.InsertName, CommandIds.InsertPath,
        CommandIds.ApplyCommand, CommandIds.UserMenu, CommandIds.Edit, CommandIds.EditNew, CommandIds.PermissionsOwnership,
    ];

    [AvaloniaFact]
    public async Task What_needs_the_system_is_off_with_the_reason_everywhere_it_is_offered()
    {
        using var sandbox = FlatpakSandbox.Assume(true);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var listing = vm.ActiveTab!.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.FocusName("a.txt"));
            var search = vm.CommandSearchEntries().ToDictionary(entry => entry.Id);
            foreach (string id in Off)
            {
                var availability = vm.GetAvailability(id);
                Assert.False(availability.Enabled, id);
                Assert.Contains("FileCat's Flatpak", availability.Reason);
                Assert.Equal(availability.Reason, search[id].Reason);
            }
            foreach (string id in new[] { CommandIds.Open, CommandIds.View, CommandIds.Copy, CommandIds.Rename, CommandIds.MakeDirectory, CommandIds.FindDeleted, CommandIds.Reveal })
                Assert.True(vm.GetAvailability(id).Enabled, id);

            // No empty command line: it could run nothing.
            Assert.True(services.Settings.ShowCommandLine);
            Assert.False(vm.ShowCommandLine);
            vm.RefreshAppearance();
            Assert.False(vm.ShowCommandLine);

            // The folder's own menu asks for no command's availability, so it has the reasons itself.
            var menu = ContextMenuFactory.BuildBackground(vm, vm.Workspace.ActivePanel!, vm.ActiveTab!, vm.ActiveTab!.Location!);
            foreach (string id in new[] { CommandIds.OpenTerminal, CommandIds.PermissionsOwnership })
            {
                var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, services.Commands.Get(id)!.ShownTitle.ToString()));
                Assert.False(item.IsEnabled);
                Assert.Equal(vm.GetAvailability(id).Reason, AutomationProperties.GetHelpText(item));
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Every_other_package_keeps_these_commands()
    {
        Assert.All(Off, id => Assert.Null(MainViewModel.NotInFlatpak(id)));
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try { Assert.True(vm.ShowCommandLine); }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Settings_say_why_the_command_line_cannot_be_shown()
    {
        using var sandbox = FlatpakSandbox.Assume(true);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var showing = SettingsDialog.ShowAsync(vm);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var box = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "Show the command line");
            Assert.False(box.IsEnabled);
            Assert.Contains("FileCat's Flatpak", AutomationProperties.GetHelpText(box));
            Click(window, "Cancel");
            await showing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task The_desktop_asks_which_program_opens_a_file_and_a_refusal_is_shown()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Windows has its own chooser.");
        var shell = new PortalShell();
        var (services, vm, window, root) = Open(shell);
        try
        {
            var tab = vm.ActiveTab!;
            await Until(() => tab.Listing.State == ListingState.Complete && tab.Listing.FocusName("a.txt"));
            Assert.True(vm.SupportsOpenWith);
            await vm.OpenWithAsync(MainViewModel.OpenWithTarget(tab));
            Assert.Equal([Path.Join(root, "files", "a.txt")], shell.Asked);
            Assert.False(vm.Dialogs.IsOpen);

            shell.Fail("Could not open \"a.txt\": This desktop has no portal for it.");
            await Until(() => vm.Notification?.Contains("no portal", StringComparison.Ordinal) == true);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_newer_release_names_the_Flatpaks_own_update()
    {
        const string url = "https://www.filecat.eu/releases/9.9.9/";
        foreach (bool flatpak in new[] { true, false })
        {
            using var sandbox = FlatpakSandbox.Assume(flatpak);
            var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
            try
            {
                var showing = vm.ShowAvailableUpdateAsync(new UpdateCheck.Result(true, "1.2.0", "9.9.9", url, null), url);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var card = Assert.Single(window.GetVisualDescendants().OfType<DialogCard>());
                Assert.Equal(flatpak, card.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.Text?.Contains("flatpak update eu.filecat.FileCat", StringComparison.Ordinal) == true));
                Click(window, "Not now");
                await showing;
            }
            finally { AccessibilityTests.Close(services, window, root); }
        }
    }

    [AvaloniaFact]
    public async Task Recovery_offers_disk_images_but_no_drives()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Windows lists its drives another way.");
        using var sandbox = FlatpakSandbox.Assume(true);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            await Until(() => vm.ActiveTab!.Listing.State == ListingState.Complete);
            vm.Execute(CommandIds.FindDeleted);
            await Until(() => vm.Dialogs.IsOpen);
            window.UpdateLayout();
            var list = window.GetVisualDescendants().OfType<DialogCard>().Single().GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(1, list.ItemCount);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.Contains("FileCat's Flatpak cannot read drives and disks", StringComparison.Ordinal) == true);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Times_can_be_changed_and_permissions_say_why_not()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Windows has attributes instead.");
        using var sandbox = FlatpakSandbox.Assume(true);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var listing = vm.ActiveTab!.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.FocusName("a.txt"));
            vm.Execute(CommandIds.Attributes);
            await Until(() => vm.Dialogs.IsOpen);
            window.UpdateLayout();
            var card = window.GetVisualDescendants().OfType<DialogCard>().Single();
            Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.Contains("Permissions cannot be changed in FileCat's Flatpak", StringComparison.Ordinal) == true);
            Assert.False(card.GetVisualDescendants().OfType<UnixPermissionModeEditor>().Single().IsEnabled);
            Assert.True(card.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Modified").IsEffectivelyEnabled);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static (AppServices Services, MainViewModel Vm, MainWindow Window, string Root) Open(IShellServices shell)
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        string files = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
        File.WriteAllText(Path.Combine(files, "a.txt"), "alpha");
        var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root), null);
        services.Shell = shell; // before the window's model, which listens to it
        var vm = new MainViewModel(services);
        var window = new MainWindow(vm, null) { Width = 1200, Height = 800 };
        vm.Initialize(null);
        foreach (var panel in vm.Workspace.Panels) panel.ActiveTab?.Navigate(Location.FileSystem(files));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (services, vm, window, root);
    }

    private static void Click(Window window, string name) => window.GetVisualDescendants().OfType<Button>()
        .Single(button => Equals(button.Content, name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    private sealed class PortalShell : PortableShellServices
    {
        public List<string> Asked { get; } = [];
        public override event Action<LocalizedText>? RequestFailed;
        public override IFileApplications? FileApplications => null;
        public override bool AsksForProgram => true;
        public override void OpenAsking(string path) => Asked.Add(path);
        public void Fail(string message) => RequestFailed?.Invoke(LocalizedText.Rendered(message));
    }
}
