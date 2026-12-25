using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// I-03: the memory table is a tree, as in TreeSize: folder rows open under themselves, every column sorts within each folder,
// the chart's deep tiles open their folders, and the keyboard and assistive technology see the tree.
public sealed partial class AnalysisRenderingTests
{
    private static ListBox TreeList(Window window) =>
        window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationLabel(box) == "Ranked analysis entries");

    private static AnalysisTreeItem TreeRow(DiskSpaceViewModel model, string name) => model.Rows.Single(row => row.Name == name);

    /// <summary>The middle of a table row's name, across from its folder arrow and icon, in the row's coordinates.</summary>
    private static double RowNameX(Control row)
    {
        var name = row.GetVisualDescendants().OfType<TextBlock>().First(text => text.Name == "RowName");
        return name.TranslatePoint(new Point(name.Bounds.Width / 2, 0), row)!.Value.X;
    }

    private static Control TreeContainer(ListBox list, DiskSpaceViewModel model, AnalysisTreeItem row) =>
        Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(model.Rows.IndexOf(row)));

    private static void PointerClick(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
        Frame(window);
    }

    /// <summary>The rows the tree table should show: each folder's rows in the table's order, those of an open one under it.</summary>
    private static string[] ExpectedTree(DiskSpaceViewModel model)
    {
        var tree = model.Tree!; var keys = new List<string>();
        void Add(string parent)
        {
            using var order = AnalysisTableOrder.Apply(tree.ChildrenOf(parent), model.Sort, model.SortDescending);
            foreach (var row in order.Rows) { keys.Add(row.Key); if (model.IsExpanded(row.Key)) Add(row.Key); }
        }
        Add(model.Selection.Scope);
        return [.. keys];
    }

    private static async Task<(DiskSpaceViewModel Model, DiskSpaceWindow Window)> TreeWindow(AnalysisSnapshot snapshot, string chart = "Treemap",
        Func<ImmutableArray<AnalysisTreeItem>, AnalysisTableSort, bool, CancellationToken, AnalysisOrderedRows>? order = null)
    {
        var model = order is null ? new DiskSpaceViewModel(snapshot) : new DiskSpaceViewModel(snapshot, order);
        model.Chart = chart; await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        window.AddSession(model); window.Show(); Frame(window);
        await Until(() => model.Selection.Scope == "n:1" && model.Rows.Length > 0); Frame(window);
        return (model, window);
    }

    [AvaloniaFact]
    public async Task OpeningAFolderRowShowsItsRowsIndentedWithSharesOfItThatAddUpToOneHundredPercent()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            var list = TreeList(window); var top = model.Rows.Select(row => row.Key).ToArray();
            var documents = TreeRow(model, "Documents");
            var children = model.Tree!.ChildrenOf(documents.Key);
            Assert.Equal(3, children.Length);
            // A click on the folder's arrow opens it: its rows follow it, one level in.
            PointerClick(window, window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button) == "Expand Documents"));
            await Until(() => model.Rows.Length == top.Length + children.Length); Frame(window);
            Assert.True(model.IsExpanded(documents.Key));
            int at = model.Rows.IndexOf(documents);
            Assert.Equal(children.Select(row => row.Key).Order(), model.Rows.Skip(at + 1).Take(children.Length).Select(row => row.Key).Order());
            double IconX(AnalysisTreeItem row)
            {
                var icon = TreeContainer(list, model, row).GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                    .Single(path => AutomationProperties.GetName(path) is { Length: > 0 });
                return icon.TranslatePoint(new Point(0, 0), list)!.Value.X;
            }
            double folderIcon = IconX(documents);
            int shown = 0;
            foreach (var child in children)
            {
                var row = model.Rows.Single(entry => entry.Key == child.Key);
                Assert.Equal(1, model.TableRow(row)!.Value.Depth);
                Assert.True(IconX(row) >= folderIcon + 12, $"{row.Name} is not indented under Documents.");
                // Each row shows its share of Documents as a bar and in figures.
                var grid = TreeContainer(list, model, row).GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 7);
                var cell = grid.Children.OfType<Grid>().Single(control => Grid.GetColumn(control) == 3);
                var track = cell.Children.OfType<Grid>().Single();
                var bar = Assert.Single(track.Children.OfType<Border>());
                string figure = cell.Children.OfType<TextBlock>().Single().Text!;
                int tenths = Assert.NotNull(ShareTenths(figure));
                Assert.Equal(model.TableRow(row)!.Value.Share, tenths);
                Assert.InRange(bar.Bounds.Width / track.Bounds.Width, tenths / 1000.0 - .02, tenths / 1000.0 + .02);
                shown += tenths;
            }
            // The shown shares of the folder's rows add up to exactly 100.0 %: rounded down they fall short, and the
            // largest remainders make up the difference (M-07).
            Assert.Equal(1000, shown);
            Assert.True(children.Sum(row => (int)(row.Value * 1000 / documents.Value)) < 1000);
            // Collapsing hides them again.
            PointerClick(window, window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button) == "Collapse Documents"));
            await Until(() => model.Rows.Length == top.Length);
            Assert.Equal(top, model.Rows.Select(row => row.Key));
            Assert.False(model.IsExpanded(documents.Key));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    [AvaloniaFact]
    public async Task EveryColumnSortsBothWaysFromItsHeaderAndTheKeyboardWithRowsKeptUnderTheirFolders()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            foreach (string name in new[] { "Documents", "Downloads", "Projects", "Media" })
            {
                model.SetExpanded(TreeRow(model, name).Key, true);
                await Until(() => model.FirstTableChild(TreeRow(model, name).Key) is not null);
            }
            model.SetExpanded(TreeRow(model, "src").Key, true);
            await Until(() => model.Rows.Length > 400 && model.Rows.Select(row => row.Key).SequenceEqual(ExpectedTree(model)));
            Button Header(string label) => window.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && AutomationLabel(button)?.StartsWith("Order by " + label, StringComparison.Ordinal) == true);
            async Task<(AnalysisTableSort Sort, bool Descending)> Ordered(Action activate)
            {
                var before = model.Rows;
                activate(); await model.RebuildAsync(true);
                await Until(() => !model.Rows.Equals(before) && model.Rows.Select(row => row.Key).SequenceEqual(ExpectedTree(model)),
                    () => $"{model.Sort} {(model.SortDescending ? "descending" : "ascending")}: " + string.Join(", ", model.Rows.Take(12).Select(row => row.Name)));
                return (model.Sort, model.SortDescending);
            }
            string measure = DiskSpaceViewModel.MeasureHeading(model.Tree!.Projection.Metric);
            var columns = new (string Label, AnalysisTableSort Sort)[]
            {
                ("Name", AnalysisTableSort.Name), (measure, AnalysisTableSort.ActiveMetric), ("% of parent", AnalysisTableSort.ActiveMetric),
                ("File size", AnalysisTableSort.FileSize), ("Files", AnalysisTableSort.FilePaths), ("State", AnalysisTableSort.MeasurementState)
            };
            foreach (var (label, sort) in columns)
            {
                // From the header: a click orders the table by the column; a second click reverses the order.
                var first = await Ordered(() => PointerClick(window, Header(label)));
                var second = await Ordered(() => PointerClick(window, Header(label)));
                Assert.Equal(sort, first.Sort); Assert.Equal(sort, second.Sort); Assert.NotEqual(first.Descending, second.Descending);
                Assert.EndsWith(second.Descending ? ", now descending" : ", now ascending", AutomationLabel(Header(label)), StringComparison.Ordinal);
                // From the keyboard: the focused header answers Enter and Space alike.
                var header = Header(label); Assert.True(header.Focus());
                var third = await Ordered(() => { window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); });
                Assert.True(Header(label).Focus());
                var fourth = await Ordered(() => { window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null); window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null); });
                Assert.Equal(sort, third.Sort); Assert.Equal(sort, fourth.Sort);
                Assert.NotEqual(second.Descending, third.Descending); Assert.NotEqual(third.Descending, fourth.Descending);
                if (label == "% of parent")
                {
                    // Within each folder the shares are in order too.
                    foreach (var group in model.Rows.Where(row => model.TableRow(row)?.Share is not null).GroupBy(row => row.ParentKey))
                    {
                        var shares = group.Select(row => model.TableRow(row)!.Value.Share!.Value).ToArray();
                        Assert.Equal(model.SortDescending ? shares.OrderDescending() : shares.Order(), shares);
                    }
                }
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    [AvaloniaFact]
    public async Task ClickingATileThreeLevelsDownOpensItsFoldersSelectsItsRowInViewAndADeepRowHighlightsItsTile()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture());
        try
        {
            var list = TreeList(window);
            // The smallest folders first, and the 400 rows of src open above Media, so Media's rows start far down the list.
            model.SortDescending = false; await model.RebuildAsync(true);
            await Until(() => model.Rows[0].Name == "Projects");
            model.SetExpanded(TreeRow(model, "Projects").Key, true); await Until(() => model.Rows.Any(row => row.Name == "src"));
            model.SetExpanded(TreeRow(model, "src").Key, true); await Until(() => model.Rows.Length > 400); Frame(window);
            var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var tree = model.Tree!;
            var (video, bounds, _) = Assert.Single(chart.DrawnParts, part => part.Item.Name == "summer.mp4");
            var folders = new List<string>();
            for (string key = tree.ParentOf(video.Key); key != model.Selection.Scope; key = tree.ParentOf(key)) folders.Add(key);
            Assert.True(folders.Count >= 3, "summer.mp4 is " + folders.Count + " folders below the table's top level.");
            Assert.All(folders, folder => Assert.False(model.IsExpanded(folder)));
            var origin = chart.TranslatePoint(new Point(0, 0), window)!.Value;
            window.MouseDown(origin + bounds.Center, MouseButton.Left); window.MouseUp(origin + bounds.Center, MouseButton.Left); Frame(window);
            // Its folders open down from the table's top level, and its row is selected and scrolled into view.
            await Until(() => list.SelectedItem is AnalysisTreeItem { Name: "summer.mp4" }); Frame(window); Frame(window);
            Assert.Equal("n:1", model.Selection.Scope);
            Assert.All(folders, folder => Assert.True(model.IsExpanded(folder), tree.NameOf(folder)));
            var row = model.Rows.Single(entry => entry.Key == video.Key);
            Assert.Equal(folders.Count, model.TableRow(row)!.Value.Depth);
            Assert.True(model.Rows.IndexOf(row) > 400);
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(viewer.Offset.Y > 0, "The list did not scroll.");
            var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(list.SelectedIndex));
            double y = container.TranslatePoint(new Point(0, 0), viewer)!.Value.Y;
            Assert.InRange(y, -0.5, viewer.Viewport.Height - container.Bounds.Height + 0.5);
            Assert.Equal(video.Key, chart.DrawnFocus);
            // Selecting a deep row from the keyboard highlights its tile.
            container.Focus(); OtherKeyStroke(window, Key.Up, PhysicalKey.ArrowUp); Frame(window);
            var summer = Assert.IsType<AnalysisTreeItem>(list.SelectedItem);
            Assert.Equal("Summer", summer.Name); Assert.Equal(summer.Key, model.Selection.Focus);
            Assert.True(model.TableRow(summer)!.Value.Depth >= 3);
            Assert.Equal(summer.Key, chart.DrawnFocus);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    [AvaloniaFact]
    public async Task ArrowKeysMoveByShownRowsOpenAndCloseFoldersAndNeverReachTheRoot()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            var list = TreeList(window);
            string Focused() => Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Name;
            var seen = new List<string?>();
            async Task Press(Key key, PhysicalKey physical, Func<bool> done)
            {
                OtherKeyStroke(window, key, physical); Frame(window);
                await Until(done, () => key + ": focus " + model.Selection.Focus + ", rows " + string.Join(", ", model.Rows.Take(8).Select(row => row.Name)));
                Frame(window); seen.Add(model.Selection.Focus);
            }
            Assert.True(list.Focus()); OtherKeyStroke(window, Key.Home, PhysicalKey.Home); Frame(window);
            Assert.Equal("Media", Focused());
            string media = TreeRow(model, "Media").Key;
            // Right opens the folder and stays on it; Right again goes to its first row.
            await Press(Key.Right, PhysicalKey.ArrowRight, () => model.Rows.Any(row => row.Name == "2026"));
            Assert.Equal("Media", Focused()); Assert.True(model.IsExpanded(media));
            await Press(Key.Right, PhysicalKey.ArrowRight, () => Focused() == "2026");
            // Down and Up move by the rows shown: past the closed 2026 to Documents, and back.
            await Press(Key.Down, PhysicalKey.ArrowDown, () => Focused() == "Documents");
            await Press(Key.Up, PhysicalKey.ArrowUp, () => Focused() == "2026");
            await Press(Key.Up, PhysicalKey.ArrowUp, () => Focused() == "Media");
            await Press(Key.Down, PhysicalKey.ArrowDown, () => Focused() == "2026");
            await Press(Key.Right, PhysicalKey.ArrowRight, () => model.Rows.Any(row => row.Name == "Trips"));
            await Press(Key.Right, PhysicalKey.ArrowRight, () => Focused() == "Trips");
            // Left on a closed row goes to its folder; on an open one it closes it.
            await Press(Key.Left, PhysicalKey.ArrowLeft, () => Focused() == "2026");
            await Press(Key.Left, PhysicalKey.ArrowLeft, () => !model.Rows.Any(row => row.Name == "Trips"));
            Assert.Equal("2026", Focused());
            await Press(Key.Left, PhysicalKey.ArrowLeft, () => Focused() == "Media");
            await Press(Key.Left, PhysicalKey.ArrowLeft, () => !model.Rows.Any(row => row.Name == "2026"));
            Assert.Equal("Media", Focused()); Assert.False(model.IsExpanded(media));
            // On the table's top level, Left stays: the selection never jumps to the scope or the root.
            OtherKeyStroke(window, Key.Left, PhysicalKey.ArrowLeft); Frame(window);
            Assert.Equal("Media", Focused()); seen.Add(model.Selection.Focus);
            Assert.Equal("n:1", model.Selection.Scope);
            Assert.DoesNotContain(AnalysisTree.RootKey, seen); Assert.DoesNotContain("n:1", seen); Assert.DoesNotContain(null, seen);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    [AvaloniaFact]
    public async Task TreeRowsExposeTheirLevelAndExpandedStateAndOpenThroughTheirPattern()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            var list = TreeList(window);
            AutomationPeer Peer(string name) => ControlAutomationPeer.CreatePeerForElement(TreeContainer(list, model, TreeRow(model, name)));
            IExpandCollapseProvider Pattern(string name) => Assert.IsAssignableFrom<IExpandCollapseProvider>(Peer(name).GetProvider<IExpandCollapseProvider>());
            Assert.Equal(ExpandCollapseState.Collapsed, Pattern("Media").ExpandCollapseState);
            Assert.Equal("Level 1, collapsed", Peer("Media").GetItemStatus());
            // Opening through the pattern opens the row.
            Pattern("Media").Expand();
            await Until(() => model.Rows.Any(row => row.Name == "2026")); Frame(window);
            Assert.Equal(ExpandCollapseState.Expanded, Pattern("Media").ExpandCollapseState);
            Assert.Equal("Level 1, expanded", Peer("Media").GetItemStatus());
            Assert.Equal(ExpandCollapseState.Collapsed, Pattern("2026").ExpandCollapseState);
            Assert.Equal("Level 2, collapsed", Peer("2026").GetItemStatus());
            Pattern("2026").Expand(); await Until(() => model.Rows.Any(row => row.Name == "Trips")); Frame(window);
            Pattern("Trips").Expand(); await Until(() => model.Rows.Any(row => row.Name == "Summer")); Frame(window);
            Pattern("Summer").Expand(); await Until(() => model.Rows.Any(row => row.Name == "summer.mp4")); Frame(window);
            // A file is a leaf, four levels down here.
            Assert.Equal(ExpandCollapseState.LeafNode, Pattern("summer.mp4").ExpandCollapseState);
            Assert.Equal("Level 5", Peer("summer.mp4").GetItemStatus());
            Assert.Equal(1, AutomationProperties.GetPositionInSet(TreeContainer(list, model, TreeRow(model, "summer.mp4"))));
            Assert.Equal(1, AutomationProperties.GetSizeOfSet(TreeContainer(list, model, TreeRow(model, "summer.mp4"))));
            Assert.Equal(model.Tree!.ChildrenOf(TreeRow(model, "Trips").Key).Length, AutomationProperties.GetSizeOfSet(TreeContainer(list, model, TreeRow(model, "Summer"))));
            // Closing through the pattern closes the row and the folders opened inside it.
            Pattern("Media").Collapse();
            await Until(() => !model.Rows.Any(row => row.Name == "2026")); Frame(window);
            Assert.Equal(ExpandCollapseState.Collapsed, Pattern("Media").ExpandCollapseState);
            Assert.False(model.IsExpanded(model.Tree.Items.Values.Single(item => item.Name == "Trips").Key));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    // Review round 1, #11: closing a folder above the focused row, through its pattern or by its arrow, focuses the folder,
    // as Left does; closing another folder leaves the focus where it is.
    [AvaloniaFact]
    public async Task ClosingAFolderAboveTheFocusedRowFocusesThatFolder()
    {
        using var styles = new ProductStyles();
        var (model, window) = await TreeWindow(DeepFixture(), "Table");
        try
        {
            var list = TreeList(window);
            IExpandCollapseProvider Pattern(string name) => Assert.IsAssignableFrom<IExpandCollapseProvider>(
                ControlAutomationPeer.CreatePeerForElement(TreeContainer(list, model, TreeRow(model, name))).GetProvider<IExpandCollapseProvider>());
            async Task Open(string name, string child)
            {
                model.SetExpanded(TreeRow(model, name).Key, true);
                await Until(() => model.Rows.Any(row => row.Name == child)); Frame(window);
            }
            string Selected() => Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Name;
            await Open("Media", "2026"); await Open("2026", "Trips"); await Open("Documents", "thesis.pdf");
            string media = TreeRow(model, "Media").Key;
            // Through the pattern: a row two levels down is focused, and its top folder closes.
            model.Focus(TreeRow(model, "Trips").Key); Frame(window);
            Assert.Equal("Trips", Selected());
            Pattern("Media").Collapse();
            await Until(() => !model.Rows.Any(row => row.Name == "2026")); Frame(window);
            Assert.Equal(media, model.Selection.Focus); Assert.Equal("Media", Selected());
            // By its arrow, with the keyboard in the table: the keyboard moves to the folder too, so Down goes on from it.
            await Open("Media", "2026");
            var year = TreeRow(model, "2026"); list.SelectedItem = year; Frame(window);
            Assert.True(TreeContainer(list, model, year).Focus()); Assert.Equal(year.Key, model.Selection.Focus);
            var arrow = TreeContainer(list, model, TreeRow(model, "Media")).GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationLabel(button) == "Collapse Media");
            arrow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => !model.Rows.Any(row => row.Name == "2026")); Frame(window); Frame(window);
            Assert.Equal(media, model.Selection.Focus); Assert.Equal("Media", Selected());
            OtherKeyStroke(window, Key.Down, PhysicalKey.ArrowDown); Frame(window);
            Assert.Equal(model.Rows[model.Rows.IndexOf(TreeRow(model, "Media")) + 1].Name, Selected());
            // Closing a folder that does not hold the focused row leaves the focus on its row.
            string focused = model.Selection.Focus!;
            Pattern("Documents").Collapse();
            await Until(() => !model.Rows.Any(row => row.Name == "thesis.pdf")); Frame(window);
            Assert.Equal(focused, model.Selection.Focus);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    /// <summary>
    /// I-03: a projection built while a folder was opened publishes that folder's rows, so the selection inside it stays,
    /// and the keys go on from it. It published the folders open at its start, which closed the folder until its rows
    /// were ordered again: in the scale test below, the window's first rebuild landing amid the Down presses left the
    /// selection on the second of two rows (seen on macOS in a full run).
    /// </summary>
    [AvaloniaFact]
    public async Task AProjectionPublishedAfterAFolderOpenedKeepsItsRowsAndTheSelectionInside()
    {
        using var styles = new ProductStyles();
        using var gate = new ManualResetEventSlim(); var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int hold = 0;
        var (model, window) = await TreeWindow(WideFixture(500), "Table", (rows, field, descending, token) =>
        {
            // The projection's own table starts with the scope's two rows; one of them waits for the test.
            if (rows.Length == 2 && Interlocked.Exchange(ref hold, 0) == 1) { held.TrySetResult(); gate.Wait(token); }
            return AnalysisTableOrder.Apply(rows, field, descending, token);
        });
        try
        {
            var list = TreeList(window); var token = TestContext.Current.CancellationToken;
            // The window's own rebuild when it opened is done.
            using (await model.HoldViewUpdatesAsync(token)) { }
            // A rebuild starts with Wide closed and waits; meanwhile Wide opens and a row inside it gets the keyboard.
            Volatile.Write(ref hold, 1); var rebuild = model.RebuildAsync(true, token);
            await held.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            var tree = model.Tree;
            model.SetExpanded(TreeRow(model, "Wide").Key, true);
            await Until(() => model.Rows.Length == 502); Frame(window);
            var inside = model.Rows[5];
            Assert.Equal("Wide", model.TableParent(inside)?.Name);
            list.SelectedItem = inside; Frame(window);
            Assert.True(TreeContainer(list, model, inside).Focus()); Assert.Equal(inside.Key, model.Selection.Focus);
            int fewest = model.Rows.Length;
            model.Changed += () => fewest = Math.Min(fewest, model.Rows.Length);
            gate.Set(); await rebuild;
            await Until(() => !ReferenceEquals(model.Tree, tree) && model.Rows.Length == 502); Frame(window);
            // Wide's rows never closed meanwhile, the selection stayed on its row, and Down goes on from it.
            Assert.Equal(502, fewest);
            Assert.Equal(inside.Key, model.Selection.Focus);
            Assert.Equal(inside.Key, Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Key);
            OtherKeyStroke(window, Key.Down, PhysicalKey.ArrowDown); Frame(window);
            Assert.Equal(model.Rows[6].Key, model.Selection.Focus);
        }
        finally { gate.Set(); window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }

    /// <summary>A folder of <paramref name="files"/> files of different sizes, next to a small folder.</summary>
    private static AnalysisSnapshot WideFixture(int files)
    {
        var nodes = ImmutableArray.CreateBuilder<AnalysisNode>(files + 4); var objects = ImmutableArray.CreateBuilder<AnalysisObject>(files + 1);
        var facts = ImmutableArray.CreateBuilder<StorageFact>(files + 1);
        nodes.Add(new(1, "r", 0, "Fixture", AnalysisKind.Directory));
        nodes.Add(new(2, "r", 1, "Wide", AnalysisKind.Directory));
        nodes.Add(new(3, "r", 1, "Small", AnalysisKind.Directory));
        void File(ulong id, ulong parent, string name, long bytes)
        {
            string obj = "o" + id.ToString(CultureInfo.InvariantCulture);
            nodes.Add(new(id, "r", parent, name, AnalysisKind.File, obj));
            objects.Add(new(obj, "device:" + obj, AnalysisMeasurement.Known((UInt128)bytes), AnalysisMeasurement.Known(1)));
            facts.Add(new(obj, obj, null, "primary", "fixture", AnalysisMeasurement.Known((UInt128)bytes), "fixture", DateTimeOffset.UnixEpoch, []));
        }
        File(4, 3, "small.bin", 1000);
        for (int i = 0; i < files; i++) File((ulong)(5 + i), 2, "f" + i.ToString("D6", CultureInfo.InvariantCulture) + ".bin", 1 + i * 7919L % 100_003);
        return new(new(Guid.NewGuid(), 1, 1, "wide-fixture", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            [new("r", "file", "Fixture", "/fixture", "fixture-device", IdentityAssurance.Verified, "Fixture")],
            nodes.MoveToImmutable(), objects.MoveToImmutable(), facts.MoveToImmutable(), [], new(), AnalysisPhase.Finished, NamespaceCoverage.CompleteUnderPolicy);
    }

    /// <summary>
    /// I-03 at scale: opening a folder of 100,000 files orders its rows off the UI thread and answers the key at once; the UI
    /// thread then only joins the ordered rows into the shown ones, and realizes the rows in view. Down answers quickly among
    /// them. FILECAT_TEST_TREE_SCALE sets another count.
    /// </summary>
    [AvaloniaFact]
    public async Task OpeningAFolderOf100000FilesKeepsTheUiThreadResponsive()
    {
        int files = int.TryParse(Environment.GetEnvironmentVariable("FILECAT_TEST_TREE_SCALE"), out int count) ? count : 100_000;
        using var styles = new ProductStyles();
        int orderedOnUiThread = 0;
        var (model, window) = await TreeWindow(WideFixture(files), "Table", (rows, field, descending, token) =>
        {
            if (rows.Length > 1000 && Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref orderedOnUiThread);
            return AnalysisTableOrder.Apply(rows, field, descending, token);
        });
        try
        {
            var list = TreeList(window); var log = TestContext.Current.TestOutputHelper;
            Assert.Equal(new[] { "Wide", "Small" }, model.Rows.Select(row => row.Name));
            Assert.True(list.Focus()); OtherKeyStroke(window, Key.Home, PhysicalKey.Home); Frame(window);
            static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
            var presses = new List<double>(); var joins = new List<double>(); var arrivals = new List<double>();
            double slowest = 0; int realized = 0;
            for (int round = 0; round < 3; round++)
            {
                Assert.Equal("Wide", Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Name);
                // The key answers at once: the rows are ordered in the background.
                var press = Stopwatch.StartNew();
                OtherKeyStroke(window, Key.Right, PhysicalKey.ArrowRight);
                presses.Add(press.Elapsed.TotalMilliseconds);
                var arrival = Stopwatch.StartNew();
                while (model.Rows.Length < files + 2 && arrival.Elapsed < TimeSpan.FromMinutes(2))
                {
                    // Sleeping holds back the dispatcher, so the job that shows the rows runs inside a measured frame.
                    var frame = Stopwatch.StartNew(); Frame(window); slowest = Math.Max(slowest, frame.Elapsed.TotalMilliseconds);
                    Thread.Sleep(5);
                }
                Assert.Equal(files + 2, model.Rows.Length);
                arrivals.Add(arrival.Elapsed.TotalMilliseconds); joins.Add(model.LastTableJoin.TotalMilliseconds);
                for (int i = 0; i < 3; i++) { var frame = Stopwatch.StartNew(); Frame(window); slowest = Math.Max(slowest, frame.Elapsed.TotalMilliseconds); }
                // Only the rows in view have containers.
                realized = Math.Max(realized, list.GetRealizedContainers().Count());
                if (round == 2) break;
                await Until(() => list.IsKeyboardFocusWithin);
                OtherKeyStroke(window, Key.Left, PhysicalKey.ArrowLeft); Frame(window);
                Assert.Equal(2, model.Rows.Length);
            }
            Assert.Equal(0, Volatile.Read(ref orderedOnUiThread));
            Assert.InRange(realized, 1, 100);
            // Down moves through the shown rows quickly.
            await Until(() => list.IsKeyboardFocusWithin);
            OtherKeyStroke(window, Key.Right, PhysicalKey.ArrowRight); Frame(window);
            Assert.Equal("Wide", model.TableParent(Assert.IsType<AnalysisTreeItem>(list.SelectedItem))?.Name);
            var down = new List<double>();
            for (int i = 0; i < 30; i++)
            {
                var step = Stopwatch.StartNew(); OtherKeyStroke(window, Key.Down, PhysicalKey.ArrowDown); Frame(window); down.Add(step.Elapsed.TotalMilliseconds);
            }
            Assert.Equal(31, model.Rows.IndexOf(Assert.IsType<AnalysisTreeItem>(list.SelectedItem)));
            // Left goes to the folder, and Left again closes it.
            OtherKeyStroke(window, Key.Left, PhysicalKey.ArrowLeft); Frame(window);
            Assert.Equal("Wide", Assert.IsType<AnalysisTreeItem>(list.SelectedItem).Name);
            var close = Stopwatch.StartNew(); OtherKeyStroke(window, Key.Left, PhysicalKey.ArrowLeft); Frame(window);
            double closed = close.Elapsed.TotalMilliseconds;
            Assert.Equal(2, model.Rows.Length);
            log?.WriteLine($"{files:N0} rows: Right {string.Join(", ", presses.Select(value => value.ToString("F1")))} ms; shown after " +
                $"{string.Join(", ", arrivals.Select(value => value.ToString("F0")))} ms; UI thread join {string.Join(", ", joins.Select(value => value.ToString("F1")))} ms; " +
                $"slowest frame {slowest:F1} ms; {realized} containers; Down median {Median(down):F1} ms max {down.Max():F1} ms; closing {closed:F1} ms");
            Assert.True(Median(presses) < 100, $"Right median {Median(presses):F1} ms.");
            // The UI thread's share of showing 100,000 rows: copying their references and one view refresh.
            Assert.True(joins.Max() < 100, $"Joining the rows took {joins.Max():F1} ms.");
            // A frame lays out and draws the rows in view only; one that grew with the folder would take seconds.
            Assert.True(slowest < 1000, $"The slowest frame took {slowest:F1} ms.");
            Assert.True(Median(down) < 50, $"Down median {Median(down):F1} ms.");
            Assert.True(closed < 1000, $"Closing took {closed:F1} ms.");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); model.Dispose(); }
    }
}
