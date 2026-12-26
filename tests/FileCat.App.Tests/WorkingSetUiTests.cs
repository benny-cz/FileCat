using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class WorkingSetUiTests
{
    private static async Task Until(Func<bool> condition, string what)
    {
        for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition(), what);
    }

    private static async Task ConfirmDialog(MainWindow window, OverlayDialogService dialogs, string? approve = null)
    {
        await Until(() => dialogs.IsOpen, "a dialog opens");
        await Task.Delay(50, TestContext.Current.CancellationToken);
        if (approve is not null)
        {
            // Consequential confirmations initially choose Cancel. The test deliberately approves
            // the named action, preserving the original file/reference assertions below.
            var action = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == approve && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            Assert.True(action.Focus());
        }
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Until(() => !dialogs.IsOpen, "the dialog closes");
        await Task.Delay(100, TestContext.Current.CancellationToken); // focus returns to the panel asynchronously
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Windows_result_folder_copy_reviews_and_binds_the_new_directory_tree(bool keepRelativeFolder)
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows result folder admission."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: true);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "files", "folder")).FullName;
            File.WriteAllBytes(Path.Combine(source, "child.bin"), [0x41]);
            string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
            File.WriteAllBytes(Path.Combine(nested, "deep.bin"), [0x42, 0x00, 0x62]);
            string destination = Directory.CreateDirectory(Path.Combine(root, "result-target")).FullName;
            var set = services.ResultSets.Create("Folder original", "local folder");
            var folder = new DirectoryInfo(source);
            set.Add(new ItemRef(Location.FileSystem(folder.Parent!.FullName), folder.Name,
                EntryKind.Directory, 0, folder.LastWriteTimeUtc.Ticks), keepRelativeFolder ? "group" : "");
            set.IsComplete = true;
            var target = vm.Workspace.Panels[0];
            var results = vm.Workspace.Panels[1];
            target.ActiveTab!.Navigate(Location.FileSystem(destination));
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 1, "the folder result lists");
            vm.Workspace.Activate(results);
            results.ActiveTab.Listing.SetFocus(0);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyEnabled),
                "the bound result folder review is ready");
            Assert.Empty(services.Jobs.Jobs);
            await ConfirmDialog(window, (OverlayDialogService)vm.Dialogs, "Copy");
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the reviewed folder copy finishes");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.NotNull(job.Request.ExpectedSourceTrees);
            Assert.NotNull(job.Request.ExpectedDestinationPath);
            string copied = Path.Combine(keepRelativeFolder ? Path.Combine(destination, "group") : destination, "folder");
            Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(source, "child.bin")));
            Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(copied, "child.bin")));
            Assert.Equal([0x42, 0x00, 0x62], File.ReadAllBytes(Path.Combine(copied, "nested", "deep.bin")));
            string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            Assert.Equal(keepRelativeFolder ? 3 : 2,
                journal.Split("\"t\":\"copy-directory\"", StringSplitOptions.None).Length - 1);
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Windows_result_folder_copy_merges_only_into_reviewed_existing_directories()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows reviewed result folder merge."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: true);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "files", "folder")).FullName;
            string sourceNested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
            string sourceNew = Directory.CreateDirectory(Path.Combine(source, "new-child")).FullName;
            File.WriteAllBytes(Path.Combine(source, "added.bin"), [0x41]);
            File.WriteAllBytes(Path.Combine(sourceNested, "added.bin"), [0x42]);
            File.WriteAllBytes(Path.Combine(sourceNew, "added.bin"), [0x43]);
            string destination = Directory.CreateDirectory(Path.Combine(root, "merge-target")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(destination, "folder")).FullName;
            string targetNested = Directory.CreateDirectory(Path.Combine(target, "nested")).FullName;
            File.WriteAllBytes(Path.Combine(target, "keep.bin"), [0x11]);
            File.WriteAllBytes(Path.Combine(targetNested, "keep.bin"), [0x12]);
            var set = services.ResultSets.Create("Merge original", "local folder");
            var folder = new DirectoryInfo(source);
            set.Add(new ItemRef(Location.FileSystem(folder.Parent!.FullName), folder.Name,
                EntryKind.Directory, 0, folder.LastWriteTimeUtc.Ticks), "");
            set.IsComplete = true;
            var targetPanel = vm.Workspace.Panels[0];
            var results = vm.Workspace.Panels[1];
            targetPanel.ActiveTab!.Navigate(Location.FileSystem(destination));
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 1, "the result folder lists");
            vm.Workspace.Activate(results);
            results.ActiveTab.Listing.SetFocus(0);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyEnabled),
                "the existing destination tree is reviewed");
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), label =>
                label.Text?.Contains("Use 2 reviewed existing folders", StringComparison.Ordinal) == true &&
                label.Text.Contains("Create 1 new destination folder", StringComparison.Ordinal));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), label =>
                label.Text?.Contains("merge reviewed folder", StringComparison.Ordinal) == true);
            await ConfirmDialog(window, (OverlayDialogService)vm.Dialogs, "Copy");
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the reviewed folder merge finishes");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(2, job.Request.ExpectedDestinationChildren!.Count);
            Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(target, "added.bin")));
            Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(targetNested, "added.bin")));
            Assert.Equal([0x43], File.ReadAllBytes(Path.Combine(target, "new-child", "added.bin")));
            Assert.Equal([0x11], File.ReadAllBytes(Path.Combine(target, "keep.bin")));
            Assert.Equal([0x12], File.ReadAllBytes(Path.Combine(targetNested, "keep.bin")));
            string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            Assert.Equal(1, journal.Split("\"t\":\"copy-directory\"", StringSplitOptions.None).Length - 1);
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Windows_mixed_file_and_folder_results_share_one_reviewed_copy_job()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows reviewed mixed local results."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: true);
        try
        {
            string source = Path.Combine(root, "files");
            string folder = Directory.CreateDirectory(Path.Combine(source, "folder")).FullName;
            File.WriteAllBytes(Path.Combine(folder, "child.bin"), [0x41]);
            string file = Path.Combine(source, "a.txt");
            File.WriteAllBytes(file, [0x42]);
            string destination = Directory.CreateDirectory(Path.Combine(root, "mixed-target")).FullName;
            var set = services.ResultSets.Create("Mixed originals", "local files and folder");
            var fileInfo = new FileInfo(file);
            var folderInfo = new DirectoryInfo(folder);
            set.Add(new ItemRef(Location.FileSystem(source), fileInfo.Name, EntryKind.File,
                fileInfo.Length, fileInfo.LastWriteTimeUtc.Ticks), "");
            set.Add(new ItemRef(Location.FileSystem(source), folderInfo.Name, EntryKind.Directory,
                0, folderInfo.LastWriteTimeUtc.Ticks), "");
            set.IsComplete = true;
            var target = vm.Workspace.Panels[0];
            var results = vm.Workspace.Panels[1];
            target.ActiveTab!.Navigate(Location.FileSystem(destination));
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 2, "both mixed originals list");
            vm.Workspace.Activate(results);
            results.ActiveTab.Listing.MarkNames(["a.txt", "folder"], true);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyEnabled),
                "the mixed native review is ready");
            await ConfirmDialog(window, (OverlayDialogService)vm.Dialogs, "Copy");
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the mixed reviewed copy finishes");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(2, job.Request.ExpectedSources!.Count);
            Assert.Single(job.Request.ExpectedSourceTrees!);
            Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(destination, "a.txt")));
            Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(destination, "folder", "child.bin")));
            Assert.Equal([0x42], File.ReadAllBytes(file));
            Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(folder, "child.bin")));
            Assert.Contains("\"state\":\"Completed\"",
                File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj"))),
                StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Windows_flat_result_copy_uses_the_reviewed_native_destination()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows native copy adapter fixture."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: true);
        try
        {
            string source = Path.Combine(root, "files");
            string destination = Directory.CreateDirectory(Path.Combine(root, "flat-copy")).FullName;
            var set = services.ResultSets.Create("Flat originals", "local files");
            foreach (string name in new[] { "a.txt", "b.txt" })
            {
                var file = new FileInfo(Path.Combine(source, name));
                set.Add(new ItemRef(Location.FileSystem(source), name, EntryKind.File,
                    file.Length, file.LastWriteTimeUtc.Ticks), "");
            }
            set.IsComplete = true;
            var target = vm.Workspace.Panels[0];
            var results = vm.Workspace.Panels[1];
            target.ActiveTab!.Navigate(Location.FileSystem(destination));
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 2, "both flat references list");
            vm.Workspace.Activate(results);
            results.ActiveTab.Listing.MarkNames(["a.txt", "b.txt"], true);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyEnabled),
                "the bound result copy is ready");
            window.GetVisualDescendants().OfType<Expander>()
                .Single(item => Equals(item.Header, "Options")).IsExpanded = true;
            window.UpdateLayout();
            var flatten = window.GetVisualDescendants().OfType<CheckBox>().Single(box =>
                box.Content?.ToString()?.StartsWith("Flatten:", StringComparison.Ordinal) == true);
            Assert.False(flatten.IsChecked == true);
            Assert.True(flatten.IsEnabled);
            await ConfirmDialog(window, (OverlayDialogService)vm.Dialogs, "Copy");
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the reviewed result copy finishes");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.NotNull(job.Request.ExpectedSources);
            Assert.NotNull(job.Request.ExpectedDestinationPath);
            Assert.False(job.Request.Options.Flatten);
            foreach (string name in new[] { "a.txt", "b.txt" })
                Assert.Equal(File.ReadAllBytes(Path.Combine(source, name)),
                    File.ReadAllBytes(Path.Combine(destination, name)));
            Assert.Equal(2, set.Count);
            string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Local_result_copy_uses_the_shared_folder_review_and_tracks_flatten_changes()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        { Assert.Skip("The reviewed existing-folder copy requires Linux or Windows."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(
            nativeWindowsOriginMarks: OperatingSystem.IsWindows());
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "files", "one")).FullName;
            string original = Path.Combine(source, "a.bin");
            File.WriteAllBytes(original, [0x41, 0x00, 0x61]);
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            string existing = Directory.CreateDirectory(Path.Combine(destination, "one")).FullName;
            File.WriteAllBytes(Path.Combine(existing, "sentinel.bin"), [0x51]);
            var file = new FileInfo(original);
            var set = services.ResultSets.Create("Copy original", "local result");
            set.Add(new ItemRef(Location.FileSystem(source), file.Name, EntryKind.File,
                file.Length, file.LastWriteTimeUtc.Ticks), "one");
            set.IsComplete = true;

            var target = vm.Workspace.Panels[0];
            var results = vm.Workspace.Panels[1];
            target.ActiveTab!.Navigate(Location.FileSystem(destination));
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => target.ActiveTab.Listing.State == ListingState.Complete,
                "the destination panel settles");
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 1, "the local result lists");
            vm.Workspace.Activate(results);
            results.ActiveTab.Listing.SetFocus(0);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("Use 1 reviewed existing", StringComparison.Ordinal) == true),
                "the existing relative folder is named in the desktop review");
            int priorTargetGeneration = target.ActiveTab.Listing.Generation;
            target.ActiveTab.Listing.Refresh();
            await Until(() => target.ActiveTab.Listing.Generation > priorTargetGeneration &&
                target.ActiveTab.Listing.State == ListingState.Complete && !target.ActiveTab.Listing.IsRefreshing,
                "the target panel refreshes in place during review");
            var expander = window.GetVisualDescendants().OfType<Expander>()
                .Single(item => Equals(item.Header, "Options"));
            expander.IsExpanded = true;
            window.UpdateLayout();
            var flatten = window.GetVisualDescendants().OfType<CheckBox>()
                .Single(item => item.Content?.ToString()?.StartsWith("Flatten:", StringComparison.Ordinal) == true);
            Assert.False(flatten.IsChecked == true);
            flatten.IsChecked = true;
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("→ " + Path.Combine(destination, "a.bin"), StringComparison.Ordinal) == true),
                "the flat destination is reviewed after changing the option");
            flatten.IsChecked = false;
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("→ " + Path.Combine(existing, "a.bin"), StringComparison.Ordinal) == true),
                "the relative destination is reviewed again");
            var copy = window.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyVisible);
            await Until(() => copy.IsEnabled, "the reviewed Copy action becomes available");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the desktop reviewed copy finishes");
            Assert.Equal(JobState.Completed, services.Jobs.Jobs[0].State);
            Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Combine(existing, "a.bin")));
            Assert.Equal(new byte[] { 0x51 }, File.ReadAllBytes(Path.Combine(existing, "sentinel.bin")));
            Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(original));
            Assert.False(File.Exists(Path.Combine(destination, "a.bin")));
            string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            Assert.DoesNotContain("\"t\":\"copy-directory\"", journal, StringComparison.Ordinal);
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Local_result_copy_without_a_target_panel_reviews_a_typed_absolute_destination()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        { Assert.Skip("The reviewed relative-folder copy requires Linux or Windows."); return; }
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(
            nativeWindowsOriginMarks: OperatingSystem.IsWindows());
        try
        {
            string source = Path.Combine(root, "files");
            string original = Path.Combine(source, "a.txt");
            string panelFolder = Directory.CreateDirectory(Path.Combine(root, "typed-target")).FullName;
            string destination = Path.Combine(panelFolder, "new");
            var file = new FileInfo(original);
            var set = services.ResultSets.Create("Typed destination", "local result");
            set.Add(new ItemRef(Location.FileSystem(source), file.Name, EntryKind.File,
                file.Length, file.LastWriteTimeUtc.Ticks), "group");
            set.IsComplete = true;
            var results = vm.Workspace.Panels[1];
            results.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => results.ActiveTab.Listing.State == ListingState.Complete &&
                results.ActiveTab.Listing.VisibleCount == 1, "the result lists");
            vm.Workspace.Activate(results);
            vm.Workspace.AddPanel(Location.FileSystem(panelFolder));
            vm.Workspace.Activate(results);
            vm.Workspace.SetTarget(results, null);
            Assert.Null(vm.Workspace.ActiveTarget);
            results.ActiveTab.Listing.SetFocus(0);
            vm.Execute(CommandIds.Copy);
            await Until(() => window.GetVisualDescendants().OfType<TextBox>().Any(box =>
                AutomationProperties.GetName(box) == "Destination"), "the local destination field opens");
            var input = window.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == "Destination");
            Assert.Equal(string.Empty, input.Text);
            input.Text = destination + Path.DirectorySeparatorChar;
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("Create folder " + destination, StringComparison.Ordinal) == true),
                "the typed destination root creation is reviewed");
            await Until(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("Create 1 new destination folder", StringComparison.Ordinal) == true),
                "the typed mapping and new folder are reviewed");
            Assert.Empty(services.Jobs.Jobs);
            var copy = window.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, "Copy") && button.IsEffectivelyVisible);
            await Until(() => copy.IsEnabled, "the typed local result copy is ready");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the typed local result copy finishes");
            Assert.Equal(JobState.Completed, services.Jobs.Jobs[0].State);
            Assert.Equal(File.ReadAllBytes(original), File.ReadAllBytes(Path.Combine(destination, "group", "a.txt")));
            string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(services.Paths.JournalDirectory, "*.fcj")));
            Assert.Equal(2,
                journal.Split("\"t\":\"copy-directory\"", StringSplitOptions.None).Length - 1);
            Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moving_result_references_follows_only_completed_originals_in_one_update(bool skipOne)
    {
        // macOS moves result references through the ordinary transfer, without the reviewed draft and its flat names.
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        { Assert.Skip("The reviewed result move requires Linux or Windows."); return; }
        // Windows exercises the same shared draft with the native parent-bound file adapter.
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(
            nativeWindowsOriginMarks: OperatingSystem.IsWindows());
        try
        {
            string source = Path.Combine(root, "files");
            string destination = Path.Combine(root, "moved");
            Directory.CreateDirectory(destination);
            if (skipOne) File.WriteAllText(Path.Combine(destination, "b.txt"), "occupied");
            var set = services.ResultSets.Create("Move originals", "local files");
            foreach (string name in new[] { "a.txt", "b.txt" })
            {
                var file = new FileInfo(Path.Combine(source, name));
                set.Add(new ItemRef(Location.FileSystem(source), name, EntryKind.File,
                    file.Length, file.LastWriteTimeUtc.Ticks), "files");
            }
            set.IsComplete = true;
            int updates = 0;
            set.Changed += () => updates++;

            var left = vm.Workspace.Panels[0];
            var right = vm.Workspace.Panels[1];
            left.ActiveTab!.Navigate(Location.FileSystem(destination));
            right.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            await Until(() => right.ActiveTab.Listing.State == ListingState.Complete &&
                right.ActiveTab.Listing.VisibleCount == 2, "both result references list");
            vm.Workspace.Activate(right);
            right.ActiveTab.Listing.MarkNames(["a.txt", "b.txt"], true);
            vm.Execute(CommandIds.Move);
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(b =>
                b.Content as string == "Move" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled),
                "the validated Move action becomes available");
            window.GetVisualDescendants().OfType<Expander>()
                .Single(item => Equals(item.Header, "Options")).IsExpanded = true;
            window.UpdateLayout();
            var layout = window.GetVisualDescendants().OfType<CheckBox>()
                .Single(item => item.Content?.ToString()?.StartsWith("Flat target names", StringComparison.Ordinal) == true);
            Assert.True(layout.IsChecked == true);
            Assert.False(layout.IsEnabled);
            if (skipOne)
            {
                var policy = window.GetVisualDescendants().OfType<ComboBox>().Single(box =>
                    box.ItemsSource?.Cast<object>().FirstOrDefault()?.ToString() == "Ask each time");
                policy.SelectedIndex = 1;
                // The review checks the destination again for the new policy and says so meanwhile. Until the dialog asks
                // the review again (every 200 ms, later on a loaded runner), Move can still show the previous review's
                // state, and an Enter then does nothing: wait for the check itself to end.
                await Until(() => !window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                        text.Text is { } shown && (shown.StartsWith("Checking destination", StringComparison.Ordinal) ||
                            shown.StartsWith("Preparing source identities", StringComparison.Ordinal))) &&
                    window.GetVisualDescendants().OfType<Button>().Any(button =>
                        Equals(button.Content, "Move") && button.IsEffectivelyEnabled),
                    "the Skip conflict policy is reviewed");
            }
            await ConfirmDialog(window, (OverlayDialogService)vm.Dialogs, "Move");

            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished(),
                "the reviewed move finishes");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(skipOne ? JobState.CompletedWithIssues : JobState.Completed, job.State);
            Assert.NotNull(job.Request.ExpectedSources);
            Assert.NotNull(job.Request.ExpectedDestinationPath);
            Assert.True(job.Request.Options.Flatten);
            Assert.Equal(skipOne ? ConflictPolicy.Skip : ConflictPolicy.Ask, job.Request.Options.Conflicts);
            Assert.Equal(skipOne ? 1 : 2, job.CompletedRootIndices.Count);
            await Until(() => updates == 1, "the desktop adapter follows the completed roots once");
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(destination, "a.txt")));
            Assert.Equal(skipOne ? "occupied" : "beta", File.ReadAllText(Path.Combine(destination, "b.txt")));
            if (skipOne)
            {
                Assert.Equal("beta", File.ReadAllText(Path.Combine(source, "b.txt")));
                Assert.Contains(set.Snapshot(), member => member.Item.Name == "a.txt" &&
                    member.Item.Parent == Location.FileSystem(destination) && member.Relative == string.Empty);
                Assert.Contains(set.Snapshot(), member => member.Item.Name == "b.txt" &&
                    member.Item.Parent == Location.FileSystem(source) && member.Relative == "files");
            }
            else
            {
                Assert.Empty(Directory.GetFiles(source));
                Assert.All(set.Snapshot(), member =>
                {
                    Assert.Equal(Location.FileSystem(destination), member.Item.Parent);
                    Assert.Equal(string.Empty, member.Relative);
                });
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task F5_toward_a_working_set_adds_references_and_deleting_the_set_keeps_the_files()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        var dialogs = (OverlayDialogService)vm.Dialogs;
        try
        {
            var left = vm.Workspace.Panels[0];
            var right = vm.Workspace.Panels[1];
            var folder = Path.Combine(root, "files");
            var files = left.ActiveTab!.Listing;
            await Until(() => files.State == ListingState.Complete && files.VisibleCount == 3, "the folder lists");

            var set = services.WorkingSets.Create("Collected");
            right.ActiveTab!.Navigate(ResultSetProvider.LocationOf(set));
            vm.Workspace.Activate(left);
            files.SetMark(1, true);
            files.SetMark(2, true);
            vm.Execute(CommandIds.Copy);
            await ConfirmDialog(window, dialogs);
            Assert.Equal(2, set.Count);
            Assert.Equal(["a.txt", "b.txt"], Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).Order());

            // Inside the set: Remove from set forgets a reference and keeps the file.
            var members = right.ActiveTab.Listing;
            await Until(() => members.State == ListingState.Complete && members.VisibleCount == 3, "the set lists its members");
            Assert.Contains("Working set", right.ActiveTab.Banner);
            vm.Workspace.Activate(right);
            members.SetFocus(1);
            vm.Execute(CommandIds.RemoveFromSet);
            await Until(() => set.Count == 1, "one reference is removed");
            Assert.True(File.Exists(Path.Combine(folder, "a.txt")) && File.Exists(Path.Combine(folder, "b.txt")));

            // Deleting through the set deletes the original and drops its reference.
            await Until(() => members.State == ListingState.Complete && members.VisibleCount == 2, "the set relists");
            members.SetFocus(1);
            string remaining = members.GetItemRef(members.FocusedStoreIndex).Name;
            vm.Execute(CommandIds.DeletePermanent);
            await ConfirmDialog(window, dialogs);
            await Until(() => !File.Exists(Path.Combine(folder, remaining)), "the original is deleted");
            await Until(() => set.Count == 0, "the deleted item leaves the set");

            // The list of sets: F8 forgets the set itself.
            right.ActiveTab.Navigate(ResultSetProvider.WorkingSetList);
            var list = right.ActiveTab.Listing;
            await Until(() => list.State == ListingState.Complete && list.VisibleCount == 1, "the list shows the set");
            vm.Workspace.Activate(right);
            list.SetFocus(0);
            vm.Execute(CommandIds.Delete);
            await ConfirmDialog(window, dialogs, "Delete set");
            Assert.Empty(services.WorkingSets.All);
            Assert.True(File.Exists(Path.Combine(folder, remaining == "a.txt" ? "b.txt" : "a.txt")));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
        }
    }
}
