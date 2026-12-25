using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Rendering.Tests;

// L-22: the cleanup review has no "0 included · N kept" counter, and where the analyzer cannot recycle or delete itself it
// offers its way on: the reviewed entries in a results tab, where the panels' commands review the live files.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCleanupReviewOffersTheSelectionInResultsWhereItCannotActItself(bool indexed)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(profile.Root, "cleanup-source")).FullName;
        File.WriteAllText(Path.Combine(input, "old.log"), "first");
        File.WriteAllText(Path.Combine(input, "kept.txt"), "second");
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow();
        var token = TestContext.Current.CancellationToken;
        main.Show();
        analysis.Show();
        try
        {
            var captured = await analysis.AddOwnedAcquisitionAsync(profile.Services, async cancellation =>
            {
                var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: indexed);
                try { await StartAcquiredAsync(owner, profile, input); return owner; }
                catch { await owner.DisposeAsync(); throw; }
            }, cancellation: token);
            Frame(analysis);
            if (captured.Indexed is { } explorer)
            {
                var list = IndexedList(analysis);
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
                Click(analysis, "Explore selected folder");
                await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Count() == 2);
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>(), row => row.Path.Name == "old.log");
                await Until(() => explorer.Inspection?.Row.Path.Name == "old.log");
                Click(analysis, "Toggle focused mark");
            }
            else
            {
                var model = Assert.IsType<DiskSpaceViewModel>(captured.Memory);
                model.Focus(AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, row => row.Name == "old.log").Id), toggleMark: true);
                Frame(analysis);
            }
            Click(analysis, "Review cleanup");
            await Until(() => ComparisonControl<ListBox>(analysis, "Cleanup review entries")?.ItemCount == 1, () => ComparisonText(analysis));
            string text = ComparisonText(analysis);
            Assert.Contains("Marked entries · 1 path", text);
            Assert.DoesNotContain("0 included", text); Assert.DoesNotContain("1 kept", text);
            // Recycling is not the analyzer's to do; the review says where to go instead, and offers it.
            Assert.Contains("Reviewed recycling is unavailable here.", text);
            Assert.Contains("Show selection in results opens these entries in a results tab", text);
            // The review's own button, beside its Cancel / Keep files (the tab's marks panel has one too).
            var keep = analysis.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Equals(button.Content, "Cancel / Keep files"));
            var results = keep.GetVisualAncestors().OfType<Panel>().Select(panel => panel.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && Equals(button.Content, "Show selection in results"))).First(button => button is not null)!;
            Assert.True(results.IsEnabled);
            Click(results);
            await Until(() => vm.ActiveTab is { Location.Scheme: Schemes.AnalysisFolder, Listing.State: ListingState.Complete },
                () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
            var shown = vm.ActiveTab!;
            Assert.Equal(1, shown.Listing.Store.Count);
            Assert.EndsWith("old.log", shown.Listing.Store[0].Name, StringComparison.Ordinal);
            Assert.Null(ComparisonControl<ListBox>(analysis, "Cleanup review entries"));
            Assert.Equal("first", File.ReadAllText(Path.Combine(input, "old.log")));
        }
        finally
        {
            analysis.ForceClose();
            await analysis.WaitForIndexedCloseAsync();
            await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
        }
    }
}
