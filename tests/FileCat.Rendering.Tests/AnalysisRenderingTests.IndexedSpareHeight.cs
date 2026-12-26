using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// I-11: the private-index view gives its chart and table the window's spare height, its aligned column header is its only
// table heading, and an inspector puts "contents were not read" above the amount it qualifies.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheIndexedViewGivesItsChartAndTableTheSpareHeight()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1500, Height = 780 };
        try
        {
            await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
            window.Show(); Frame(window); Frame(window); Frame(window);
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var list = IndexedList(window);
            var page = treemap.FindAncestorOfType<ScrollViewer>()!;
            // At the default height the chart and the table keep their least heights; the page scrolls below them.
            Assert.Equal(300, treemap.Height);
            Assert.Equal(420, list.MaxHeight);
            // A tall window gives them its spare height, 16 : 9, and the page then fits without scrolling.
            window.Height = 1700; Frame(window); Frame(window); Frame(window);
            Assert.True(treemap.Height > 300, $"The treemap is {treemap.Height} px high in a {page.Viewport.Height} px viewport.");
            Assert.True(list.MaxHeight >= 420, $"The table may grow to {list.MaxHeight} px.");
            Assert.True(treemap.Height + list.MaxHeight > 720 + 100, $"{treemap.Height} + {list.MaxHeight}");
            Assert.True(page.Extent.Height <= page.Viewport.Height + 1, $"The page is {page.Extent.Height} px in a {page.Viewport.Height} px viewport.");
            // The grown table keeps its area to the window's edge, though it holds one row.
            Assert.Equal(list.MaxHeight, list.Bounds.Height, 0.5);
            Assert.True(page.Extent.Height >= page.Viewport.Height - 2, $"The page is {page.Extent.Height} px in a {page.Viewport.Height} px viewport.");
            string output = Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
            using (var frame = new RenderTargetBitmap(new PixelSize(1500, 1700))) { frame.Render(window); frame.Save(Path.Combine(output, "i11-indexed-tall.png"), new PngBitmapEncoderOptions()); }
            // Another layout pass changes nothing.
            double chart = treemap.Height, table = list.MaxHeight;
            Frame(window); Frame(window);
            Assert.Equal(chart, treemap.Height); Assert.Equal(table, list.MaxHeight);
            // Back to the default height, they return to their least heights.
            window.Height = 780; Frame(window); Frame(window); Frame(window);
            Assert.Equal(300, treemap.Height); Assert.Equal(420, list.MaxHeight); Assert.True(double.IsNaN(list.Height));
            // The aligned column header is the table's only heading: no text line repeats it out of line.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("Mark · Name", StringComparison.Ordinal) == true);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), control => AutomationLabel(control) == "Indexed table columns");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task AnInspectorPutsUnreadContentsAboveTheAmount()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        s = s with
        {
            Coverage = NamespaceCoverage.Partial,
            Nodes = s.Nodes.SetItem(4, s.Nodes[4] with { MetadataState = MeasurementState.Failed }),
            Issues = [new AnalysisIssue("entry-metadata-unavailable", 5), new AnalysisIssue("enumeration-access-denied", 3)]
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            // The folder whose listing was denied (node 3) is the unread one.
            var unread = model.Tree!.Items["n:3"];
            Assert.True(unread is { Kind: AnalysisKind.Directory, NamespaceIncomplete: true });
            model.Focus(unread.ParentKey, open: true); Frame(window);
            model.Focus(unread.Key); Frame(window); Frame(window);
            TextBlock Shown(Func<string, bool> match) => window.GetVisualDescendants().OfType<TextBlock>()
                .First(text => text.IsEffectivelyVisible && text.Text is { } value && match(value.Replace(' ', ' ')));
            var warning = Shown(text => text.Contains("contents were not", StringComparison.Ordinal));
            var amount = Shown(text => text.StartsWith(DiskSpaceViewModel.MetricTitle(model.Metric) + ":", StringComparison.Ordinal));
            double Top(Control control) => control.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            Assert.True(Top(warning) < Top(amount), $"The warning is at {Top(warning)}, the amount at {Top(amount)}.");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
