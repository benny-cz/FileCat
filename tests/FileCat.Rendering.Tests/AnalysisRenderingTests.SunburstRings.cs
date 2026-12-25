using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-10: the sunburst sizes its rings to the depth present and labels the segments wide enough to hold a label.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheSunburstFillsAShallowScopeAndLabelsItsWideSegments()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1");
            window.GetVisualDescendants().OfType<AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 1;
            var tree = model.Tree!;
            string documents = tree.Items.Values.Single(item => item.Name == "Documents").Key;
            model.Focus(documents, open: true); await Until(() => model.Selection.Scope == documents); Frame(window); Frame(window);
            var chart = window.GetVisualDescendants().OfType<SunburstControl>().Single(control => control.IsEffectivelyVisible);
            var plot = chart.PlotArea; double radius = Math.Min(plot.Width, plot.Height) / 2;
            // One level deep: the ring reaches past 80% of the radius all the way round.
            var children = tree.ChildrenOf(documents).Select(item => item.Key).ToHashSet();
            for (int degree = 0; degree < 360; degree += 5)
            {
                double angle = degree * Math.PI / 180;
                var at = plot.Center + new Vector(Math.Cos(angle), Math.Sin(angle)) * (.85 * radius);
                Assert.Contains(chart.KeyAt(at) ?? "(none)", children);
            }
            // Every segment of at least 15° shows its name and size.
            foreach (var child in tree.ChildrenOf(documents).Where(item => (double)item.Value / (double)tree.ScopeValue(documents) * 360 >= 15))
                Assert.Contains(chart.DrawnLabels, label => !label.Callout && label.Key == child.Key &&
                    label.Text.StartsWith(child.Name, StringComparison.Ordinal) && label.Text.Contains(DiskSpaceViewModel.ValueText(child, tree.Metric), StringComparison.Ordinal));

            // At the top, a narrow focused segment gets a callout instead.
            model.Back(); await Until(() => model.Selection.Scope == "n:1");
            var projects = tree.Items.Values.Single(item => item.Name == "Projects");
            Assert.True((double)projects.Value / (double)tree.ScopeValue("n:1") * 360 < 15);
            model.Focus(projects.Key); Frame(window); Frame(window);
            Assert.Contains(chart.DrawnLabels, label => label.Callout && label.Key == projects.Key && label.Text.StartsWith("Projects", StringComparison.Ordinal));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
