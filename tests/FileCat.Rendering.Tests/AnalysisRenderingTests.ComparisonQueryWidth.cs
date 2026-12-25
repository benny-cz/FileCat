using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-16: the comparison query box stretches to the width it has, so it fits a window at its 360 px minimum.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheComparisonQueryFitsTheNarrowestWindowAndStretchesInAWideOne()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var source = new DiskSpaceViewModel(fixture.Services, ImportedFixture()) { Metric = AnalysisMetric.FileSize };
        await source.RebuildAsync(true); await source.SaveNewAsync("width.fcdsa");
        using var comparison = await source.CompareSavedAsync("width.fcdsa");
        var window = new DiskSpaceWindow { Width = 360, Height = 600 };
        try
        {
            window.AddSession(comparison); window.Show(); Frame(window);
            window.GetVisualDescendants().OfType<Expander>().Single(expander => AutomationLabel(expander) == "Comparison query and ranking controls").IsExpanded = true;
            Frame(window); Frame(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Comparison query");
            double right = query.TranslatePoint(new Avalonia.Point(query.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= window.ClientSize.Width + 0.5, $"The query ends at {right} in a {window.ClientSize.Width} px window.");
            Assert.True(query.Bounds.Width >= 180, $"The query is {query.Bounds.Width} px.");
            window.Width = 1180; Frame(window); Frame(window);
            Assert.True(query.Bounds.Width > 310, $"The query is {query.Bounds.Width} px in a wide window.");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
