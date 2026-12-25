using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// L-20: recorded times read in local time everywhere, and default filenames take invariant ISO dates, whatever the calendar.
public sealed partial class AnalysisRenderingTests
{
    [Fact]
    public void RecordedTimesReadInLocalTimeAndFileStampsInInvariantDigits()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // Under a Buddhist calendar the culture's own year is 2569; a filename keeps the Gregorian ISO date.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            var moment = new DateTime(2026, 12, 9, 21, 48, 5);
            Assert.StartsWith("2569", moment.ToString("yyyy-MM-dd HHmmss", CultureInfo.CurrentCulture));
            Assert.Equal("2026-12-09 214805", DiskSpaceViewModel.FileStamp(moment));
        }
        finally { CultureInfo.CurrentCulture = culture; }
        var utc = new DateTimeOffset(2026, 12, 9, 20, 48, 0, TimeSpan.Zero);
        var local = utc.ToLocalTime();
        Assert.Equal(local.ToString("g", CultureInfo.CurrentCulture) + " (" + local.ToString("zzz", CultureInfo.InvariantCulture) + ")", DiskSpaceViewModel.LocalTime(utc));
        // An interval within one day gives the end's time only, and the offset once.
        string interval = DiskSpaceViewModel.LocalInterval(utc, utc.AddMinutes(2));
        Assert.Equal(local.ToString("g", CultureInfo.CurrentCulture) + " – " + local.AddMinutes(2).ToString("t", CultureInfo.CurrentCulture) +
            " (" + local.ToString("zzz", CultureInfo.InvariantCulture) + ")", interval);
        Assert.DoesNotContain("Z", interval);
    }

    [AvaloniaFact]
    public async Task TheSaveDialogShowsLocalTimesAndAnInvariantDefaultName()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(fixture.Services, ImportedFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow(); window.AddSession(model); window.Show();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            Frame(window);
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            Click(window, "Save…"); Frame(window);
            var name = window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Inventory filename");
            Assert.Matches(@"^Analysis 20\d\d-\d\d-\d\d \d{6}\.fcdsa$", name.Text);
            var identity = model.Tree!.Snapshot.Identity;
            string observed = "Observed " + DiskSpaceViewModel.LocalInterval(identity.StartedUtc, identity.ObservedUtc);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text?.Contains(observed, StringComparison.Ordinal) == true);
            Click(window, "Cancel");
        }
        finally { CultureInfo.CurrentCulture = culture; window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
