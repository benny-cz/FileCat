using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// L-14: a long scope heading, cut to fit, is whole in its tooltip and accessible name, with the folders that hold it.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ALongScopeHeadingIsWholeInItsTooltipAndAccessibleName()
    {
        using var styles = new ProductStyles();
        string longName = "Projects " + new string('x', 180) + " end";
        var snapshot = Fixture(); snapshot = snapshot with { Nodes = snapshot.Nodes.SetItem(1, snapshot.Nodes[1] with { Name = longName }) };
        using var model = new DiskSpaceViewModel(snapshot); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2"); Frame(window); Frame(window);
            var scope = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "AnalysisReadingScope");
            Assert.Equal(longName, scope.Text);
            // The heading is narrower than its text, so it is cut on screen.
            Assert.True(scope.MaxWidth <= 420 && scope.TextTrimming != Avalonia.Media.TextTrimming.None);
            var tip = Assert.IsType<RichTip>(ToolTip.GetTip(scope));
            Assert.Contains(longName, tip.Text);
            Assert.Contains(" in ", tip.Text);
            string name = AutomationProperties.GetName(scope)!;
            Assert.StartsWith("Scope: " + longName + " in ", name);
            Assert.EndsWith("Fixture", name);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
