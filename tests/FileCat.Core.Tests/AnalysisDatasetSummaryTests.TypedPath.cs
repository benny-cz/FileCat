using FileCat.Core.Analysis;
using FileCat.Core.Threading;

namespace FileCat.Core.Tests;

public sealed partial class AnalysisDatasetSummaryTests
{
    [Fact]
    public async Task Typed_path_can_locate_a_file_beyond_the_first_sorted_page_or_report_its_active_filter()
    {
        Ordinary();
        using var io = new DeviceIoScheduler();
        var fixture = AnalysisAccountingTests.Golden();
        fixture = fixture with { Nodes = fixture.Nodes.AddRange(Enumerable.Range(0, 1200).Select(i =>
            new AnalysisNode((ulong)i + 7, "r", 2, $"file-{i:D4}.bin", AnalysisKind.File, "Z"))) };
        await using var dataset = await Build(fixture, io);
        await using var lease = await dataset.AcquireAsync(Cancellation);
        await using var lookup = await lease.OpenTypedPathLookupAsync(Cancellation);
        var found = (await lookup.ResolveAsync("Root/A/file-1199.bin", 0, Cancellation)).Path;
        Assert.NotNull(found);
        await using var all = await AnalysisDatasetExplorer.CreateAsync(lease, AnalysisMetric.Files, cancellation: Cancellation);
        Assert.True(await all.LoadPageAsync(2, AnalysisHierarchySort.Name, maximum: 128, cancellation: Cancellation, descending: false));
        Assert.DoesNotContain(all.Page!.Children.Rows, row => row.Path.Id == found.Id);
        var position = await all.LocateChildAsync(found.Id, AnalysisHierarchySort.Name, descending: false, cancellation: Cancellation);
        Assert.Equal(2UL, position.ParentId);
        Assert.True(position.Offset > 128);
        Assert.True(await all.LoadPageAsync(position.ParentId, AnalysisHierarchySort.Name, position.Offset,
            maximum: 1, cancellation: Cancellation, descending: false));
        Assert.Equal(found.Id, Assert.Single(all.Page!.Children.Rows).Path.Id);
        await using var filtered = await AnalysisDatasetExplorer.CreateAsync(lease, AnalysisMetric.Files, new("name:x.bin"), Cancellation);
        await Assert.ThrowsAsync<InvalidOperationException>(() => filtered.LocateChildAsync(found.Id, cancellation: Cancellation));
        Assert.Equal(found.Id, (await lookup.ResolveAsync("Root/A/file-1199.bin", 0, Cancellation)).Path?.Id);
    }

    [Fact]
    public async Task Typed_path_uses_each_captured_roots_name_rules_and_retains_the_offline_store()
    {
        Ordinary();
        using var io = new DeviceIoScheduler();
        var fixture = AnalysisAccountingTests.Golden();
        var unix = fixture.Roots[0] with { DisplayLocator = "/offline/unix", CanonicalLocator = "/offline/unix", Label = "Unix", NameRules = AnalysisNameRules.Unix };
        var windows = new RootBinding("w", "file", @"Q:\Offline", @"Q:\Offline", null, IdentityAssurance.Unknown, "Win")
            { NameRules = AnalysisNameRules.Windows };
        fixture = fixture with
        {
            Roots = [unix, windows],
            Nodes = fixture.Nodes.AddRange(new AnalysisNode[]
            {
                new(7, "w", 0, "Win", AnalysisKind.Directory),
                new(8, "w", 7, "Docs", AnalysisKind.Directory),
                new(9, "w", 8, "Readme", AnalysisKind.File, "X"),
                new(10, "w", 7, "Notes", AnalysisKind.File, "Z"),
                new(11, "w", 7, "NOTES", AnalysisKind.File, "Z"),
                new(12, "r", 1, "Unread", AnalysisKind.Directory) { MetadataState = MeasurementState.Failed },
                new(13, "r", 1, "Excluded", AnalysisKind.Directory) { IncludedByPolicy = false, MetadataState = MeasurementState.Excluded },
                new(14, "r", 2, "X.bin", AnalysisKind.File, "Z"),
            }),
            Coverage = NamespaceCoverage.Partial,
        };
        var directory = new MemoryDirectory();
        var dataset = await Build(fixture, io, directory);
        var lease = await dataset.AcquireAsync(Cancellation);
        await using var lookup = await lease.OpenTypedPathLookupAsync(Cancellation);
        await lease.DisposeAsync();
        await dataset.DisposeAsync();
        Assert.False(directory.Closed);
        async Task<AnalysisTypedPathResult> Resolve(string path, ulong current = 0) => await lookup.ResolveAsync(path, current, Cancellation);

        Assert.Equal(9UL, (await Resolve(@"q:/OFFLINE/dOCS/reADME")).Path?.Id);
        Assert.Equal(9UL, (await Resolve(@"Win\DOCS\readme")).Path?.Id);
        Assert.Equal(4UL, (await Resolve("/offline/unix/A/x.bin")).Path?.Id);
        Assert.Equal(14UL, (await Resolve("Unix/A/X.bin")).Path?.Id);
        Assert.Equal(5UL, (await Resolve("../B/y.bin", current: 2)).Path?.Id);
        Assert.Contains("More than one", (await Resolve("Win/notes")).Problem);
        Assert.Contains("could not be read", (await Resolve("Unix/Unread/child")).Problem);
        Assert.Contains("excluded", (await Resolve("Unix/Excluded/child")).Problem);
        Assert.Contains("incomplete", (await Resolve("Unix/A/missing")).Problem);
        Assert.Contains("outside", (await Resolve("/elsewhere")).Problem);
        Assert.Contains("above", (await Resolve("../..", current: 2)).Problem);
        Assert.Contains("depth limit", (await Resolve("Unix/" + string.Concat(Enumerable.Repeat("./", 257)))).Problem);
        await lookup.DisposeAsync();
        Assert.True(directory.Closed);
    }
}
