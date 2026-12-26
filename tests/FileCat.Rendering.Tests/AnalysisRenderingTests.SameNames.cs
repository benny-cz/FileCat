using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-07: one name per concept and one control type per setting: the window is "Disk usage", as its command is; the memory
// and private-index tabs name their commands alike and order their tables from the column headers.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task MemoryAndIndexedTabsNameTheirCommandsAlikeAndOrderTheirTablesFromTheHeaders()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
        model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
        // Wide enough for every column of the table beside the inspector (M-11 hides the lower-ranked ones when narrow).
        var window = new DiskSpaceWindow { Width = 1900, Height = 900 };
        try
        {
            Assert.Equal("Disk usage — FileCat", window.Title);
            window.AddSession(model);
            var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
            window.Show(); Frame(window);
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            Click(window, "Explore selected folder"); await Until(() => IndexedReady(window, explorer, 1)); Frame(window);
            foreach (string caption in new[] { "Back", "Up", "Save…", "Compare…", "Open saved…" })
                Assert.True(FindAnalysisButton(window, caption) is not null, "The private-index tab has no " + caption);
            foreach (string old in new[] { "Parent", "Save named analysis", "Open saved analysis" })
                Assert.Null(FindAnalysisButton(window, old));
            // The order is chosen in the column headers only.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible &&
                AutomationLabel(control) is "Indexed table order" or "Indexed descending table order");
            Click(window, "Order by Name");
            await Until(() => explorer.Page is { Sort: AnalysisHierarchySort.Name, Descending: false } && IndexedReady(window, explorer, 1));
            Frame(window);
            Assert.NotNull(FindAnalysisButton(window, "Order by Name, now ascending"));
            var names = list.Items.OfType<AnalysisHierarchyRow>().Select(row => row.Path.Name).ToArray();
            Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
            Click(window, "Order by Name, now ascending");
            await Until(() => explorer.Page is { Sort: AnalysisHierarchySort.Name, Descending: true } && IndexedReady(window, explorer, 1));
            Click(window, "Order by File size");
            await Until(() => explorer.Page is { Sort: AnalysisHierarchySort.FileSize, Descending: true } && IndexedReady(window, explorer, 1));
            Frame(window);
            Assert.NotNull(FindAnalysisButton(window, "Order by File size, now descending"));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text?.EndsWith("· File size · Descending", StringComparison.Ordinal) == true);

            // The memory tab names the same commands the same way, and orders its table from the same headers.
            window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 0; Frame(window);
            foreach (string caption in new[] { "Back", "Up", "Save…", "Compare…", "Order by Name" })
                Assert.True(FindAnalysisButton(window, caption) is not null, "The memory tab has no " + caption);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
