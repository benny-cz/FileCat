using Avalonia.Headless.XUnit;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-18: "C:" scans the drive's root; a path that took a current folder ("C:foo") is shown for review first.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ABareDriveScansItsRootAndADriveRelativePathAsksForReview()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Drive letters are Windows paths.");
        OrdinaryPreparation(); using var fixture = new PreparationFixture();
        string drive = Path.GetPathRoot(fixture.Root)![..2];
        var requested = new List<string>();
        IAnalysisBackend Prepare(string path) { lock (requested) requested.Add(path); return new PreparedSource(path); }

        using (var model = new DiskSpaceViewModel(fixture.Services, Prepare))
        {
            await model.StartAsync([drive]);
            Assert.Equal(drive + "\\", Assert.Single(requested));
            Assert.DoesNotContain("Review the resolved locations", model.Status, StringComparison.Ordinal);
            model.Stop();
        }

        requested.Clear();
        using (var model = new DiskSpaceViewModel(fixture.Services, Prepare))
        {
            await model.StartAsync([drive + "fixture-relative"]);
            string resolved = Assert.Single(requested);
            Assert.True(Path.IsPathFullyQualified(resolved));
            Assert.Contains("Review the resolved locations", model.Status, StringComparison.Ordinal);
            Assert.Contains("fixture-relative", model.ResolvedTargets, StringComparison.Ordinal);
            Assert.Equal(AnalysisPhase.Ready, model.Phase);
        }
    }
}
