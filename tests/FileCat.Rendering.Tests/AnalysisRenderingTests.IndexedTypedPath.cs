using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task IndexedTypedPathOpensAnOffPageFileFromTheCaptureAndRestoresKeyboardFocus()
    {
        Assert.SkipUnless(DesktopReleaseFeatures.IndexedPathEntry, "Use an indexed-path staging build.");
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow();
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window);
            var order = window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed table order");
            var descending = window.GetVisualDescendants().OfType<CheckBox>().Single(check => AutomationLabel(check) == "Indexed descending table order");
            order.SelectedIndex = 3; descending.IsChecked = false;
            await Until(() => { Frame(window); return explorer.Page is { Sort: AnalysisHierarchySort.Name, Descending: false }; });
            Click(window, "Go to…"); Frame(window);
            var entry = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Captured path");
            Assert.True(entry.IsEffectivelyVisible);
            Assert.Contains("Enter goes to", AutomationProperties.GetHelpText(entry));
            entry.Text = Path.Combine(fixture.Lease!.Descriptor.Roots.Single().DisplayLocator, "file-0299.bin");
            Assert.True(entry.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            // The row is selected before the awaited navigation returns and closes the entry: wait for both (a CI run on
            // ubuntu-24.04 asserted in between, 17 December 2026).
            await Until(() =>
            {
                Frame(window);
                return list.SelectedItem is AnalysisHierarchyRow { Path.Name: "file-0299.bin" } &&
                    explorer.Page is { ParentId: 1, Children.Offset: > 128 } && !entry.IsEffectivelyVisible;
            }, () => $"status '{CapturedScopeStatus(window)}', page {explorer.Page?.ParentId}/{explorer.Page?.Children.Offset}, entry visible {entry.IsEffectivelyVisible}");
            Assert.False(entry.IsEffectivelyVisible);
            Assert.True(list.IsKeyboardFocusWithin);
            Assert.Equal(AnalysisKind.File, Assert.IsType<AnalysisHierarchyRow>(list.SelectedItem).Path.Kind);
            Assert.Equal(fixture.Payload, File.ReadAllBytes(fixture.PayloadPath));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task IndexedTypedPathKeepsTheScopeWhenAFilterHidesTheMatchAndExplainsGroupedView()
    {
        Assert.SkipUnless(DesktopReleaseFeatures.IndexedPathEntry, "Use an indexed-path staging build.");
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow();
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files,
            new("name:file-0001.bin"), TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window);
            var before = explorer.Page?.ParentId;
            var selected = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            list.SelectedItem = selected;
            Click(window, "Go to…"); Frame(window);
            var entry = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Captured path");
            entry.Text = Path.Combine(fixture.Lease!.Descriptor.Roots.Single().DisplayLocator, "file-0299.bin");
            Assert.True(entry.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => { Frame(window); return CapturedScopeStatus(window).Contains("hidden by the current filter", StringComparison.Ordinal); },
                () => CapturedScopeStatus(window));
            Assert.True(entry.IsEffectivelyVisible);
            Assert.Equal(before, explorer.Page?.ParentId);
            Assert.Same(selected, list.SelectedItem);
            Assert.Contains("Clear the filter", CapturedScopeStatus(window));
            var status = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Indexed analysis status");
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Frame(window); Assert.False(entry.IsEffectivelyVisible);

            GroupingSelector(window).SelectedIndex = (int)AnalysisGroupingDimension.Extension;
            await Until(() => { Frame(window); return GroupReady(window) && list.Items.OfType<AnalysisDatasetGroup>().Any(); });
            Click(window, "Go to…"); Frame(window);
            Assert.Contains("Choose the captured folders view", CapturedScopeStatus(window));
            Assert.False(entry.IsEffectivelyVisible);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
