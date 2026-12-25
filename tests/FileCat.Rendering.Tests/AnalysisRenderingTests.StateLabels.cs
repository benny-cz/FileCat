using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-03: recorded states read as words, never as enum names.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public void RecordedStatesReadAsWords()
    {
        var camel = new Regex("[a-z][A-Z]");
        var labels = Enum.GetValues<MeasurementState>().SelectMany(state => new[] { DiskSpaceViewModel.MeasurementLabel(state), DiskSpaceViewModel.MetadataLabel(state) })
            .Concat(Enum.GetValues<AnalysisOrigin>().Select(DiskSpaceViewModel.OriginLabel))
            .Concat(Enum.GetValues<NamespaceCoverage>().Select(DiskSpaceViewModel.CoverageLabel))
            .Concat(Enum.GetValues<AnalysisFreshness>().Select(DiskSpaceViewModel.FreshnessLabel))
            .Concat(Enum.GetValues<AnalysisPhase>().Select(DiskSpaceViewModel.PhaseLabel))
            .Concat(Enum.GetValues<AnalysisMetric>().Select(DiskSpaceViewModel.MeasureHeading)).ToArray();
        Assert.All(labels, label => Assert.False(camel.IsMatch(label), label));
        Assert.Equal("Metadata unreadable", DiskSpaceViewModel.MetadataLabel(MeasurementState.Failed));
        Assert.Equal("possibly out of date", DiskSpaceViewModel.FreshnessLabel(AnalysisFreshness.PossiblyStale));
        Assert.Equal("Rescanning", DiskSpaceViewModel.PhaseLabel(AnalysisPhase.Refreshing));
        Assert.Equal("On disk", DiskSpaceViewModel.MeasureHeading(AnalysisMetric.OnDisk));
    }
    // Review round 2, L2: the kinds, missing measurements and unavailable values the views print read as words too.
    [AvaloniaFact]
    public void KindsAndMissingOrUnavailableMeasurementsReadAsWords()
    {
        var camel = new Regex("[a-z][A-Z]");
        Assert.All(Enum.GetValues<AnalysisKind>(), kind => Assert.False(camel.IsMatch(DiskSpaceViewModel.KindLabel(kind)), kind.ToString()));
        Assert.Equal("Folder", DiskSpaceViewModel.KindLabel(AnalysisKind.Directory));
        Assert.Equal("Special entry", DiskSpaceViewModel.KindLabel(AnalysisKind.Special));
        var missing = Enum.GetValues<MeasurementState>().Where(state => state != MeasurementState.Known).ToDictionary(state => state, _ => 3UL);
        string text = DiskSpaceViewModel.MissingLabel(missing);
        Assert.All(missing.Keys, state => Assert.Contains(DiskSpaceViewModel.MeasurementLabel(state) + ": 3", text));
        foreach (string name in new[] { "Failed", "Unsupported", "Pending" }) Assert.DoesNotContain(name, text);
        Assert.Equal("None recorded", DiskSpaceViewModel.MissingLabel(new Dictionary<MeasurementState, ulong>()));
        Assert.Equal("Unavailable · Could not be read", DiskSpaceViewModel.UnavailableLabel(MeasurementState.Failed));
    }

    // Review round 2, L2: a marked folder is described as a folder, not by the enum name "Directory".
    [AvaloniaFact]
    public async Task TheMarksReviewNamesAnEntrysKindInWords()
    {
        using var styles = new ProductStyles(); using var model = new DiskSpaceViewModel(Fixture());
        model.Selection.MarkCaptured([3]); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow(); window.AddSession(model); window.Show(); Frame(window);
        try
        {
            await Until(() => model.MarkVisibility is not null); Click(window, "Review marked entries");
            await Until(() => window.GetVisualDescendants().OfType<ListBox>().Any(list => AutomationLabel(list) == "Captured marked entries")); Frame(window);
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Captured marked entries");
            list.SelectedIndex = 0; Frame(window);
            string details = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Captured marked entry details").Text ?? "";
            Assert.StartsWith("Captured entry 3 · Folder · ", details);
            Click(window, "Keep files / Close review");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); await model.CloseCompletion; }
    }
}
