using Avalonia.Headless.XUnit;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// V12 (many tabs): only the active tab of each panel watches its folder (plan §8.2: not every persisted tab), so forty
/// open tabs hold two watches; a tab not watched while its folder changed shows the change once it is active again.
/// </summary>
public sealed class ManyTabsTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selecting_a_new_tab_as_it_opens_does_not_schedule_a_second_read(bool restoreWorkspace)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        var createMonitor = TabViewModel.NewChangeMonitor;
        var watcherWait = TabViewModel.WatcherWait;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "opened")).FullName;
            File.WriteAllText(Path.Combine(folder, "first.txt"), "1");
            var location = Location.FileSystem(folder);
            TabViewModel.WatcherWait = TimeSpan.FromSeconds(5);
            TabViewModel.NewChangeMonitor = (path, changed) =>
            {
                // A platform watcher may report changes made before it started (notably macOS FSEvents). This test
                // isolates activation from those notices; the listing generation below measures actual scans.
                return createMonitor(path, path == folder ? () => { } : changed);
            };

            if (restoreWorkspace)
                vm.Workspace.LoadState(new WorkspaceState { Panels = [new PanelState { Tabs = [new TabState { Location = location }] }] });
            else vm.Workspace.ActivePanel!.OpenTab(location);

            var tab = vm.Workspace.ActiveTab!;
            await FileListFixture.Wait(() => tab.Listing.State == ListingState.Complete);
            Assert.True(tab.IsWatching);
            Assert.Equal(1, tab.Listing.Generation);
        }
        finally
        {
            TabViewModel.NewChangeMonitor = createMonitor;
            TabViewModel.WatcherWait = watcherWait;
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Only_the_active_tabs_watch_and_a_tab_catches_up_when_it_is_active_again()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tabs = new List<TabViewModel>();
            for (int i = 0; i < 40; i++)
            {
                string folder = Directory.CreateDirectory(Path.Combine(root, i == 4 ? "Downloads" : $"folder-{i:00}")).FullName;
                File.WriteAllText(Path.Combine(folder, "first.txt"), "1");
                tabs.Add(vm.Workspace.Panels[i % 2].OpenTab(Location.FileSystem(folder)));
            }
            var all = vm.Workspace.Panels.SelectMany(p => p.Tabs).ToList();
            Assert.True(all.Count >= 40);
            Assert.Equal(vm.Workspace.Panels.Count, all.Count(t => t.IsWatching));
            Assert.All(vm.Workspace.Panels, p => Assert.True(p.ActiveTab!.IsWatching));

            // A tab in the background catches up even if the folder reports the same timestamp.
            var behind = tabs[4];
            var listing = behind.Listing;
            for (int i = 0; i < 300 && listing.State != ListingState.Complete; i++) await Task.Delay(20, ct);
            Assert.Equal(ListingState.Complete, listing.State);
            Assert.False(behind.IsWatching);
            Assert.True(listing.FocusName("first.txt"));
            listing.SetMark(listing.FocusedIndex, true);
            string changedFolder = behind.Location!.Path;
            var timestamp = Directory.GetLastWriteTimeUtc(changedFolder);
            string download = Path.Combine(changedFolder, "download.txt");
            File.WriteAllText(download + ".part", "downloaded content");
            File.Move(download + ".part", download);
            Directory.SetLastWriteTimeUtc(changedFolder, timestamp);
            Assert.Equal(timestamp, Directory.GetLastWriteTimeUtc(changedFolder));
            Assert.Equal(-1, listing.FindStoreIndex("download.txt"));

            behind.Panel.ActiveTab = behind;
            Assert.True(behind.IsWatching);
            for (int i = 0; i < 300 && listing.FindStoreIndex("download.txt") < 0; i++) await Task.Delay(20, ct);
            Assert.True(listing.FindStoreIndex("download.txt") >= 0, "the tab did not catch up with its folder once active");
            Assert.True(listing.TryGetFocused(out var focused));
            Assert.Equal("first.txt", focused.Name);
            Assert.True(listing.IsMarked(listing.FocusedStoreIndex));
            Assert.Equal(vm.Workspace.Panels.Count, vm.Workspace.Panels.SelectMany(p => p.Tabs).Count(t => t.IsWatching));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }
}
