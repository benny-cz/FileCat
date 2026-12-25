using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;

namespace FileCat.Rendering.Tests;

// M-23: both tab kinds resolve keys through the shared keymap: remapped Mark and Parent, Ctrl+F and Alt+Left/Right.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task RemappedMarkAndParentWorkInBothTabKinds()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var map = new Keymap(CommandRegistry.CreateDefault(), new Dictionary<string, string[]> { [CommandIds.DiskSpaceMark] = ["M"], [CommandIds.DiskSpaceParent] = ["U"] });
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow(keymap: () => map) { Width = 1180, Height = 780 };
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); Frame(window); }
        try
        {
            // The memory tab.
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1");
            var ranked = window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries");
            model.Focus("n:3"); Assert.True(ranked.Focus()); Frame(window);
            Press(Key.M, PhysicalKey.M); Assert.Contains(3UL, model.Selection.Marks);
            model.Focus("n:2", open: true); await Until(() => model.Selection.Scope == "n:2"); Assert.True(ranked.Focus()); Frame(window);
            Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt); await Until(() => model.Selection.Scope == "n:1");
            Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt); await Until(() => model.Selection.Scope == "n:2");
            Press(Key.U, PhysicalKey.U); await Until(() => model.Selection.Scope == "n:1");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Assert.Equal("Filter observations", AutomationLabel(Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement())));

            // The private-index tab, with the same keymap.
            var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
            window.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1; Frame(window);
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<ListBox>().Any(list => AutomationLabel(list) == "Indexed analysis entries" && list.IsEffectivelyVisible); });
            var list = IndexedList(window);
            await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(); });
            var top = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            list.SelectedItem = top; Assert.True(list.Focus()); Frame(window);
            Press(Key.M, PhysicalKey.M); await Until(() => IndexedSelectionCount(window, 1, 0));
            Click(window, "Explore selected folder"); await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.ParentId == top.Path.Id));
            Assert.True(list.Focus()); Frame(window);
            Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt); await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Id == top.Path.Id));
            Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt); await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.ParentId == top.Path.Id));
            Assert.True(list.Focus()); Frame(window);
            Press(Key.U, PhysicalKey.U); await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Id == top.Path.Id));
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Assert.Equal("Search within observations…", Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement()).PlaceholderText);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
