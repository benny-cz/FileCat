using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-17: history rows say which location was scanned.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task HistoryRowsNameTheScannedLocations()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture();
        var token = TestContext.Current.CancellationToken;
        profile.Services.Settings.AnalysisPreferences = new() { RollingHistory = new(true, 10) };
        string parent = Path.Combine(profile.Root, "scanned places");
        string alpha = Path.Combine(parent, "Alpha photos"), beta = Path.Combine(parent, "Beta music");
        foreach (string folder in new[] { alpha, beta })
        {
            Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "item.txt"), folder);
            var outcome = await CaptureMoreHistoryAsync(profile, folder);
            Assert.Equal(AnalysisRollingCaptureState.Saved, outcome?.State);
        }
        var page = await profile.Services.AnalysisHistory.ReadHistoryPageAsync(0, token);
        Assert.Equal(2, page.Rows.Length);
        Assert.Contains(page.Rows, row => row.ToString().StartsWith("Alpha photos · ", StringComparison.Ordinal));
        Assert.Contains(page.Rows, row => row.ToString().StartsWith("Beta music · ", StringComparison.Ordinal));
        Assert.All(page.Rows, row => Assert.Contains(" · On disk · copy ", row.ToString(), StringComparison.Ordinal));
        Assert.All(page.Rows, row => Assert.Contains("scanned places", row.ToString(), StringComparison.Ordinal));

        // The browser's list shows the same rows.
        using var ui = new HistoryDialogFixture();
        var browser = AnalysisHistoryBrowser.ShowAsync(profile.Services, ui.Dialogs, token);
        await Until(() => ui.Window.GetVisualDescendants().OfType<ListBox>().Any(list => AutomationLabel(list) == "Rolling history entries")); Frame(ui.Window);
        var list = ui.Window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Rolling history entries");
        string shown = string.Join('\n', list.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        Assert.Contains("Alpha photos", shown, StringComparison.Ordinal); Assert.Contains("Beta music", shown, StringComparison.Ordinal);
        ui.Click("Close"); await browser.WaitAsync(TimeSpan.FromSeconds(10), token);

        // The name and the folder it is in, shortened from the left when long.
        char separator = Path.DirectorySeparatorChar; string top = OperatingSystem.IsWindows() ? "C:\\" : "/";
        string home = top + "Users" + separator + "me";
        Assert.Equal("Downloads · " + home, AnalysisHistoryRow.PlaceOf([("Downloads", home + separator + "Downloads")]));
        Assert.Equal(top, AnalysisHistoryRow.PlaceOf([("", top)]));
        string deep = top + string.Join(separator, Enumerable.Range(0, 12).Select(i => "level" + i)) + separator + "Target";
        string place = AnalysisHistoryRow.PlaceOf([("Target", deep), ("Other", top + "Other")])!.ToString();
        Assert.StartsWith("Target · …" + separator, place, StringComparison.Ordinal);
        Assert.EndsWith(separator + "level11 + 1 more", place, StringComparison.Ordinal);
    }

    // M-17 and M-03, review round 2, L8: a branch refresh records its root by its canonical locator, with the long-path
    // prefix; its history row shows the path as people write it.
    [AvaloniaFact]
    public void AHistoryRowShowsABranchRefreshsLocatorWithoutTheLongPathPrefix()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Long-path prefixes are Windows paths.");
        Assert.Equal(@"sub · C:\Users\me\Downloads", AnalysisHistoryRow.PlaceOf([("sub", @"\\?\C:\Users\me\Downloads\sub")]));
        Assert.Equal(@"Downloads · \\server\share", AnalysisHistoryRow.PlaceOf([("", @"\\?\UNC\server\share\Downloads")]));
        Assert.DoesNotContain(@"\\?\", AnalysisHistoryRow.PlaceOf([("", @"\\?\D:\")]));
    }
}
