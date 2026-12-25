using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAnalysisChangeHintsFlagExternalWritesWithoutRefreshingTheCapturedResult(bool indexed)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var fixture = new PreparationFixture();
        string root = Path.Combine(fixture.Root, "watched");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "keep.txt"), "original");
        var pool = new AnalysisSessionAdmission();
        var window = new DiskSpaceWindow(null, null, pool);
        int startingHandles = AnalysisNativeHandles.Count;
        try
        {
            window.Show();
            var original = await window.AddOwnedAcquisitionAsync(fixture.Services, async token =>
            {
                var owner = await AnalysisIndexedAcquisition.PrepareAsync(fixture.Services, token, indexedStorage: indexed);
                try { await StartAcquiredAsync(owner, fixture, root); return owner; }
                catch { await owner.DisposeAsync(); throw; }
            });
            // M-03: the standing watch notice is in Coverage details; only possibly stale locations show on the page. The
            // details open once their unread items are gathered, off the UI thread: each reading opens them once, waits for
            // them, and closes them (a wait whose condition opened and closed them read them again, before they opened).
            async Task<string> CoverageDetailsTextAsync()
            {
                // The link shows once there are results to describe.
                if (FindAnalysisButton(window, "Coverage details") is not { IsEffectivelyEnabled: true }) return "";
                Click(window, "Coverage details");
                await Until(() => { Frame(window); return CoverageDetailsOpen(window); });
                string text = ComparisonText(window);
                Click(window, "Close"); Frame(window);
                return text;
            }
            string details = await CoverageDetailsTextAsync();
            for (var deadline = DateTime.UtcNow.AddSeconds(20); !details.Contains("Direct changes watched at 1 of 1", StringComparison.Ordinal) && DateTime.UtcNow < deadline;)
            {
                Frame(window); await Task.Delay(50, TestContext.Current.CancellationToken);
                details = await CoverageDetailsTextAsync();
            }
            Assert.Contains("Direct changes watched at 1 of 1", details);
            Assert.DoesNotContain("Direct changes watched", ComparisonText(window));
            File.WriteAllText(Path.Combine(root, "external.txt"), "new observations require explicit refresh");
            await Until(() => ComparisonText(window).Contains("Possibly stale: watched.", StringComparison.Ordinal),
                () => ComparisonText(window), TimeSpan.FromSeconds(20));
            Assert.Equal(1, window.SessionCount);
            if (original.Indexed is { } explorer) Assert.Equal(1UL, explorer.LogicalTotals.Files);
            else Assert.DoesNotContain(original.Memory!.Tree!.Snapshot.Nodes, node => node.Name == "external.txt");
            Assert.Equal("original", File.ReadAllText(Path.Combine(root, "keep.txt")));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        await AssertAllRuntimePlacesAvailableAsync(pool);
        Assert.Equal(startingHandles, AnalysisNativeHandles.Count);
    }

    [AvaloniaFact]
    public async Task NativeAnalysisChangeHintsRefuseToWatchAReplacementAtTheSamePath()
    {
        OrdinaryPreparation();
        using var fixture = new PreparationFixture();
        string root = Path.Combine(fixture.Root, "watched");
        Directory.CreateDirectory(root);
        await using var owner = await AnalysisIndexedAcquisition.PrepareAsync(fixture.Services);
        await StartAcquiredAsync(owner, fixture, root);
        Directory.Move(root, Path.Combine(fixture.Root, "original"));
        Directory.CreateDirectory(root);

        await Until(() => owner.ReadRuntimeChangeHints()?.ToString().Contains("source identity changed", StringComparison.Ordinal) == true,
            () => owner.ReadRuntimeChangeHints()?.ToString() ?? "", TimeSpan.FromSeconds(20));
        Assert.Contains("Live change hints are unavailable", owner.ReadRuntimeChangeHints()?.ToString(), StringComparison.Ordinal);
    }
}
