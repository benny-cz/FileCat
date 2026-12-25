using Avalonia.Headless.XUnit;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-18: closing the last tab by its own button closes the window, as the close key does, instead of leaving it empty.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ClosingTheLastTabByItsButtonClosesTheWindow()
    {
        using var styles = new ProductStyles();
        using var first = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await first.RebuildAsync(true);
        using var second = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await second.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(first); window.AddSession(second); window.Show(); Frame(window);
            // Another tab is left: the window stays.
            Click(window, "Close analysis"); Frame(window);
            Assert.Equal(1, window.SessionCount); Assert.True(window.IsVisible);
            // The last one takes the window with it.
            Click(window, "Close analysis");
            await Until(() => !window.IsVisible);
            Assert.Equal(0, window.SessionCount);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
