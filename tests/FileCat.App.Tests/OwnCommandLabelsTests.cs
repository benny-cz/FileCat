using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>A person's own titles and key-bar labels, from <c>lang/&lt;culture&gt;.json</c> in the settings folder.</summary>
public sealed class OwnCommandLabelsTests
{
    [AvaloniaFact]
    public Task Own_labels_stand_in_the_menus_and_on_the_key_bar() => WithLabels(isElevated: false, async (vm, window) =>
    {
        var key = vm.KeyBar[4];
        Assert.Equal(("Kopie", "Kopírovat_vše", CommandIds.Copy), (key.Label, key.Title, key.CommandId));
        Assert.StartsWith("F5: Kopírovat_vše", key.Tip, StringComparison.Ordinal);

        // A menu reads a single underscore as the mark of an access key, so the person's own is written twice there.
        var file = window.MainMenu.Items.OfType<MenuItem>().First();
        Assert.Equal("Kopírovat__vše", Item(file, CommandIds.Copy).Header);
        Assert.Equal(vm.Services.Commands.Get(CommandIds.Move)!.Title.ToString(), Item(file, CommandIds.Move).Header);

        // The search shows the person's title and finds the command by FileCat's too.
        var commands = vm.CommandSearchEntries();
        Assert.Equal(("Kopírovat_vše", CommandIds.Copy), (CommandSearch.Rank("kopírovat", commands, [])[0].Title, CommandSearch.Rank("kopírovat", commands, [])[0].Id));
        Assert.Contains(CommandSearch.Rank("copy", commands, []), entry => entry.Id == CommandIds.Copy);

        // An item that is added beside a command finds its place by the title that stands there.
        var listing = vm.ActiveTab!.Listing;
        for (int i = 0; i < 250 && listing.State != ListingState.Complete; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        listing.SetFocus(1);
        string?[] menu = [.. ContextMenuFactory.Build(vm, invokedAnalysisRoot: vm.ActiveTab.Location!.Path).ItemsSource!.OfType<MenuItem>().Select(item => item.Header as string)];
        Assert.Contains("Kopírovat__vše", menu);
        int added = Array.IndexOf(menu, MainViewModel.AnalyzeDiskSpaceTitle);
        Assert.Equal((true, "Vlastnosti__položky"), (added >= 0, menu[added + 1]));
    });

    /// <summary>What an ordinary account can write does not word the commands of an administrator's window.</summary>
    [AvaloniaFact]
    public Task An_elevated_window_shows_the_built_in_labels() => WithLabels(isElevated: true, (vm, _) =>
    {
        var builtIn = CommandRegistry.CreateDefault().Get(CommandIds.Copy)!;
        Assert.Equal((builtIn.Title.ToString(), builtIn.KeyBarLabel!.ToString()), (vm.Services.Commands.Get(CommandIds.Copy)!.ShownTitle.ToString(), vm.KeyBar[4].Label));
        return Task.CompletedTask;
    });

    private static MenuItem Item(MenuItem menu, string command) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, command));

    private static async Task WithLabels(bool isElevated, Func<MainViewModel, MainWindow, Task> check)
    {
        string state = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        var before = CultureInfo.CurrentUICulture;
        using var authority = ProcessAuthority.Assume(isElevated);
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: state);
            string folder = Directory.CreateDirectory(Path.Combine(paths.SettingsDirectory, CommandLabelFile.FolderName)).FullName;
            File.WriteAllText(Path.Combine(folder, "cs.json"),
                """{ "file.copy": "Kopírovat_vše", "file.copy#bar": "Kopie", "file.properties": "Vlastnosti_položky" }""");
            CultureInfo.CurrentUICulture = new CultureInfo("cs-CZ");
            var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: paths);
            try { await check(vm, window); }
            finally { AccessibilityTests.Close(services, window, root); }
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
            try { Directory.Delete(state, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
