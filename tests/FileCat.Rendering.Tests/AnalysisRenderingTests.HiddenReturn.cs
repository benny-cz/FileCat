using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// L-19: Disk usage on a hidden window never ignores the panel's folder: it comes back on the tab that scanned that folder,
// or with a new tab for it.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AHiddenWindowComesBackOnThePanelFoldersTabOrWithANewOne()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture();
        string first = Directory.CreateDirectory(Path.Combine(profile.Root, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(profile.Root, "second")).FullName;
        File.WriteAllText(Path.Combine(first, "kept.txt"), "kept");
        var manager = profile.Services.DiskSpace;
        manager.OpenFromTools([first], null, startAtOnce: true);
        var window = manager.Window!;
        try
        {
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            await Until(() => { Frame(window); return window.HasTemporaryWork && window.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text?.Contains("Finished", StringComparison.Ordinal) == true); }, timeout: TimeSpan.FromSeconds(25));
            // The folder's own scan is the tab it comes back on.
            window.Hide();
            Assert.False(window.IsVisible);
            Assert.True(window.SelectSessionOf([first]), "The scanned tab does not show " + first);
            manager.OpenFromTools([first], null, startAtOnce: true);
            Assert.True(window.IsVisible); Assert.Same(window, manager.Window);
            Assert.Equal(1, window.SessionCount);
            // Another folder gets a tab of its own, beside the earlier one.
            window.Hide();
            manager.OpenFromTools([second], null, startAtOnce: false);
            Frame(window);
            Assert.True(window.IsVisible); Assert.Equal(2, window.SessionCount); Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(new[] { second }, DiskSpaceEntryRoots(window));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
