using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-10: one formatter for amounts: comparison rows and totals read in the charts' units, with the exact bytes in their tooltips.
public sealed partial class AnalysisRenderingTests
{
    [Fact]
    public void AmountsReadInTheChartsUnitsAndExactBytesInWords()
    {
        Assert.Equal(DiskSpaceViewModel.Bytes(1536), DiskSpaceViewModel.Amount(1536, AnalysisMetric.FileSize));
        Assert.Equal(DiskSpaceViewModel.Bytes(1536), DiskSpaceViewModel.Amount(1536, AnalysisMetric.OnDisk));
        Assert.Equal("1 path", DiskSpaceViewModel.Amount(1, AnalysisMetric.Files));
        Assert.Equal(12345.ToString("N0", CultureInfo.CurrentCulture) + " paths", DiskSpaceViewModel.ExactAmount(12345, AnalysisMetric.Files));
        Assert.Equal(1234567.ToString("N0", CultureInfo.CurrentCulture) + " bytes", DiskSpaceViewModel.ExactAmount(1234567, AnalysisMetric.OnDisk));
        Assert.Equal("1 byte", DiskSpaceViewModel.ExactBytes(1));
    }

    [AvaloniaFact]
    public async Task ComparisonRowsAndTotalsReadInTheChartsUnitsWithExactBytesInTheirTooltips()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        var old = Fixture(); old = old with { Roots = [old.Roots[0] with { CanonicalLocator = "/previous", SourceIdentity = "previous-source" }] };
        using var previous = new DiskSpaceViewModel(fixture.Services, ImportedFixture(old)) { Metric = AnalysisMetric.FileSize };
        await previous.RebuildAsync(true); await previous.SaveNewAsync("units.fcdsa");
        // The current revision's source.cs grew from 64 KiB to 128 KiB; the locations are paired explicitly.
        var grown = Fixture(); grown = grown with { Roots = [grown.Roots[0] with { CanonicalLocator = "/current", SourceIdentity = "current-source" }],
            Objects = grown.Objects.SetItem(0, grown.Objects[0] with { LogicalLength = AnalysisMeasurement.Known(131072) }) };
        using var current = new DiskSpaceViewModel(fixture.Services, ImportedFixture(grown)) { Metric = AnalysisMetric.FileSize };
        await current.RebuildAsync(true);
        using var captured = current.CaptureDisplayedRevision();
        using var inputs = await current.PrepareComparisonAsync("units.fcdsa", null, captured, current.Metric, CancellationToken.None);
        using var comparison = await inputs.BuildAsync(new Dictionary<string, string> { [inputs.PreviousRoots[0].Id] = inputs.CurrentRoots[0].Id }, CancellationToken.None);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(comparison); window.Show(); Frame(window);
            var rows = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Comparison rows");
            await Until(() => { Frame(window); return rows.ItemCount > 0; });
            var shown = window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "").ToArray();
            string grew = "+" + DiskSpaceViewModel.Bytes(65536);
            Assert.Contains(shown, text => text.Contains("↑ Growing · " + grew, StringComparison.Ordinal));
            Assert.Contains(shown, text => text.Contains("Observed net change: " + grew, StringComparison.Ordinal));
            // No exact byte counts with a bare "B" are left on the rows or the totals.
            Assert.DoesNotContain(shown, text => text.Contains(65536.ToString("N0", CultureInfo.CurrentCulture) + " B", StringComparison.Ordinal));
            var growing = window.GetVisualDescendants().OfType<StackPanel>().First(panel => panel.IsEffectivelyVisible &&
                ToolTip.GetTip(panel) is RichTip tip && tip.Text.Contains("Exact: previous", StringComparison.Ordinal) &&
                AutomationLabel(panel)?.StartsWith("↑ Growing", StringComparison.Ordinal) == true);
            Assert.Contains("difference +" + 65536.ToString("N0", CultureInfo.CurrentCulture) + " bytes", Assert.IsType<RichTip>(ToolTip.GetTip(growing)).Text);
            var totals = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text?.Contains("\nObserved net change: ", StringComparison.Ordinal) == true);
            Assert.Contains("Observed net change: +" + 65536.ToString("N0", CultureInfo.CurrentCulture) + " bytes", Assert.IsType<RichTip>(ToolTip.GetTip(totals)).Text);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
