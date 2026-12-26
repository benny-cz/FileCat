using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-02: one folder opens on its children, and "All locations" is the root only when there are two or more locations.
public sealed partial class AnalysisRenderingTests
{
    private static string[] SingleFolderTrail(Window window) => window.GetVisualDescendants().OfType<WrapPanel>()
        .Single(panel => AutomationLabel(panel) == "Analysis location breadcrumbs").GetVisualDescendants().OfType<TextBlock>()
        .Where(text => text.IsEffectivelyVisible && text.Text is { Length: > 0 } and not "›").Select(text => text.Text!).ToArray();

    [AvaloniaFact]
    public async Task OneFolderOpensOnItsChildrenAndTwoLocationsKeepAllLocations()
    {
        using var styles = new ProductStyles();
        using var single = new DiskSpaceViewModel(LayoutFixture()); await single.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(single); window.Show(); Frame(window);
            // The table lists the folder's children, and the breadcrumb starts at the folder.
            await Until(() => single.Rows.Length == 14); Frame(window);
            Assert.Equal("n:1", single.Selection.Scope);
            Assert.All(single.Rows, row => Assert.Equal("n:1", row.ParentKey));
            Assert.Equal(["Fixture"], single.Breadcrumbs.Select(part => part.Label));
            Assert.Equal(["Fixture"], SingleFolderTrail(window));
            // The folder is the top: Up stays there.
            Click(window, "Up"); await single.RebuildAsync(true); Frame(window);
            Assert.Equal("n:1", single.Selection.Scope); Assert.Null(single.Selection.BackScope);
            // Two locations: "All locations" is the root of the trail and lists both.
            var s = LayoutFixture();
            var two = s with
            {
                Roots = s.Roots.Add(new("second", "file", "Other", "/other", "other-device", IdentityAssurance.Verified, "Other")),
                Nodes = s.Nodes.Add(new AnalysisNode(99, "second", 0, "Other", AnalysisKind.Directory))
            };
            using var both = new DiskSpaceViewModel(two); await both.RebuildAsync(true);
            window.AddSession(both); Frame(window);
            await Until(() => both.Rows.Length == 2); Frame(window);
            Assert.Equal(AnalysisTree.RootKey, both.Selection.Scope);
            Assert.Equal(["All locations"], both.Breadcrumbs.Select(part => part.Label));
            Assert.Equal(["All locations"], SingleFolderTrail(window));
            both.Focus("n:1", open: true); await Until(() => both.Selection.Scope == "n:1"); Frame(window);
            Assert.Equal(["All locations", "Fixture"], both.Breadcrumbs.Select(part => part.Label));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task AScannedFolderOpensOnItsChildren()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(fixture.Root, "scanned")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "inner"));
        File.WriteAllBytes(Path.Combine(input, "large.bin"), new byte[8192]);
        File.WriteAllBytes(Path.Combine(input, "inner", "small.bin"), new byte[16]);
        using var model = new DiskSpaceViewModel(fixture.Services) { Metric = AnalysisMetric.FileSize };
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model, [input]); window.Show(); Frame(window);
            await model.StartAsync([input]);
            await Until(() => model.Phase == AnalysisPhase.Finished, timeout: TimeSpan.FromSeconds(25));
            await model.RebuildAsync(true); Frame(window);
            await Until(() => model.Rows.Length == 2);
            Assert.Equal(["large.bin", "inner"], model.Rows.Select(row => row.Name));
            Assert.Equal(model.Selection.Scope, Assert.Single(model.Breadcrumbs).Key); Assert.NotEqual(AnalysisTree.RootKey, model.Selection.Scope);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
