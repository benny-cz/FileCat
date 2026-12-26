using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class BulkRenameScopeTests
{
    [AvaloniaFact]
    public async Task Parent_row_renames_visible_panel_items_unless_marks_choose_a_smaller_scope()
    {
        string hiddenName = OperatingSystem.IsWindows() ? "secret.txt" : ".secret.txt";
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(prepareFiles: folder =>
        {
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            string hidden = Path.Combine(folder, hiddenName);
            File.WriteAllText(hidden, "secret");
            if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden);
        });
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            var listing = tab.Listing;
            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 250 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition());
            }
            services.Settings.ShowHidden = false;
            vm.ApplySettings();
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 4);
            listing.SetFocus(0);
            Assert.Equal(EntryKind.Parent, listing.GetVisible(0).Kind);
            Assert.False(listing.HasMarks);

            vm.Execute(CommandIds.BulkRename);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var preview = window.GetVisualDescendants().OfType<BulkRenameReview>().Single();
            await Until(() => preview.AllRows.Count == 3);
            Assert.Equal(["a.txt", "b.txt", "sub"], preview.AllRows.Select(row => row.Plan.OldName).Order().ToArray());
            Assert.False(listing.HasMarks);
            dialogs.CancelAll();
            await Until(() => !dialogs.IsOpen);

            listing.MarkNames(["b.txt"], true);
            listing.SetFocus(0);
            vm.Execute(CommandIds.BulkRename);
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            preview = window.GetVisualDescendants().OfType<BulkRenameReview>().Single();
            await Until(() => preview.AllRows.Count == 1);
            Assert.Equal("b.txt", preview.AllRows[0].Plan.OldName);
            dialogs.CancelAll();
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_completed_preview_publishes_the_full_mapping_after_its_count_summary()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition());
            }
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 3);
            listing.MarkNames(["a.txt", "b.txt"], true);
            vm.Execute(CommandIds.BulkRename);
            await Until(() => ((OverlayDialogService)vm.Dialogs).IsOpen);
            window.UpdateLayout();
            var preview = window.GetVisualDescendants().OfType<BulkRenameReview>().Single();
            await Until(() => preview.AllRows.Count == 2);
            var summary = window.GetVisualDescendants().OfType<TextBlock>().Single(block =>
                AutomationProperties.GetAutomationId(block) == "Bulk rename validation status");
            var position = window.GetVisualDescendants().OfType<TextBlock>().Single(block =>
                AutomationProperties.GetLiveSetting(block) == AutomationLiveSetting.Polite &&
                block.Text?.Contains(" of 2 shown", StringComparison.Ordinal) == true);
            var mask = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Name mask");
            var published = new List<string>();
            summary.PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBlock.TextProperty && summary.Text?.Contains("names change", StringComparison.Ordinal) == true)
                    published.Add("summary");
            };
            position.PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBlock.TextProperty && position.Text?.Contains("reviewed_1.txt", StringComparison.Ordinal) == true)
                    published.Add("mapping");
            };
            mask.Text = "reviewed_[C]";
            await Until(() => preview.AllRows.Count == 2 &&
                preview.AllRows.All(row => row.Plan.NewName.StartsWith("reviewed_", StringComparison.Ordinal)));
            Assert.Contains("summary", published);
            Assert.Contains("mapping", published);
            Assert.True(published.LastIndexOf("summary") < published.LastIndexOf("mapping"),
                string.Join(", ", published));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "files", "a.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "files", "b.txt")));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Editor_result_from_old_rules_cannot_replace_the_new_preview_or_submission()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 3);
            listing.MarkNames(["a.txt", "b.txt"], true);
            vm.BulkRenameEditorLauncher = path => File.WriteAllText(path, "stale_a.txt\nstale_b.txt\n");
            vm.Execute(CommandIds.BulkRename);
            await Until(() => ((OverlayDialogService)vm.Dialogs).IsOpen);
            window.UpdateLayout();
            var mask = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Name mask");
            var preview = window.GetVisualDescendants().OfType<BulkRenameReview>().Single();
            var editor = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Edit names in editor…");
            var rename = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Rename");
            mask.Text = "first_[C]";
            await Until(() => editor.IsEnabled && rename.IsEnabled && preview.AllRows.Count == 2 &&
                preview.AllRows.All(row => row.Plan.NewName.StartsWith("first_", StringComparison.Ordinal)));
            editor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                button.Content as string == "Load names"));

            // The editor confirmation is modal. Changing the underlying rule here
            // simulates a concurrent update without activating an obscured field.
            mask.Text = "second_[C]";
            await Until(() => rename.IsEnabled && preview.AllRows.Count == 2 && preview.AllRows.All(row =>
                row.Plan.NewName.StartsWith("second_", StringComparison.Ordinal)));
            var load = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Load names");
            load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => vm.Notification?.Contains("rename rules or scope changed", StringComparison.Ordinal) == true);
            await Until(() => rename.IsEnabled && preview.AllRows.Count == 2);
            Assert.Equal(["second_1.txt", "second_2.txt"], preview.AllRows.Select(row => row.Plan.NewName));
            Assert.DoesNotContain(preview.AllRows, row => row.Plan.NewName.StartsWith("stale_", StringComparison.Ordinal));

            rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished());
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "files", "second_1.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "files", "second_2.txt")));
            Assert.False(File.Exists(Path.Combine(root, "files", "stale_a.txt")));

            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition(), "Expected editor confirmation, rule preview or rename result did not arrive.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Editor_result_from_old_hidden_mark_scope_cannot_replace_the_new_preview_or_submission()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var listing = vm.ActiveTab!.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 3);
            listing.MarkNames(["a.txt", "b.txt"], true);
            vm.ActiveTab.SetFilter("b*");
            await Until(() => listing.VisibleCount == 2);
            vm.BulkRenameEditorLauncher = path => File.WriteAllText(path, "stale_editor_name.txt\n");
            vm.Execute(CommandIds.BulkRename);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout();
            var hidden = window.GetVisualDescendants().OfType<CheckBox>().Single(box =>
                (box.Content as string)?.StartsWith("Include 1 marked item hidden", StringComparison.Ordinal) == true);
            var mask = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Name mask");
            var preview = window.GetVisualDescendants().OfType<BulkRenameReview>().Single();
            var editor = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Edit names in editor…");
            var rename = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Rename");
            mask.Text = "reviewed_[C]";
            await Until(() => editor.IsEnabled && rename.IsEnabled && preview.AllRows.Count == 1);
            editor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.GetVisualDescendants().OfType<Button>().Any(button =>
                button.Content as string == "Load names"));

            // A programmatic scope transition while the editor confirmation is open
            // reproduces the async race without activating an obscured UI control.
            hidden.IsChecked = true;
            await Until(() => preview.AllRows.Count == 2 && rename.IsEnabled);
            var load = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content as string == "Load names");
            load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => vm.Notification?.Contains("scope changed", StringComparison.Ordinal) == true);
            Assert.Equal(2, preview.AllRows.Count);
            Assert.DoesNotContain(preview.AllRows, row => row.Plan.NewName == "stale_editor_name.txt");
            Assert.Contains(preview.AllRows, row => row.Plan.OldName == "b.txt" && row.Plan.NewName == "reviewed_1.txt");
            Assert.Contains(preview.AllRows, row => row.Plan.OldName == "a.txt" && row.Plan.NewName == "reviewed_2.txt");

            rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished());
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.True(job.State == JobState.Completed,
                $"Rename finished as {job.State}: {string.Join("; ", job.Issues)}");
            Assert.Equal(["b.txt", "a.txt"], job.Request.Sources.Select(item => item.Name));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "files", "reviewed_1.txt")));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "files", "reviewed_2.txt")));
            Assert.False(File.Exists(Path.Combine(root, "files", "stale_editor_name.txt")));

            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition(), "Expected editor confirmation, scope preview or rename result did not arrive.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Hidden_marks_are_explicit_and_the_reviewed_scope_survives_later_navigation(bool include, bool navigate)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            var listing = tab.Listing;
            await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 3);
            listing.MarkNames(["a.txt", "b.txt"], true);
            tab.SetFilter("b*");
            await Until(() => listing.VisibleCount == 2);
            vm.Execute(CommandIds.BulkRename);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            await Until(() => dialogs.IsOpen);
            window.UpdateLayout(); // Realize the modal's scrollable body before querying visual controls.
            var boxes = window.GetVisualDescendants().OfType<CheckBox>();
            var hidden = Assert.Single(boxes, b => (b.Content as string)?.StartsWith("Include 1 marked item hidden", StringComparison.Ordinal) == true);
            Assert.False(hidden.IsChecked);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Only visible marked items", StringComparison.Ordinal) == true);
            TextBox Mask() => window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Name mask");
            var preview = window.GetVisualDescendants().OfType<ListBox>().Single(t => AutomationProperties.GetName(t) == "Preview of new names");
            var rename = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Rename");
            Mask().Text = "reviewed_[C]";
            await Until(() => rename.IsEnabled);
            // The scope switch invalidates the old preview immediately; the new counter order arrives after validation.
            hidden.IsChecked = include;
            await Until(() => preview.ItemCount == (include ? 2 : 1) && rename.IsEnabled);
            Assert.Equal(include ? 2 : 1, preview.ItemCount);
            Assert.Contains(preview.ItemsSource!.Cast<BulkRenameReview.Row>(), r => r.Plan.OldName == "b.txt" && r.Plan.NewName == "reviewed_1.txt");
            if (include) Assert.Contains(preview.ItemsSource!.Cast<BulkRenameReview.Row>(), r => r.Plan.OldName == "a.txt" && r.Plan.NewName == "reviewed_2.txt");
            Assert.Equal(2, listing.GetMarkStats().Count);
            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            File.WriteAllText(Path.Combine(other, "b.txt"), "new destination must stay unchanged");
            if (navigate)
            {
                tab.Navigate(Location.FileSystem(other));
                await Until(() => listing.State == ListingState.Complete && listing.VisibleCount == 2);
                Assert.False(listing.HasLastOperation);
            }
            rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => services.Jobs.Jobs.Count == 1 && services.Jobs.Jobs[0].State.IsFinished());
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.True(job.State == JobState.Completed,
                $"Rename finished as {job.State}: {string.Join("; ", job.Issues)}");
            Assert.Equal(include ? new[] { "b.txt", "a.txt" } : new[] { "b.txt" }, job.Request.Sources.Select(i => i.Name));
            string files = Path.Combine(root, "files");
            Assert.Equal("beta", File.ReadAllText(Path.Combine(files, "reviewed_1.txt")));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(files, include ? "reviewed_2.txt" : "a.txt")));
            Assert.False(File.Exists(Path.Combine(files, "b.txt")));
            Assert.Equal("new destination must stay unchanged", File.ReadAllText(Path.Combine(other, "b.txt")));
            if (navigate) Assert.False(listing.HasLastOperation);

            async Task Until(Func<bool> condition)
            {
                for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20, ct);
                Assert.True(condition(), "Expected asynchronous UI/job state did not arrive.");
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_scope_with_only_hidden_marks_starts_empty_and_cannot_be_renamed_without_inclusion()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var tab = vm.ActiveTab!;
            for (int i = 0; i < 250 && tab.Listing.State != ListingState.Complete; i++) await Task.Delay(20, ct);
            tab.Listing.MarkNames(["a.txt"], true);
            tab.SetFilter("b*");
            for (int i = 0; i < 250 && tab.Listing.VisibleCount != 2; i++) await Task.Delay(20, ct);
            vm.Execute(CommandIds.BulkRename);
            var dialogs = (OverlayDialogService)vm.Dialogs;
            for (int i = 0; i < 250 && !dialogs.IsOpen; i++) await Task.Delay(20, ct);
            window.UpdateLayout();
            var preview = window.GetVisualDescendants().OfType<ListBox>().Single(t => AutomationProperties.GetName(t) == "Preview of new names");
            Assert.Equal(0, preview.ItemCount);
            var rename = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Rename");
            Assert.False(rename.IsEnabled);
            rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(services.Jobs.Jobs);
            dialogs.CancelAll();
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "files", "a.txt")));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }
}
