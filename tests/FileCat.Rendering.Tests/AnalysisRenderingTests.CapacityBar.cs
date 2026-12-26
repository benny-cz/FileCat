using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// I-10: Volume capacity draws a stacked bar beside its figures: this analysis's observed allocation where it is known,
// the rest of the reported used space, free space, and what is reported as neither.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public void TheCapacityBarSplitsUsedSpaceIntoThisAnalysisAndTheRest()
    {
        using var styles = new ProductStyles(); ThemeManager.Apply("Classic"); // The analysis brushes for the evidence render; ProductStyles restores the theme.
        const ulong GiB = 1UL << 30;
        var sample = new AnalysisVolumeCapacity("volume-1", DateTimeOffset.UtcNow, 100 * (UInt128)GiB, 60 * (UInt128)GiB, 38 * (UInt128)GiB,
            30 * (UInt128)GiB, WholeVolumeVerified: false, MayShareCapacity: false);
        var bar = DiskSpaceWindow.CapacityBar(sample, 15 * (UInt128)GiB);
        var host = new Window { Width = 600, Height = 200, Content = new StackPanel { Margin = new Thickness(20), Children = { bar } } };
        try
        {
            host.Show(); Frame(host);
            var segments = bar.GetVisualDescendants().OfType<Grid>().First().Children.OfType<Border>().ToArray();
            Assert.Equal(4, segments.Length);
            double width = segments.Sum(segment => segment.Bounds.Width);
            // 15 of 100 GiB is this analysis's, 45 the rest of the used space, 38 free and 2 neither.
            Assert.Equal(0.15, segments[0].Bounds.Width / width, 0.02);
            Assert.Equal(0.45, segments[1].Bounds.Width / width, 0.02);
            Assert.Equal(0.38, segments[2].Bounds.Width / width, 0.02);
            string legend = string.Join(" | ", bar.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text?.Replace(' ', ' ')));
            Assert.Contains("This analysis " + DiskSpaceViewModel.Bytes(15 * (UInt128)GiB), legend);
            Assert.Contains("Other used " + DiskSpaceViewModel.Bytes(45 * (UInt128)GiB), legend);
            Assert.Contains("Free " + DiskSpaceViewModel.Bytes(38 * (UInt128)GiB), legend);
            Assert.Contains("Neither used nor free " + DiskSpaceViewModel.Bytes(2 * (UInt128)GiB), legend);
            var frame = bar.GetVisualDescendants().OfType<Border>().First(border => (AutomationProperties.GetName(border) ?? "").StartsWith("Capacity bar:", StringComparison.Ordinal));
            Assert.Equal("Capacity bar: " + DiskSpaceViewModel.Bytes(60 * (UInt128)GiB) + " used of " + DiskSpaceViewModel.Bytes(100 * (UInt128)GiB) + ", " +
                DiskSpaceViewModel.Bytes(15 * (UInt128)GiB) + " of it by this analysis, " + DiskSpaceViewModel.Bytes(38 * (UInt128)GiB) + " free", AutomationProperties.GetName(frame));
            // The evidence render: these synthetic figures, so no machine's volume shows.
            string output = Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
            using (var image = new RenderTargetBitmap(new PixelSize(600, 200))) { image.Render(host); image.Save(Path.Combine(output, "i10-capacity-bar.png"), new PngBitmapEncoderOptions()); }
        }
        finally { host.Close(); }

        // Without a known allocation the used space is one part; a tiny share still shows.
        var plain = DiskSpaceWindow.CapacityBar(sample with { UsedBytes = 99 * (UInt128)GiB, FreeBytes = 1 }, null);
        var other = new Window { Width = 600, Height = 200, Content = plain };
        try
        {
            other.Show(); Frame(other);
            var parts = plain.GetVisualDescendants().OfType<Grid>().First().Children.OfType<Border>().ToArray();
            Assert.Equal(3, parts.Length);
            Assert.True(parts[1].Bounds.Width >= 2, $"The free sliver is {parts[1].Bounds.Width} px wide.");
            Assert.DoesNotContain(plain.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("This analysis", StringComparison.Ordinal) == true);
        }
        finally { other.Close(); }
    }

    [AvaloniaFact]
    public async Task NativeVolumeCapacityDrawsTheBarWithThisAnalysisShare()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        using var model = new DiskSpaceViewModel(fixture.Services);
        string source = Directory.CreateDirectory(Path.Combine(fixture.Root, "capacity-bar")).FullName;
        File.WriteAllBytes(Path.Combine(source, "data.bin"), new byte[1 << 20]);
        var window = new DiskSpaceWindow(null, null, new AnalysisSessionAdmission()) { Width = 1180, Height = 780 };
        window.AddSession(model, [source]); window.Show();
        try
        {
            await model.StartAsync([source]);
            await Until(() => { Frame(window); return model.Phase == AnalysisPhase.Finished && model.Tree is not null; }, timeout: TimeSpan.FromSeconds(25));
            Assert.Equal(AnalysisMetric.OnDisk, model.Metric);
            var ribbon = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "AnalysisVolumeCapacity");
            Click(ribbon); Frame(window);
            await Until(() => { Frame(window); return window.GetVisualDescendants().Any(control => AutomationProperties.GetAutomationId(control) == "AnalysisCapacityBar"); });
            var bar = window.GetVisualDescendants().OfType<Control>().Single(control => AutomationProperties.GetAutomationId(control) == "AnalysisCapacityBar");
            string legend = string.Join(" | ", bar.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text?.Replace(' ', ' ')));
            // A single-location analysis opens on its folder (M-02), which holds the whole analysis: its share shows.
            Assert.Equal(DiskSpaceViewModel.SingleRootFolder(model.Tree!), model.PublishedReportView.Scope);
            Assert.Contains("This analysis " + DiskSpaceViewModel.Bytes(model.Tree!.Projection.Totals.Known), legend);
            Assert.Contains("Free ", legend);
            Click(window, "Close"); Frame(window);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); await model.CloseCompletion; }
    }
}
