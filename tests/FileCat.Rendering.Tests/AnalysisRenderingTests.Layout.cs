using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-01 and M-01: the results layout gives the chart and table the window, and every command has a home.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>One location holding fourteen entries of different sizes, so the table has more rows than it shows.</summary>
    private static AnalysisSnapshot LayoutFixture()
    {
        var s = Fixture();
        var nodes = ImmutableArray.CreateBuilder<AnalysisNode>(); var objects = ImmutableArray.CreateBuilder<AnalysisObject>();
        var facts = ImmutableArray.CreateBuilder<StorageFact>();
        nodes.Add(new AnalysisNode(1, "r", 0, "Fixture", AnalysisKind.Directory));
        for (int i = 0; i < 14; i++)
        {
            ulong id = (ulong)(10 + i); string key = "o" + i; long size = (14 - i) * 40_960L;
            nodes.Add(new AnalysisNode(id, "r", 1, $"entry-{i:D2}.{(i % 3 == 0 ? "mp4" : i % 3 == 1 ? "jpg" : "txt")}", AnalysisKind.File, key));
            objects.Add(new AnalysisObject(key, "device:" + key, AnalysisMeasurement.Known((ulong)size), AnalysisMeasurement.Known(1)));
            facts.Add(new StorageFact(key, key, null, "primary", "fixture", AnalysisMeasurement.Known((ulong)size), "fixture", DateTimeOffset.UnixEpoch, []));
        }
        return s with { Origin = AnalysisOrigin.ImportedInventory, Nodes = nodes.ToImmutable(), Objects = objects.ToImmutable(), Facts = facts.ToImmutable() };
    }

    private static double LayoutTop(Window window, Visual visual) => visual.TranslatePoint(default, window)!.Value.Y;

    /// <summary>
    /// Whether the window shows a notice: as visible text, or through the summary line's warning chip, whose help holds
    /// the full notices (H-01, M-03: notices no longer take rows above the chart).
    /// </summary>
    private static bool NoticeShown(Window window, string fragment) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.Contains(fragment, StringComparison.Ordinal) == true) ||
        window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && button.Classes.Contains("warning") &&
            AutomationProperties.GetHelpText(button)?.Contains(fragment, StringComparison.Ordinal) == true);

    /// <summary>The rows of a list shown whole, within both the list and the window.</summary>
    private static int LayoutWholeRows(Window window, ListBox list) => list.GetRealizedContainers().Count(row =>
        row.IsEffectivelyVisible && row.TranslatePoint(default, list) is { } at && at.Y >= -0.5 && at.Y + row.Bounds.Height <= list.Bounds.Height + 0.5 &&
        LayoutTop(window, row) >= -0.5 && LayoutTop(window, row) + row.Bounds.Height <= window.ClientSize.Height + 0.5);

    [AvaloniaFact]
    public async Task ResultsLayoutGivesTheChartAndTableTheWindowAtTheDefaultSizes()
    {
        using var styles = new ProductStyles();
        string output = Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
        foreach (string theme in new[] { "ClassicDark", "Classic" })
        foreach (var (width, height) in new[] { (1180, 780), (1000, 700) })
        {
            ThemeManager.Apply(theme);
            using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
            model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
            var window = new DiskSpaceWindow { Width = width, Height = height, FontSize = 13 };
            try
            {
                window.AddSession(model); window.Show(); Frame(window); Frame(window);
                using (var frame = new RenderTargetBitmap(new PixelSize(width, height))) { frame.Render(window); frame.Save(Path.Combine(output, $"h01-{theme}-{width}x{height}.png"), new PngBitmapEncoderOptions()); }
                var page = window.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer => viewer.Name == "AnalysisPageScroll");
                Assert.True(page.Extent.Height <= page.Viewport.Height + 1, $"{theme} {width}×{height}: the page scrolls ({page.Extent.Height} in {page.Viewport.Height}).");
                var legend = window.GetVisualDescendants().OfType<AnalysisColorLegend>().Single();
                var strip = Assert.IsAssignableFrom<Control>(legend.Parent);
                var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single();
                double top = LayoutTop(window, strip), bottom = LayoutTop(window, chart) + chart.Bounds.Height;
                Assert.True(top <= 170, $"{theme} {width}×{height}: {top} px above the chart.");
                Assert.True(bottom - top >= 0.45 * window.ClientSize.Height, $"{theme} {width}×{height}: the chart takes {bottom - top} of {window.ClientSize.Height} px.");
                var table = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries");
                int rows = LayoutWholeRows(window, table);
                Assert.True(rows >= 5, $"{theme} {width}×{height}: the table shows {rows} whole rows.");
                Assert.True(table.GetRealizedContainers().First().Bounds.Height <= 28.5, $"{theme} {width}×{height}: rows are {table.GetRealizedContainers().First().Bounds.Height} px.");
            }
            finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        }
    }

    [AvaloniaFact]
    public async Task LargeTextAndNarrowWindowsKeepTheReadingAndTheFirstRowsInView()
    {
        using var styles = new ProductStyles();
        foreach (var (width, height, fontSize, rowsWanted) in new[] { (1180, 780, 20d, 3), (380, 430, 13d, 1) })
        {
            using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
            model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
            var window = new DiskSpaceWindow { Width = width, Height = height, FontSize = fontSize };
            try
            {
                window.AddSession(model); window.Show(); Frame(window); Frame(window);
                var table = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries");
                Assert.True(LayoutWholeRows(window, table) >= rowsWanted, $"{width}×{height} at {fontSize}: {LayoutWholeRows(window, table)} rows in view.");
                if (width < 640) continue;
                foreach (string id in new[] { "AnalysisReadingScope", "AnalysisReadingCoverage" })
                {
                    var reading = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == id);
                    double y = LayoutTop(window, reading);
                    Assert.True(reading.IsEffectivelyVisible && y >= 0 && y + reading.Bounds.Height <= window.ClientSize.Height, $"{id} is out of view at {y}.");
                }
            }
            finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        }
    }

    [AvaloniaFact]
    public async Task EveryCommandHasItsHomeAndTheToolbarKeepsToItsRows()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        using var model = new DiskSpaceViewModel(fixture.Services, ImportedFixture(LayoutFixture())); await model.RebuildAsync(true);
        model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
        bool added = false;
        var window = new DiskSpaceWindow(() => added = true, null, AnalysisSessionAdmission.Shared, fixture.Services) { Width = 1180, Height = 780, FontSize = 13 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            Button Visible(string name) => window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                (Equals(button.Content, name) || AutomationLabel(button) == name));
            // Reachable without opening a menu, each by keyboard: navigation, the views, the measure, search, scans, Save, Compare and Mark….
            foreach (string name in new[] { "Back", "Forward", "Up", "Treemap", "Sunburst", "Table", "Rescan all", "Save…", "Compare…", "Mark…", "Analysis actions", "Search options" })
            {
                var button = Visible(name);
                Assert.True(button.Focusable && KeyboardNavigation.GetIsTabStop(button), name + " cannot take the keyboard.");
            }
            foreach (string name in new[] { "Analysis grouping", "Analysis metric", "Chart color dimension" })
                Assert.True(window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == name).IsEffectivelyVisible, name);
            Assert.True(window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Filter observations").IsEffectivelyVisible);
            Assert.True(window.GetVisualDescendants().OfType<WrapPanel>().Single(panel => AutomationLabel(panel) == "Analysis location breadcrumbs").IsEffectivelyVisible);
            foreach (string name in new[] { "Coverage details" })
                Assert.Contains("analysisLink", Visible(name).Classes);
            // The menus hold the secondary commands.
            DiskSpaceWindow.AnalysisCommandMenu Menu(string name) => window.GetVisualDescendants().OfType<DiskSpaceWindow.AnalysisCommandMenu>().Single(menu => menu.Label == name);
            var actions = Menu("Analysis actions");
            foreach (string caption in new[] { "Open saved…", "Import analysis…", "Open comparison…", "Export entire inventory…", "Export report…", "Copy summary", "History…", "Resource limits…" })
                Assert.Contains(caption, actions.Captions);
            Assert.Contains(actions.Captions, caption => caption.StartsWith("Candidate recipes", StringComparison.Ordinal));
            Assert.Equal(["Mark matching files in this scope"], Menu("Mark…").Captions);
            Assert.Equal(["Case sensitive", "Clear filter"], Menu("Search options").Captions);
            // The menu opens from the keyboard, and closing it gives the keyboard back to its button.
            Assert.True(actions.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Frame(window);
            Assert.True(actions.IsMenuOpen);
            var items = ((MenuFlyout)actions.Flyout!).Items.OfType<MenuItem>().Select(item => item.Header as string ?? "").ToArray();
            Assert.Equal(actions.Captions, items);
            actions.Collapse(); Frame(window);
            Assert.False(actions.IsMenuOpen);
            Assert.True(ReferenceEquals(actions, window.FocusManager?.GetFocusedElement()), "Focus went to " + (window.FocusManager?.GetFocusedElement() is Control focused ? focused.GetType().Name + " " + AutomationLabel(focused) + " " + (focused as ContentControl)?.Content : "nothing"));
            // The inspector's actions are one row with Preview and Reveal in panel as its primary buttons.
            Assert.Contains("primary", Visible("Preview file").Classes); Assert.Contains("primary", Visible("Reveal in panel").Classes);
            Assert.Equal(LayoutTop(window, Visible("Preview file")), LayoutTop(window, Visible("Reveal in panel")));
            // The tab strip: "+" adds an analysis, each tab closes from its own button, and Hide keeps the tabs.
            Visible("New analysis").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Assert.True(added);
            Assert.True(Visible("Close Fixture (imported)").IsEffectivelyVisible); Assert.True(Visible("Hide").IsEffectivelyVisible);
            // The toolbar takes one row when wide, two at the default sizes and at most three down to 640 px.
            var toolbar = Visible("Save…").Parent as WrapPanel ?? throw new InvalidOperationException("The toolbar is not a wrap panel.");
            foreach (var (width, height, most) in new[] { (1600, 1000, 1), (1180, 780, 2), (1000, 700, 2), (800, 700, 3), (640, 700, 3) })
            {
                window.Width = width; window.Height = height; Frame(window); Frame(window);
                int rows = toolbar.Children.Where(child => child.IsVisible && child.Bounds.Height > 0).Select(child => Math.Round(child.Bounds.Y / 8)).Distinct().Count();
                Assert.True(rows <= most, $"At {width}×{height} the toolbar takes {rows} rows.");
            }
            // Below 640 px, where only the table shows, the buttons show icons and keep their names and places.
            window.Width = 600; Frame(window); Frame(window);
            foreach (string name in new[] { "Back", "Save…", "Compare…", "Rescan all", "Mark…", "Analysis actions" })
            {
                var button = Visible(name);
                Assert.IsType<Image>(button.Content); Assert.Equal(name, AutomationLabel(button)); Assert.NotNull(ToolTip.GetTip(button));
            }
            Assert.Same(toolbar, Visible("Save…").Parent);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
