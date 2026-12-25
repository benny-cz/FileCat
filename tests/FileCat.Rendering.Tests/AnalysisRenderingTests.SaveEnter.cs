using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-21: Enter in the Save name box keeps Cancel as the default but says that nothing was saved; both Open dialogs open by default.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task EnterInTheSaveNameSaysNothingWasSavedAndBothOpenDialogsOpenByDefault()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(fixture.Services, ImportedFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow(); window.AddSession(model); window.Show();
        try
        {
            Frame(window);
            Click(window, "Save…"); Frame(window);
            var name = window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Inventory filename");
            Assert.True(name.Focus()); Frame(window);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => !window.GetVisualDescendants().OfType<TextBox>().Any(box => AutomationLabel(box) == "Inventory filename"));
            Assert.Equal("Not saved: press Save new inventory to save.", model.Status);
            Assert.False(Directory.Exists(fixture.Services.Paths.AnalysisSnapshotsDirectory) && Directory.GetFiles(fixture.Services.Paths.AnalysisSnapshotsDirectory, "*.fcdsa").Length != 0);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }

        // The private-index view's Open dialog defaults to opening too, as the memory view's does.
        await using var source = await IndexedFixture.CreateAsync();
        var indexed = new DiskSpaceWindow();
        try
        {
            await indexed.AddIndexedSessionAsync(source.Lease!, AnalysisMetric.FileSize, new(""), TestContext.Current.CancellationToken, fixture.Services); indexed.Show(); Frame(indexed);
            Click(indexed, "Open saved…");
            await Until(() => indexed.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Open inventory")));
            Assert.True(indexed.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Open inventory")).IsDefault);
            Assert.False(indexed.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Cancel") && button.IsEffectivelyVisible).IsDefault);
            Click(indexed, "Cancel");
        }
        finally { indexed.ForceClose(); await indexed.WaitForIndexedCloseAsync(); }
    }
}
