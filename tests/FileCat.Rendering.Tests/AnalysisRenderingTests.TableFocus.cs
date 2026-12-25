using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TablePublicationPreservesKeyboardRoutingWithoutTakingFocusFromAnEditor()
    {
        foreach (int pointerX in new[] { 20, 65 })
        {
            using var styles = new ProductStyles(); using var model = new DiskSpaceViewModel(Fixture());
            await model.RebuildAsync(true); var prepared = model.Tree;
            var window = new DiskSpaceWindow { Height = 960 }; window.AddSession(model); window.Show();
            try
            {
                // L-21: showing the tab keeps its projection; no rebuild runs at attach to wait for.
                Assert.Same(prepared, model.Tree);
                void Frame() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(2); }
                Frame();
                var list = window.GetVisualDescendants().OfType<ListBox>().Single(c => AutomationLabel(c) == "Ranked analysis entries");
                var row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(0));
                // 65 stands for the row's body, past its mark box: its name, after the folder's arrow (I-03).
                var point = row.TranslatePoint(new Point(pointerX == 65 ? RowNameX(row) : pointerX, row.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                // M-02: one folder opens on its children, so the first row is its largest child.
                Assert.Equal("n:2", model.Selection.Focus); Assert.True(list.IsKeyboardFocusWithin);
                Assert.Equal(pointerX == 20, window.FocusManager?.GetFocusedElement() is CheckBox);
                // A completed scan can still publish its final projection after the first row is clicked.
                // Replacing the recorded row must leave keyboard commands routed through the table.
                model.Metric = AnalysisMetric.FileSize; await model.RebuildAsync(true); Frame();
                Assert.Equal("n:2", model.Selection.Focus); Assert.True(list.IsKeyboardFocusWithin);
                Assert.Equal(pointerX == 20, window.FocusManager?.GetFocusedElement() is CheckBox);
                bool marked = model.Selection.Marks.Contains(2ul);
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                Assert.Equal(!marked, model.Selection.Marks.Contains(2ul));
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await Until(() => model.Selection.Scope == "n:2"); Frame();
                var editor = window.GetVisualDescendants().OfType<TextBox>().Single(c => c.IsEffectivelyVisible && c.PlaceholderText == "Search within observations…");
                Assert.True(editor.Focus()); model.Sort = AnalysisTableSort.Name;
                await model.RebuildAsync(true); Frame(); Assert.Same(editor, window.FocusManager?.GetFocusedElement());
            }
            finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        }
    }
}
