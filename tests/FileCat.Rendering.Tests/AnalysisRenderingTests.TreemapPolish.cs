using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// I-09: treemap tiles carry their name and size where they fit, a folder opened from its tile zooms out of it briefly
// where motion is allowed, and the breadcrumb's path can be typed.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TreemapTilesShowNameAndSizeAndAnOpenedFolderZoomsOutOfItsTile()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window); Frame(window);
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            // Tiles large enough show their name and size; each name's box stays inside the chart.
            var projects = Assert.Single(treemap.DrawnLabels, label => label.Key == "n:2");
            Assert.Equal("Projects · " + DiskSpaceViewModel.ValueText(model.Tree!.Items["n:2"], model.Tree.Metric), projects.Text);
            Assert.All(treemap.DrawnLabels, label => Assert.True(treemap.PlotArea.Contains(label.Box.TopLeft) && label.Box.Right <= treemap.PlotArea.Right + 0.5, label.Text));

            // Without motion (the default here: the desktop's preference is not known) a folder opens at once.
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2"); Frame(window);
            Assert.Null(treemap.ZoomRect);
            model.Parent(); await Until(() => model.Selection.Scope == "n:1"); Frame(window); Frame(window);

            // Where motion is allowed, it grows from its tile to the whole chart in 180 ms.
            var clock = TimeSpan.Zero;
            treemap.TransitionsForTests = true; treemap.ZoomClock = () => clock;
            var tile = Assert.Single(treemap.DrawnLabels, label => label.Key == "n:2").Box;
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2");
            var start = Assert.NotNull(treemap.ZoomRect);
            Assert.Equal(tile.X - 7, start.X, 0.5); Assert.Equal(tile.Y - 5, start.Y, 0.5);
            clock = TimeSpan.FromMilliseconds(90);
            var middle = Assert.NotNull(treemap.ZoomRect);
            Assert.True(middle.Width > start.Width && middle.Width < treemap.PlotArea.Width, $"{start.Width} < {middle.Width} < {treemap.PlotArea.Width}");
            Frame(window);
            clock = AnalysisChartControl.ZoomDuration;
            Assert.Null(treemap.ZoomRect);
            Frame(window);
            Assert.Contains(treemap.DrawnLabels, label => label.Key == "n:4");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task TheBreadcrumbsPathCanBeTypedToGoToAFolderOrEntry()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1");
            TextBox Box() => window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Captured location to go to");
            void Type(string text)
            {
                Click(window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && AutomationLabel(button) == "Type a location"));
                Frame(window);
                Assert.True(Box().IsVisible && Box().IsFocused);
                Box().Text = text;
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Frame(window);
            }
            // The box offers the location shown, whole.
            Click(window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && AutomationLabel(button) == "Type a location"));
            Frame(window);
            string top = model.TypedLocationText();
            Assert.Equal(top, Box().Text);
            Assert.Equal(top.Length, Box().SelectionEnd - Box().SelectionStart);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Frame(window);
            Assert.False(Box().IsVisible);
            Assert.Equal("n:1", model.Selection.Scope);

            // Relative to the folder shown, up with "..", from the analyzed folder's name, and a full path to an entry.
            Type("Projects"); await Until(() => model.Selection.Scope == "n:2");
            Assert.False(Box().IsVisible);
            Type(".."); await Until(() => model.Selection.Scope == "n:1");
            Type("Fixture/Photos"); await Until(() => model.Selection.Scope == "n:3");
            Type(top + "/Projects/source.cs"); await Until(() => model.Selection.Scope == "n:2" && model.Selection.Focus == "n:4");
            Assert.StartsWith(top, model.TypedLocationText(), StringComparison.Ordinal); Assert.EndsWith("Projects", model.TypedLocationText(), StringComparison.Ordinal);

            // Nothing there: the status says so and the box keeps the text to correct.
            Type("Nowhere/else");
            Assert.True(Box().IsVisible);
            Assert.Equal("Nothing captured in this analysis is at Nowhere/else.", model.Status);
            Assert.Equal("n:2", model.Selection.Scope);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
