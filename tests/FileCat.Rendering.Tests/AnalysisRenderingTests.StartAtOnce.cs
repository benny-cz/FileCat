using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// M-09: "Disk usage…" on a panel folder scans at once; the setup form is for "Always show options" and new analyses.
public sealed partial class AnalysisRenderingTests
{
    private static Expander SetupOptions(Window window) => window.GetVisualDescendants().OfType<Expander>()
        .Single(expander => expander.Header as string == "Options");

    /// <summary>Opens the setup form's Options, where the scan's choices live (M-09).</summary>
    private static void ShowSetupOptions(Window window)
    {
        Frame(window);
        SetupOptions(window).IsExpanded = true;
        Frame(window);
    }

    [AvaloniaTheory]
    [InlineData(380, 430)]
    [InlineData(1180, 780)]
    public async Task TheSetupFormShowsTheLocationsAndStartWithTheOptionsFolded(int width, int height)
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(fixture.Services);
        var window = new DiskSpaceWindow { Width = width, Height = height };
        try
        {
            window.AddSession(model, [fixture.Root]); window.Show(); Frame(window); Frame(window);
            var start = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == "Start analysis");
            var at = start.TranslatePoint(default, window)!.Value;
            Assert.True(at.X >= 0 && at.Y >= 0 && at.X + start.Bounds.Width <= window.ClientSize.Width + .5 && at.Y + start.Bounds.Height <= window.ClientSize.Height + .5,
                "Start clipped: " + at + " / " + start.Bounds + " in " + window.ClientSize);
            // Start sits right under the location it scans, before the folded options.
            var location = window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Analysis location 1");
            var locationAt = location.TranslatePoint(default, window)!.Value;
            var options = SetupOptions(window);
            Assert.False(options.IsExpanded);
            Assert.True(at.Y > locationAt.Y && at.Y - (locationAt.Y + location.Bounds.Height) < 48, $"Start at {at.Y}, location ends {locationAt.Y + location.Bounds.Height}");
            Assert.True(options.TranslatePoint(default, window)!.Value.Y > at.Y);
            // The scan's choices and the helper notice are under Options, out of the way until opened.
            foreach (string label in new[] { "Allocation components", "Use a private index for standard analysis" })
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible && AutomationLabel(control) == label);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Content as string is "Fast NTFS scan…" or "Resource limits…");
            ShowSetupOptions(window);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible && AutomationLabel(control) == "Allocation components");
            Assert.Contains(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible && AutomationLabel(box) == "Always show options before scanning");
            string output = System.IO.Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
            using var image = new RenderTargetBitmap(new PixelSize(width, height)); image.Render(window);
            image.Save(System.IO.Path.Combine(output, $"setup-m09-{width}x{height}.png"), new PngBitmapEncoderOptions());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task DiskUsageOnAPanelFolderShowsResultsWithoutAnotherClickUnlessOptionsAreAlwaysShown()
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string source = Directory.CreateDirectory(System.IO.Path.Combine(profile.Root, "source")).FullName;
        File.WriteAllText(System.IO.Path.Combine(source, "scan-this.bin"), "keep");
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        main.Show();
        try
        {
            Assert.False(profile.Services.Settings.AnalysisPreferences.AlwaysShowOptions);
            var tab = vm.ActiveTab!;
            tab.Navigate(Location.FileSystem(source));
            await Until(() => tab.Listing.State == ListingState.Complete);
            // From the panel folder the scan starts at once: results, no setup form, no other click.
            await vm.ExecuteAsync(CommandIds.DiskSpace);
            var analyzer = profile.Services.DiskSpace.Window!;
            await Until(() => analyzer.HasTemporaryWork && analyzer.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text?.StartsWith("Finished", StringComparison.Ordinal) == true),
                () => ComparisonText(analyzer), TimeSpan.FromSeconds(20));
            Assert.DoesNotContain(analyzer.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Content as string == "Start analysis");
            await Until(() => { Frame(analyzer); return analyzer.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "scan-this.bin"); },
                () => ComparisonText(analyzer));

            // "Always show options" is in a new analysis's Options, and it is saved with the settings.
            Click(analyzer, "New analysis");
            ShowSetupOptions(analyzer);
            var always = analyzer.GetVisualDescendants().OfType<CheckBox>().Single(box => box.IsEffectivelyVisible && AutomationLabel(box) == "Always show options before scanning");
            Assert.False(always.IsChecked == true);
            always.IsChecked = true; Frame(analyzer);
            Assert.True(profile.Services.Settings.AnalysisPreferences.AlwaysShowOptions);

            // Now the panel command shows the setup form for the folder, with its options open, and scans nothing yet.
            int tabs = analyzer.SessionCount;
            await vm.ExecuteAsync(CommandIds.DiskSpace);
            await Until(() => analyzer.SessionCount == tabs + 1);
            Assert.Equal(new[] { source }, DiskSpaceEntryRoots(analyzer));
            Assert.True(SetupOptions(analyzer).IsExpanded);
            var start = analyzer.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Start analysis");
            Assert.True(start.IsEnabled);
            Dispatcher.UIThread.RunJobs(); Frame(analyzer);
            Assert.DoesNotContain(analyzer.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text?.StartsWith("Scanning", StringComparison.Ordinal) == true);
        }
        finally { await CloseDiskSpaceEntryAsync(profile.Services, vm, main); }
    }
}
