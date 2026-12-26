using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-13: the private-index view names the change a rebuild applies (a measure, a grouping, a location), not "the query" for all.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task IndexedRebuildsNameTheChangeTheyApply()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow(); var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window); bool pressed = false;
        var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(); var point = chart.TranslatePoint(new Point(30, 30), window)!.Value;
        string Status() => string.Join(" | ", window.GetVisualDescendants().OfType<TextBlock>().Where(text => AutomationLabel(text) == "Indexed analysis status").Select(text => text.Text));
        try
        {
            // A held chart gesture keeps the new view waiting, so the status that names it can be read.
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); pressed = true;
            window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed metric").SelectedIndex = (int)AnalysisMetric.Files;
            await Until(() => Status() == "Measure ready. Finish the current interaction to display it.", Status);
            Assert.DoesNotContain("query", Status(), StringComparison.OrdinalIgnoreCase);
            window.MouseUp(point, MouseButton.Left); pressed = false;
            await Until(() => explorer is not null && Status() != "Measure ready. Finish the current interaction to display it.", Status);
            // The view now shows the new measure, and no progress message is left behind.
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.StartsWith("Order by File count", StringComparison.Ordinal) == true) ||
                window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && AutomationLabel(button)?.StartsWith("Order by File count", StringComparison.Ordinal) == true), Status);
            Assert.DoesNotContain("Measuring by", Status(), StringComparison.Ordinal);
        }
        finally { if (pressed) window.MouseUp(point, MouseButton.Left); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
