using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class DirectoryDiffTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public void Synchronization_step_row_names_the_action_path_and_inclusion()
    {
        var result = new TreeCompareResult([
            new TreeDiffEntry("sub/only-left.txt", TreeDiffKind.LeftOnly,
                new EntryData("only-left.txt", EntryKind.File), null),
        ], true, 2);
        var window = new SyncWindow(result, new SyncContext("owned-left", "owned-right",
            true, true, true, true, static (_, _, _) => false));
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var row = Assert.Single(window.GetVisualDescendants().OfType<ListBoxItem>(),
                item => item.DataContext is SyncItem);
            Assert.Equal("copy sub/only-left.txt, included, Only in the source",
                ControlAutomationPeer.CreatePeerForElement(row).GetName());
            var box = Assert.Single(row.GetVisualDescendants().OfType<CheckBox>());
            box.IsChecked = false;
            Assert.Equal("copy sub/only-left.txt, excluded, Only in the source",
                ControlAutomationPeer.CreatePeerForElement(row).GetName());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Native_result_rows_name_the_relative_file_and_difference_without_internal_records()
    {
        var result = new TreeCompareResult([
            new TreeDiffEntry("sub/changed.txt", TreeDiffKind.Different,
                new EntryData("changed.txt", EntryKind.File), new EntryData("changed.txt", EntryKind.File),
                LocalizedText.Rendered("Same size, different content")),
            new TreeDiffEntry("only-left.txt", TreeDiffKind.LeftOnly,
                new EntryData("only-left.txt", EntryKind.File), null),
        ], true, 2);
        var window = DirectoryDiffWindow.StartAsync("owned-left", "owned-right", "owned comparison",
            (_, _) => Task.FromResult(result), (_, _) => { });
        try
        {
            for (int i = 0; i < 200 && window.IsComparing; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.False(window.IsComparing);
            Dispatcher.UIThread.RunJobs();
            var names = window.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(row => row.DataContext is TreeDiffEntry)
                .Select(row => ControlAutomationPeer.CreatePeerForElement(row).GetName()).ToArray();
            Assert.Equal(["sub/changed.txt, different, Same size, different content", "only-left.txt, only left"], names);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_progress_line_names_the_name_checks_after_a_separator_in_one_culture()
    {
        // The line ended with a folder and ran straight into "Checking names…", with the name checks counted in the invariant
        // culture beside a folder count in the user's (review round 2, finding 7). Review round 4, L-E: in a culture that
        // groups digits otherwise (Czech: a no-break space), so counts in the invariant culture fail on any host.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("cs-CZ");
        Assert.NotEqual(System.Globalization.CultureInfo.InvariantCulture.NumberFormat.NumberGroupSeparator,
            System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberGroupSeparator);
        var finish = new TaskCompletionSource<TreeCompareResult>();
        var window = DirectoryDiffWindow.StartAsync("owned-left", "owned-right", "owned comparison", (_, _) => finish.Task, (_, _) => { });
        try
        {
            window.ShowNameChecks(new Core.Compare.NameCheckProgress(1234, 5678));
            Dispatcher.UIThread.RunJobs();
            string line = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text?.StartsWith("Comparing", StringComparison.Ordinal) == true).Text!;
            Assert.EndsWith($" · Checking names in the target: {1234:N0} of {5678:N0}.", line, StringComparison.Ordinal);
        }
        finally
        {
            finish.SetResult(new TreeCompareResult([], true, 0));
            window.Close();
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [AvaloniaFact]
    public async Task Ctrl_F10_with_subfolders_previews_differences_and_opens_them_as_results()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string l = Directory.CreateDirectory(Path.Combine(root, "L", "sub")).Parent!.FullName;
            string r = Directory.CreateDirectory(Path.Combine(root, "R", "sub")).Parent!.FullName;
            File.WriteAllText(Path.Combine(l, "same.txt"), "x");
            File.WriteAllText(Path.Combine(r, "same.txt"), "x");
            File.SetLastWriteTimeUtc(Path.Combine(r, "same.txt"), File.GetLastWriteTimeUtc(Path.Combine(l, "same.txt")));
            File.WriteAllText(Path.Combine(l, "sub", "only-left.txt"), "l");
            File.WriteAllText(Path.Combine(r, "sub", "only-right.txt"), "r");
            vm.Workspace.Panels[0].ActiveTab!.Navigate(Location.FileSystem(l));
            vm.Workspace.Panels[1].ActiveTab!.Navigate(Location.FileSystem(r));
            vm.Workspace.Activate(vm.Workspace.Panels[0]);
            foreach (var p in vm.Workspace.Panels)
                for (int i = 0; i < 250 && p.ActiveTab!.Listing.State != Core.Listing.ListingState.Complete; i++) await Task.Delay(20, ct);

            vm.Execute(CommandIds.CompareDirectories);
            for (int i = 0; i < 250 && !window.GetVisualDescendants().OfType<CheckBox>().Any(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true); i++)
                await Task.Delay(20, ct);
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true).IsChecked = true;
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Compare").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 250 && DirectoryDiffWindow.OpenWindows.Count == 0; i++) await Task.Delay(20, ct);
            var diff = Assert.Single(DirectoryDiffWindow.OpenWindows);
            for (int i = 0; i < 250 && diff.IsComparing; i++) await Task.Delay(20, ct);
            Assert.StartsWith("2 differences in 2 folders: 1 only left, 1 only right; 1 the same.", diff.Summary);
            Assert.Equal(["sub/only-left.txt", "sub/only-right.txt"], diff.ShownEntries.Select(e => e.RelativePath));

            diff.OpenSide(left: true);
            var results = vm.Workspace.Panels[0].ActiveTab!;
            Assert.Equal(Schemes.ResultSet, results.Location!.Scheme);
            for (int i = 0; i < 250 && !(results.Listing.State == Core.Listing.ListingState.Complete && results.Listing.VisibleCount >= 1); i++) await Task.Delay(20, ct);
            Assert.Equal(["only-left.txt"], Enumerable.Range(0, results.Listing.VisibleCount).Select(i => results.Listing.GetVisible(i).Name).Where(n => n != ".."));
            diff.Close();
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Folders_inside_each_other_are_compared_but_not_offered_for_synchronizing()
    {
        // I94: mirroring backup onto its parent would remove the parent's "backup", the source itself.
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            // This test qualifies overlap/synchronization policy, not asynchronous native watcher delivery.
            // Keep its owned listings stable; watcher/current-demand behavior has separate controls.
            const bool isolateOwnedWatchers = true;
            if (isolateOwnedWatchers)
                foreach (var p in vm.Workspace.Panels) p.ActiveTab!.IsActiveTab = false;
            string parent = Directory.CreateDirectory(Path.Combine(root, "P")).FullName;
            string inner = Directory.CreateDirectory(Path.Combine(parent, "backup")).FullName;
            File.WriteAllText(Path.Combine(parent, "a.txt"), "a");
            File.WriteAllText(Path.Combine(inner, "a.txt"), "a");
            File.SetLastWriteTimeUtc(Path.Combine(inner, "a.txt"), File.GetLastWriteTimeUtc(Path.Combine(parent, "a.txt")));
            vm.Workspace.Panels[0].ActiveTab!.Navigate(Location.FileSystem(parent));
            vm.Workspace.Panels[1].ActiveTab!.Navigate(Location.FileSystem(inner));
            vm.Workspace.Activate(vm.Workspace.Panels[0]);
            foreach (var p in vm.Workspace.Panels)
            {
                for (int i = 0; i < 500 && (p.ActiveTab!.Listing.State != Core.Listing.ListingState.Complete || p.ActiveTab.Listing.IsRefreshing); i++) await Task.Delay(20, ct);
                Assert.Equal(Core.Listing.ListingState.Complete, p.ActiveTab!.Listing.State);
                Assert.False(p.ActiveTab.Listing.IsRefreshing); Assert.Empty(p.ActiveTab.Listing.Issues);
            }

            // Observe the actual async command completion, rather than assuming native path/volume checks finish
            // inside a five-second window. A canceled/failed command still leaves Assert.Single failing below.
            var comparison = (Task)typeof(FileCat.App.ViewModels.MainViewModel).GetMethod("CompareDirectoriesAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, [])!;
            for (int i = 0; i < 250 && !window.GetVisualDescendants().OfType<CheckBox>().Any(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true); i++)
                await Task.Delay(20, ct);
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true).IsChecked = true;
            var left = vm.Workspace.Panels[0].ActiveTab!; var right = vm.Workspace.Panels[1].ActiveTab!;
            int leftGeneration = left.Listing.Generation, rightGeneration = right.Listing.Generation;
            bool watched = left.IsWatching;
            // Owned fixture churn while the options are open must not be mistaken for a failed overlap check.
            string witness = Path.Combine(parent, "watcher-witness.txt");
            File.WriteAllText(witness, "owned comparison watcher witness");
            if (watched)
            {
                for (int i = 0; i < 500 && left.Listing.Generation == leftGeneration; i++) await Task.Delay(20, ct);
                Assert.NotEqual(leftGeneration, left.Listing.Generation);
            }
            Assert.Equal(!isolateOwnedWatchers, watched);
            if (isolateOwnedWatchers)
            {
                Assert.False(right.IsWatching);
                Assert.Equal(leftGeneration, left.Listing.Generation);
                Assert.Equal(rightGeneration, right.Listing.Generation);
            }
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Compare").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await comparison.WaitAsync(TimeSpan.FromSeconds(15), ct);
            output.WriteLine("DIRECTORY_OVERLAP_FIXTURE " + System.Text.Json.JsonSerializer.Serialize(new {
                isolateOwnedWatchers, watched, leftGeneration, rightGeneration,
                leftAfter = left.Listing.Generation, rightAfter = right.Listing.Generation,
                actualCompletedCommand = comparison.IsCompletedSuccessfully,
                windows = DirectoryDiffWindow.OpenWindows.Count, ownedWitnessBytes = File.ReadAllText(witness), root,
                historicalCIWatcherCauseNotEstablished = true }));
            var diff = Assert.Single(DirectoryDiffWindow.OpenWindows);
            for (int i = 0; i < 250 && diff.IsComparing; i++) await Task.Delay(20, ct);
            Assert.False(diff.OffersSync);
            Assert.Contains("Synchronize is not offered. The two folders overlap: one is inside the other.", diff.CriteriaText);
            diff.Close();
        }
        finally
        {
            foreach (var w in DirectoryDiffWindow.OpenWindows.ToList()) w.Close();
            AccessibilityTests.Close(services, window, root);
        }
    }

    [AvaloniaFact]
    public async Task Synchronize_previews_every_step_and_runs_only_the_chosen_ones_as_jobs()
    {
        // The headless application does not run App.OnFrameworkInitializationCompleted, which registers
        // the Windows adapter. Synchronize must use the same file operations as the shipping app.
        using var nativePlatform = new WindowsAdapterScope();
        // Other tests may have comparisons open at the same time: this one compares changed.txt.
        static bool ChangedTxt(CompareWindow w) => w.Title == "Compare: changed.txt ↔ changed.txt";
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string l = Directory.CreateDirectory(Path.Combine(root, "L", "sub")).Parent!.FullName;
            string r = Directory.CreateDirectory(Path.Combine(root, "R", "sub")).Parent!.FullName;
            File.WriteAllText(Path.Combine(l, "sub", "new.txt"), "new");
            File.WriteAllText(Path.Combine(l, "changed.txt"), "newer");
            File.WriteAllText(Path.Combine(r, "changed.txt"), "old");
            File.SetLastWriteTimeUtc(Path.Combine(r, "changed.txt"), DateTime.UtcNow.AddDays(-3));
            // A viewer may keep its read handle open while Synchronize replaces the same file.
            // Holding it here makes the Windows adapter difference deterministic.
            using var openTarget = OperatingSystem.IsWindows() ? new FileContentSource(Path.Combine(r, "changed.txt")) : null;
            File.WriteAllText(Path.Combine(r, "extra.txt"), "only right");
            vm.Workspace.Panels[0].ActiveTab!.Navigate(Location.FileSystem(l));
            vm.Workspace.Panels[1].ActiveTab!.Navigate(Location.FileSystem(r));
            vm.Workspace.Activate(vm.Workspace.Panels[0]);
            foreach (var p in vm.Workspace.Panels)
                for (int i = 0; i < 250 && p.ActiveTab!.Listing.State != Core.Listing.ListingState.Complete; i++) await Task.Delay(20, ct);

            vm.Execute(CommandIds.CompareDirectories);
            for (int i = 0; i < 250 && !window.GetVisualDescendants().OfType<CheckBox>().Any(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true); i++)
                await Task.Delay(20, ct);
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => (c.Content as string)?.StartsWith("Include subfolders", StringComparison.Ordinal) == true).IsChecked = true;
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Compare").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 250 && DirectoryDiffWindow.OpenWindows.Count == 0; i++) await Task.Delay(20, ct);
            var diff = Assert.Single(DirectoryDiffWindow.OpenWindows);
            for (int i = 0; i < 250 && diff.IsComparing; i++) await Task.Delay(20, ct);

            // Enter on a file present on both sides compares their contents.
            Assert.True(diff.Select("changed.txt"), string.Join(", ", diff.ShownEntries.Select(e => e.RelativePath)));
            var differences = diff.GetVisualDescendants().OfType<ListBox>().Single();
            diff.Activate(); // keys go to the active window
            Assert.True(FileCat.App.Controls.ListKeys.Focus(differences)); // the selected row, laid out first
            diff.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            for (int i = 0; i < 250 && !CompareWindow.OpenWindows.Any(ChangedTxt); i++) await Task.Delay(20, ct);
            Assert.Single(CompareWindow.OpenWindows, ChangedTxt).Close();

            var sync = diff.OpenSync()!;
            // Files are replaced only on a local Windows drive (the owner's policy of 2b62355f); elsewhere the plan keeps
            // them, before anything runs.
            bool replaces = services.Platform.FileOperations.CanReplaceReviewed(r);
            string planned = replaces ? "Planned: copy 1, replace 1" : "Planned: copy 1";
            Assert.StartsWith(planned + ".", sync.Summary);
            if (!replaces)
                Assert.Contains("not replaced", Assert.Single(sync.Items, i => i.Entry.RelativePath == "changed.txt").Reason, StringComparison.Ordinal);
            sync.Choose(sourceIsLeft: true, SyncMode.Mirror);
            Assert.Single(sync.Items, i => i.Action == SyncAction.Remove && i.Include);
            // Without a Recycle Bin (the portable test platform), removals wait for an explicit permanent deletion.
            Assert.StartsWith(sync.TargetRecycles ? planned + ", remove 1." : planned + ".", sync.Summary);
            // The user keeps the extra item, by keyboard (Space on the step): Mirror removes only what stays chosen.
            var steps = sync.GetVisualDescendants().OfType<ListBox>().Single();
            for (int i = 0; i < 250 && sync.FocusManager?.GetFocusedElement() is not ListBoxItem; i++) await Task.Delay(20, ct);
            Assert.IsType<ListBoxItem>(sync.FocusManager?.GetFocusedElement()); // the steps have the keyboard when the preview opens
            var remove = sync.Items.Single(i => i.Action == SyncAction.Remove);
            steps.SelectedItem = remove;
            sync.Activate();
            Assert.True(FileCat.App.Controls.ListKeys.Focus(steps));
            sync.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.False(remove.Include);
            sync.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null); // the keyboard stays on the step
            Assert.True(remove.Include);
            sync.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.False(remove.Include);
            sync.Run();
            // The job may be writing the file just then.
            static string? Read(string path)
            {
                try { return File.ReadAllText(path); }
                catch (IOException) { return null; }
            }
            string expected = replaces ? "newer" : "old";
            for (int i = 0; i < 500 && !(File.Exists(Path.Combine(r, "sub", "new.txt")) && Read(Path.Combine(r, "changed.txt")) == expected); i++)
                await Task.Delay(20, ct);
            for (int i = 0; i < 250 && services.Jobs.HasActiveWork; i++) await Task.Delay(20, ct);
            // Release issue I22: this failed once in an unelevated Windows 11 VM ("old" after the run); say what the jobs did.
            string Jobs() => $"Adapter {services.Platform.FileOperations.GetType().FullName}; " + string.Join("; ", services.Jobs.Jobs.Select(j => $"{j.Title}: {j.State} [{string.Join(", ", j.Issues.Select(x => $"{x.Outcome} {Path.GetFileName(x.Path)}: {x.Message}"))}]; decision {j.Decision?.Request.ClassKey}: {j.Decision?.Request.Title}: {j.Decision?.Request.Message}"));
            Assert.True(File.ReadAllText(Path.Combine(r, "sub", "new.txt")) == "new", Jobs());
            Assert.True(File.ReadAllText(Path.Combine(r, "changed.txt")) == expected, $"changed.txt reads \"{File.ReadAllText(Path.Combine(r, "changed.txt"))}\"; {Jobs()}");
            Assert.DoesNotContain(services.Jobs.Jobs, j => j.Decision is not null);
            Assert.True(File.Exists(Path.Combine(r, "extra.txt")));
            if (openTarget is not null)
            {
                var bytes = new byte[8];
                Assert.Equal("old", System.Text.Encoding.UTF8.GetString(bytes, 0, openTarget.Read(0, bytes)));
                Assert.Equal(["changed.txt", "extra.txt"], Directory.GetFiles(r).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            }
            for (int i = 0; i < 250 && services.Jobs.HasActiveWork; i++) await Task.Delay(20, ct);
        }
        finally
        {
            foreach (var w in CompareWindow.OpenWindows.Where(ChangedTxt).ToList()) w.Close(); // not other tests' comparisons
            foreach (var w in DirectoryDiffWindow.OpenWindows.ToList()) w.Close();
            AccessibilityTests.Close(services, window, root);
        }
    }

    private sealed class WindowsAdapterScope : IDisposable
    {
        private readonly Func<IPlatform>? _before = PlatformFactory.WindowsFactory;

        public WindowsAdapterScope()
        {
            if (OperatingSystem.IsWindows())
                PlatformFactory.WindowsFactory = () => new FileCat.Platform.Windows.WindowsPlatform();
        }

        public void Dispose() => PlatformFactory.WindowsFactory = _before;
    }
}
