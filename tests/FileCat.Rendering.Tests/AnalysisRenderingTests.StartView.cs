using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// I-02: a tab with no analysis yet is a start view: Scan the active panel's folder, the volumes, the recent folders, and the
// options folded under Options.
public sealed partial class AnalysisRenderingTests
{
    private static StackPanel StartList(Window window, string name) =>
        window.GetVisualDescendants().OfType<StackPanel>().Single(panel => AutomationLabel(panel) == name);

    private static string[] StartListLocations(Window window, string name) =>
        [.. StartList(window, name).Children.OfType<Button>().Select(button => (string)button.Tag!)];

    /// <summary>A backend for the real path, recording each path the analysis binds.</summary>
    private static Func<string, IAnalysisBackend> RecordingBackend(List<string> bound) => path =>
    {
        lock (bound) bound.Add(path);
        return OperatingSystem.IsWindows() ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path) : new UnixAnalysisBackend(path);
    };

    [AvaloniaFact]
    public async Task TheStartViewListsReadyLocalVolumesWithUsedAndFreeBarsAndFigures()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        bool windows = OperatingSystem.IsWindows();
        const long GiB = 1L << 30;
        IReadOnlyList<DriveTag> drives =
        [
            new(windows ? @"C:\" : "/", "System", DriveKind.Fixed, "NTFS", 188 * GiB, 500 * GiB, true),
            new(windows ? @"D:\" : "/mnt/data", "Data", DriveKind.Fixed, "ext4", 0, 2048 * GiB, true),
            new(windows ? @"E:\" : "/media/disc", null, DriveKind.CDRom, null, -1, -1, false),
            new(windows ? @"Z:\" : "/mnt/share", "Share", DriveKind.Network, "cifs", 10 * GiB, 100 * GiB, true)
        ];
        using var model = new DiskSpaceViewModel(fixture.Services) { DriveSource = _ => Task.FromResult(drives) };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            var volumes = StartList(window, "Volumes");
            await Until(() => volumes.Children.Count > 0); Frame(window);
            // The ready local volumes are offered; one not ready, and a network drive, are not.
            var buttons = volumes.Children.OfType<Button>().ToArray();
            Assert.Equal(drives.Take(2).Select(drive => drive.RootPath), buttons.Select(button => (string)button.Tag!));
            foreach (var (button, drive) in buttons.Zip(drives))
            {
                string used = DiskSpaceViewModel.Bytes((UInt128)(drive.TotalBytes - drive.FreeBytes)), free = DiskSpaceViewModel.Bytes((UInt128)drive.FreeBytes),
                    total = DiskSpaceViewModel.Bytes((UInt128)drive.TotalBytes);
                Assert.Equal($"Scan {drive.RootPath} · {drive.Label}: {used} used, {free} free of {total}", AutomationLabel(button));
                // Each shows its used and free space as a bar, and both in figures.
                Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Replace('\u00a0', ' ') == $"{used} used · {free} free of {total}");
                var bar = button.GetVisualDescendants().OfType<Grid>().Single(grid => AutomationLabel(grid) == $"{used} used, {free} free");
                var fill = Assert.Single(bar.Children.OfType<Border>());
                double share = (double)(drive.TotalBytes - drive.FreeBytes) / drive.TotalBytes;
                Assert.InRange(fill.Bounds.Width / bar.Bounds.Width, share - .01, share + .01);
            }
            Assert.True(window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Volumes").IsEffectivelyVisible);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task TheStartViewListsThePanelsOwnVolumesWithoutPseudoFilesystems()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        using var model = new DiskSpaceViewModel(fixture.Services);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            var computer = Assert.IsAssignableFrom<ComputerProvider>(fixture.Services.Providers.For(new Location(Schemes.Computer, string.Empty)));
            var expected = (await computer.QueryDrivesAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
                .Where(drive => drive.Ready && drive.TotalBytes > 0 && drive.FreeBytes >= 0 && drive.DriveType != nameof(DriveType.Network))
                .Select(drive => drive.RootPath).ToArray();
            Assert.NotEmpty(expected);
            await Until(() => StartList(window, "Volumes").Children.Count == expected.Length);
            // The volumes the panels list, as This PC (or Computer) lists them.
            string[] listed = StartListLocations(window, "Volumes");
            Assert.Equal(expected.Order(), listed.Order());
            if (OperatingSystem.IsWindows()) return;
            // On Linux and macOS, no pseudo filesystem: only the root, and real mounts where volumes are mounted.
            string[] pseudo = ["proc", "sysfs", "tmpfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "mqueue", "debugfs", "tracefs", "securityfs",
                "pstore", "bpf", "configfs", "fusectl", "hugetlbfs", "autofs", "binfmt_misc", "efivarfs", "rpc_pipefs", "nsfs", "ramfs", "devfs"];
            foreach (string root in listed)
            {
                Assert.True(root == "/" || new[] { "/media", "/mnt", "/Volumes", "/home" }.Any(place => root.StartsWith(place, StringComparison.Ordinal)), root);
                Assert.True(root == "/" || !pseudo.Contains(new DriveInfo(root).DriveFormat), root + " is " + new DriveInfo(root).DriveFormat);
            }
            Assert.DoesNotContain(listed, root => root.StartsWith("/proc", StringComparison.Ordinal) || root.StartsWith("/sys", StringComparison.Ordinal) ||
                root.StartsWith("/dev", StringComparison.Ordinal) || root.StartsWith("/run", StringComparison.Ordinal));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task RecentFoldersListTheLastLocalFoldersOnceMostRecentFirstCheckedOffTheUiThread()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        var history = fixture.Services.History.Folders; history.Clear();
        var now = DateTime.UtcNow; int minute = 0;
        void Visit(Location location) => history.Add(new HistoryEntry { Location = location, LastUsedUtc = now.AddMinutes(-minute++) });
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(fixture.Root, "recent", name)).FullName;
        var folders = Enumerable.Range(0, 10).Select(i => Folder("folder-" + i)).ToArray();
        // From the most recent visit on: a folder that is gone, then archives, remote and virtual places, then the folders,
        // a few of them visited twice under another spelling.
        Visit(Location.FileSystem(Path.Combine(fixture.Root, "recent", "gone")));
        Visit(new Location(Schemes.Zip, "/inside", Location.FileSystem(Path.Combine(fixture.Root, "archive.zip"))));
        Visit(new Location(Schemes.Sftp, "/home/user", null, "example-host"));
        Visit(new Location(Schemes.ResultSet, "search-1"));
        if (OperatingSystem.IsWindows()) Visit(Location.FileSystem(@"\\server\share\folder"));
        for (int i = 0; i < folders.Length; i++)
        {
            Visit(Location.FileSystem(folders[i]));
            if (i is 1 or 3) Visit(Location.FileSystem(folders[i] + Path.DirectorySeparatorChar));
            if (i == 2 && OperatingSystem.IsWindows()) Visit(Location.FileSystem(folders[i].ToUpperInvariant()));
        }
        // Shuffle the stored order: the list goes by when each folder was used.
        var stored = history.ToList(); history.Clear(); history.AddRange(stored.OrderBy(entry => entry.Location!.Path.Length).ThenBy(entry => entry.LastUsedUtc));
        int onUiThread = 0, checks = 0;
        // The panel's own folder is the Scan button's; the list does not offer it again.
        string panel = Folder("panel"); Visit(Location.FileSystem(panel));
        history.Insert(0, new HistoryEntry { Location = Location.FileSystem(panel), LastUsedUtc = now.AddMinutes(1) });
        using var model = new DiskSpaceViewModel(fixture.Services)
        {
            PanelFolder = panel,
            DriveSource = _ => Task.FromResult<IReadOnlyList<DriveTag>>([]),
            FolderExists = path => { Interlocked.Increment(ref checks); if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref onUiThread); return Directory.Exists(path); }
        };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            await Until(() => StartList(window, "Recent folders").Children.Count > 0); Frame(window);
            // The eight most recent local folders, newest first, each once; the gone folder and the other places are left out.
            Assert.Equal(folders.Take(DiskSpaceViewModel.RecentFolderLimit), StartListLocations(window, "Recent folders"));
            Assert.Equal(folders.Take(8).Select(folder => "Scan " + folder), StartList(window, "Recent folders").Children.OfType<Button>().Select(AutomationLabel));
            Assert.DoesNotContain(panel, StartListLocations(window, "Recent folders"));
            // Whether each still exists was asked off the UI thread.
            Assert.True(checks >= 9, checks + " checks");
            Assert.Equal(0, onUiThread);
            Assert.True(window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Recent folders").IsEffectivelyVisible);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task ARecentFolderScansThroughTheChecksOfALocationTypedInTheForm()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string kept = Directory.CreateDirectory(Path.Combine(fixture.Root, "kept")).FullName;
        string removed = Directory.CreateDirectory(Path.Combine(fixture.Root, "removed")).FullName;
        File.WriteAllText(Path.Combine(kept, "kept-file.bin"), "kept");
        var history = fixture.Services.History.Folders; history.Clear();
        history.Add(new HistoryEntry { Location = Location.FileSystem(removed), LastUsedUtc = DateTime.UtcNow });
        history.Add(new HistoryEntry { Location = Location.FileSystem(kept), LastUsedUtc = DateTime.UtcNow.AddMinutes(-1) });
        var bound = new List<string>();
        using var model = new DiskSpaceViewModel(fixture.Services, RecordingBackend(bound)) { DriveSource = _ => Task.FromResult<IReadOnlyList<DriveTag>>([]) };
        using var typed = new DiskSpaceViewModel(fixture.Services, RecordingBackend(bound));
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(typed, [removed]); window.AddSession(model, []); window.Show(); Frame(window);
            await Until(() => StartList(window, "Recent folders").Children.Count == 2);
            // A listed folder that is gone by the time it is chosen stops as a typed one does, with the same message.
            Directory.Delete(removed);
            Click(StartList(window, "Recent folders").Children.OfType<Button>().Single(button => (string)button.Tag! == removed));
            await Until(() => model.Status.StartsWith("Analysis could not start", StringComparison.Ordinal), () => model.Status);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single(); tabs.SelectedIndex = 0; Frame(window);
            Click(window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Start analysis"));
            await Until(() => typed.Status.StartsWith("Analysis could not start", StringComparison.Ordinal), () => typed.Status);
            Assert.Equal(typed.Status, model.Status);
            Assert.Equal(AnalysisPhase.Ready, model.Phase); Assert.Null(model.Tree);
            // One that is there is scanned, exactly that folder.
            tabs.SelectedIndex = 1; Frame(window);
            lock (bound) bound.Clear();
            Click(StartList(window, "Recent folders").Children.OfType<Button>().Single(button => (string)button.Tag! == kept));
            await Until(() => model.Tree is { } tree && model.Phase == AnalysisPhase.Finished && tree.Items.Values.Any(item => item.Name == "kept-file.bin"), () => model.Status);
            lock (bound) Assert.Equal([kept], bound);
            Assert.Single(model.Tree!.Snapshot.Roots);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task TheLargeScanButtonScansExactlyTheActivePanelFolder()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var profile = new PreparationFixture();
        string source = Directory.CreateDirectory(Path.Combine(profile.Root, "panel-folder")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(profile.Root, "typed-folder")).FullName;
        File.WriteAllText(Path.Combine(source, "panel-file.bin"), "panel");
        File.WriteAllText(Path.Combine(other, "typed-file.bin"), "typed");
        profile.Services.Settings.AnalysisPreferences = profile.Services.Settings.AnalysisPreferences with { AlwaysShowOptions = true };
        var vm = new MainViewModel(profile.Services);
        var main = new MainWindow(vm, null);
        vm.Initialize(null); main.Show();
        try
        {
            var tab = vm.ActiveTab!;
            tab.Navigate(Location.FileSystem(source));
            await Until(() => tab.Listing.State == ListingState.Complete);
            await vm.ExecuteAsync(CommandIds.DiskSpace);
            var analyzer = profile.Services.DiskSpace.Window!;
            // A new analysis, with nothing typed in it yet, offers the active panel's folder as its large primary button.
            Click(analyzer, "New analysis");
            await Until(() => analyzer.SessionCount == 2); Frame(analyzer);
            var scan = FindAnalysisButton(analyzer, "Scan " + source) ?? throw new InvalidOperationException("No Scan button for " + source);
            Assert.True(scan.IsEffectivelyVisible && scan.IsEnabled);
            Assert.Contains("primary", scan.Classes);
            Assert.Equal("Scan " + source, Assert.IsType<TextBlock>(scan.Content).Text);
            var start = analyzer.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Start analysis");
            Assert.True(scan.FontSize > start.FontSize && scan.Bounds.Height > start.Bounds.Height, $"Scan {scan.Bounds} at {scan.FontSize}, Start {start.Bounds} at {start.FontSize}");
            // Another folder typed in the form does not change what the button scans.
            analyzer.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible && AutomationLabel(box) == "Analysis location 1").Text = other;
            Click(scan);
            await Until(() =>
            {
                Frame(analyzer);
                var texts = analyzer.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
                return texts.Contains("panel-file.bin") && texts.Any(text => text?.StartsWith("Finished", StringComparison.Ordinal) == true);
            }, () => ComparisonText(analyzer), TimeSpan.FromSeconds(30));
            Assert.DoesNotContain(analyzer.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "typed-file.bin");
            Assert.DoesNotContain(analyzer.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && AutomationLabel(button) == "Scan " + source);
        }
        finally { await CloseDiskSpaceEntryAsync(profile.Services, vm, main); }
    }

    [AvaloniaTheory]
    [InlineData(380, 430, 13)]
    [InlineData(1180, 780, 20)]
    public async Task TheScanButtonAndStartBothShowInTheWindow(int width, int height, double fontSize)
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "a folder with a long name to scan")).FullName;
        using var model = new DiskSpaceViewModel(fixture.Services) { PanelFolder = folder, DriveSource = _ => Task.FromResult<IReadOnlyList<DriveTag>>([]) };
        var window = new DiskSpaceWindow { Width = width, Height = height, FontSize = fontSize };
        try
        {
            window.AddSession(model, [folder]); window.Show(); Frame(window); Frame(window);
            var scan = FindAnalysisButton(window, "Scan " + folder)!;
            var start = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Start analysis");
            foreach (var button in new[] { scan, start })
            {
                var at = button.TranslatePoint(default, window)!.Value;
                Assert.True(at.X >= 0 && at.Y >= 0 && at.X + button.Bounds.Width <= window.ClientSize.Width + .5 && at.Y + button.Bounds.Height <= window.ClientSize.Height + .5,
                    $"{AutomationLabel(button) ?? button.Content} clipped: {at} / {button.Bounds} in {window.ClientSize}");
            }
            // The Scan button comes first, then the location it stands for and Start (M-09).
            Assert.True(scan.TranslatePoint(default, window)!.Value.Y < start.TranslatePoint(default, window)!.Value.Y);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task TheOptionsExpanderStartsFoldedAndOpensFromTheKeyboard()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        Assert.False(fixture.Services.Settings.AnalysisPreferences.AlwaysShowOptions);
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "panel")).FullName;
        using var model = new DiskSpaceViewModel(fixture.Services) { PanelFolder = folder, DriveSource = _ => Task.FromResult<IReadOnlyList<DriveTag>>([]) };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, [folder]); window.Show(); Frame(window);
            var options = SetupOptions(window);
            Assert.False(options.IsExpanded);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible && AutomationLabel(control) == "Allocation components");
            // Tab goes from the Scan button to the Options header, and Space opens it.
            var scan = FindAnalysisButton(window, "Scan " + folder)!; Assert.True(scan.Focus());
            var header = options.GetVisualDescendants().OfType<ToggleButton>().First();
            for (int presses = 0; presses < 40 && !ReferenceEquals(window.FocusManager?.GetFocusedElement(), header); presses++)
            { window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null); window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null); Frame(window); }
            Assert.Same(header, window.FocusManager?.GetFocusedElement());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null); window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null); Frame(window);
            Assert.True(options.IsExpanded);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible && AutomationLabel(control) == "Allocation components");
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    /// <summary>A bound location that resolved elsewhere, as a link, a junction or a subst drive does.</summary>
    private sealed class ResolvedSource(string resolved) : IAnalysisBackend
    {
        public RootBinding Root { get; } = new("1", "file", resolved, resolved, "fixture", IdentityAssurance.Verified, "fixture");
        public string Basis => "fixture-v1";
        public AnalysisEntry RootEntry => new([], "root", [], AnalysisKind.Directory, "fixture", AnalysisMeasurement.Known(0),
            AnalysisMeasurement.Known(0), AnalysisMeasurement.Known(1), null, "v1");
        public IEnumerable<AnalysisEntry> Children(AnalysisEntry directory, CancellationToken cancellation) => [];
        public void ValidateReadScope(AnalysisEntry directory) { }
        public void Dispose() { }
    }

    // I-02, review round 2, L6: a scan that cuts the start view's lists short and then stops for review leaves the form with
    // its lists, loaded again.
    [AvaloniaFact]
    public async Task TheStartListsLoadAgainWhenAScanCutsThemShortAndStopsForReview()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "linked")).FullName;
        IAnalysisBackend Prepare(string path) => path == folder ? new ResolvedSource(folder + "-target") : new PreparedSource(path);
        IReadOnlyList<DriveTag> drives = [new(OperatingSystem.IsWindows() ? @"C:\" : "/", "System", DriveKind.Fixed, "NTFS", 1L << 30, 4L << 30, true)];
        int calls = 0; var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<IReadOnlyList<DriveTag>> Drives(CancellationToken token)
        {
            // The first load waits until it is cancelled; a later one answers at once.
            if (Interlocked.Increment(ref calls) == 1) { loading.TrySetResult(); await Task.Delay(Timeout.Infinite, token); }
            return drives;
        }
        using var model = new DiskSpaceViewModel(fixture.Services, Prepare) { PanelFolder = folder, DriveSource = Drives };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            await loading.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Click(FindAnalysisButton(window, "Scan " + folder)!);
            await Until(() => model.Status.Contains("Review the resolved location", StringComparison.Ordinal), () => model.Status);
            // The form shows again, and its volumes with it.
            await Until(() => { Frame(window); return StartList(window, "Volumes").Children.Count == 1; }, () => calls + " loads");
            Assert.Equal(2, calls);
            // Review round 3, L6: the keyboard is back on the button pressed.
            await Until(() => { Frame(window); return ReferenceEquals(window.FocusManager?.GetFocusedElement(), FindAnalysisButton(window, "Scan " + folder)); });
            Assert.True(window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Volumes").IsEffectivelyVisible);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // I-02, review round 3, L6 and n3: lists that had loaded stay as they are after a Scan button's scan stops for review, the
    // keyboard goes back to the button pressed, and the status names that button as it reads (a recent folder by its path).
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AButtonWhoseScanStopsForReviewKeepsTheListsAndTheKeyboard(bool recent)
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "linked")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(fixture.Root, "other")).FullName;
        IAnalysisBackend Prepare(string path) => path == folder ? new ResolvedSource(folder + "-target") : new PreparedSource(path);
        IReadOnlyList<DriveTag> drives = [new(OperatingSystem.IsWindows() ? @"C:\" : "/", "System", DriveKind.Fixed, "NTFS", 1L << 30, 4L << 30, true)];
        int loads = 0;
        // The recent folder resolves elsewhere when it is the button pressed; otherwise the panel's folder does.
        var history = fixture.Services.History.Folders; history.Clear();
        history.Add(new HistoryEntry { Location = Location.FileSystem(recent ? folder : other), LastUsedUtc = DateTime.UtcNow });
        using var model = new DiskSpaceViewModel(fixture.Services, Prepare)
        {
            PanelFolder = recent ? other : folder, FolderExists = _ => true,
            DriveSource = _ => { Interlocked.Increment(ref loads); return Task.FromResult(drives); }
        };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            await Until(() => { Frame(window); return StartList(window, "Volumes").Children.Count == 1 && StartList(window, "Recent folders").Children.Count == 1; });
            Button Pressed() => recent ? StartList(window, "Recent folders").Children.OfType<Button>().Single() : FindAnalysisButton(window, "Scan " + folder)!;
            var pressed = Pressed();
            Assert.True(pressed.Focus()); Click(pressed);
            await Until(() => model.Status.Contains("Review the resolved location", StringComparison.Ordinal), () => model.Status);
            Frame(window); Frame(window);
            // The lists had loaded: they were not loaded again, and the button pressed is still there, with the keyboard.
            Assert.Equal(1, loads);
            Assert.Same(pressed, Pressed());
            Assert.Same(pressed, window.FocusManager?.GetFocusedElement());
            Assert.Contains("then choose " + (recent ? folder : "Scan " + folder) + " again", model.Status, StringComparison.Ordinal);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 1, #3 and round 2, L3: a Scan button whose folder resolves elsewhere stops for review; the same button then
    // scans it with the reviewed binding, and the locations typed in the form stay as they are.
    [AvaloniaFact]
    public async Task AScannedLocationHeldForReviewScansOnTheSameButtonAndKeepsTheForm()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "linked")).FullName;
        string typed = Directory.CreateDirectory(Path.Combine(fixture.Root, "typed")).FullName;
        string resolved = folder + "-target";
        var bound = new List<string>();
        IAnalysisBackend Prepare(string path)
        {
            lock (bound) bound.Add(path);
            return path == folder ? new ResolvedSource(resolved) : new PreparedSource(path);
        }
        using var model = new DiskSpaceViewModel(fixture.Services, Prepare) { PanelFolder = folder, DriveSource = _ => Task.FromResult<IReadOnlyList<DriveTag>>([]) };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, [typed]); window.Show(); Frame(window);
            Click(FindAnalysisButton(window, "Scan " + folder)!);
            await Until(() => model.Status.Contains("Review the resolved location", StringComparison.Ordinal), () => model.Status);
            Assert.Equal(AnalysisPhase.Ready, model.Phase);
            Assert.Contains(resolved, model.ResolvedTargets, StringComparison.Ordinal);
            // The status names the button to choose again, and the form keeps the location typed there.
            Assert.Equal("Review the resolved location shown above, then choose Scan " + folder + " again to scan it. The locations in the form are unchanged.", model.Status);
            Assert.Equal([typed], DiskSpaceEntryRoots(window));
            Click(FindAnalysisButton(window, "Scan " + folder)!);
            await Until(() => model.Tree is { } tree && model.Phase == AnalysisPhase.Finished, () => model.Status);
            // The reviewed binding was used: nothing was bound again, and the typed location was never bound.
            lock (bound) Assert.Equal([folder], bound);
            Assert.Equal(resolved, Assert.Single(model.Tree!.Snapshot.Roots).CanonicalLocator);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
