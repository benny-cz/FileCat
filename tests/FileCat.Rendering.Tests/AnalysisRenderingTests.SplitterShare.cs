using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-15: the chart/table split the user drags survives refreshes and resizing.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheDraggedChartTableSplitSurvivesRefreshesAndResizing()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            var splitter = window.GetVisualDescendants().OfType<GridSplitter>().Single(control => control.IsEffectivelyVisible);
            var explorer = Assert.IsType<Grid>(splitter.Parent);
            double Share() => splitter.Bounds.Y / (explorer.Bounds.Height - splitter.Bounds.Height);
            double before = Share();
            var at = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            for (int step = 1; step <= 8; step++) window.MouseMove(at + new Vector(0, 10 * step));
            window.MouseUp(at + new Vector(0, 80), MouseButton.Left); Frame(window);
            double dragged = Share();
            Assert.True(Math.Abs(dragged - before) > .05, $"the drag moved the split from {before:F3} to {dragged:F3}");
            // Refreshes (focus changes) and a resize keep the proportion within 1%.
            for (int refresh = 0; refresh < 10; refresh++) { model.Focus(refresh % 2 == 0 ? "n:2" : "n:3"); Frame(window); }
            Assert.InRange(Share(), dragged - .01, dragged + .01);
            window.Height = 900; Frame(window); Frame(window);
            Assert.InRange(Share(), dragged - .01, dragged + .01);
            window.Width = 1000; Frame(window); Frame(window);
            Assert.InRange(Share(), dragged - .01, dragged + .01);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
