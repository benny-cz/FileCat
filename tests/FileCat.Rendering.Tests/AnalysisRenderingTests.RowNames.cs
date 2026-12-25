using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-19, review round 1, #17: a row's accessible name gives its file count the unit only when it is a count.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ARowNamesItsFileCountWithTheUnitOnlyOnACount()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        // At the top: a hard-linked alias of source.cs, charged once as "Shared hard-linked files", an excluded file and a link.
        s = s with
        {
            Nodes = s.Nodes.Add(new(7, "r", 1, "source-alias.cs", AnalysisKind.File, "a"))
                .Add(new(8, "r", 1, "excluded.bin", AnalysisKind.File, "c") { IncludedByPolicy = false })
                .Add(new(9, "r", 1, "link-outside", AnalysisKind.Link)),
            Objects = s.Objects.SetItem(0, s.Objects[0] with { LinkCount = AnalysisMeasurement.Known(2) })
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1");
            window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 2;
            Frame(window); Frame(window);
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationLabel(box) == "Ranked analysis entries");
            string Name(string row)
            {
                int at = model.Rows.IndexOf(model.Rows.Single(item => item.Name == row));
                list.ScrollIntoView(at); Frame(window);
                var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(at));
                return AutomationLabel(container.GetVisualDescendants().OfType<Grid>().First(grid => grid.ColumnDefinitions.Count == 7))!;
            }
            Assert.Contains(", files Excluded", Name("excluded.bin"));
            Assert.Contains(", files Not counted", Name("link-outside"));
            Assert.Matches(", [0-9]+ file references?(,|$)", Name("Shared hard-linked files"));
            Assert.True(Name("Photos").Contains(", 1 file", StringComparison.Ordinal), Name("Photos")); Assert.DoesNotContain("1 files", Name("Photos"));
            Assert.Contains(", 2 files", Name("Projects"));
            foreach (var row in model.Rows)
            {
                string name = Name(row.Name);
                foreach (string wrong in new[] { "Excluded files", "Not counted files", "references files", " 1 files" })
                    Assert.DoesNotContain(wrong, name);
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
