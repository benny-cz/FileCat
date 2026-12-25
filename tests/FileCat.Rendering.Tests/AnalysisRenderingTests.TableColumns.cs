using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-11: widening the window never hides a table column, and the inspector only takes room the table can spare.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(13d)]
    [InlineData(20d)]
    public async Task WideningTheWindowNeverHidesATableColumnAndTheInspectorWaitsForRoom(double fontSize)
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 640, Height = 780, FontSize = fontSize };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            string[] headings = ["Name", "Measure", "% of parent", "File size", "Files", "State"];
            int previous = 0;
            for (int width = 640; width <= 1400; width += 20)
            {
                window.Width = width; Frame(window); Frame(window);
                int shown = window.GetVisualDescendants().OfType<TextBlock>()
                    .Count(text => text.IsEffectivelyVisible && headings.Contains(AutomationProperties.GetName(text)));
                bool inspector = window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "Selection inspector");
                Assert.True(shown >= previous, $"{width} px at {fontSize}: {shown} columns after {previous}");
                if (inspector) Assert.True(shown == headings.Length, $"{width} px at {fontSize}: the inspector shows beside {shown} columns");
                previous = shown;
            }
            Assert.Equal(headings.Length, previous);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
