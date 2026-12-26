using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-09: "Other small items" is explained in the memory view's inspector, and Mark current members marks only its entries.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task OtherSmallItemsIsExplainedInTheInspectorAndMarksOnlyItsEntries()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            string other = treemap.DrawnParts.Select(part => part.Item.Key).First(key => key.StartsWith("other:", StringComparison.Ordinal));
            var point = EntryMenuPointOf(window, treemap, other);
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Frame(window);
            await Until(() => model.Selection.Focus == other, () => model.Selection.Focus ?? "no focus");
            Frame(window);
            var tree = model.Tree!;
            var members = tree.ChildrenOf(other);
            Assert.NotEmpty(members);
            // The inspector names the bucket, gives its amount and says what it is, not the generic "Choose an entry".
            var shown = window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "").ToArray();
            Assert.Contains("Other small items", shown);
            Assert.Contains(DiskSpaceWindow.OtherBucketNotes(members.Length), shown);
            Assert.DoesNotContain(shown, text => text.StartsWith("Choose an entry", StringComparison.Ordinal));
            Assert.True(FindAnalysisButton(window, "Copy details")?.IsEnabled);
            // Mark current members marks the bucket's entries, and neither their folder nor the entries drawn beside them.
            Click(window, "Mark current members"); Frame(window);
            var expected = members.Select(item => item.NodeId!.Value).ToHashSet();
            Assert.True(expected.SetEquals(model.Selection.Marks), $"Marked {model.Selection.Marks.Count} of {expected.Count}.");
            string parent = tree.ParentOf(other);
            Assert.DoesNotContain(tree.Items[parent].NodeId!.Value, model.Selection.Marks);
            var drawnBeside = tree.ChildrenOf(parent).Where(item => !expected.Contains(item.NodeId!.Value)).ToArray();
            Assert.NotEmpty(drawnBeside);
            Assert.DoesNotContain(drawnBeside, item => model.Selection.Marks.Contains(item.NodeId!.Value));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
