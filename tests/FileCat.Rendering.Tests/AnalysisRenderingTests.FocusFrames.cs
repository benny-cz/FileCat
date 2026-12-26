using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-15: Rescan all's frame takes the keyboard only while Rescan all is off (to give its reason); a working command is one Tab stop.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task ACommandsFrameTakesTheKeyboardOnlyWhileTheCommandIsOff()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(fixture.Root, "frames")).FullName;
        File.WriteAllText(Path.Combine(input, "kept.txt"), "kept");
        using var imported = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await imported.RebuildAsync(true);
        using var live = new DiskSpaceViewModel(fixture.Services);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(imported); window.Show(); Frame(window);
            Border Frame_() => window.GetVisualDescendants().OfType<Border>().Single(border => border.IsEffectivelyVisible && AutomationProperties.GetName(border) == "Rescan all locations");
            Button Rescan() => (Button)Frame_().Child!;
            // Imported observations cannot be rescanned: the frame takes the keyboard to say why.
            Assert.False(Rescan().IsEnabled); Assert.True(Frame_().Focusable);
            window.AddSession(live, [input]); Frame(window);
            await live.StartAsync([input]);
            await Until(() => { Frame(window); return live.Phase == AnalysisPhase.Finished && Rescan().IsEnabled; }, () => live.Status, TimeSpan.FromSeconds(25));
            // A working Rescan all is one Tab stop: the button, not its frame.
            Assert.False(Frame_().Focusable);
            var before = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible && control.Focusable && control.IsEffectivelyEnabled)
                .TakeWhile(control => !ReferenceEquals(control, Rescan()) && !ReferenceEquals(control, Frame_())).LastOrDefault();
            Assert.NotNull(before);
            Assert.True(before!.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null); window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Frame(window);
            Assert.Same(Rescan(), window.FocusManager?.GetFocusedElement());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); await live.CloseCompletion; }
    }
}
