using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-12: the setup form leaves its blank rows out, says what is wrong when nothing is left, and its only row's Remove is off and
// says why.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task SetupIgnoresBlankRowsAndItsOnlyRowsRemoveSaysWhyItIsOff()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(fixture.Root, "rows")).FullName;
        Directory.CreateDirectory(Path.Combine(input, "Cache"));
        File.WriteAllText(Path.Combine(input, "Cache", "skipped.bin"), "skipped");
        File.WriteAllText(Path.Combine(input, "kept.txt"), "kept");
        using var model = new DiskSpaceViewModel(fixture.Services);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, [""]); window.Show(); Frame(window);
            Button Remove(int row) => window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button) == "Remove analysis location " + row);
            TextBox Location(int row) => window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Analysis location " + row);
            // The only row cannot be removed, and its Remove says why.
            Assert.False(Remove(1).IsEnabled);
            Assert.Contains("keeps one location row", Avalonia.Automation.AutomationProperties.GetHelpText(Remove(1)));
            // Nothing typed: the status says to enter a location.
            Click(window, "Start analysis"); Frame(window);
            Assert.Equal(DiskSpaceViewModel.LocationCountProblem([""]), model.Status);
            Assert.Equal("Enter a location to scan, or choose folders or files.", model.Status);
            // A second row: both rows can be removed. The first stays blank; the second is the folder, with its own exclusion.
            Click(window, "Add location"); Frame(window);
            Assert.True(Remove(1).IsEnabled); Assert.True(Remove(2).IsEnabled);
            Location(2).Text = input;
            ShowSetupOptions(window);
            window.GetVisualDescendants().OfType<Expander>().Single(control => control.Header as string == "Exclude folders…").IsExpanded = true; Frame(window);
            window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Excluded folders for location 2").Text = "Cache";
            Click(window, "Start analysis");
            // The blank row is left out: the folder is scanned, and its exclusion stays with it.
            await Until(() => model.Phase == AnalysisPhase.Finished && model.Tree is not null, () => model.Status, TimeSpan.FromSeconds(25));
            var snapshot = model.Tree!.Snapshot;
            Assert.Single(snapshot.Roots);
            Assert.Contains(snapshot.Nodes, node => node.Name == "kept.txt");
            Assert.Contains(snapshot.Nodes, node => node.Name == "Cache" && !node.IncludedByPolicy);
            Assert.DoesNotContain(snapshot.Nodes, node => node.Name == "skipped.bin");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); await model.CloseCompletion; }
    }

    [Fact]
    public void LocationProblemsSayWhatIsWrong()
    {
        Assert.Equal("Enter a location to scan, or choose folders or files.", DiskSpaceViewModel.LocationCountProblem([]));
        Assert.Equal("A location is blank. Enter it, or remove it before starting.", DiskSpaceViewModel.LocationCountProblem(["/a", " "]));
        Assert.StartsWith("Choose at most 32 locations.", DiskSpaceViewModel.LocationCountProblem([.. Enumerable.Range(0, 33).Select(index => "/r" + index)]));
    }
}
