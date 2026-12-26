using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-04: no partial badge while the scan runs, and afterwards the coverage of the scope being viewed.
public sealed partial class AnalysisRenderingTests
{
    private static (string Text, bool Warning) ScopeCoverageShown(Window window)
    {
        var line = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "AnalysisReadingCoverage");
        return (line.Text ?? "", line.GetVisualParent() is Border { BorderThickness.Left: > 0 });
    }

    [AvaloniaFact]
    public async Task ThePartialBadgeBelongsToTheScopeWhoseFoldersWereNotRead()
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        s = s with
        {
            Coverage = NamespaceCoverage.Partial,
            Nodes = s.Nodes.SetItem(2, s.Nodes[2] with { MetadataState = MeasurementState.Failed }),
            Issues = [new AnalysisIssue("enumeration-unavailable", 3)]
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            // The folder holding the unread one is partial, and says how many folders here were not read.
            Assert.Equal(("Partial · 1 folder here couldn't be read", true), ScopeCoverageShown(window));
            // A fully read folder shows no partial badge, and names what is unread elsewhere.
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2"); Frame(window);
            Assert.Equal(("This folder complete · 1 folder elsewhere unread", false), ScopeCoverageShown(window));
            // The unread folder itself is partial.
            model.Back(); await Until(() => model.Selection.Scope == "n:1");
            model.Focus("n:3", open: true); await Until(() => model.Selection.Scope == "n:3"); Frame(window);
            Assert.Equal(("Partial · 1 folder here couldn't be read", true), ScopeCoverageShown(window));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task ARunningScanShowsResultsSoFarWithoutAWarning()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Path.Combine(fixture.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "held"));
        File.WriteAllBytes(Path.Combine(input, "read.bin"), new byte[7]);
        File.WriteAllBytes(Path.Combine(input, "held", "later.bin"), new byte[5]);
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The native scan reads the folder, then waits before listing "held", so it stays running with results.
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        {
            if (directory.Name != "held") return;
            entered.TrySetResult(); gate.Wait(TimeSpan.FromSeconds(25), cancellation);
        }
        using var model = new DiskSpaceViewModel(fixture.Services, path => OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path, null, BeforeChildren, null)
            : new UnixAnalysisBackend(path, null, BeforeChildren, null));
        var window = new DiskSpaceWindow();
        Task? run = null;
        try
        {
            window.AddSession(model, [input]); window.Show(); Frame(window);
            run = model.StartAsync([input]);
            await Until(() => entered.Task.IsCompleted && model.Running && model.Tree?.Snapshot.Nodes.Any(node => node.Name == "read.bin") == true,
                () => model.Status, TimeSpan.FromSeconds(25)); Frame(window);
            Assert.Equal(("Scanning · results so far", false), ScopeCoverageShown(window));
            gate.Set(); await run.WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken);
            await Until(() => model.Phase == AnalysisPhase.Finished, () => model.Status); await model.RebuildAsync(true); Frame(window);
            Assert.Equal(("Complete", false), ScopeCoverageShown(window));
        }
        finally { gate.Set(); if (run is not null) await run.WaitAsync(TimeSpan.FromSeconds(25)); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task AStoppedScanReadsStoppedAndPartialNotComplete()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Path.Combine(fixture.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "held"));
        File.WriteAllBytes(Path.Combine(input, "read.bin"), new byte[7]);
        File.WriteAllBytes(Path.Combine(input, "held", "never-listed.bin"), new byte[5]);
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The scan reads the folder, then waits before listing "held"; Stop ends it there, with no issue for "held".
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        {
            if (directory.Name != "held") return;
            entered.TrySetResult(); gate.Wait(TimeSpan.FromSeconds(25), cancellation);
        }
        using var model = new DiskSpaceViewModel(fixture.Services, path => OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path, null, BeforeChildren, null)
            : new UnixAnalysisBackend(path, null, BeforeChildren, null));
        var window = new DiskSpaceWindow();
        Task? run = null;
        try
        {
            window.AddSession(model, [input]); window.Show(); Frame(window);
            run = model.StartAsync([input]);
            await Until(() => entered.Task.IsCompleted && model.Running && model.Tree?.Snapshot.Nodes.Any(node => node.Name == "read.bin") == true,
                () => model.Status, TimeSpan.FromSeconds(25));
            model.Stop();
            await Until(() => model.Phase == AnalysisPhase.Stopped, () => model.Status); await model.RebuildAsync(true); Frame(window);
            Assert.Equal(NamespaceCoverage.Partial, model.Tree!.Snapshot.Coverage);
            // The folder the scan never listed has no issue, yet the scope that holds it is not complete.
            Assert.DoesNotContain(model.Tree.Snapshot.Issues, issue => issue.NodeId is { } id && model.Tree.Snapshot.Nodes.Any(node => node.Id == id && node.Name == "held"));
            Assert.Equal(("Stopped · partial results", true), ScopeCoverageShown(window));
        }
        finally { gate.Set(); if (run is not null) await run.WaitAsync(TimeSpan.FromSeconds(25)); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaTheory]
    [InlineData("ntfs")]
    [InlineData("stopped")]
    [InlineData("unplaced")]
    public async Task APartialCaptureWithoutIssuesOnItsEntriesIsPartialInEveryScope(string kind)
    {
        using var styles = new ProductStyles();
        var s = Fixture();
        // Partial with no entry to blame: a Fast NTFS capture (which folders its records covered is not known), a stopped
        // one recorded and opened later, and one whose issue is tied to no entry.
        s = kind switch
        {
            "ntfs" => s with
            {
                Coverage = NamespaceCoverage.Partial,
                CoverageDetails = new AnalysisCoverageRecord(0, 0, 0, true, 0, 0, 0, 0, System.Collections.Immutable.ImmutableDictionary<MeasurementState, ulong>.Empty, 0, 0, [])
                { Qualification = new(false, 3, false, false) }
            },
            "stopped" => s with { Coverage = NamespaceCoverage.Partial, Phase = AnalysisPhase.Stopped },
            _ => s with { Coverage = NamespaceCoverage.Partial, Issues = [new AnalysisIssue("source-unavailable", null)] }
        };
        using var model = new DiskSpaceViewModel(s); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            string expected = kind switch
            {
                "ntfs" => "Partial results · which folders were read is unknown",
                "stopped" => "Stopped · partial results",
                _ => "Partial results · some contents were not read"
            };
            Assert.Equal((expected, true), ScopeCoverageShown(window));
            // A folder whose entries were all read is not complete either: its gaps cannot be ruled out.
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2"); Frame(window);
            Assert.Equal((expected, true), ScopeCoverageShown(window));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
