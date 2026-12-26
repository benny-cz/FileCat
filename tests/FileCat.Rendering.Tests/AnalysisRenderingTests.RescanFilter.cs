using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Selection;

namespace FileCat.Rendering.Tests;

// M-14: a tab that rescans keeps its panel display filter while the rescan runs in a new tab.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task RescanAllKeepsTheOriginalTabsPanelFilter()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        var token = TestContext.Current.CancellationToken;
        string input = Directory.CreateDirectory(Path.Combine(fixture.Root, "input")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "held"));
        File.WriteAllText(Path.Combine(input, "keep.txt"), "12345");
        File.WriteAllText(Path.Combine(input, "skip.txt"), "12345678");
        File.WriteAllText(Path.Combine(input, "other.bin"), "1234");
        Assert.True(Mask.TryParse("@candidate", name => name == "candidate" ? "*.txt|skip.txt" : null, out var mask, out _));
        string? captured = AnalysisPanelFilter.Capture(mask); Assert.NotNull(captured);
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int sources = 0;
        // The rescan (the second source) waits before listing "held", so it keeps running.
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        {
            if (directory.Name != "held" || Volatile.Read(ref sources) < 2) return;
            entered.TrySetResult(); gate.Wait(TimeSpan.FromSeconds(25), cancellation);
        }
        using var model = new DiskSpaceViewModel(fixture.Services, path =>
        {
            Interlocked.Increment(ref sources);
            return OperatingSystem.IsWindows() ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path, null, BeforeChildren, null)
                : new UnixAnalysisBackend(path, null, BeforeChildren, null);
        }) { OfferedPanelFilter = captured, Metric = AnalysisMetric.FileSize };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        string Chip() => string.Join("|", window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Text?.Contains("anel filter", StringComparison.Ordinal) == true).Select(text => text.Text));
        try
        {
            window.AddSession(model, [input]); window.Show(); Frame(window);
            await model.StartAsync([input], usePanelFilter: true);
            await Until(() => model.Phase == AnalysisPhase.Finished, timeout: TimeSpan.FromSeconds(25));
            await model.RebuildAsync(true, token); await Until(() => model.CanRescan); Frame(window);
            Assert.True(model.PanelFilterApplied); Assert.Equal((UInt128)5, model.Tree!.Projection.Totals.Known);

            var rescan = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Rescan all" && button.IsEffectivelyVisible);
            rescan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(25), token);
            await Until(() => model.IsRescanning && model.Running, () => model.Status);
            // A sort change in the old tab rebuilds it: the totals stay filtered.
            model.Sort = AnalysisTableSort.Name; model.SortDescending = false; await model.RebuildAsync(true, token); Frame(window);
            Assert.True(model.PanelFilterApplied); Assert.Equal((UInt128)5, model.Tree!.Projection.Totals.Known);
            Assert.Equal("Panel filter active", Chip());

            gate.Set();
            await Until(() => window.SessionCount == 2 && !model.IsRescanning, () => model.Status, TimeSpan.FromSeconds(25)); Frame(window);
            window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 0; Frame(window);
            Assert.False(model.Running); Assert.True(model.PanelFilterApplied); Assert.Equal((UInt128)5, model.Tree!.Projection.Totals.Known);
            Assert.Equal("Panel filter active", Chip());
        }
        finally { gate.Set(); window.ForceClose(); await window.WaitForIndexedCloseAsync(); await model.CloseCompletion; }
    }
}
