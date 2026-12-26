using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using Location = FileCat.Core.Resources.Location;
using ResourceProvider = FileCat.Core.Resources.ResourceProvider;

namespace FileCat.App.Tests;

public sealed class MutationPreparationTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task Repeated_link_edits_coalesce_behind_one_owned_preview_call()
    {
        using var f = new Fixture("volume"); await f.Load(false); var task = f.Vm.ExecuteAsync(CommandIds.CreateLink);
        try
        {
            await Wait(() => f.Button("Create") is not null && f.Gate.Active == 1);
            for (int i = 0; i < 16; i++) { f.PathBox("Link path").Text = Path.Join(f.Target, "replacement-" + i + ".txt"); await Task.Delay(225, TestContext.Current.CancellationToken); }
            int held = f.Gate.Active; int admitted = f.Gate.Calls.Count(c => c.Operation == "volume");
            Emit("coalesced-preview", f, new { edits = 16, held, admitted }); Assert.Equal(1, held); Assert.Equal(1, admitted); Assert.False(f.Button("Create")!.IsEnabled);
            f.Click("Cancel"); Assert.False(task.IsCompleted); f.Gate.Release.Set(); await task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Empty(f.Services.Jobs.Jobs);
        }
        finally { f.Services.Io.Dispose(); f.Gate.Release.Set(); await Drain(f, task); }
    }

    [AvaloniaTheory]
    [InlineData("unchanged")]
    [InlineData("changed")]
    [InlineData("shutdown")]
    public async Task Inline_archive_rename_keeps_the_preapproval_revision(string action)
    {
        using var f = new Fixture(); await f.Load(true); var task = f.Vm.ExecuteAsync(CommandIds.Rename);
        await Wait(() => f.Window.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsEffectivelyVisible && t.Text == "kept.txt"));
        var editor = f.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible && t.Text == "kept.txt"); editor.Text = "renamed.txt";
        if (action == "changed") f.ReplaceArchive(); var approvedHash = f.Hash();
        if (action == "shutdown") f.Services.Io.Dispose();
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); await task.WaitAsync(TimeSpan.FromSeconds(15));
        if (action == "shutdown") Assert.Empty(f.Services.Jobs.Jobs);
        else
        {
            var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished());
            if (action == "changed") { Assert.Equal(approvedHash, f.Hash()); Assert.NotEqual(JobState.Completed, job.State); }
            else { Assert.Equal(JobState.Completed, job.State); using var zip = ZipFile.OpenRead(f.Archive); Assert.NotNull(zip.GetEntry("renamed.txt")); Assert.Null(zip.GetEntry("kept.txt")); }
        }
        Emit("inline-rename", f, new { action, approvedHash });
    }

    [AvaloniaTheory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task Duplicate_member_delete_keeps_its_selected_ordinal_and_refuses_changed_archives(int ordinal, bool changed)
    {
        using var f = new Fixture();
        using (var zip = new ZipArchive(File.Create(f.Archive), ZipArchiveMode.Create))
            for (int i = 0; i < 2; i++) { using var writer = new StreamWriter(zip.CreateEntry("kept.txt").Open()); writer.Write("owned duplicate " + i); }
        await f.Load(true);
        int index = Enumerable.Range(0, f.Left.Listing.VisibleCount).Single(i => { var item = f.Left.Listing.GetItemRef(f.Left.Listing.GetStoreIndex(i)); return item.Name == "kept.txt" && item.Ordinal == ordinal; });
        f.Left.Listing.SetFocus(index); var task = f.StartArchive("delete"); await Wait(() => f.Button("Delete") is not null);
        if (changed) f.ReplaceArchive(); string approvedHash = f.Hash(); f.Click("Delete"); await task;
        var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished());
        Emit("duplicate-delete", f, new { ordinal, changed, approvedHash, state = job.State.ToString(), plannedOrdinal = Assert.Single(job.Request.Archive!.Changes).Ordinal });
        Assert.Equal(ordinal, Assert.Single(job.Request.Archive!.Changes).Ordinal);
        if (changed) { Assert.Equal(approvedHash, f.Hash()); Assert.NotEqual(JobState.Completed, job.State); }
        else { Assert.Equal(JobState.Completed, job.State); using var zip = ZipFile.OpenRead(f.Archive); using var reader = new StreamReader(Assert.Single(zip.Entries).Open()); Assert.Equal("owned duplicate " + (1 - ordinal), reader.ReadToEnd()); }
    }

    [AvaloniaTheory]
    [InlineData("delete")]
    [InlineData("folder")]
    [InlineData("add")]
    [InlineData("pack")]
    public async Task Held_archive_metadata_stays_owned_after_shutdown_without_late_prompts_or_jobs(string operation)
    {
        using var f = new Fixture("info"); await f.Load(operation is "delete" or "folder"); var task = f.StartArchive(operation);
        try
        {
            if (operation == "pack")
            {
                await Wait(() => f.Button("Pack") is not null);
                f.PathBox("Archive path").Text = f.Archive;
                if (!DesktopReleaseFeatures.DestinationPanelReview) f.Click("Pack");
            }
            await Wait(() => f.Gate.Active > 0 || task.IsCompleted || f.Button("Cancel") is not null);
            AssertWorkers(f.Gate, "info"); Assert.True(f.Gate.Active > 0); f.Services.Io.Dispose(); await Task.Delay(40, TestContext.Current.CancellationToken);
            Assert.False(task.IsCompleted); Assert.Empty(f.Services.Jobs.Jobs);
            if (operation == "pack" && DesktopReleaseFeatures.DestinationPanelReview && f.Button("Cancel") is not null)
                f.Click("Cancel"); // The held destination check has not accepted Pack yet.
            f.Gate.Release.Set(); await task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Null(f.Button("Cancel")); Assert.Empty(f.Services.Jobs.Jobs); Assert.Equal(f.Before, f.Hash()); Emit("archive-held-shutdown", f, new { operation });
        }
        finally { f.Services.Io.Dispose(); f.Gate.Release.Set(); if (f.Button("Cancel") is not null) f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15)); }
    }

    [AvaloniaFact]
    public async Task Eight_archive_add_preparations_share_the_device_limit_and_other_devices_progress()
    {
        using var f = new Fixture("info"); await f.Load(false); var tasks = new List<Task>();
        try
        {
            for (int i = 0; i < 8; i++) tasks.Add(f.StartArchive("add"));
            await Wait(() => f.Gate.Active >= 2 || tasks.Any(t => t.IsCompleted)); AssertWorkers(f.Gate, "info");
            bool other = await f.Services.Io.Run("owned-independent-archive-device", IoPriority.Normal, _ => true).WaitAsync(TimeSpan.FromSeconds(2));
            var health = f.Services.Io.GetHealth(f.Provider.GetDeviceKey(Location.FileSystem(f.Archive))); int limit = health == DeviceHealth.Responsive ? f.Services.Io.ThreadsPerDevice : f.Services.Io.MaxThreadsPerDevice;
            Assert.True(other); Assert.InRange(f.Gate.Active, 2, limit); Assert.All(tasks, t => Assert.False(t.IsCompleted));
            f.Services.Io.Dispose(); f.Gate.Release.Set(); await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15)); Assert.Empty(f.Services.Jobs.Jobs); Assert.Equal(f.Before, f.Hash()); Emit("archive-shared-admission", f, new { other, limit });
        }
        finally { f.Services.Io.Dispose(); f.Gate.Release.Set(); await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15)); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_approved_real_hard_link_keeps_the_captured_source_and_destination(bool navigate)
    {
        using var f = new Fixture(); await f.Load(false); var task = f.Vm.ExecuteAsync(CommandIds.CreateLink); await Wait(() => f.Button("Create")?.IsEnabled == true);
        string link = f.PathBox("Link path").Text!;
        if (navigate) { f.Right.Navigate(Location.FileSystem(f.Root)); f.Left.Navigate(Location.FileSystem(f.Root)); }
        // I529: Create is enabled exactly while a click on it acts (the dialog checks it at once when the preview changes).
        await Wait(() => f.Button("Create")?.IsEnabled == true);
        f.Click("Create");
        var elapsed = Stopwatch.StartNew();
        try { await task.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException)
        {
            // I529 has recurred on loaded macOS CI after many clean focused runs. Capture the phase
            // before fixture disposal so a future failure distinguishes a live preview/dialog from
            // an already submitted job. This retains the original finite response guard.
            Emit("actual-hard-link-command-timeout", f, new
            {
                navigate, elapsedMs = elapsed.ElapsedMilliseconds, taskCompleted = task.IsCompleted,
                dialogOpen = f.Button("Cancel") is not null,
                createEnabled = f.Button("Create")?.IsEnabled,
                link, jobs = f.Services.Jobs.Jobs.Select(j => new { state = j.State.ToString(), j.Request.Kind }).ToArray(),
            });
            throw;
        }
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await Wait(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State); Assert.Equal(f.Target, job.Request.Destination!.Path); Assert.Equal(Path.Join(f.Folder, "source.txt"), Assert.Single(job.Request.Sources).FileSystemPath);
        File.WriteAllText(Path.Join(f.Folder, "source.txt"), "changed through the actual hard link"); Assert.Equal("changed through the actual hard link", File.ReadAllText(link));
        Emit("actual-hard-link", f, new { navigate, link, state = job.State.ToString() });
    }

    [AvaloniaFact]
    public async Task A_stale_link_preview_turns_Create_off_at_once_so_no_click_is_lost()
    {
        // I529: the dialog checked its buttons every 200 ms, so for up to that long after the preview went stale Create still
        // looked ready while a click on it did nothing. On a loaded runner the hard-link test's click landed there, and the
        // dialog stayed open with Create enabled and no job.
        using var f = new Fixture(); await f.Load(false); var task = f.Vm.ExecuteAsync(CommandIds.CreateLink);
        await Wait(() => f.Button("Create")?.IsEnabled == true);
        var box = f.PathBox("Link path"); string link = box.Text!;
        box.Text = link + "-changed";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // Avalonia reports the change on a later dispatcher turn, as when typing
        Assert.False(f.Button("Create")!.IsEnabled); // at once, not at the dialog's next check
        f.Click("Create"); // a click now does nothing, as the button shows
        Assert.False(task.IsCompleted); Assert.NotNull(f.Button("Cancel"));
        box.Text = link;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        await Wait(() => f.Button("Create")?.IsEnabled == true);
        f.Click("Create");
        await task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        await Wait(() => job.State.IsFinished());
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(Path.GetFileName(link), Assert.Single(job.Request.NewNames!));
    }

    [AvaloniaTheory]
    [InlineData("delete", "unchanged")]
    [InlineData("delete", "changed")]
    [InlineData("delete", "same-metadata")]
    [InlineData("delete", "shutdown")]
    [InlineData("folder", "unchanged")]
    [InlineData("folder", "changed")]
    [InlineData("folder", "same-metadata")]
    [InlineData("folder", "shutdown")]
    public async Task Archive_prompts_keep_the_preapproval_revision_and_shutdown_cannot_submit(string operation, string action)
    {
        using var f = new Fixture(); await f.Load(true);
        var task = f.StartArchive(operation); await Wait(() => f.Button(operation == "delete" ? "Delete" : "Create") is not null);
        if (operation == "folder") f.PathBox($"Folder name in {Path.GetFileName(f.Archive)} (use / for nested folders):").Text = "new-folder";
        if (action is "changed" or "same-metadata") f.ReplaceArchive(action == "same-metadata");
        var approvedHash = f.Hash(); var approvedBaseline = ArchiveBaseline.Of(f.Archive);
        if (action == "shutdown") f.Services.Io.Dispose();
        f.Click(operation == "delete" ? "Delete" : "Create"); await task.WaitAsync(TimeSpan.FromSeconds(15));
        foreach (var completed in f.Services.Jobs.Jobs) await Wait(() => completed.State.IsFinished());
        Emit("archive-approval", f, new { operation, action, approvedBaseline, approvedHash, jobs = f.Services.Jobs.Jobs.Select(j => new { state = j.State.ToString(), baseline = j.Request.Archive!.Baseline }).ToArray() });
        if (action == "shutdown") Assert.Empty(f.Services.Jobs.Jobs);
        else
        {
            var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished());
            if (action is "changed" or "same-metadata") { Assert.NotEqual(approvedBaseline, job.Request.Archive!.Baseline); Assert.Equal(approvedHash, f.Hash()); Assert.NotEqual(JobState.Completed, job.State); }
            else
            {
                Assert.Equal(JobState.Completed, job.State); using var zip = ZipFile.OpenRead(f.Archive);
                Assert.Equal(operation == "folder", zip.GetEntry("kept.txt") is not null); Assert.Equal(operation == "folder", zip.GetEntry("new-folder/") is not null);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("delete", "plain")]
    [InlineData("delete", "io")]
    [InlineData("folder", "plain")]
    [InlineData("folder", "access")]
    [InlineData("add", "plain")]
    [InlineData("add", "io")]
    [InlineData("pack", "plain")]
    [InlineData("pack", "access")]
    public async Task Archive_preparation_uses_device_metadata_and_refuses_unreadable_inputs(string operation, string outcome)
    {
        using var f = new Fixture(outcome: outcome); await f.Load(operation is "delete" or "folder");
        var task = f.StartArchive(operation);
        if (operation == "pack")
        {
            await Wait(() => f.Button("Pack") is not null);
            var first = f.Button("Pack");
            f.PathBox("Archive path").Text = f.Archive;
            if (!DesktopReleaseFeatures.DestinationPanelReview) f.Click("Pack");
            if (outcome != "plain")
            {
                string problem = DesktopReleaseFeatures.DestinationPanelReview ? "owned failure" : "Cannot read this archive path";
                await Wait(() => f.Button("Pack") is { IsEnabled: false } current &&
                    (DesktopReleaseFeatures.DestinationPanelReview || !ReferenceEquals(current, first)) &&
                    f.Window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                        text.Text?.Contains(problem, StringComparison.Ordinal) == true));
                Assert.False(task.IsCompleted); AssertWorkers(f.Gate, "info");
                Assert.Contains(f.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(problem, StringComparison.Ordinal) == true);
                Assert.Equal(f.Archive, f.PathBox("Archive path").Text);
                f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Empty(f.Services.Jobs.Jobs); Assert.Equal(f.Before, f.Hash());
                Emit("archive-admission-draft-retained", f, new { operation, outcome });
                return;
            }
            // The archive path names the existing ZIP: it is changed only after an explicit "Add to this archive".
            if (DesktopReleaseFeatures.DestinationPanelReview)
            {
                await Wait(() => f.Button("Continue")?.IsEffectivelyEnabled == true);
                f.Click("Continue");
            }
            await Wait(() => task.IsCompleted || f.Button("Add") is not null);
            Assert.False(task.IsCompleted); f.Click("Add");
        }
        await Wait(() => task.IsCompleted || f.Button(operation == "delete" ? "Delete" : "Create") is not null);
        bool shown = !task.IsCompleted; if (shown) f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15));
        foreach (var completed in f.Services.Jobs.Jobs) await Wait(() => completed.State.IsFinished());
        Emit("archive-admission", f, new { operation, outcome, shown }); AssertWorkers(f.Gate, "info");
        if (outcome != "plain") Assert.False(shown);
        if (outcome == "plain" && operation is "add" or "pack")
        {
            var job = Assert.Single(f.Services.Jobs.Jobs); await Wait(() => job.State.IsFinished()); Assert.Equal(JobState.Completed, job.State);
            using var zip = ZipFile.OpenRead(f.Archive); Assert.NotNull(zip.GetEntry("source.txt"));
        }
        else { Assert.Empty(f.Services.Jobs.Jobs); Assert.Equal(f.Before, f.Hash()); }
    }

    [AvaloniaTheory]
    [InlineData("capability", "refresh")]
    [InlineData("capability", "navigate")]
    [InlineData("capability", "close")]
    [InlineData("capability", "shutdown")]
    [InlineData("info", "shutdown")]
    public async Task Initial_link_preparation_keeps_active_calls_owned_and_never_opens_a_stale_dialog(string held, string action)
    {
        using var f = new Fixture(held); await f.Load(false); Task? task = null;
        using var rescue = new Timer(_ => f.Gate.Release.Set(), null, TimeSpan.FromSeconds(4), Timeout.InfiniteTimeSpan);
        try
        {
            task = f.Vm.ExecuteAsync(CommandIds.CreateLink); await Wait(() => f.Gate.Active > 0 || task.IsCompleted);
            AssertWorkers(f.Gate, held); rescue.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (action == "refresh") f.Left.Navigate(f.Left.Location!);
            else if (action == "navigate") f.Left.Navigate(Location.FileSystem(f.Root));
            else if (action == "close") { var replacement = f.Left.Panel.OpenTab(Location.FileSystem(f.Root)); await Wait(() => replacement.Listing.State == ListingState.Complete); f.Left.Panel.CloseTab(f.Left); } else f.Services.Io.Dispose();
            await Task.Delay(40, TestContext.Current.CancellationToken); bool pending = !task.IsCompleted;
            Emit("initial-held", f, new { held, action, pending, f.Gate.Active }); Assert.True(pending); Assert.Null(f.Button("Create"));
            f.Gate.Release.Set(); await task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Null(f.Button("Create")); Assert.Empty(f.Services.Jobs.Jobs);
        }
        finally { f.Services.Io.Dispose(); f.Gate.Release.Set(); if (task is not null) await Drain(f, task); }
    }

    [AvaloniaTheory]
    [InlineData("target")]
    [InlineData("selection")]
    public async Task Link_defaults_capture_the_target_and_selection_before_capability_preparation(string change)
    {
        using var f = new Fixture("capability");
        // This test changes focus or the target tab. A delayed native folder notification would also
        // refresh the source generation and exercise the separate cancellation contract.
        f.Left.IsActiveTab = f.Right.IsActiveTab = false;
        await f.Load(false);
        Assert.False(f.Left.IsWatching);
        Assert.False(f.Right.IsWatching);
        int generation = f.Left.Listing.Generation;
        var task = f.Vm.ExecuteAsync(CommandIds.CreateLink);
        try
        {
            await Wait(() => f.Gate.Active == 1 || task.IsCompleted);
            AssertWorkers(f.Gate, "capability");
            Assert.False(task.IsCompleted, "The command finished before the test could change the captured selection.");
            if (change == "target") f.Right.Navigate(Location.FileSystem(f.Root)); else Assert.True(f.Left.Listing.FocusName("second.txt"));
            f.Gate.Release.Set();
            await Wait(() => f.Button("Create") is not null || task.IsCompleted);
            Assert.Equal(generation, f.Left.Listing.Generation);
            Assert.False(task.IsCompleted, "The command finished without showing the captured link review.");
            string proposed = f.PathBox("Link path").Text!; Emit("captured-default", f, new { change, proposed });
            Assert.Equal(Path.Join(f.Target, "source.txt"), proposed); f.Click("Cancel"); await task;
        }
        finally { f.Gate.Release.Set(); if (f.Button("Cancel") is not null) f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15)); }
    }

    [AvaloniaFact]
    public async Task Eight_initial_link_checks_share_the_finite_worker_limit_and_other_devices_progress()
    {
        using var f = new Fixture("capability"); await f.Load(false); var tasks = new List<Task>();
        try
        {
            for (int i = 0; i < 8; i++) tasks.Add(f.Vm.ExecuteAsync(CommandIds.CreateLink));
            await Wait(() => f.Gate.Active >= 2); AssertWorkers(f.Gate, "capability");
            bool other = await f.Services.Io.Run("owned-independent-link-device", IoPriority.Normal, _ => true).WaitAsync(TimeSpan.FromSeconds(2));
            var health = f.Services.Io.GetHealth(f.Provider.GetDeviceKey(f.Left.Location!)); int limit = health == DeviceHealth.Responsive ? f.Services.Io.ThreadsPerDevice : f.Services.Io.MaxThreadsPerDevice;
            Emit("link-shared-admission", f, new { other, limit, f.Gate.Active }); Assert.True(other); Assert.InRange(f.Gate.Active, 2, limit); Assert.All(tasks, t => Assert.False(t.IsCompleted));
            f.Services.Io.Dispose(); f.Gate.Release.Set(); await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15)); Assert.Null(f.Button("Create")); Assert.Empty(f.Services.Jobs.Jobs);
        }
        finally { f.Services.Io.Dispose(); f.Gate.Release.Set(); await Drain(f, Task.WhenAll(tasks)); }
    }

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("edit")]
    [InlineData("shutdown")]
    public async Task Pending_link_preview_cannot_publish_after_its_dialog_or_generation_ends(string action)
    {
        using var f = new Fixture("volume"); await f.Load(false); var task = f.Vm.ExecuteAsync(CommandIds.CreateLink);
        try
        {
            await Wait(() => f.Button("Create") is not null && f.Gate.Active > 0); AssertWorkers(f.Gate, "volume");
            await Wait(() => { f.Window.UpdateLayout(); return f.Window.GetVisualDescendants().OfType<ListBox>()
                .Any(l => AutomationProperties.GetName(l) == "Links to create"); });
            var preview = f.Window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Links to create");
            if (action == "edit")
            {
                f.PathBox("Link path").Text = ""; await Task.Delay(350, TestContext.Current.CancellationToken);
                Assert.False(f.Button("Create")!.IsEnabled); f.Gate.Release.Set(); await Wait(() => f.Gate.Active == 0); await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.False(f.Button("Create")!.IsEnabled); f.Click("Cancel");
            }
            else
            {
                if (action == "shutdown") f.Services.Io.Dispose();
                f.Click("Cancel"); f.Gate.Release.Set(); await task.WaitAsync(TimeSpan.FromSeconds(15)); await Wait(() => f.Gate.Active == 0); await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.Empty(preview.ItemsSource?.Cast<object>() ?? []);
            }
            await task.WaitAsync(TimeSpan.FromSeconds(15)); Emit("ended-preview", f, new { action }); Assert.Empty(f.Services.Jobs.Jobs);
        }
        finally { f.Gate.Release.Set(); if (f.Button("Cancel") is not null) f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15)); await Wait(() => f.Gate.Active == 0); }
    }

    [AvaloniaTheory]
    [InlineData("free")]
    [InlineData("existing")]
    [InlineData("self")]
    [InlineData("missing-folder")]
    [InlineData("relative")]
    [InlineData("io")]
    [InlineData("access")]
    public async Task Link_preview_preserves_validation_and_uses_device_workers(string outcome)
    {
        using var f = new Fixture(outcome: outcome is "io" or "access" ? outcome : "plain"); await f.Load(false);
        var task = f.Vm.ExecuteAsync(CommandIds.CreateLink);
        try
        {
            await Wait(() => task.IsCompleted || f.Button("Create") is not null);
            if (task.IsCompleted) { Emit("link-validation", f, new { outcome, enabled = false }); AssertWorkers(f.Gate, "info"); Assert.Contains("owned failure", f.Vm.Notification); return; }
            string link = outcome switch { "existing" => Path.Join(f.Folder, "second.txt"), "self" => Path.Join(f.Folder, "source.txt"), "missing-folder" => Path.Join(f.Root, "missing", "link.txt"), "relative" => "relative-link.txt", _ => Path.Join(f.Target, "new-link.txt") };
            f.PathBox("Link path").Text = link;
            await Wait(() => { f.Window.UpdateLayout(); return f.Window.GetVisualDescendants().OfType<ListBox>()
                .Any(l => AutomationProperties.GetName(l) == "Links to create"); });
            var preview = f.Window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Links to create");
            await Wait(() => outcome is "free" or "relative"
                ? f.Button("Create")!.IsEnabled && (preview.ItemsSource?.Cast<string>().Any(r => r.StartsWith(Path.GetFileName(link), StringComparison.Ordinal)) ?? false)
                : outcome == "missing-folder"
                    ? f.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains("does not exist", StringComparison.Ordinal) == true)
                    : preview.ItemsSource?.Cast<string>().Any(r => r.StartsWith("⚠ " + Path.GetFileName(link), StringComparison.Ordinal)) == true);
            bool enabled = f.Button("Create")!.IsEnabled; Emit("link-validation", f, new { outcome, enabled }); Assert.Equal(outcome is "free" or "relative", enabled);
            AssertWorkers(f.Gate, "info"); if (outcome is "free" or "relative") AssertWorkers(f.Gate, "volume");
            f.Click("Cancel"); await task; Assert.Empty(f.Services.Jobs.Jobs);
        }
        finally { if (f.Button("Cancel") is not null) f.Click("Cancel"); await task.WaitAsync(TimeSpan.FromSeconds(15)); }
    }

    private void Emit(string control, Fixture f, object details) => output.WriteLine("MUTATION_PREPARATION " + JsonSerializer.Serialize(new { control, details, Calls = f.Gate.Calls.ToArray(), f.Before, After = f.Hash(), NativeDesktopInteraction = false, PhysicalDeviceAccess = false, MetadataAndVolumeControlInjected = true }));
    private static void AssertWorkers(Gate gate, string operation) { var calls = gate.Calls.Where(c => c.Operation == operation).ToArray(); Assert.NotEmpty(calls); Assert.All(calls, c => { Assert.False(c.Ui); Assert.StartsWith("FileCat I/O ", c.Thread); }); }
    private static async Task Wait(Func<bool> done)
    {
        // The gate itself bounds a held provider call; allow loaded CI hosts to schedule
        // its continuation and the headless dialog before declaring a missing checkpoint.
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "Owned mutation checkpoint timed out.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
    private static async Task Drain(Fixture f, Task task)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(15)) { if (f.Button("Cancel") is not null) f.Click("Cancel"); await Task.Delay(10, TestContext.Current.CancellationToken); }
        await task.WaitAsync(TimeSpan.FromSeconds(1));
    }
    private sealed class Fixture : IDisposable
    {
        public readonly AppServices Services; public readonly MainViewModel Vm; public readonly MainWindow Window; public readonly TabViewModel Left, Right;
        public readonly string Root, Folder, Target, Archive, Before; public readonly Gate Gate; public readonly ResourceProvider Provider;
        private readonly IPlatform _original; private static readonly FieldInfo PlatformField = typeof(AppServices).GetField("<Platform>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        public Fixture(string? held = null, string outcome = "plain")
        {
            (Services, Vm, Window, Root) = AccessibilityTests.OpenMainWindow(); _original = Services.Platform;
            Folder = Directory.CreateDirectory(Path.Join(Root, "sources")).FullName; Target = Directory.CreateDirectory(Path.Join(Root, "links")).FullName; Archive = Path.Join(Root, "owned.zip");
            File.WriteAllText(Path.Join(Folder, "source.txt"), "owned source bytes"); File.WriteAllText(Path.Join(Folder, "second.txt"), "owned second bytes");
            using (var zip = new ZipArchive(File.Create(Archive), ZipArchiveMode.Create)) { using var s = zip.CreateEntry("kept.txt").Open(); s.Write("original owned ZIP member"u8); }
            Before = Hash(); Left = Vm.Workspace.Panels[0].ActiveTab!; Right = Vm.Workspace.Panels[1].ActiveTab!; Gate = new Gate(held);
            Provider = new FilesProvider(Services.Providers.Get(Schemes.FileSystem)); Services.Providers.Register(Provider); PlatformField.SetValue(Services, new TestPlatform(new TestFiles(Gate, outcome)));
        }
        public async Task Load(bool inside)
        {
            Left.Navigate(inside ? ZipProvider.ForFile(Archive) : Location.FileSystem(Folder)); Right.Navigate(Location.FileSystem(Target)); Vm.Workspace.Activate(Left.Panel);
            await Wait(() => Left.Listing.State == ListingState.Complete && Right.Listing.State == ListingState.Complete); Assert.True(Left.Listing.FocusName(inside ? "kept.txt" : "source.txt"));
        }
        public string Hash() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Archive)));
        public void ReplaceArchive(bool sameMetadata = false)
        {
            Services.Zip.Release(Archive);
            string replacement = Path.Join(Root, "external-replacement.zip");
            if (sameMetadata)
            {
                byte[] bytes = File.ReadAllBytes(Archive);
                byte[] name = Encoding.ASCII.GetBytes("kept.txt");
                int changed = 0;
                for (int i = 0; i <= bytes.Length - name.Length; i++)
                    if (bytes.AsSpan(i, name.Length).SequenceEqual(name)) { bytes[i] = (byte)'l'; changed++; }
                Assert.Equal(2, changed); // local header and central directory keep one valid new name
                File.WriteAllBytes(replacement, bytes);
                File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(Archive));
                Assert.Equal(new FileInfo(Archive).Length, new FileInfo(replacement).Length);
            }
            else
            {
                using (var zip = new ZipArchive(File.Create(replacement), ZipArchiveMode.Create))
                { using var s = zip.CreateEntry("kept.txt").Open(); s.Write("new external bytes must survive the old approval"u8); }
                File.SetLastWriteTimeUtc(replacement, DateTime.UtcNow.AddMinutes(1));
            }
            File.Move(replacement, Archive, true);
        }
        public Button? Button(string text) => Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == text && b.GetVisualAncestors().OfType<Border>().Any(a => a.Classes.Contains("backdrop")));
        public void Click(string text) => Assert.IsType<Button>(Button(text)).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        public TextBox PathBox(string name)
        {
            Window.UpdateLayout(); // A ready footer can precede its scrollable Pack or Link fields.
            var box = Window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == name);
            Assert.True(box.IsArrangeValid && box.Bounds.Width > 0 && box.Bounds.Height > 0);
            return box;
        }
        public Task StartArchive(string operation) => operation switch
        {
            "delete" => Vm.ExecuteAsync(CommandIds.Delete), "folder" => Vm.ExecuteAsync(CommandIds.MakeDirectory), "pack" => Vm.ExecuteAsync(CommandIds.Pack),
            _ => (Task)typeof(MainViewModel).GetMethod("AddToArchiveAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Vm, [JobKind.Copy, new List<ItemRef> { ItemRef.ForFileSystemPath(Path.Join(Folder, "source.txt"), EntryKind.File) }, ZipProvider.ForFile(Archive), new TransferOptions()])!,
        };
        public void Dispose() { Gate.Release.Set(); PlatformField.SetValue(Services, _original); AccessibilityTests.Close(Services, Window, Root); Gate.Dispose(); }
    }
    private sealed record Call(string Operation, bool Ui, string Thread);
    private sealed class Gate(string? held) : IDisposable
    {
        public readonly ConcurrentQueue<Call> Calls = new(); public readonly ManualResetEventSlim Release = new(held is null); private int _active;
        public int Active => Volatile.Read(ref _active);
        public void Invoke(string operation) { Calls.Enqueue(new(operation, Dispatcher.UIThread.CheckAccess(), Thread.CurrentThread.Name ?? "")); if (operation != held) return; Interlocked.Increment(ref _active); try { if (!Release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Owned call was not released."); } finally { Interlocked.Decrement(ref _active); } }
        public void Dispose() => Release.Dispose();
    }
    private sealed class TestPlatform : PortablePlatform { public TestPlatform(TestFiles files) => FileOperations = files; }
    private sealed class TestFiles(Gate gate, string outcome) : PortableFileOperations
    {
        private readonly FileCat.Platform.Windows.WindowsFileOperations? _windows = OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.WindowsFileOperations() : null;
        public override bool? CanCreateSymbolicLinks { get { gate.Invoke("capability"); return false; } }
        public override FileSystemItemInfo? TryGetInfo(string path) { gate.Invoke("info"); if (outcome == "io") throw new IOException("owned failure"); if (outcome == "access") throw new UnauthorizedAccessException("owned failure"); return base.TryGetInfo(path); }
        public override VolumeInfo GetVolumeInfo(string path) { gate.Invoke("volume"); return VolumeInfo.Unknown(path) with { SupportsHardLinks = true, SupportsSymbolicLinks = true }; }
        public override string? GetFileIdentity(string path) => _windows is { } native
            ? native.GetFileIdentity(path) : base.GetFileIdentity(path);
        public override string? GetFinalPath(string path) => _windows is { } native
            ? native.GetFinalPath(path) : base.GetFinalPath(path);
    }
    private sealed class FilesProvider(ResourceProvider inner) : ResourceProvider
    {
        public override string Scheme => Schemes.FileSystem; public override string GetDeviceKey(Location l) => "owned-mutation-preparation";
        public override string GetDisplayPath(Location l) => inner.GetDisplayPath(l); public override Location? GetParent(Location l) => inner.GetParent(l);
        public override Location? GetChildLocation(Location l, in EntryData e) => inner.GetChildLocation(l, e); public override LocationCapabilities GetCapabilities(Location l) => inner.GetCapabilities(l);
        public override bool TryParse(string t, Location? current, out Location? l) => inner.TryParse(t, current, out l);
        public override Task EnumerateAsync(Location l, IEnumerationSink sink, CancellationToken ct) => inner.EnumerateAsync(l, sink, ct);
    }
}
