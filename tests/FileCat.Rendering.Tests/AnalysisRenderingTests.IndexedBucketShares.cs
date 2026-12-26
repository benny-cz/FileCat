using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-07, review round 1, #6: in the private-index view a level's accounting bucket shows its share, so the shown shares add up,
// and a page of a longer grouped level shows each row's share of the group.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>The share a row's share cell shows, in tenths of a percent; null for an empty cell or "unknown".</summary>
    private static int? IndexedRowShare(Window window, ListBox list, int index)
    {
        list.ScrollIntoView(index); Frame(window);
        var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
        var grid = container.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 7);
        string text = grid.Children.OfType<Grid>().Single(cell => Grid.GetColumn(cell) == 3).Children.OfType<TextBlock>().Single().Text ?? "";
        return ShareTenths(text);
    }

    /// <summary>A share as the region writes it ("12.3%", "12,3 %"), in tenths of a percent; null for a text that is none.</summary>
    private static int? ShareTenths(string text)
    {
        var numbers = CultureInfo.CurrentCulture.NumberFormat;
        return text.EndsWith(numbers.PercentSymbol, StringComparison.Ordinal) &&
            double.TryParse(text[..^numbers.PercentSymbol.Length].TrimEnd(), NumberStyles.Float, numbers, out double share) ? (int)Math.Round(share * 10) : null;
    }

    [AvaloniaFact]
    public async Task AnIndexedLevelsBucketShowsItsShareSoTheShownSharesAddUp()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync(folderAlias: true);
        var window = new DiskSpaceWindow { Width = 1600, Height = 900 };
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.UniqueFileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            Click(window, "Explore selected folder"); await Until(() => IndexedReady(window, explorer, 1)); Frame(window);
            while (!list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "folder"))
            {
                ulong previous = explorer.Page!.Children.Offset;
                Click(window, "Next entries"); await Until(() => explorer.Page!.Children.Offset > previous && IndexedReady(window, explorer, 1)); Frame(window);
            }
            var folder = list.Items.OfType<AnalysisHierarchyRow>().Single(row => row.Path.Name == "folder");
            list.SelectedItem = folder; Click(window, "Explore selected folder");
            await Until(() => IndexedReady(window, explorer, folder.Path.Id)); Frame(window); Frame(window);
            // The whole level: plain.bin and the two names of the hard-linked file, beside the bucket that charges it once.
            var names = list.Items.OfType<AnalysisHierarchyRow>().Select(row => row.Path.Name).ToArray();
            Assert.Contains("plain.bin", names); Assert.Contains("second-alias.bin", names); Assert.False(explorer.Page!.Children.HasMore);
            var bucket = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button) == "Inspect Shared hard-linked files");
            string caption = Assert.IsType<string>(bucket.Content);
            int bucketShare = Assert.NotNull(ShareTenths(caption[(caption.LastIndexOf(" · ", StringComparison.Ordinal) + 3)..]));
            int rowShares = Enumerable.Range(0, list.ItemCount).Sum(index => IndexedRowShare(window, list, index) ?? 0);
            // The shown shares, rows and bucket, add up to exactly 100.0 %.
            Assert.True(bucketShare > 0, caption + " · rows " + string.Join(", ", names));
            Assert.True(rowShares + bucketShare == 1000, $"rows {rowShares} + bucket {bucketShare} tenths; rows: {string.Join(", ", names)}");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task APageOfALongerGroupShowsEachRowsShareOfTheGroup()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1600, Height = 900 };
        await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            await SelectGrouping(window, AnalysisGroupingDimension.Extension);
            var list = IndexedList(window);
            var largest = list.Items.OfType<AnalysisDatasetGroup>().MaxBy(group => group.Members)!;
            Assert.True(largest.Members > 128, largest.Members + " members");
            list.SelectedItem = largest; Click(window, "Explore selected group");
            await Until(() => MemberReady(window)); Frame(window); Frame(window);
            // A page of the group, not all of it: each row shows its share of the group, as a folder's page does.
            Assert.True(list.ItemCount < (int)largest.Members);
            Assert.All(Enumerable.Range(0, Math.Min(list.ItemCount, 5)), index => Assert.NotNull(IndexedRowShare(window, list, index)));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 2, M1: on disk, a page of a longer folder level shares the rows' own measure, which counts the bytes of
    // entries whose identity is not verified; their known total alone is 0 here.
    [AvaloniaFact]
    public async Task APageOfALongerFolderShowsSharesOnDiskWhenIdentitiesAreUnverified()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync(unverified: true);
        var window = new DiskSpaceWindow { Width = 1600, Height = 900 };
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.OnDisk, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            Click(window, "Explore selected folder"); await Until(() => IndexedReady(window, explorer, 1)); Frame(window); Frame(window);
            var page = explorer.Page!;
            Assert.True(page.Children.HasMore, "The level fits one page.");
            Assert.Equal((UInt128)0, page.Scope!.Totals.Known); Assert.True(page.Scope.Totals.IdentityUnverified > 0);
            // Each row shows its share of the level; all of them together would make 100 %.
            Assert.All(Enumerable.Range(0, Math.Min(list.ItemCount, 5)), index => Assert.True(IndexedRowShare(window, list, index) is > 0, "Row " + index + " shows no share."));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
