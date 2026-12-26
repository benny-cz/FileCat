using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-25: the private-index view keeps its coverage chip apart from its status line.
public sealed partial class AnalysisRenderingTests
{
    private static string CapturedScopeCoverage(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Indexed analysis coverage").Text ?? "";

    [AvaloniaFact]
    public async Task SavingAndNavigatingLeaveTheIndexedCoverageChipAlone()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture();
        await using var source = await IndexedFixture.CreateAsync(); var token = TestContext.Current.CancellationToken;
        var window = new DiskSpaceWindow();
        try
        {
            await window.AddIndexedSessionAsync(source.Lease!, AnalysisMetric.FileSize, new(""), token, profile.Services);
            window.Show(); Frame(window);
            await Until(() => { Frame(window); return CapturedScopeCoverage(window).Length > 0; });
            string coverage = CapturedScopeCoverage(window);
            Assert.StartsWith("Complete under the scan policy", coverage, StringComparison.Ordinal);

            // Saving speaks in the status line; the chip keeps the coverage, in its usual style.
            Click(window, "Save…");
            await Until(() => window.GetVisualDescendants().OfType<TextBox>().Any(text => AutomationLabel(text) == "Inventory filename"));
            IndexedPersistenceControl<TextBox>(window, "Inventory filename").Text = "m25-status.fcdsa"; Click(window, "Save new inventory");
            await Until(() => { Frame(window); return CapturedScopeStatus(window).StartsWith("Saved m25-status.fcdsa", StringComparison.Ordinal); });
            Assert.Equal(coverage, CapturedScopeCoverage(window));

            // Navigating speaks there too, and the chip keeps the coverage throughout.
            var list = IndexedList(window); var top = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>()); list.SelectedItem = top;
            var seen = new List<string>();
            Click(window, "Explore selected folder");
            await Until(() =>
            {
                Frame(window); seen.Add(CapturedScopeCoverage(window));
                return list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.ParentId == top.Path.Id);
            });
            Assert.All(seen, shown => Assert.Equal(coverage, shown));
            Assert.DoesNotContain("Saved", CapturedScopeCoverage(window));
            Assert.DoesNotContain("Loading", CapturedScopeStatus(window));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
