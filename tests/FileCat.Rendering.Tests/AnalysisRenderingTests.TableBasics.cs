using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-07: the table's share column, icons, state badges and numbers-only numeric columns.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheTableShowsSharesOfTheLevelIconsAndBadgesWithNumbersOnlyInNumericColumns()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        // A hard-linked alias charges source.cs at the top as "Shared hard-linked files"; the top folder's own allocation
        // is a "Directory allocation" row; 4,097 bytes make the shares uneven.
        s = s with
        {
            Nodes = s.Nodes.Add(new(7, "r", 3, "source-alias.cs", AnalysisKind.File, "a")),
            Objects = s.Objects.SetItem(0, s.Objects[0] with { LinkCount = AnalysisMeasurement.Known(2) }),
            Facts = s.Facts.Add(new("dir-1", null, 1UL, "primary", "fixture", AnalysisMeasurement.Known(4097), "fixture", DateTimeOffset.UnixEpoch, []))
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1");
            window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 2;
            Frame(window); Frame(window);
            // The header names its columns, the value column after the measure.
            foreach (string heading in new[] { "Name", DiskSpaceViewModel.MeasureHeading(model.Tree!.Projection.Metric), "% of parent", "File size", "Files", "State" })
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text?.StartsWith(heading, StringComparison.Ordinal) == true);

            var rows = model.Rows;
            Assert.Contains(rows, row => row.Synthetic && row.Name == "Shared hard-linked files");
            Assert.Contains(rows, row => row.Synthetic && row.Name == "Directory allocation");
            var shares = DiskSpaceViewModel.Shares(rows);
            var known = rows.Where(row => DiskSpaceViewModel.AmountCell(row, model.Tree.Projection.Metric) is not null).ToArray();
            UInt128 total = 0; foreach (var row in known) total += row.Value;
            // The computed shares add up to 100% within 0.1%, the synthetic rows included; the shown ones exactly.
            double exact = known.Sum(row => 100.0 * (double)row.Value / (double)total);
            Assert.InRange(exact, 99.9, 100.1);
            Assert.Equal(known.Select(row => row.Key).Order(), shares.Keys.Order());
            Assert.Equal(1000, shares.Values.Sum());
            // The shares rounded down fall short of 100%, so the largest remainders were handed out.
            Assert.True(known.Sum(row => (int)(row.Value * 1000 / total)) < 1000);

            var list = window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationLabel(box) == "Ranked analysis entries");
            var numeric = new Regex(@"^[0-9][0-9\s.,  ]*( ?[KMGTPE]?i?B)?$");
            for (int index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
                var grid = container.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 7);
                string Cell(int column) => string.Concat(grid.Children.Where(child => Grid.GetColumn(child) == column)
                    .SelectMany(child => child is TextBlock text ? [text] : child.GetVisualDescendants().OfType<TextBlock>()).Select(text => text.Text));
                // Numeric columns hold numbers only, or nothing.
                foreach (int column in new[] { 2, 4, 5 })
                    Assert.True(Cell(column).Length == 0 || numeric.IsMatch(Cell(column)), $"{row.Name}: column {column} holds \"{Cell(column)}\"");
                // Every row with an amount shows its share; a row of unknown size says "unknown" and carries its badge.
                string share = Cell(3);
                if (shares.TryGetValue(row.Key, out int tenths)) Assert.Equal(DiskSpaceViewModel.ShareText(tenths), share);
                else if (row.Unknown && row.Value == 0) { Assert.Equal("unknown", share); Assert.NotEqual("", Cell(6)); }
                if (row.SharedElsewhere || row.Unknown) Assert.NotEqual("", Cell(6));
                if (DiskSpaceViewModel.StateBadge(row) is null) Assert.Equal("", Cell(6));
                // Folders and files read apart by their icons.
                var icon = Assert.Single(grid.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), path => AutomationProperties.GetName(path) is { Length: > 0 });
                Assert.Equal(row.Kind == AnalysisKind.Directory ? "Folder" : row.Kind == AnalysisKind.File ? "File" : row.Synthetic ? "Group" : "Other entry",
                    AutomationProperties.GetName(icon));
            }
            Assert.Contains(rows, row => row.Unknown && row.Value == 0);
            string output = System.IO.Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
            using var image = new RenderTargetBitmap(new PixelSize(1180, 780)); image.Render(window);
            image.Save(System.IO.Path.Combine(output, "table-mode-m07.png"), new PngBitmapEncoderOptions());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
