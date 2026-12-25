using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-03: the window speaks plainly: a plain summary, the value column named after the measure, paths without \\?\.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>Every text the window shows: text blocks, string contents of controls, and the shown choice of a combo box.</summary>
    private static string[] WordingShown(Window window) => window.GetVisualDescendants().OfType<Visual>().Where(visual => visual.IsEffectivelyVisible)
        .Select(visual => visual switch { TextBlock text => text.Text, ContentControl { Content: string content } => content, ComboBox { SelectedItem: string item } => item, _ => null })
        .OfType<string>().ToArray();

    [AvaloniaFact]
    public async Task VisibleWordingIsPlainAndPathsLoseTheLongPathPrefix()
    {
        using var styles = new ProductStyles();
        var s = LayoutFixture();
        s = s with { Roots = [s.Roots[0] with { DisplayLocator = @"\\?\C:\Fixture", CanonicalLocator = @"\\?\C:\Fixture", NameRules = AnalysisNameRules.Windows }] };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780, FontSize = 13 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Rows.Length == 14);
            model.Focus("n:10"); Frame(window); Frame(window);
            var shown = WordingShown(window);
            foreach (string engineering in new[] { "Active metric", "observed file paths", @"\\?\" })
                Assert.DoesNotContain(shown, text => text.Contains(engineering, StringComparison.Ordinal));
            // The plain summary: the amount and its measure, in the user's culture, without "known".
            var headline = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "AnalysisReadingAmount");
            Assert.DoesNotContain("known", headline.Text);
            Assert.Equal(DiskSpaceViewModel.Bytes(105 * 40_960UL) + " on disk", headline.Text?.Replace('\u00a0', ' '));
            Assert.Contains(shown, text => text == "14 files" || text == 14.ToString("N0") + " files");
            // The value column is named after the measure, and the focused path shows as people write it.
            Assert.Contains(shown, text => text.StartsWith("On disk", StringComparison.Ordinal));
            Assert.Contains(shown, text => text.Contains(@"C:\Fixture\entry-00.mp4", StringComparison.Ordinal));
            // The copied path keeps the prefix, which opens long paths reliably.
            Assert.StartsWith(@"\\?\C:\Fixture\", model.FocusedPath());
            string output = Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
            using var frame = new RenderTargetBitmap(new PixelSize(1180, 780)); frame.Render(window);
            frame.Save(Path.Combine(output, "m03-plain-summary.png"), new PngBitmapEncoderOptions());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // M-03, review round 2, L1: the private-index view reads as plainly, for a folder and for a group.
    [AvaloniaFact]
    public async Task TheIndexedReadingIsPlainForFoldersAndGroups()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1180, Height = 780, FontSize = 13 };
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.OnDisk, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var headline = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "AnalysisReadingAmount");
            string Plain(string? text) => (text ?? "").Replace(' ', ' ');
            await Until(() => { Frame(window); return explorer.Page is not null && Plain(headline.Text).Length > 0; });
            var page = explorer.Page!;
            var totals = page.Scope?.Totals ?? explorer.Totals; var logical = page.Scope?.Logical ?? explorer.LogicalTotals;
            // The amount and its measure, without "known" or the measure's title; then the files and their size.
            Assert.Equal(DiskSpaceViewModel.Bytes(AnalysisGroupedChart.Area(totals, AnalysisMetric.OnDisk)) + " on disk", Plain(headline.Text));
            string facts = logical.Files.ToString("N0") + (logical.Files == 1 ? " file · " : " files · ") + DiskSpaceViewModel.Bytes(logical.KnownBytes) + " in files";
            Assert.Contains(WordingShown(window), text => Plain(text).StartsWith(facts, StringComparison.Ordinal));
            Assert.DoesNotContain(WordingShown(window), text => text.Contains("matching file paths", StringComparison.Ordinal));
            // A group reads the same way.
            await SelectGrouping(window, AnalysisGroupingDimension.Extension); Frame(window);
            Assert.DoesNotContain("known", headline.Text); Assert.DoesNotContain("—", headline.Text);
            Assert.EndsWith(" on disk", Plain(headline.Text));
            Assert.DoesNotContain(WordingShown(window), text => text.Contains("matching file paths", StringComparison.Ordinal));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
