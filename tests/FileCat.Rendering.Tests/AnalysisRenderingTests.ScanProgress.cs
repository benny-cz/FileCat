using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-13: a scan shows its progress in the summary line, and nothing above the chart moves while it runs.
public sealed partial class AnalysisRenderingTests
{
    // The default size, H-01's smaller one and widths where the line wraps more. Before the summary line reserved room for
    // its readings (19 December 2026), a scan at 980 px moved the chart down while it ran and back up when it ended, and
    // at 700 px moved Coverage details to another line; CI saw the chart move at 1180 px on three runners.
    [AvaloniaTheory]
    [InlineData(true, 1180)]
    [InlineData(false, 1180)]
    [InlineData(true, 1000)]
    [InlineData(true, 980)]
    [InlineData(true, 820)]
    [InlineData(true, 700)]
    public async Task AScanShowsItsProgressAndNothingAboveTheChartMoves(bool wholeVolume, int width)
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(fixture.Root, "volume")).FullName;
        for (int folder = 0; folder < 4; folder++)
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(input, "folder" + folder)).FullName, "data.bin"), new byte[64 * 1024]);
        using var gate = new SemaphoreSlim(0); int waiting = 0;
        // The native scan waits before listing each folder until the test lets it go on.
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        {
            if (!directory.Name.StartsWith("folder", StringComparison.Ordinal)) return;
            Interlocked.Increment(ref waiting);
            try { gate.Wait(TimeSpan.FromSeconds(25), cancellation); } finally { Interlocked.Decrement(ref waiting); }
        }
        using var model = new DiskSpaceViewModel(fixture.Services, path => OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path, null, BeforeChildren, null)
            : new UnixAnalysisBackend(path, null, BeforeChildren, null));
        // A test cannot scan a whole volume: it stands in a whole-volume capacity sample of 2.5 folders' worth of used space,
        // so the bytes read pass it before the scan ends.
        if (wholeVolume)
            model.CapacitiesForTests = () => ImmutableDictionary<string, AnalysisVolumeCapacity>.Empty.Add("1",
                new("fixture-volume", DateTimeOffset.UtcNow, 1 << 30, 160 * 1024, (1 << 30) - 160 * 1024, (1 << 30) - 160 * 1024, true, false));
        var window = new DiskSpaceWindow { Width = width, Height = 780 };
        Task? run = null;
        try
        {
            window.AddSession(model, [input]); window.Show(); Frame(window);
            run = model.StartAsync([input]);
            // The scan has read the volume's root and its folders' names, and waits at the first folder.
            await Until(() => model.Running && Volatile.Read(ref waiting) > 0, () => model.Status, TimeSpan.FromSeconds(25));
            await Until(() => { Frame(window); return model.Tree?.Snapshot.Nodes.Count(node => node.Kind == AnalysisKind.Directory) == 5; },
                () => model.Status, TimeSpan.FromSeconds(25));
            Frame(window); Frame(window);
            var start = AboveTheChart(window);
            var line = window.GetVisualDescendants().OfType<ReservedWrapPanel>().Single();
            Assert.Contains(line.Children, child => child.IsVisible && ReservedWrapPanel.GetReservedWidth(child) > 0);
            Assert.True(wholeVolume == ScanProgressShown(window)!.Contains('%'), ScanProgressShown(window));
            var percents = new List<int>();
            for (int folder = 0; folder < 4; folder++)
            {
                // L-01: the progress counts files; its help splits the paths into files and folders.
                string paths = (folder + 1).ToString("N0", CultureInfo.CurrentCulture) + (folder == 0 ? " file · " : " files · ");
                // The scan reports progress at most every 250 ms, so each folder is let go after that long.
                await Task.Delay(300); gate.Release();
                await Until(() => { Frame(window); return ScanProgressShown(window)?.Contains(paths, StringComparison.Ordinal) == true || model.Phase == AnalysisPhase.Finished; },
                    () => ScanProgressShown(window) ?? model.Status, TimeSpan.FromSeconds(25));
                string shown = ScanProgressShown(window)!;
                Steady(start, AboveTheChart(window), $"with \"{shown}\"");
                if (model.Phase == AnalysisPhase.Finished) continue;
                if (wholeVolume)
                {
                    int percent = int.Parse(shown[..shown.IndexOf('%')], CultureInfo.CurrentCulture);
                    Assert.InRange(percent, 0, 99); percents.Add(percent);
                    Assert.True(ScanProgressBar(window) is { IsEffectivelyVisible: true } bar && (int)bar.Value == percent, shown);
                }
                else { Assert.DoesNotContain("%", shown); Assert.False(ScanProgressBar(window)?.IsEffectivelyVisible == true); }
            }
            await run.WaitAsync(TimeSpan.FromSeconds(25));
            await Until(() => model.Phase == AnalysisPhase.Finished, () => model.Status, TimeSpan.FromSeconds(25));
            await model.RebuildAsync(true); Frame(window); Frame(window);
            string final = ScanProgressShown(window)!;
            Assert.Contains((4).ToString("N0", CultureInfo.CurrentCulture) + " files · ", final, StringComparison.Ordinal);
            string detail = AutomationProperties.GetHelpText(window.GetVisualDescendants().OfType<StackPanel>().Single(panel => AutomationProperties.GetName(panel) == "Scan progress"))!;
            Assert.StartsWith("Read: 4 files, 5 folders (9 paths), ", detail, StringComparison.Ordinal);
            if (wholeVolume)
            {
                // The percentage never went down, stayed below 100% while the scan ran and reads 100% at its end.
                Assert.Equal(percents.Order(), percents); Assert.Equal(99, percents[^1]);
                Assert.StartsWith("100% · ", final, StringComparison.Ordinal);
                Assert.Equal(100, (int)ScanProgressBar(window)!.Value);
            }
            else Assert.DoesNotContain("%", final);

            // Nothing above the chart moved between the start and the end of the scan.
            var end = AboveTheChart(window);
            Steady(start, end, "at the end");
            foreach (string name in new[] { "Save…", "Compare…", "Mark…" })
                Assert.True(Math.Abs(start.Controls[name].X - end.Controls[name].X) < 1, $"{name} moved from {start.Controls[name]} to {end.Controls[name]}.");

            // The first change of view after the scan ends the reservations: the line takes its own widths again.
            Assert.Contains(line.Children, child => child.IsVisible && ReservedWrapPanel.GetReservedWidth(child) > 0);
            string folderKey = AnalysisTree.Key(model.Tree!.Snapshot.Nodes.First(node => node.Name == "folder0").Id);
            model.Focus(folderKey, open: true);
            await Until(() => { Frame(window); return model.Selection.Scope == folderKey; }, () => model.Status, TimeSpan.FromSeconds(25));
            Frame(window);
            Assert.All(line.Children, child => Assert.Equal(0, ReservedWrapPanel.GetReservedWidth(child)));
        }
        finally { gate.Release(8); if (run is not null) await run.WaitAsync(TimeSpan.FromSeconds(25)); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    /// <summary>
    /// Nothing above the chart moved since <paramref name="start"/>: the chart and the row of each named control. When the
    /// chart moves, the message lists what was above it at both times (a loaded Windows runner once saw it 21 px lower, in
    /// pipeline 3219658454, before the message said what grew).
    /// </summary>
    private static void Steady((double ChartTop, Dictionary<string, Rect> Controls, string Texts) start,
        (double ChartTop, Dictionary<string, Rect> Controls, string Texts) now, string when)
    {
        Assert.True(Math.Abs(start.ChartTop - now.ChartTop) < 1,
            $"The chart moved from {start.ChartTop} to {now.ChartTop} {when}. Above it at the start: {start.Texts}. Then: {now.Texts}.");
        foreach (var (name, bounds) in start.Controls)
            if (now.Controls.TryGetValue(name, out var after))
                Assert.True(Math.Abs(bounds.Y - after.Y) < 1 && Math.Abs(bounds.Height - after.Height) < 1, $"{name} moved from {bounds} to {after} {when}.");
    }

    private static string? ScanProgressShown(Window window) => window.GetVisualDescendants().OfType<StackPanel>()
        .SingleOrDefault(panel => AutomationProperties.GetName(panel) == "Scan progress" && panel.IsEffectivelyVisible)?
        .Children.OfType<TextBlock>().Single().Text;
    private static ProgressBar? ScanProgressBar(Window window) => window.GetVisualDescendants().OfType<ProgressBar>()
        .SingleOrDefault(bar => AutomationProperties.GetName(bar) == "Scan progress");

    /// <summary>The chart's top and the bounds of the named controls above it, in window coordinates.</summary>
    private static (double ChartTop, Dictionary<string, Rect> Controls, string Texts) AboveTheChart(Window window)
    {
        var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
        double top = chart.TranslatePoint(default, window)!.Value.Y;
        var controls = new Dictionary<string, Rect>(StringComparer.Ordinal);
        foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible && control is Button or ComboBox or TextBox or AnalysisViewSwitch))
        {
            string? name = AutomationProperties.GetName(control) is { Length: > 0 } label ? label : (control as Button)?.Content as string;
            if (string.IsNullOrEmpty(name) || control.TranslatePoint(default, window) is not { } at || at.Y >= top) continue;
            controls.TryAdd(name, new Rect(at, control.Bounds.Size));
        }
        var texts = window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))
            .Select(text => (text.Text, At: text.TranslatePoint(default, window), text.Bounds.Height))
            .Where(item => item.At is { } at && at.Y < top)
            .Select(item => $"\"{item.Text}\" at {item.At!.Value.Y:0}+{item.Height:0}");
        return (top, controls, string.Join(", ", texts));
    }
}
