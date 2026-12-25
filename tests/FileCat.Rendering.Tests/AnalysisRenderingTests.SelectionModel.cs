using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-23: one selection model in both views: the focused entry is what the inspector shows, marks are what the review commands
// act on, the review basket is a kept copy of marks. Its commands and counts are named alike, and the model is said once,
// where the counts show, not by the inspector.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task BothViewsNameFocusMarksAndTheReviewBasketAlike()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var memory = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            memory.AddSession(model); memory.Show(); Frame(memory);
            // The inspector does not have to explain the difference.
            Assert.DoesNotContain(memory.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("are separate", StringComparison.Ordinal) == true);
            model.Focus("n:4"); Frame(memory);
            Click(memory, "Add to review basket"); Frame(memory);
            Assert.Contains(4UL, model.Selection.Basket);
            model.Focus("n:5", toggleMark: true); Frame(memory);
            var summary = memory.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Captured selection summary");
            Assert.StartsWith(DiskSpaceWindow.SelectionCounts(1, 1), summary.Text);
            Assert.Equal("1 marked · 1 in review basket.", DiskSpaceWindow.SelectionCounts(1, 1));
            Assert.Equal(DiskSpaceWindow.SelectionModelHelp, AutomationProperties.GetHelpText(summary));
            Assert.Equal(DiskSpaceWindow.AddToBasketHelp, AutomationProperties.GetHelpText(FindAnalysisButton(memory, "Add to review basket")!));
        }
        finally { memory.ForceClose(); await memory.WaitForIndexedCloseAsync(); }

        await using var fixture = await IndexedFixture.CreateAsync();
        var indexed = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            await indexed.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
            indexed.Show(); Frame(indexed);
            var summary = indexed.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "Indexed captured selection");
            Assert.Equal(DiskSpaceWindow.SelectionCounts(0, 0), summary.Text);
            Assert.Equal(DiskSpaceWindow.SelectionModelHelp, AutomationProperties.GetHelpText(summary));
            // With an entry focused, its Add to review basket says what it adds, in the memory view's words.
            var list = IndexedList(indexed); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            await Until(() => { Frame(indexed); return FindAnalysisButton(indexed, "Add to review basket")?.IsEffectivelyEnabled == true; });
            var tip = Assert.IsType<FileCat.App.Controls.RichTip>(ToolTip.GetTip(FindAnalysisButton(indexed, "Add to review basket")!));
            Assert.Contains(tip.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == DiskSpaceWindow.AddToBasketHelp);
        }
        finally { indexed.ForceClose(); await indexed.WaitForIndexedCloseAsync(); }
    }
}
