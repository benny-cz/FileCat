using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Threading;

namespace FileCat.Rendering.Tests;

// M-12, review round 2, L5: the private-index view's tiles, segments and rows offer the memory view's entry menu.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheIndexedViewOffersTheEntryMenuOnTilesSegmentsAndRows()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            Click(window, "Explore selected folder"); await Until(() => IndexedReady(window, explorer, 1)); Frame(window); Frame(window);
            // A tile: the entry under the pointer is selected and read, then the menu offers its buttons' commands.
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var tile = treemap.DrawnParts.First(part => part.Item.NodeId is not null && !part.Item.Synthetic).Item;
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, tile.Key));
            var tileMenu = Assert.IsType<ContextMenu>(treemap.ContextMenu);
            await Until(() => { Frame(window); return tileMenu.IsOpen; });
            Assert.Equal(tile.NodeId, explorer.Inspection?.Row.Path.Id);
            var captions = EntryMenuCaptions(tileMenu);
            foreach (string caption in new[] { "Copy path", "Copy details", "Toggle focused mark", "Mark current members", "Add to review basket" })
                Assert.Contains(caption, captions);
            // Each item runs its button's command.
            Assert.True(IndexedSelectionCount(window, 0, 0));
            EntryMenuChoose(window, tileMenu, "Toggle focused mark");
            await Until(() => IndexedSelectionCount(window, 1, 0), () => IndexedSelectionSummary(window));
            tileMenu.Close(); Frame(window);
            // A row: Shift+F10 opens the menu for the selected row.
            list = IndexedList(window);
            var row = list.Items.OfType<AnalysisHierarchyRow>().First(entry => entry.Path.Id != tile.NodeId);
            list.SelectedItem = row; Frame(window);
            await Until(() => { Frame(window); return explorer.Inspection?.Row.Path.Id == row.Path.Id; });
            Assert.True(Assert.IsAssignableFrom<Control>(list.ContainerFromItem(row)).Focus());
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); Frame(window);
            var rowMenu = Assert.IsType<ContextMenu>(list.ContextMenu); Assert.True(rowMenu.IsOpen);
            EntryMenuChoose(window, rowMenu, "Add to review basket");
            await Until(() => IndexedSelectionCount(window, 1, 1), () => IndexedSelectionSummary(window));
            rowMenu.Close(); Frame(window);
            // The sunburst's centre is no entry: no menu.
            var mode = window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed chart mode");
            mode.SelectedIndex = 1; Frame(window); Frame(window);
            var sunburst = window.GetVisualDescendants().OfType<SunburstControl>().Single(control => control.IsEffectivelyVisible);
            var centre = new Point(sunburst.Bounds.Width / 2, sunburst.Bounds.Height / 2);
            Assert.Null(sunburst.KeyAt(centre));
            EntryMenuRightClick(window, sunburst.TranslatePoint(centre, window)!.Value);
            Frame(window); Frame(window);
            Assert.False(Assert.IsType<ContextMenu>(sunburst.ContextMenu).IsOpen);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // M-12, review round 3, n4: when the right-clicked entry is not read in time, no menu opens and the inspector's status
    // says why. Review round 4, nit 3: the read replaces that message when it ends, and the analysis status stays as it was.
    [AvaloniaFact]
    public async Task AnIndexedEntryMenuThatGivesUpWaitingSaysWhy()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        var wait = DiskSpaceWindow.IndexedEntryMenuWait;
        using var holder = new DeviceIoScheduler(); using var holding = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        Task<bool>? hold = null;
        try
        {
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            Click(window, "Explore selected folder"); await Until(() => IndexedReady(window, explorer, 1)); Frame(window); Frame(window);
            // The menu waits for nothing, and the entry is not read before it has given up: the fixture's device is held, so no
            // read there ends, from before the right-click until after it. A wait of nothing alone did not always give up: a
            // read can end before the menu waits for it, and the menu then opens for the entry it has read. So it did on a busy
            // Windows runner (CI pipeline 3179072300), and so it does every time with the test on one processor.
            DiskSpaceWindow.IndexedEntryMenuWait = TimeSpan.Zero;
            var treemap = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var tile = treemap.DrawnParts.First(part => part.Item.NodeId is not null && !part.Item.Synthetic).Item;
            // Every text the inspector's status shows, however briefly, for the messages of the checks below.
            var inspector = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Indexed inspector status");
            var said = new List<string>();
            void Said(object? sender, AvaloniaPropertyChangedEventArgs change) { if (change.Property == TextBlock.TextProperty) said.Add(change.NewValue as string ?? ""); }
            inspector.PropertyChanged += Said;
            string status = CapturedScopeStatus(window);
            hold = AnalysisIo.Run(holder, PathUtil.GetDeviceKey(fixture.Root), _ => { holding.Set(); return release.Wait(TimeSpan.FromSeconds(30)); },
                TestContext.Current.CancellationToken);
            await Until(() => holding.IsSet, () => "The fixture's device was not held.");
            EntryMenuRightClick(window, EntryMenuPointOf(window, treemap, tile.Key));
            Assert.False(Assert.IsType<ContextMenu>(treemap.ContextMenu).IsOpen, "The menu opened; the inspector said: " + string.Join(" | ", said));
            Assert.Equal(DiskSpaceWindow.EntryMenuStillReading, inspector.Text);
            release.Set();
            Assert.True(await hold);
            await Until(() => { Frame(window); return inspector.Text?.StartsWith("Captured metadata ready for ", StringComparison.Ordinal) == true; }, () => string.Join(" | ", said));
            inspector.PropertyChanged -= Said;
            Assert.Equal(status, CapturedScopeStatus(window));
        }
        finally
        {
            release.Set();
            if (hold is not null) await Task.WhenAny(hold);
            DiskSpaceWindow.IndexedEntryMenuWait = wait; window.ForceClose(); await window.WaitForIndexedCloseAsync();
        }
    }

    // M-12, review round 3, M2: grouped, a group's tile and its sunburst segment open the menu for that group, also when the
    // table's page does not list the group: the menu waits until the group has been read.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGroupsTileOrSegmentOpensTheIndexedEntryMenuForThatGroup(bool sunburst)
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync(extraExtensions: 140);
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            await SelectGrouping(window, AnalysisGroupingDimension.Extension);
            // The table by name from Z, so its first page lists the 140 small groups and not the largest one the chart draws.
            window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed table order").SelectedIndex = 3;
            window.GetVisualDescendants().OfType<CheckBox>().Single(check => AutomationLabel(check) == "Indexed descending table order").IsChecked = true;
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.EndsWith("Name · Descending", StringComparison.Ordinal) == true); });
            if (sunburst)
            {
                window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed chart mode").SelectedIndex = 1;
                Frame(window); Frame(window);
            }
            AnalysisChartControl chart = sunburst
                ? window.GetVisualDescendants().OfType<SunburstControl>().Single(control => control.IsEffectivelyVisible)
                : window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var largest = chart.DrawnParts.Where(part => part.Item.GroupDefinition is not null).MaxBy(part => part.Item.Value).Item;
            var list = IndexedList(window);
            Assert.DoesNotContain(list.Items.OfType<AnalysisDatasetGroup>(), group => group.Definition.Key == largest.Key);
            // Another group is selected first; the right-click selects and reads the largest one, then opens its menu.
            var other = list.Items.OfType<AnalysisDatasetGroup>().First();
            list.SelectedItem = other; Frame(window);
            await Until(() => { Frame(window); return IndexedDetails(window).Text?.StartsWith(AnalysisNames.Display(other.Definition.Label, 256), StringComparison.Ordinal) == true; });
            EntryMenuRightClick(window, EntryMenuPointOf(window, chart, largest.Key));
            var menu = Assert.IsType<ContextMenu>(chart.ContextMenu);
            await Until(() => { Frame(window); return menu.IsOpen; }, () => IndexedDetails(window).Text ?? "");
            Assert.StartsWith(largest.Name, IndexedDetails(window).Text ?? "");
            Assert.Contains("Mark current members", EntryMenuCaptions(menu));
            menu.Close(); Frame(window);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // M-12, review round 4, L-D: when the right-clicked group cannot be read, the entry selected before stays inspected; no
    // menu opens for it, and the inspector's status says why, with the read's error below.
    [AvaloniaFact]
    public async Task AGroupThatCannotBeReadOpensNoMenuForTheEntrySelectedBefore()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync(extraExtensions: 140);
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.FileSize, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        var held = new List<IDisposable>();
        try
        {
            await SelectGrouping(window, AnalysisGroupingDimension.Extension);
            window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed table order").SelectedIndex = 3;
            window.GetVisualDescendants().OfType<CheckBox>().Single(check => AutomationLabel(check) == "Indexed descending table order").IsChecked = true;
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.EndsWith("Name · Descending", StringComparison.Ordinal) == true); });
            var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var largest = chart.DrawnParts.Where(part => part.Item.GroupDefinition is not null).MaxBy(part => part.Item.Value).Item;
            var list = IndexedList(window);
            Assert.DoesNotContain(list.Items.OfType<AnalysisDatasetGroup>(), group => group.Definition.Key == largest.Key);
            var other = list.Items.OfType<AnalysisDatasetGroup>().First();
            list.SelectedItem = other; Frame(window);
            await Until(() => { Frame(window); return IndexedDetails(window).Text?.StartsWith(AnalysisNames.Display(other.Definition.Label, 256), StringComparison.Ordinal) == true; });
            // Every explorer request taken, so the group's read fails as an expected error, at once.
            try { while (true) held.Add(AnalysisExplorerAdmission.Acquire()); } catch (InvalidOperationException) { }
            EntryMenuRightClick(window, EntryMenuPointOf(window, chart, largest.Key));
            foreach (var owner in held) owner.Dispose();
            held.Clear();
            Frame(window);
            Assert.Contains("explorer requests", IndexedDetails(window).Text ?? "");
            Assert.False(Assert.IsType<ContextMenu>(chart.ContextMenu).IsOpen);
            var inspector = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationLabel(text) == "Indexed inspector status");
            Assert.Equal(DiskSpaceWindow.EntryMenuUnreadGroup, inspector.Text);
            // Once the group can be read, its menu opens for it.
            EntryMenuRightClick(window, EntryMenuPointOf(window, chart, largest.Key));
            var menu = Assert.IsType<ContextMenu>(chart.ContextMenu);
            await Until(() => { Frame(window); return menu.IsOpen; }, () => IndexedDetails(window).Text ?? "");
            Assert.StartsWith(largest.Name, IndexedDetails(window).Text ?? "");
            menu.Close(); Frame(window);
        }
        finally { foreach (var owner in held) owner.Dispose(); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
