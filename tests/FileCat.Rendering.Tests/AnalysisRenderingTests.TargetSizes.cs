using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// Review round 1, #13: the tree's folder arrows and the tabs' close buttons are 24 px square targets (WCAG 2.5.8).
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task FolderArrowsAndTabCloseButtonsAreTwentyFourPixelTargets()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            var list = TreeList(window);
            var documents = TreeRow(model, "Documents");
            var arrow = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button) == "Expand Documents");
            Assert.True(arrow.Bounds.Width >= 24 && arrow.Bounds.Height >= 24, "The arrow is " + arrow.Bounds.Size + ".");
            // A press near the target's corner, outside the 16 px the arrow takes in the row, opens the folder.
            var corner = arrow.TranslatePoint(new Point(arrow.Bounds.Width - 1.5, arrow.Bounds.Height - 1.5), window)!.Value;
            window.MouseMove(corner); window.MouseDown(corner, MouseButton.Left); window.MouseUp(corner, MouseButton.Left); Frame(window);
            await Until(() => model.FirstTableChild(documents.Key) is not null); Frame(window);
            // The arrow's room in the row is unchanged: a row one level in starts its icon one indent (16 px) further.
            double IconX(AnalysisTreeItem row) => TreeContainer(list, model, row).GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                .Single(path => AutomationProperties.GetName(path) is { Length: > 0 }).TranslatePoint(new Point(0, 0), list)!.Value.X;
            var child = model.FirstTableChild(documents.Key)!;
            Assert.Equal(16, IconX(child) - IconX(documents), 1);
            // The tab's close button.
            var close = window.GetVisualDescendants().OfType<Button>()
                .Single(button => button.FindAncestorOfType<TabItem>() is not null && AutomationLabel(button)?.StartsWith("Close ", StringComparison.Ordinal) == true);
            Assert.True(close.Bounds.Width >= 24 && close.Bounds.Height >= 24, "The close button is " + close.Bounds.Size + ".");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }
}
