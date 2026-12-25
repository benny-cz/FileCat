using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// L-02: the controls viewport shows whole rows, and below 640 px the chart view choice says why it is unavailable.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(380d, 430d, 13d)]
    [InlineData(520d, 600d, 20d)]
    [InlineData(700d, 520d, 16d)]
    public async Task TheControlsViewportShowsWholeRowsAndANarrowWindowExplainsTheMissingChart(double width, double height, double fontSize)
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = width, Height = height, FontSize = fontSize };
        try
        {
            window.AddSession(model); window.Show(); Frame(window); Frame(window); Frame(window);
            var viewport = window.GetVisualDescendants().OfType<ScrollViewer>().First(view => AutomationProperties.GetName(view) == "Analysis view controls" && view.IsEffectivelyVisible);
            double shown = viewport.Bounds.Height;
            // At 380×430 the controls take more rows than the viewport shows, so it has to choose where to end.
            if (width == 380) Assert.True(((Control)viewport.Content!).Bounds.Height > shown + 1, $"{((Control)viewport.Content!).Bounds.Height} in {shown}");
            foreach (var control in ((Panel)viewport.Content!).GetVisualDescendants().OfType<Control>()
                .Where(control => control.IsEffectivelyVisible && control is Button or ComboBox or TextBox or AnalysisViewSwitch && control.Bounds.Height > 0))
            {
                var top = control.TranslatePoint(default, viewport)!.Value.Y; double bottom = top + control.Bounds.Height;
                Assert.True(bottom <= shown + .5 || top >= shown - .5, $"{AutomationLabel(control) ?? (control as Button)?.Content} is cut: {top:F1}–{bottom:F1} in {shown:F1} px.");
            }
            var view = window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(control => AutomationLabel(control) == "Chart view");
            bool narrow = width < 640;
            Assert.Equal(!narrow, view.IsEnabled);
            if (narrow)
            {
                Assert.Contains("640 px", AutomationProperties.GetHelpText(view));
                Assert.True(ToolTip.GetShowOnDisabled(view));
                window.Width = 900; Frame(window); Frame(window);
                Assert.True(view.IsEnabled);
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
