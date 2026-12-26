using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-11: the private-index view's "Review marked entries" pages its marked entries with "Previous/Next marked entries", as the
// memory view does, not with the basket's words.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task IndexedMarkReviewPagesWithTheMarkedEntriesWords()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow(); await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken); window.Show(); Frame(window);
        try
        {
            await SelectGrouping(window, AnalysisGroupingDimension.Extension); var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisDatasetGroup>());
            Click(window, "Mark current members"); await Until(() => IndexedSelectionCount(window, 303, 0));
            Click(window, "Review marked entries"); await Until(() => window.GetVisualDescendants().OfType<ListBox>().Any(control => AutomationLabel(control) == "Captured marked entries")); Frame(window);
            var marked = window.GetVisualDescendants().OfType<ListBox>().Single(control => AutomationLabel(control) == "Captured marked entries");
            Assert.Equal(128, marked.ItemCount);
            Assert.Null(FindAnalysisButton(window, "Next basket entries")); Assert.Null(FindAnalysisButton(window, "Previous basket entries"));
            var first = marked.Items.Cast<object>().Select(row => row.ToString()).ToArray();
            Click(window, "Next marked entries"); await Until(() => marked.ItemCount == 128 && !first.Contains(marked.Items[0]?.ToString())); Frame(window);
            Click(window, "Previous marked entries"); await Until(() => first.Contains(marked.Items[0]?.ToString())); Frame(window);
            Click(window, "Keep files / Close review"); Assert.True(IndexedSelectionCount(window, 303, 0));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
