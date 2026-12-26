using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-12: tiles, sunburst segments and table rows share one context menu whose items run the same commands as their buttons.
public sealed partial class AnalysisRenderingTests
{
    private static Point EntryMenuPointOf(Window window, AnalysisChartControl chart, string key)
    {
        for (double y = 12; y < chart.Bounds.Height; y += 6)
        for (double x = 12; x < chart.Bounds.Width; x += 6)
            if (chart.KeyAt(new Point(x, y)) == key) return chart.TranslatePoint(new Point(x, y), window)!.Value;
        throw new InvalidOperationException($"{key} is not drawn in the chart.");
    }

    private static void EntryMenuRightClick(Window window, Point point)
    {
        window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right); Frame(window);
    }

    private static string[] EntryMenuCaptions(ContextMenu menu) => menu.Items.OfType<MenuItem>().Select(item => item.Header as string ?? "").ToArray();

    private static void EntryMenuChoose(Window window, ContextMenu menu, string caption)
    {
        var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, caption));
        Assert.True(item.IsEnabled, caption + " is disabled.");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Frame(window); Frame(window);
    }

    [AvaloniaFact]
    public async Task TilesSegmentsAndRowsShareOneEntryMenuThatRunsTheButtonsCommands()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
        model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780, FontSize = 13 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window); Frame(window);
            string[] expected = ["Preview file", "Reveal in panel", "Show selection in results", "Copy path", "Copy details", "Mark", "Mark matching files in this scope",
                "Mark current members", "Add to review basket", "Refresh branch", "Review cleanup"];
            // A tile: the entry under the pointer becomes the focused entry, and the menu shows the commands its buttons offer.
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single();
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, "n:13"));
            Assert.Equal("n:13", model.Selection.Focus);
            var tileMenu = Assert.IsType<ContextMenu>(treemap.ContextMenu); Assert.True(tileMenu.IsOpen);
            Assert.Equal(expected, EntryMenuCaptions(tileMenu));
            // Each item is its button: the same enabled state, and the same effect.
            foreach (var item in tileMenu.Items.OfType<MenuItem>())
            {
                var button = FindAnalysisButton(window, (string)item.Header!);
                if (button is not null) Assert.Equal(button.IsEffectivelyEnabled, item.IsEnabled);
            }
            EntryMenuChoose(window, tileMenu, "Mark");
            Assert.False(tileMenu.IsOpen); Assert.Contains(13UL, model.Selection.Marks);
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, "n:13"));
            Assert.Contains("Unmark", EntryMenuCaptions(tileMenu));
            EntryMenuChoose(window, tileMenu, "Add to review basket");
            Assert.Contains(13UL, model.Selection.Basket);
            // A segment: the sunburst offers the same menu for the segment under the pointer.
            window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 1; Frame(window); Frame(window);
            var sunburst = window.GetVisualDescendants().OfType<SunburstControl>().Single();
            EntryMenuRightClick(window, EntryMenuPointOf(window, sunburst, "n:10"));
            Assert.Equal("n:10", model.Selection.Focus);
            var segmentMenu = Assert.IsType<ContextMenu>(sunburst.ContextMenu); Assert.True(segmentMenu.IsOpen);
            Assert.Equal(expected, EntryMenuCaptions(segmentMenu));
            EntryMenuChoose(window, segmentMenu, "Mark");
            Assert.Contains(10UL, model.Selection.Marks);
            // A row: Shift+F10 opens the menu for the focused row, and its Review cleanup opens the same preserving review.
            var table = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries");
            table.SelectedIndex = 2; Frame(window); Assert.Equal("n:12", model.Selection.Focus);
            Assert.True(table.ContainerFromIndex(2)!.Focus());
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); Frame(window);
            var rowMenu = Assert.IsType<ContextMenu>(table.ContextMenu); Assert.True(rowMenu.IsOpen);
            Assert.Equal(expected, EntryMenuCaptions(rowMenu));
            EntryMenuChoose(window, rowMenu, "Review cleanup");
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && Equals(button.Content, "Cancel / Keep files")));
            Click(window, "Cancel / Keep files"); Frame(window);
            // A right-click on another row moves the focus there first.
            var row = table.ContainerFromIndex(4)!;
            EntryMenuRightClick(window, row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value);
            Assert.Equal("n:14", model.Selection.Focus); Assert.True(rowMenu.IsOpen);
            rowMenu.Close();
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 1, #2: the menu belongs to the entry under the pointer, and to no other.
    [AvaloniaFact]
    public async Task TheEntryMenuOpensOnlyOverAnEntryAndADeepTileShowsItsRow()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var tileMenu = Assert.IsType<ContextMenu>(treemap.ContextMenu);
            var documents = model.Rows.Single(row => row.Name == "Documents");
            model.Focus(documents.Key); Frame(window);
            // "Other small items" stands for many entries and is none of them: no menu, and the focus stays.
            string other = treemap.DrawnParts.Select(part => part.Item.Key).First(key => key.StartsWith("other:", StringComparison.Ordinal));
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, other));
            Assert.False(tileMenu.IsOpen); Assert.Equal(documents.Key, model.Selection.Focus);
            // A deep tile becomes the focused entry as a click makes it: its folders open in the table, its row is selected.
            var video = treemap.DrawnParts.Single(part => part.Item.Name == "summer.mp4").Item;
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, video.Key));
            Assert.True(tileMenu.IsOpen); Assert.Equal(video.Key, model.Selection.Focus);
            tileMenu.Close(); Frame(window);
            var table = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries");
            await Until(() => table.SelectedItem is AnalysisTreeItem { Name: "summer.mp4" }, () => model.Selection.Focus + " / " + table.SelectedItem);
            // The sunburst's centre is no entry either.
            window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 1; Frame(window); Frame(window);
            var sunburst = window.GetVisualDescendants().OfType<SunburstControl>().Single();
            var segmentMenu = Assert.IsType<ContextMenu>(sunburst.ContextMenu);
            var centre = sunburst.TranslatePoint(new Point(sunburst.Bounds.Width / 2, sunburst.Bounds.Height / 2), window)!.Value;
            Assert.Null(sunburst.KeyAt(new Point(sunburst.Bounds.Width / 2, sunburst.Bounds.Height / 2)));
            EntryMenuRightClick(window, centre);
            Assert.False(segmentMenu.IsOpen); Assert.Equal(video.Key, model.Selection.Focus);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
