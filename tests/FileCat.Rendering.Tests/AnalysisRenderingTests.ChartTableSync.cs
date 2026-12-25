using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-08: the chart and the table show the same level, and arrow keys move among the focused entry's siblings. Since I-03 the
// table is a tree: a deep tile's folders open in it, and the chart keeps its level.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ClickingADeepTileShowsItAmongItsSiblingsAndArrowsStayAmongThem()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var tree = model.Tree!;
            // A file inside "Documents", drawn as its own tile below the table's level.
            var (thesis, bounds, _) = Assert.Single(chart.DrawnParts, part => part.Item.Name == "thesis.pdf");
            string documents = tree.ParentOf(thesis.Key);
            Assert.NotEqual(model.Selection.Scope, documents);
            var origin = chart.TranslatePoint(new Point(0, 0), window)!.Value;
            window.MouseDown(origin + bounds.Center, MouseButton.Left); window.MouseUp(origin + bounds.Center, MouseButton.Left); Frame(window);
            // The table now lists the tile's siblings under their open folder, with the tile selected there.
            await Until(() => model.Selection.Focus == thesis.Key && model.Rows.Any(row => row.Key == thesis.Key)); Frame(window);
            Assert.Equal("n:1", model.Selection.Scope);
            var siblings = tree.ChildrenOf(documents).Select(row => row.Key).ToArray();
            int folder = model.Rows.IndexOf(model.Rows.Single(row => row.Key == documents));
            Assert.Equal(siblings.Order(), model.Rows.Skip(folder + 1).Take(siblings.Length).Select(row => row.Key).Order());
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationLabel(box) == "Ranked analysis entries");
            Assert.Equal(thesis.Key, Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Key);
            // Right moves to another sibling, never up to the root or out of the folder.
            var shown = model.Rows;
            Assert.True(chart.Focus()); Frame(window);
            OtherKeyStroke(window, Key.Right, PhysicalKey.ArrowRight); Frame(window);
            await Until(() => model.Selection.Focus != thesis.Key);
            Assert.Contains(model.Selection.Focus, siblings);
            Assert.Equal("n:1", model.Selection.Scope);
            string after = model.Selection.Focus!;
            OtherKeyStroke(window, Key.Right, PhysicalKey.ArrowRight); Frame(window);
            OtherKeyStroke(window, Key.Down, PhysicalKey.ArrowDown); Frame(window);
            Assert.Contains(model.Selection.Focus, siblings);
            Assert.NotEqual(AnalysisTree.RootKey, model.Selection.Focus);
            Assert.NotEqual("n:1", model.Selection.Focus);
            Assert.Equal("n:1", model.Selection.Scope);
            Assert.Equal(model.Selection.Focus, Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Key);
            // Moving among siblings whose folder is open only moves the selection: the table keeps its rows (I-03).
            Assert.True(shown.Equals(model.Rows));
            Assert.NotNull(after);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
