using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Themes.Fluent;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;
using FileCat.Core.State;

[assembly: AvaloniaTestApplication(typeof(FileCat.App.Tests.HeadlessTestAppBuilder))]
// One application and dispatcher for all tests: recreating them per test raced with Avalonia's shared render loop
// ("a different thread owns it" while setting up the next test, seen on macOS CI). Tests restore what they change.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]
// One test at a time: keyboard focus and the active window are shared by every window, so a test pressing keys in
// its window could lose them to another test activating its own. (All UI work shares one dispatcher: no slower.)
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FileCat.App.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        LocalizedApplication.Configure(AppBuilder.Configure<HeadlessTestApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions()));
}

public sealed class HeadlessTestApplication : Avalonia.Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        LocalizedApplication.Install(this);
    }
}

public sealed class FileListSmokeTests
{
    [AvaloniaFact]
    public async Task Refresh_does_not_pull_a_manually_scrolled_view_back_to_its_focused_row()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "changing");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 250; i++) File.WriteAllText(Path.Combine(folder, $"item-{i:D3}.txt"), "x");
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            var tab = panel.OpenTab(Location.FileSystem(folder));
            var list = new FileListControl { Tab = tab };
            var window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            try
            {
                var ct = TestContext.Current.CancellationToken;
                for (int i = 0; i < 250 && tab.Listing.State != ListingState.Complete; i++) await Task.Delay(20, ct);
                Assert.Equal(ListingState.Complete, tab.Listing.State);
                Assert.True(tab.Listing.FocusedIndex < 20);
                var scroll = Assert.Single(list.GetVisualDescendants().OfType<ScrollBar>(),
                    bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
                scroll.Value = 100;
                Assert.Equal(100, scroll.Value);
                int focusedBeforeScroll = tab.Listing.FocusedIndex;
                // Wheel input is a direct user viewport change. A click at 75% of the
                // scrollbar track can land on the thumb after the host runner lays out
                // a different viewport, leaving the value unchanged.
                window.MouseWheel(new Point(100, 200), new Vector(0, -5));
                Assert.Equal(focusedBeforeScroll, tab.Listing.FocusedIndex);
                double manuallyScrolledTop = scroll.Value;
                Assert.True(manuallyScrolledTop > 100);
                Assert.Null(list.FocusedRowBounds());

                File.WriteAllText(Path.Combine(folder, "item-250.txt"), "x");
                tab.Refresh();
                for (int i = 0; i < 250 && (tab.Listing.IsRefreshing || tab.Listing.TotalCount != 251); i++) await Task.Delay(20, ct);
                Assert.Equal(251, tab.Listing.TotalCount);
                Assert.Equal(manuallyScrolledTop, scroll.Value);
                Assert.Null(list.FocusedRowBounds());

                window.Height = 460;
                Assert.Equal(manuallyScrolledTop, scroll.Value); // resizing must not seek back to the cursor either

                File.WriteAllText(Path.Combine(folder, "item-251.txt"), "x");
                tab.Refresh();
                // A scrollbar movement made while the folder is already refreshing wins over
                // the top row captured when that refresh started.
                scroll.Value = 75;
                for (int i = 0; i < 250 && (tab.Listing.IsRefreshing || tab.Listing.TotalCount != 252); i++) await Task.Delay(20, ct);
                Assert.Equal(252, tab.Listing.TotalCount);
                Assert.Equal(75, scroll.Value);

                tab.Listing.SetFocus(220);
                Assert.True(scroll.Value > 100); // an explicit cursor move still reveals the focused row
            }
            finally
            {
                window.Close();
                tab.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void File_list_constructs_and_lays_out_without_a_tab()
    {
        var list = new FileListControl();
        var window = new Window { Width = 640, Height = 420, Content = list };
        window.Show();
        Assert.True(list.Bounds.Width > 0);
        Assert.True(list.Bounds.Height > 0);
        window.Close();
    }
    [AvaloniaFact]
    public async Task Inline_rename_validates_then_commits_and_returns_focus()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "files");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "sample.txt"), "x");
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            workspace.ActivePanel = panel;
            var tab = panel.OpenTab(Location.FileSystem(folder));
            var list = new FileListControl { Tab = tab };
            var window = new Window { Width = 640, Height = 420, Content = list };
            window.Show();
            try
            {
                for (int i = 0; i < 200 && tab.Listing.State == ListingState.Loading; i++)
                    await Task.Delay(10, TestContext.Current.CancellationToken);
                Assert.Equal(ListingState.Complete, tab.Listing.State);
                Assert.True(tab.Listing.FocusName("sample.txt"));
                list.Focus();
                var task = list.BeginRename(new PromptOptions("Rename", "New name")
                {
                    Text = "sample.txt",
                    SelectStem = true,
                    Validate = name => name == "bad.txt" ? "That name is unavailable." : null,
                });
                Assert.NotNull(task);
                await Task.Delay(20, TestContext.Current.CancellationToken);
                var editor = list.GetVisualDescendants().OfType<TextBox>().Single();
                Assert.True(editor.IsFocused);
                Assert.Equal(0, editor.SelectionStart);
                Assert.Equal("sample".Length, editor.SelectionEnd);
                editor.Text = "bad.txt";
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Assert.False(task.IsCompleted);
                editor.Text = "renamed.txt";
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Assert.Equal("renamed.txt", await task);
                Assert.False(list.IsRenaming);
                Assert.True(list.IsFocused);
                var canceled = list.BeginRename(new PromptOptions("Rename", "New name") { Text = "sample.txt" });
                Assert.NotNull(canceled);
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(editor.IsFocused);
                // In a Mac headless window, changing the model's focus can
                // synthesize an actual editor blur before the synthetic Esc
                // reaches it. That is the separate blur-cancel route, while
                // the signed native Mac journey checks displaced-row Escape.
                if (!OperatingSystem.IsMacOS()) tab.Listing.SetFocus(0);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.Null(await canceled);
                Assert.True(tab.Listing.TryGetFocused(out var restored));
                Assert.Equal("sample.txt", restored.Name);
                if (OperatingSystem.IsMacOS())
                {
                    // The immediately replayed AX request is covered by the
                    // time-bound guard test below. Under CI load this test's
                    // synthetic request may arrive after that window.
                    await Task.Delay(150, TestContext.Current.CancellationToken);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    list.FocusAutomationItem(0);
                    Assert.Equal(EntryKind.Parent, tab.Listing.GetVisible(tab.Listing.FocusedIndex).Kind);
                }
            }
            finally
            {
                window.Close();
                tab.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Rename_focus_guard_blocks_only_the_immediate_stale_automation_request()
    {
        static bool Ignore(bool invoke = false, bool sameStore = true, int requested = 0,
            int restored = 1, int focused = 1, int elapsedMs = 0)
            => FileListControl.IgnoreStaleRenameAutomationFocus(invoke, sameStore, requested,
                restored, focused, TimeSpan.FromMilliseconds(elapsedMs));

        Assert.True(Ignore());
        Assert.True(Ignore(elapsedMs: 99));
        Assert.False(Ignore(elapsedMs: 100));
        Assert.False(Ignore(invoke: true));
        Assert.False(Ignore(sameStore: false));
        Assert.False(Ignore(requested: 1));
        Assert.False(Ignore(focused: 0));
    }

    /// <summary>A location that cannot be read says so in the status line instead of counting nothing.</summary>
    [AvaloniaFact]
    public async Task A_missing_folder_is_not_available_rather_than_empty()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            var workspace = new WorkspaceViewModel(services);
            var panel = new PanelViewModel(workspace, services);
            workspace.Panels.Add(panel);
            var tab = panel.OpenTab(Location.FileSystem(Path.Combine(root, "gone")));
            var ct = TestContext.Current.CancellationToken;
            for (int i = 0; i < 250 && tab.Listing.State != ListingState.Failed; i++) await Task.Delay(20, ct);
            Assert.Equal(ListingState.Failed, tab.Listing.State);
            tab.UpdateStatus();
            Assert.StartsWith("Not available", tab.StatusLeft);
            tab.Dispose();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
