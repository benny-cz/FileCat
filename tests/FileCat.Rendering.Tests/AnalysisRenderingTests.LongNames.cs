using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// GUI audit 2026-12-17: in the Disk usage table a long folder name ran over the size and share columns (its cell was a
// horizontal StackPanel, which measured the name unbounded, so its ellipsis never applied).
public sealed partial class AnalysisRenderingTests
{
    private static AnalysisSnapshot LongNameFixture(string longName) => new(
        new(Guid.NewGuid(), 1, 1, "long-name-fixture", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
        [new("r", "file", "Fixture", "/fixture", "fixture-device", IdentityAssurance.Verified, "Fixture")],
        [new(1, "r", 0, "Fixture", AnalysisKind.Directory), new(2, "r", 1, longName, AnalysisKind.Directory),
         new(3, "r", 2, "inside.bin", AnalysisKind.File, "a"), new(4, "r", 1, "short.txt", AnalysisKind.File, "b")],
        [new("a", "device:a", AnalysisMeasurement.Known(303104), AnalysisMeasurement.Known(1)),
         new("b", "device:b", AnalysisMeasurement.Known(4096), AnalysisMeasurement.Known(1))],
        [new("a", "a", null, "primary", "fixture", AnalysisMeasurement.Known(303104), "fixture", DateTimeOffset.UnixEpoch, []),
         new("b", "b", null, "primary", "fixture", AnalysisMeasurement.Known(4096), "fixture", DateTimeOffset.UnixEpoch, [])],
        [], new(), AnalysisPhase.Finished, NamespaceCoverage.CompleteUnderPolicy);

    [AvaloniaFact]
    public async Task ALongTableNameEndsInAnEllipsisInsideItsColumnInsteadOfRunningOverTheSizes()
    {
        using var styles = new ProductStyles();
        string longName = "Dlouhá složka špatně zalomené cesty Δελτα 0123456789 " + new string('x', 120);
        var (model, window) = await TreeWindow(LongNameFixture(longName), "Table");
        try
        {
            var container = TreeContainer(TreeList(window), model, TreeRow(model, longName));
            var name = container.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "RowName");
            var amount = container.GetVisualDescendants().OfType<TextBlock>()
                .First(text => text.TextAlignment == TextAlignment.Right && text.Text is { Length: > 0 });
            double nameRight = name.TranslatePoint(new Point(name.Bounds.Width, 0), container)!.Value.X;
            double amountLeft = amount.TranslatePoint(new Point(0, 0), container)!.Value.X;
            Assert.True(nameRight <= amountLeft + 0.5, $"The name ends at {nameRight:0.#} px, past the size column at {amountLeft:0.#} px.");
            Assert.True(name.TextLayout.TextLines[0].HasCollapsed, "The long name was not shortened with an ellipsis.");
            Assert.Equal(longName, name.Text);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }
}
