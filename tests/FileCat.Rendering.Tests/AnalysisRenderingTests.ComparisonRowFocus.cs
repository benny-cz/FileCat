using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-05: in the indexed comparison an inspection no longer disables the focused list.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ComparisonRowsKeepFocusAndInspectEachRowAsDownMovesThrough()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var source = await IndexedFixture.CreateAsync();
        var token = TestContext.Current.CancellationToken; var window = new DiskSpaceWindow();
        await window.AddIndexedComparisonSessionAsync(source.Lease!, source.Lease!, AnalysisMetric.FileSize, cancellation: token);
        await source.ReleaseInitialLeaseAsync(); window.Show(); Frame(window);
        try
        {
            var rows = ComparisonControl<ListBox>(window, "Captured comparison rows")!;
            var status = ComparisonControl<TextBlock>(window, "Comparison status")!;
            bool Idle() => status.Text == "Captured observations · offline.";
            Assert.True(rows.ItemCount > 4);
            rows.SelectedIndex = 0;
            await Until(() => window.SelectedComparisonInspections == 1 && Idle(), () => ComparisonText(window));
            Frame(window);
            Assert.True(Assert.IsAssignableFrom<Control>(rows.ContainerFromIndex(0)).Focus()); Frame(window);
            Assert.True(rows.IsKeyboardFocusWithin);
            for (int press = 1; press <= 3; press++)
            {
                OtherKeyStroke(window, Key.Down, PhysicalKey.ArrowDown); Frame(window);
                // The list keeps focus and stays enabled while the row it moved to is read.
                Assert.True(rows.IsEnabled, "rows disabled after Down " + press);
                Assert.True(rows.IsKeyboardFocusWithin, "focus left the rows after Down " + press);
                await Until(() => window.SelectedComparisonInspections == 1 + press && Idle(), () => ComparisonText(window));
                Assert.Equal(press, rows.SelectedIndex);
                Assert.True(rows.IsKeyboardFocusWithin);
            }
            Assert.Equal(4, window.SelectedComparisonInspections);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
