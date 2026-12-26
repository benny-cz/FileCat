using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows;

namespace FileCat.Rendering.Tests;

// M-03, review round 3, L3: the private-index reading says "some sizes unknown" when the measure's own values are missing, as
// the memory view's reading does, also when every file size is known.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheIndexedReadingSaysSomeSizesUnknownWhenTheMeasuresOwnValuesAreMissing()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture(); var token = TestContext.Current.CancellationToken;
        await using (var prepared = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, token, indexedStorage: false)) { }
        string path = profile.Services.Paths.AnalysisSnapshotsDirectory;
        // The render fixture: three files whose sizes are all known; one of them has no recorded allocation.
        var snapshot = Fixture();
        Assert.All(snapshot.Objects, item => Assert.True(item.LogicalLength.IsKnown));
        Assert.Contains(snapshot.Facts, fact => !fact.Measurement.IsKnown);
        var entry = await AnalysisIo.Run(profile.Services.Io, PathUtil.GetDeviceKey(path), cancellation =>
        {
            using AnalysisPrivateDirectory directory = OperatingSystem.IsWindows() ? new WindowsAnalysisPrivateDirectory(Path.GetDirectoryName(path)!, Path.GetFileName(path))
                : new UnixAnalysisPrivateDirectory(Path.GetDirectoryName(path)!, Path.GetFileName(path));
            using var store = new AnalysisPrivateInventoryStore(directory, leaveOpen: true); var catalog = new AnalysisSavedCatalog(store);
            catalog.SaveNew("partly-unmeasured.fcdsa", snapshot, Guid.NewGuid(), AnalysisSavedView.Default with { Metric = AnalysisMetric.OnDisk }, cancellation);
            using var entries = catalog.Read(cancellation); return Assert.Single(entries.Entries);
        }, token);
        var window = new DiskSpaceWindow();
        try
        {
            await window.AddSavedIndexedSessionAsync(profile.Services, entry.Name, entry, token); window.Show(); Frame(window);
            bool Says(string words) => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                text.Text?.Replace((char)0xA0, ' ').Contains(words, StringComparison.Ordinal) == true);
            await Until(() => { Frame(window); return Says(" on disk"); });
            Assert.True(Says("some sizes unknown"), string.Join(" | ", WordingShown(window)));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
