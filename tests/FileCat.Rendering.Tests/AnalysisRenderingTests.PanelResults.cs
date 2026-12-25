using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Analysis;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAnalysisPanelResultsKeepHiddenMarksAndGiveLiveEntriesFileActions(bool indexed)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(profile.Root, "old-source")).FullName;
        File.WriteAllText(Path.Combine(input, "visible.txt"), "first");
        File.WriteAllText(Path.Combine(input, "hidden.txt"), "second");
        File.WriteAllText(Path.Combine(input, "unmarked.txt"), "third");
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow();
        var token = TestContext.Current.CancellationToken;
        main.Show();
        analysis.Show();
        try
        {
            var captured = await analysis.AddOwnedAcquisitionAsync(profile.Services, async cancellation =>
            {
                var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: indexed);
                try { await StartAcquiredAsync(owner, profile, input); return owner; }
                catch { await owner.DisposeAsync(); throw; }
            }, cancellation: token);
            Frame(analysis);
            if (captured.Indexed is { } explorer)
            {
                var list = IndexedList(analysis);
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
                Click(analysis, "Explore selected folder");
                await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Count() == 3);
                foreach (string name in new[] { "visible.txt", "hidden.txt" })
                {
                    list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>(), row => row.Path.Name == name);
                    await Until(() => explorer.Inspection?.Row.Path.Name == name);
                    Click(analysis, "Toggle focused mark");
                }
                var query = analysis.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationLabel(box) == "Filter indexed observations");
                query.Text = "name:visible.txt";
                Click(analysis, "Apply filter");
                await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Count() == 1 && IndexedSelectionCount(analysis, 2, 0));
            }
            else
            {
                var model = Assert.IsType<DiskSpaceViewModel>(captured.Memory);
                string root = AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, row => row.ParentId == 0).Id);
                model.Focus(root, open: true);
                await Until(() => model.Selection.Scope == root);
                foreach (string name in new[] { "visible.txt", "hidden.txt" })
                    model.Focus(AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, row => row.Name == name).Id), toggleMark: true);
                model.Query = "name:visible.txt";
                await model.RebuildAsync(true, token);
                await Until(() => model.PublishedReportView.Query == "name:visible.txt");
                Assert.Equal(2, model.Selection.Marks.Count);
                Assert.Contains(model.Rows, row => row.Name == "visible.txt");
                Assert.DoesNotContain(model.Rows, row => row.Name == "hidden.txt");
            }

            string replaced = Path.Combine(input, "hidden.txt");
            string moved = Path.Combine(profile.Root, "moved.txt");
            File.Move(replaced, moved);
            File.WriteAllText(replaced, "update");
            File.SetLastWriteTimeUtc(replaced, File.GetLastWriteTimeUtc(moved));
            await Until(() => analysis.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.IsEnabled && Equals(button.Content, "Show selection in results")));
            Click(analysis, "Show selection in results");
            await Until(() => vm.ActiveTab is { Location.Scheme: Schemes.AnalysisFolder, Listing.State: ListingState.Complete },
                () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
            var shown = vm.ActiveTab!;
            Assert.Contains("One recorded location is offline", shown.Banner);
            Assert.Equal("Disk Usage results", shown.Listing.Provider!.GetDisplayName(shown.Location!));
            Assert.Equal(2, shown.Listing.Store.Count);
            var rows = Enumerable.Range(0, shown.Listing.Store.Count).Select(index => shown.Listing.Store[index]).ToArray();
            var offline = Assert.Single(rows, row => row.Name.EndsWith("hidden.txt", StringComparison.Ordinal));
            Assert.True(shown.Listing.FocusName(offline.Name));
            Assert.Null(shown.Listing.GetItemRef(shown.Listing.FocusedStoreIndex).FileSystemPath);
            Assert.Equal(CommandAvailability.No(AnalysisPanelFolderProvider.OfflineRefusal), vm.GetAvailability(CommandIds.Open));
            Assert.Equal(CommandAvailability.No(AnalysisPanelFolderProvider.OfflineRefusal), vm.GetAvailability(CommandIds.View));
            var live = Assert.Single(rows, row => row.Name.EndsWith("visible.txt", StringComparison.Ordinal));
            Assert.True(shown.Listing.FocusName(live.Name));
            await AssertAnalysisFileActionsAsync(vm, Path.Combine(input, "visible.txt"), "first");
            Assert.False(vm.GetAvailability(CommandIds.AddToWorkingSet).Enabled);
            Assert.Null(shown.ToState().Location);
            Assert.Equal("second", File.ReadAllText(moved));
            Assert.Equal("update", File.ReadAllText(replaced));
        }
        finally
        {
            analysis.ForceClose();
            await analysis.WaitForIndexedCloseAsync();
            await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
        }
    }

    [AvaloniaFact]
    public async Task NativeAnalysisPanelResultsRefuseAnOversizedSelectionBeforeReadingEntries()
    {
        OrdinaryPreparation();
        var selected = Enumerable.Range(1, AnalysisPanelFolder.MaximumEntries + 1).Select(id => (ulong)id).ToHashSet();
        bool read = false;
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => AnalysisPanelResults.ReadAsync(selected, DiskUsageWindowMsg.MarkedEntriesText, [],
            AnalysisTaint.OrdinarySensitive,
            (_, _) => { read = true; throw new InvalidOperationException(); }, TestContext.Current.CancellationToken));
        Assert.Equal(AnalysisPanelResults.LimitMessage, error.Message);
        Assert.False(read);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAnalysisPanelResultsOpenFilesAndFoldersWhilePausedAndAfterStop(bool indexed)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        string input = Directory.CreateDirectory(Path.Combine(profile.Root, "input")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(input, "regular-folder")).FullName;
        string file = Path.Combine(input, "plain.txt");
        File.WriteAllText(file, "captured bytes");
        File.WriteAllText(Path.Combine(folder, "child.txt"), "child");
        Directory.CreateDirectory(Path.Combine(input, "waiting", "next"));
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        {
            if (directory.Name != "waiting") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(30), cancellation)) throw new IOException("The test did not release enumeration.");
        }

        using var model = new DiskSpaceViewModel(profile.Services, path => OperatingSystem.IsWindows()
            ? new WindowsAnalysisBackend(path, null, BeforeChildren, null) : new UnixAnalysisBackend(path, null, BeforeChildren, null),
            indexedStorage: indexed);
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow();
        analysis.AddSession(model, [input]);
        main.Show();
        analysis.Show();
        try
        {
            Click(AnalyzerButton(analysis, "Start analysis"));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            await Until(() => model.Tree?.Snapshot.Nodes.Count(node => node.Name is "regular-folder" or "plain.txt") == 2,
                () => model.Status);
            Click(AnalyzerButton(analysis, "Pause"));
            await Until(() => model.Phase is AnalysisPhase.Pausing or AnalysisPhase.Paused);
            release.Set();
            await Until(() => model.Phase == AnalysisPhase.Paused, () => model.Status);
            foreach (string name in new[] { "plain.txt", "regular-folder" })
                model.Focus(AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, node => node.Name == name).Id), toggleMark: true);

            var shown = await ShowSelectionInPanelAsync(analysis, vm);
            var fileRow = PanelResultRow(shown, "plain.txt");
            Assert.True(shown.Listing.FocusName(fileRow.Name));
            await AssertAnalysisFileActionsAsync(vm, file, "captured bytes");
            var folderRow = PanelResultRow(shown, "regular-folder");
            Assert.True(shown.Listing.FocusName(folderRow.Name));
            Assert.Equal(folder, vm.PropertiesPathForFocus());
            Assert.Equal(folder, Assert.Single(MainViewModel.CapturePermissionsSelection(shown).Targets).Source!.FileSystemPath);
            Assert.True(vm.GetAvailability(CommandIds.Reveal).Enabled);
            await vm.ExecuteAsync(CommandIds.OpenInNewTab);
            await Until(() => vm.Workspace.ActivePanel!.Tabs.Any(tab => tab.Location == Location.FileSystem(folder) &&
                tab.Listing.State == ListingState.Complete));
            Assert.Equal(AnalysisPhase.Paused, model.Phase);

            Click(AnalyzerButton(analysis, "Stop"));
            await model.PanelResultsRuntime!.RuntimeSession.Completion.WaitAsync(TimeSpan.FromSeconds(20), token);
            await Until(() => model.Phase == AnalysisPhase.Stopped);
            shown = await ShowSelectionInPanelAsync(analysis, vm);
            Assert.True(shown.Listing.FocusName(PanelResultRow(shown, "regular-folder").Name));
            await vm.ExecuteAsync(CommandIds.Open);
            await Until(() => shown.Location == Location.FileSystem(folder) && shown.Listing.State == ListingState.Complete);
            Assert.True(shown.Listing.FocusName("child.txt"));
        }
        finally
        {
            release.Set();
            analysis.ForceClose();
            await analysis.WaitForIndexedCloseAsync();
            await model.CloseCompletion;
            await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAnalysisPanelResultsVerifyFinishedPreviewsAndRecheckBeforeActions(bool indexed)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(profile.Root, "source")).FullName;
        const string name = "plain.txt";
        string file = Path.Combine(input, name);
        string moved = Path.Combine(profile.Root, "retained.txt");
        File.WriteAllText(file, "captured bytes");
        using var model = new DiskSpaceViewModel(profile.Services);
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow();
        analysis.AddSession(model, [input]);
        main.Show();
        analysis.Show();
        try
        {
            Frame(analysis);
            PrivateIndexChoice(analysis).IsChecked = indexed;
            Click(AnalyzerButton(analysis, "Start analysis"));
            await Until(() => model.Phase == AnalysisPhase.Finished && model.Tree?.Snapshot.Nodes.Any(node => node.Name == name) == true,
                () => model.Status, TimeSpan.FromSeconds(20));
            Assert.Equal(indexed, model.IsIndexedRuntimePreview);
            model.Focus(AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, node => node.Name == name).Id));

            var shown = await ShowSelectionInPanelAsync(analysis, vm);
            string recorded = PanelResultRow(shown, name).Name;
            Assert.True(shown.Listing.FocusName(recorded));
            await AssertAnalysisFileActionsAsync(vm, file, "captured bytes");
            if (indexed)
            {
                await Until(() => model.CanOpenRecordedResult);
                Click(analysis, "Open recorded result");
                await Until(() => analysis.SessionCount == 2, () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
                analysis.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 0;
                shown = await ShowSelectionInPanelAsync(analysis, vm);
                Assert.True(shown.Listing.FocusName(PanelResultRow(shown, name).Name));
                Assert.Equal(file, vm.PropertiesPathForFocus());
            }

            File.Move(file, moved);
            shown.Refresh();
            await Until(() => !shown.Listing.IsRefreshing && PanelResultRow(shown, name).Has(EntryFlags.Unavailable));
            Assert.Contains("No live entries could be verified", shown.Banner);
            await vm.ExecuteAsync(CommandIds.CopyPaths);
            Assert.Equal(recorded, await TopLevel.GetTopLevel(main)!.Clipboard!.TryGetTextAsync());

            File.Move(moved, file);
            shown.Refresh();
            await Until(() => !shown.Listing.IsRefreshing && PanelResultRow(shown, name).Tag is ItemRef);
            Assert.Contains("available for verified entries", shown.Banner);
            Assert.True(shown.Listing.FocusName(recorded));

            File.Move(file, moved);
            File.WriteAllText(file, "replacement");
            await vm.ExecuteAsync(CommandIds.View);
            await Until(() => !shown.Listing.IsRefreshing && PanelResultRow(shown, name).Has(EntryFlags.Unavailable));
            Assert.False(vm.GetAvailability(CommandIds.View).Enabled);
            Assert.DoesNotContain(ViewerWindow.OpenWindows, viewer => viewer.DisplayName == file);
            Assert.Equal("captured bytes", File.ReadAllText(moved));
            Assert.Equal("replacement", File.ReadAllText(file));
        }
        finally
        {
            analysis.ForceClose();
            await analysis.WaitForIndexedCloseAsync();
            await model.CloseCompletion;
            await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
        }
    }

    private static EntryData PanelResultRow(TabViewModel tab, string name) =>
        Assert.Single(Enumerable.Range(0, tab.Listing.Store.Count).Select(index => tab.Listing.Store[index]),
            row => Path.GetFileName(row.Name) == name);

    private static async Task<TabViewModel> ShowSelectionInPanelAsync(DiskSpaceWindow analysis, MainViewModel vm)
    {
        var previous = vm.ActiveTab;
        // M-13: with nothing marked the marks panel may never have been shown, so its button is found in the logical tree.
        Button Results() => analysis.GetLogicalDescendants().OfType<Button>().First(button => Equals(button.Content, "Show selection in results"));
        await Until(() => Results().IsEnabled);
        if (Results().IsEffectivelyVisible && TopLevel.GetTopLevel(Results()) is not null) Click(analysis, "Show selection in results");
        else
        {
            // M-01: with nothing marked the marks panel is hidden, and the command is in the entry menu (Shift+F10).
            var table = analysis.GetVisualDescendants().OfType<ListBox>().First(list => list.IsEffectivelyVisible && AutomationLabel(list) == "Ranked analysis entries");
            Assert.True(table.Focus());
            analysis.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); analysis.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null); Frame(analysis);
            var item = Assert.IsType<ContextMenu>(table.ContextMenu).Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Show selection in results"));
            Assert.True(item.IsEnabled);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Frame(analysis);
        }
        await Until(() => vm.ActiveTab is { Location.Scheme: Schemes.AnalysisFolder, Listing.State: ListingState.Complete } shown &&
            !ReferenceEquals(shown, previous), () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
        return vm.ActiveTab!;
    }

    [AvaloniaFact]
    public async Task NativeAnalysisPanelResultsRetainImportedAndPrivilegedProvenance()
    {
        OrdinaryPreparation();
        var snapshot = Fixture();
        var taint = AnalysisTaint.OrdinarySensitive | AnalysisTaint.ImportedUnverified | AnalysisTaint.PrivilegedDerived;
        var listing = await AnalysisPanelResults.ReadAsync(new HashSet<ulong> { 4 }, DiskUsageWindowMsg.FocusedEntryText, snapshot.Roots, taint,
            (id, _) => Task.FromResult(AnalysisPathMetadata.From(snapshot.Nodes.Single(node => node.Id == id))),
            TestContext.Current.CancellationToken, (_, _) => throw new InvalidOperationException("Historical results must stay offline."));
        var provider = new AnalysisPanelFolderProvider();
        using var lease = provider.Publish(listing);
        Assert.Equal(taint, listing.Taint);
        Assert.Contains("Imported observations are unverified", provider.GetBanner(lease.Location));
        Assert.Contains("privileged-derived metadata", provider.GetBanner(lease.Location));
        Assert.Null(provider.GetItemRef(lease.Location, Assert.Single(listing.Entries)).FileSystemPath);
    }
}
