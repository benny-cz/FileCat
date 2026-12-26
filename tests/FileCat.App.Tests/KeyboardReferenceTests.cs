using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;

namespace FileCat.App.Tests;

public sealed class KeyboardReferenceTests
{
    [AvaloniaFact]
    public async Task Remap_only_reference_selects_a_shortcut_without_running_a_command()
    {
        var host = new Grid();
        var window = new Window { Width = 1000, Height = 750, Content = host };
        window.Show();
        try
        {
            var dialogs = new OverlayDialogService(host, () => null);
            var task = dialogs.KeyboardReferenceAsync([
                new KeyboardHelpEntry("file.copy", "Copy", CommandCategory.File, "F5", null),
            ], remapOnly: true);
            // The overlay attaches its parts over a few layout passes (the search box sits in a templated part); under parallel
            // test load that takes longer than a fixed delay, so wait for both parts the test uses.
            var attached = System.Diagnostics.Stopwatch.StartNew();
            while (!(host.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Run command")) &&
                     host.GetVisualDescendants().OfType<TextBox>().Any(x => x.PlaceholderText == "Find the command to remap")) &&
                   attached.Elapsed < TimeSpan.FromSeconds(15))
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            var run = host.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Run command"));
            Assert.False(run.IsVisible);
            var search = host.GetVisualDescendants().OfType<TextBox>().Single(x => x.PlaceholderText == "Find the command to remap");
            Assert.True(search.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(new KeyboardReferenceChoice("file.copy", ChangeShortcut: true), await task);
            Assert.False(dialogs.IsOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Search_filters_commands_and_enter_runs_selected_command()
    {
        var host = new Grid();
        var window = new Window { Width = 1000, Height = 750, Content = host };
        window.Show();
        try
        {
            var dialogs = new OverlayDialogService(host, () => null);
            var task = dialogs.KeyboardReferenceAsync([
                new KeyboardHelpEntry("file.copy", "Copy", CommandCategory.File, "F5", null),
                new KeyboardHelpEntry("file.move", "Move", CommandCategory.File, "F6", null),
                new KeyboardHelpEntry("app.settings", "Settings", CommandCategory.Application, null, null, false, "No active workspace"),
            ]);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            var search = host.GetVisualDescendants().OfType<TextBox>().Single(x => x.PlaceholderText == "Search command, shortcut, or command ID");
            var list = host.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.True(search.Focus());
            search.Text = "F6";
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.Single(list.ItemsSource!.Cast<KeyboardHelpEntry>());
            Assert.Null(Avalonia.Automation.AutomationProperties.GetHelpText(host.GetVisualDescendants().OfType<ListBoxItem>().Single()));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(new KeyboardReferenceChoice("file.move", ChangeShortcut: false), await task);
            Assert.False(dialogs.IsOpen);
            var unavailable = dialogs.KeyboardReferenceAsync([
                new KeyboardHelpEntry("app.settings", "Settings", CommandCategory.Application, null, null, false, "No active workspace"),
            ]);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            var disabledRun = host.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Run command"));
            Assert.False(disabledRun.IsEnabled);
            Assert.Contains(host.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("No active workspace", StringComparison.Ordinal) == true);
            // Menus skip disabled commands, so a screen reader hears the reason from the list item itself.
            Assert.Equal("Unavailable: No active workspace",
                Avalonia.Automation.AutomationProperties.GetHelpText(host.GetVisualDescendants().OfType<ListBoxItem>().Single()));
            var secondSearch = host.GetVisualDescendants().OfType<TextBox>().Single(x => x.PlaceholderText == "Search command, shortcut, or command ID");
            secondSearch.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.False(unavailable.IsCompleted);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Null(await unavailable);
        }
        finally { window.Close(); }
    }
}
