using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.App.Services;

namespace FileCat.Rendering.Tests;

// Review of 2026-12-17: the boundary between the chart and the table was an unnamed Tab stop that showed no focus,
// and a resize with Up/Down was dropped at the next layout (only a drag kept the chart's share).
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheChartAndTableBoundaryIsANamedTabStopThatShowsItsFocusAndKeepsAKeyboardResize()
    {
        using var styles = new ProductStyles(); ThemeManager.Apply("Classic"); // its brushes; ProductStyles restores the theme
        var (model, window) = await TreeWindow(LongNameFixture("folder"));
        try
        {
            var splitter = window.GetVisualDescendants().OfType<GridSplitter>().Single(s => s.IsEffectivelyVisible);
            Assert.Equal("Boundary between chart and table", AutomationProperties.GetName(splitter));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(splitter)));
            Assert.True(splitter.IsTabStop);
            var resting = Assert.IsAssignableFrom<ISolidColorBrush>(splitter.Background);
            Assert.Equal(0, resting.Color.A); // drawn only while it has the keyboard
            Assert.True(splitter.Focus(NavigationMethod.Tab));
            Frame(window);
            var shown = Assert.IsAssignableFrom<ISolidColorBrush>(splitter.Background);
            Assert.True(shown.Color.A > 0, "The focused boundary shows nothing.");

            double share = window.ChartShare;
            for (int i = 0; i < 3; i++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Frame(window);
            }
            Assert.True(window.ChartShare > share, $"Down left the chart's share at {window.ChartShare:0.###} (was {share:0.###}).");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }
}
