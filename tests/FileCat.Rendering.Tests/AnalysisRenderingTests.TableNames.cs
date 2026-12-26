using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-19: the memory table's mark boxes and rows have names a screen reader can read.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TableMarkBoxesAndRowsHaveReadableNames()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationLabel(box) == "Ranked analysis entries");
            var shares = DiskSpaceViewModel.Shares(model.Rows);
            string measure = DiskSpaceViewModel.MeasureHeading(model.Tree!.Projection.Metric);
            for (int index = 0; index < model.Rows.Length; index++)
            {
                var row = model.Rows[index];
                var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
                var grid = container.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 7);
                Assert.Equal("Mark " + row.Name, AutomationProperties.GetName(Assert.Single(grid.GetVisualDescendants().OfType<CheckBox>())));
                string name = AutomationProperties.GetName(grid) ?? "";
                Assert.StartsWith(row.Name + ", " + measure + " " + DiskSpaceViewModel.ValueText(row, model.Tree.Projection.Metric), name, StringComparison.Ordinal);
                if (shares.TryGetValue(row.Key, out int tenths)) Assert.Contains(", " + DiskSpaceViewModel.ShareText(tenths) + " of parent", name, StringComparison.Ordinal);
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
