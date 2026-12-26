using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-05, review round 1, #4: a metric chosen while the comparison reads is applied, even when a row is chosen after it.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AComparisonMetricChosenDuringAReadIsAppliedEvenWhenARowIsChosenAfterIt()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var source = await IndexedFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken; var window = new DiskSpaceWindow();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); bool hold = false;
        async Task<AnalysisIndexedComparison> Compare(AnalysisDatasetLease old, AnalysisDatasetLease now, AnalysisMetric selected,
            IReadOnlyDictionary<string, string>? roots, CancellationToken cancellation)
        {
            if (hold) await release.Task.WaitAsync(cancellation);
            return await now.CompareIndexedAsync(old, selected, roots, cancellation);
        }
        await window.AddIndexedComparisonSessionAsync(source.Lease!, source.Lease!, AnalysisMetric.FileSize, cancellation: token, compare: Compare);
        await source.ReleaseInitialLeaseAsync(); window.Show(); Frame(window);
        try
        {
            var metric = ComparisonControl<ComboBox>(window, "Comparison metric")!; var rows = ComparisonControl<ListBox>(window, "Captured comparison rows")!;
            await Until(() => !window.ComparisonReading && rows.IsEnabled && rows.ItemCount > 2, () => ComparisonText(window));
            // One metric change holds its read; meanwhile another metric is chosen, and then a row, which takes the queue's
            // one place.
            hold = true; metric.SelectedIndex = (int)AnalysisMetric.OnDisk;
            await Until(() => window.ComparisonReading, () => ComparisonText(window));
            metric.SelectedIndex = (int)AnalysisMetric.Files;
            rows.SelectedIndex = 1;
            hold = false; release.SetResult();
            await Until(() => !window.ComparisonReading && rows.IsEnabled, () => ComparisonText(window));
            // The metric last chosen is the one shown, not only the one in the box.
            Assert.Equal((int)AnalysisMetric.Files, metric.SelectedIndex);
            Assert.Equal(AnalysisMetric.Files, window.SelectedComparisonMetric);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
