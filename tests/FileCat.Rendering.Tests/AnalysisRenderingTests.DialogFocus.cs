using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-22: after the Save dialog is cancelled, the keyboard is back on Save…, not on the tab strip.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task CancellingSaveFromTheKeyboardReturnsTheKeyboardToSave()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(fixture.Services, ImportedFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 }; window.AddSession(model); window.Show();
        try
        {
            Frame(window);
            var save = window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save…") && button.IsEffectivelyVisible);
            await Until(() => { Frame(window); return save.IsEffectivelyEnabled; });
            Assert.True(save.Focus(NavigationMethod.Tab)); Frame(window);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<TextBox>().Any(box => AutomationLabel(box) == "Inventory filename"); });
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Until(() => { Frame(window); return !window.GetVisualDescendants().OfType<TextBox>().Any(box => AutomationLabel(box) == "Inventory filename"); });
            await Until(() => { Frame(window); return ReferenceEquals(window.FocusManager?.GetFocusedElement(), save); },
                () => "Focused: " + window.FocusManager?.GetFocusedElement(), TimeSpan.FromSeconds(5));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
