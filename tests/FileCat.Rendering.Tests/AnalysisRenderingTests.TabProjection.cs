using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-21: a tab shown again keeps its projection (switching tabs re-projected the whole analysis), and the comparison
// inspector reads its measurement bases off the UI thread.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task SwitchingTabsKeepsEachTabsProjection()
    {
        using var styles = new ProductStyles();
        using var first = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await first.RebuildAsync(true);
        using var second = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await second.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(first); window.AddSession(second); window.Show(); Frame(window);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            var firstTree = first.Tree; var secondTree = second.Tree;
            Assert.NotNull(firstTree); Assert.NotNull(secondTree);
            for (int round = 0; round < 3; round++)
            {
                tabs.SelectedIndex = 0; Frame(window); Frame(window);
                tabs.SelectedIndex = 1; Frame(window); Frame(window);
            }
            await Task.Delay(100); Frame(window);
            Assert.Same(firstTree, first.Tree); Assert.Same(secondTree, second.Tree);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task ComparisonBasesAreReadOffTheUiThread()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture();
        using var previous = new DiskSpaceViewModel(fixture.Services, ImportedFixture()); await previous.RebuildAsync(true); await previous.SaveNewAsync("bases.fcdsa");
        var s = Fixture(); s = s with { Objects = s.Objects.SetItem(0, s.Objects[0] with { LogicalLength = AnalysisMeasurement.Known(131072) }) };
        using var current = new DiskSpaceViewModel(fixture.Services, ImportedFixture(s)) { Metric = AnalysisMetric.OnDisk }; await current.RebuildAsync(true);
        using var comparison = await CompareStructurallyAsync(current, "bases.fcdsa");
        var row = comparison.Comparison!.Rows.First(entry => entry.Previous is not null && entry.Current is not null);
        var read = await comparison.ComparisonBasesAsync(row.Previous, row.Current);
        Assert.Equal(comparison.ComparisonBases(true, row.Previous), read.Previous);
        Assert.Equal(comparison.ComparisonBases(false, row.Current), read.Current);
    }
}
