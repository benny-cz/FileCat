using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-26: a history entry opens as a tab of the managed Disk usage window.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AHistoryEntryOpensAsATabOfTheManagedWindow()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture();
        await using var source = await NativeNamesFixture.CreateAsync(false); var token = TestContext.Current.CancellationToken;
        await SeedHistoryAsync(profile, source);
        var manager = profile.Services.DiskSpace;
        using var ui = new HistoryDialogFixture();
        try
        {
            var browser = AnalysisHistoryBrowser.ShowAsync(profile.Services, ui.Dialogs, token);
            await Until(() => ui.Window.GetVisualDescendants().OfType<ListBox>().Any(list => AutomationLabel(list) == "Rolling history entries"));
            ui.Window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Rolling history entries").SelectedIndex = 0; Frame(ui.Window);
            ui.Click("Open observations");
            await Until(() => manager.Window is { SessionCount: 1 });
            var window = manager.Window!; Frame(window);
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<ListBox>().Any(list => AutomationLabel(list) == "Indexed analysis entries"); });
            await Until(() => ui.Window.GetVisualDescendants().OfType<Button>().Any(button => button.Content as string == "Refresh"));
            ui.Click("Close"); await browser.WaitAsync(TimeSpan.FromSeconds(10), token);

            // Its marks count when FileCat asks before exiting.
            Assert.False(manager.HasTemporaryWork);
            var list = IndexedList(window);
            await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(); });
            list.SelectedItem = list.Items.OfType<AnalysisHierarchyRow>().First(); Frame(window);
            await Until(() => { Frame(window); return FindAnalysisButton(window, "Toggle focused mark")?.IsEnabled == true; });
            Click(window, "Toggle focused mark"); await Until(() => IndexedSelectionCount(window, 1, 0));
            Assert.True(manager.HasTemporaryWork);

            // New analysis adds a tab beside it.
            Click(window, "New analysis"); await Until(() => window.SessionCount == 2);
        }
        finally
        {
            if (manager.Window is { } managed) { managed.ForceClose(); await managed.WaitForIndexedCloseAsync(); }
        }
    }
}
