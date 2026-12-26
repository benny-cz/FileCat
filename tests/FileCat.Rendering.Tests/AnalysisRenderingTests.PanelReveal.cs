using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

public sealed partial class AnalysisRenderingTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NativeAnalysisPanelRevealOpensTheCurrentFolderAndFocusesTheExactFile(bool indexed, bool file)
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var analysis = new DiskSpaceWindow { Width = indexed ? 1180 : 380, Height = 540 };
        string input = Path.Combine(profile.Root, "input");
        string branch = Directory.CreateDirectory(Path.Combine(input, "branch")).FullName;
        string original = Path.Combine(branch, "original.txt");
        File.WriteAllText(original, "original");
        const string alias = ".z-alias.txt";
        string aliasPath = Path.Combine(branch, alias);
        if (file)
        {
            CreateGroupedNativeAlias(original, aliasPath);
            if (OperatingSystem.IsWindows()) File.SetAttributes(aliasPath, File.GetAttributes(aliasPath) | FileAttributes.Hidden);
            profile.Services.Settings.ShowHidden = false;
        }
        string selectedName = file ? alias : "branch";
        string[] expected = file ? [alias, "new\u202E.txt", "original.txt"] : ["new\u202E.txt", "original.txt"];
        var token = TestContext.Current.CancellationToken;
        main.Show();
        analysis.Show();
        try
        {
            var result = await analysis.AddOwnedAcquisitionAsync(profile.Services, async cancellation =>
            {
                var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: indexed);
                try { await StartAcquiredAsync(owner, profile, input); return owner; }
                catch { await owner.DisposeAsync(); throw; }
            }, cancellation: token);
            Frame(analysis);
            if (result.Indexed is { } explorer)
            {
                var list = IndexedList(analysis);
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
                Click(analysis, "Explore selected folder");
                await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "branch"));
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>(), row => row.Path.Name == "branch");
                if (file)
                {
                    Click(analysis, "Explore selected folder");
                    await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == alias));
                    list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>(), row => row.Path.Name == alias);
                }
                await Until(() => explorer.Inspection?.Row.Path.Name == selectedName);
            }
            else
            {
                var model = Assert.IsType<DiskSpaceViewModel>(result.Memory);
                model.Focus(AnalysisTree.Key(Assert.Single(model.Tree!.Snapshot.Nodes, node => node.Name == selectedName).Id));
                Click(analysis, "Inspect selection");
            }

            File.WriteAllText(Path.Combine(branch, "new\u202E.txt"), "after the scan");
            await Until(() => analysis.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.IsEnabled && Equals(button.Content, "Reveal in panel")));
            Click(analysis, "Reveal in panel");
            var panel = vm.Workspace.ActivePanel!;
            await Until(() => panel.ActiveTab?.Location == Location.FileSystem(branch) &&
                panel.ActiveTab?.Listing.State == ListingState.Complete, () => ComparisonText(analysis), TimeSpan.FromSeconds(25));
            var tab = panel.ActiveTab!;
            Assert.Equal(expected, Enumerable.Range(0, tab.Listing.Store.Count).Select(index => tab.Listing.Store[index])
                .Where(row => row.Kind != EntryKind.Parent).Select(row => row.Name).Order(StringComparer.Ordinal).ToArray());
            if (file)
            {
                Assert.True(tab.Listing.TryGetFocused(out var focused));
                Assert.Equal(alias, focused.Name);
                await AssertAnalysisFileActionsAsync(vm, aliasPath, "original");
            }
        }
        finally
        {
            analysis.ForceClose();
            await analysis.WaitForIndexedCloseAsync();
            await CloseDiskSpaceEntryAsync(profile.Services, vm, main);
        }

    }

    private static async Task AssertAnalysisFileActionsAsync(MainViewModel vm, string path, string content)
    {
        var commands = ContextMenuFactory.Build(vm).ItemsSource!.OfType<MenuItem>().ToArray();
        foreach (string command in new[] { CommandIds.Open, CommandIds.View, CommandIds.Properties, CommandIds.PermissionsOwnership, CommandIds.Reveal })
            Assert.Contains(commands, item => item.IsEnabled && Equals(item.Header, vm.Services.Commands.Get(command)!.Title.ToString()));

        Assert.Equal(path, vm.PropertiesPathForFocus());
        var permissions = MainViewModel.CapturePermissionsSelection(vm.ActiveTab!);
        Assert.Null(permissions.Refusal);
        Assert.Equal(path, Assert.Single(permissions.Targets).Source!.FileSystemPath);

        await vm.ExecuteAsync(CommandIds.View);
        try
        {
            await Until(() => ViewerWindow.OpenWindows.Any(window => window.DisplayName == path && window.ReadyForRefresh));
            var viewer = Assert.Single(ViewerWindow.OpenWindows, window => window.DisplayName == path);
            var reader = Assert.Single(viewer.GetVisualDescendants().OfType<TextViewer>(), text => text.IsEffectivelyVisible).Reader!;
            var bytes = new byte[Encoding.UTF8.GetByteCount(content)];
            await Until(() => reader.TryRead(0, bytes, out int read) && read == bytes.Length);
            Assert.Equal(content, Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            foreach (var viewer in ViewerWindow.OpenWindows.Where(window => window.DisplayName == path).ToArray())
                viewer.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnalysisPanelVisitsDoNotEnterNavigationHistoryOrKeepTheirLease()
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null);
        var start = Location.FileSystem(Directory.CreateDirectory(Path.Combine(profile.Root, "start")).FullName);
        var next = Location.FileSystem(Directory.CreateDirectory(Path.Combine(profile.Root, "next")).FullName);
        var token = TestContext.Current.CancellationToken;
        main.Show();
        try
        {
            var provider = profile.Services.AnalysisPanelFolders;
            var tab = vm.Workspace.ActivePanel!.OpenTab(start);
            await Until(() => tab.Location == start && tab.Listing.State == ListingState.Complete);
            string setBookmark = CommandIds.BookmarkSetPrefix + "1";
            await vm.ExecuteAsync(setBookmark);
            Assert.Equal(start, Assert.Single(profile.Services.History.Bookmarks).Location);
            Location first = OpenAnalysisPanel(tab, provider);
            await Until(() => tab.Location == first && tab.Listing.State == ListingState.Complete);
            Assert.Equal(start, Assert.Single(tab.BackHistory));
            Assert.DoesNotContain(profile.Services.History.Folders, entry => entry.Location == first);
            Assert.Equal(CommandAvailability.No(AnalysisPanelFolderProvider.BookmarkRefusal), vm.GetAvailability(setBookmark));
            await vm.ExecuteAsync(setBookmark);
            Assert.Equal(start, Assert.Single(profile.Services.History.Bookmarks).Location);

            tab.GoBack();
            await Until(() => tab.Location == start && tab.Listing.State == ListingState.Complete);
            Assert.Empty(tab.ForwardHistory);
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => provider.PrepareNavigationAsync(first, token));

            Location second = OpenAnalysisPanel(tab, provider);
            await Until(() => tab.Location == second && tab.Listing.State == ListingState.Complete);
            tab.Navigate(next);
            await Until(() => tab.Location == next && tab.Listing.State == ListingState.Complete);
            Assert.Equal(start, Assert.Single(tab.BackHistory));
            Assert.Equal(start, Assert.Single(tab.ToState().BackHistory));
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => provider.PrepareNavigationAsync(second, token));
        }
        finally { await CloseDiskSpaceEntryAsync(profile.Services, vm, main); }

        static Location OpenAnalysisPanel(TabViewModel tab, AnalysisPanelFolderProvider provider)
        {
            using var pending = provider.Publish(new("Read-only fixture", []));
            tab.Navigate(pending.Location);
            return pending.Location;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAnalysisPanelRevealRefusesAReplacedSelectedFile(bool indexed)
    {
        OrdinaryPreparation();
        using var profile = new PreparationFixture();
        string input = Directory.CreateDirectory(Path.Combine(profile.Root, "input")).FullName;
        string selected = Path.Combine(input, "selected.txt");
        File.WriteAllText(selected, "original");
        var token = TestContext.Current.CancellationToken;
        await using var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, token, indexedStorage: indexed);
        var scan = await StartAcquiredAsync(owner, profile, input);
        await using var dataset = await scan.AcquireDatasetAsync(token);
        var snapshot = scan.Snapshot();
        var revision = dataset?.Descriptor.Identity ?? snapshot.Identity;
        ulong id = dataset is null ? Assert.Single(snapshot.Nodes, row => row.Name == "selected.txt").Id :
            Assert.Single((await dataset.ReadPathsAsync(0, cancellation: token)).Rows, row => row.Name == "selected.txt").Id;
        string retained = Path.Combine(input, "original.txt");
        File.Move(selected, retained);
        File.WriteAllText(selected, "replaced");
        File.SetLastWriteTimeUtc(selected, File.GetLastWriteTimeUtc(retained));

        await Assert.ThrowsAsync<AnalysisSourceChangedException>(() => owner.ReadPanelTargetAsync(revision, id, token));
        Assert.Equal("original", File.ReadAllText(retained));
        Assert.Equal("replaced", File.ReadAllText(selected));
    }

    [AvaloniaFact]
    public async Task NativeAnalysisPanelRevealCanOpenAFolderLargerThanTheResultsLimit()
    {
        OrdinaryPreparation();
        using var profile = new PreparationFixture();
        string input = Path.Combine(profile.Root, "input");
        string branch = Directory.CreateDirectory(Path.Combine(input, "branch")).FullName;
        var token = TestContext.Current.CancellationToken;
        await using var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, token, indexedStorage: false);
        var scan = await StartAcquiredAsync(owner, profile, input);
        var (revision, folder) = await FinishedBranchAsync(scan, token);
        for (int index = 0; index <= AnalysisPanelFolder.MaximumEntries; index++)
        {
            token.ThrowIfCancellationRequested();
            File.WriteAllBytes(Path.Combine(branch, $"row-{index:D5}.bin"), []);
        }

        var target = await owner.ReadPanelTargetAsync(revision, folder, token);
        Assert.Equal(branch, target.FileSystemPath);
        Assert.Equal(AnalysisPanelFolder.MaximumEntries + 1, Directory.EnumerateFiles(branch).Count());
        Assert.True(owner.HasRuntimeBranchContext);
    }
}
