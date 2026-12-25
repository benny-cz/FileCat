using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class UndoLifecycleUiTests
{
    [AvaloniaFact]
    public async Task Clearing_history_reviews_unused_undo_and_removes_only_rows_presented_before_confirmation()
    {
        using var f = await Fixture.Open();
        var original = await f.CreateEmpty();
        var center = f.Vm.Operations;
        center.IsOpen = true;
        await Fixture.Wait(() => center.Jobs.Any(j => j.Job == original));
        Assert.True(original.CanUndo);
        f.Window.UpdateLayout();
        Assert.Contains(f.Window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Clear finished history…");

        ClickHistory("Clear finished history…");
        await f.WaitButton("Clear finished history");
        Assert.Contains(f.Window.GetVisualDescendants().OfType<Thumb>(),
            grip => grip.Name == "DialogResizeGrip" && AutomationProperties.GetName(grip) == "Resize dialog");
        Assert.Contains("1 unused Undo record", f.Text);
        Assert.Contains("also removes their reports and unused Undo steps", f.Text);
        Assert.Contains("does not change files", f.Text);
        Assert.Contains("Important effects", f.Text);
        var effects = Assert.Single(f.Window.GetVisualDescendants().OfType<Border>(),
            border => border.Classes.Contains("reviewWarnings"));
        var effectLines = effects.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Select(block => block.Inlines is { } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text))
                : block.Text ?? string.Empty).ToArray();
        Assert.Contains("Unused Undo: 1 eligible record removed if approved", effectLines);
        Assert.Contains("Reports: selected operation reports leave this session's history if approved", effectLines);
        Assert.Contains("File changes: none", effectLines);
        Assert.Contains($"configured to keep {f.Services.Jobs.KeepFinished:N0} finished operations", f.Text);
        var historyRows = f.Window.GetVisualDescendants().OfType<ListBox>()
            .Single(l => AutomationProperties.GetName(l) == "Finished operations and records to remove");
        Assert.Contains("removes 1 unused Undo record", AutomationProperties.GetHelpText(historyRows));
        Assert.Contains("does not change files", AutomationProperties.GetHelpText(historyRows));
        var keepHistory = f.Window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Content as string == "Keep history");
        Assert.Equal(AutomationProperties.GetHelpText(historyRows), AutomationProperties.GetHelpText(keepHistory));
        Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(historyRows));
        var historyText = historyRows.GetVisualDescendants().OfType<TextBlock>().ToArray();
        Assert.NotEmpty(historyText);
        Assert.All(historyText, row => Assert.Equal(TextWrapping.Wrap, row.TextWrapping));
        f.Click("Keep history");
        await Fixture.Wait(() => !f.Vm.Dialogs.IsOpen);
        Assert.Contains(original, f.Services.Jobs.Jobs);
        Assert.True(original.CanUndo);

        ClickHistory("Clear finished history…");
        await f.WaitButton("Clear finished history");
        string target = Directory.CreateDirectory(Path.Combine(f.Root, "newer-copy")).FullName;
        var newer = f.Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(f.EmptyPath, EntryKind.File)],
            Destination = Location.FileSystem(target),
        });
        await Fixture.Wait(() => newer.State.IsFinished() && center.Jobs.Any(j => j.Job == newer));
        f.Click("Clear finished history");
        await Fixture.Wait(() => !f.Vm.Dialogs.IsOpen && !f.Services.Jobs.Jobs.Contains(original));
        Assert.Contains(newer, f.Services.Jobs.Jobs);
        Assert.True(File.Exists(f.EmptyPath));
        Assert.True(File.Exists(Path.Combine(target, "created-empty.txt")));

        // The routine successful copy has no unused Undo or problem report, so a second warning is unnecessary.
        ClickHistory("Clear finished history…");
        await Fixture.Wait(() => !f.Services.Jobs.Jobs.Contains(newer));
        Assert.False(f.Vm.Dialogs.IsOpen);

        void ClickHistory(string label) => f.Window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task Keyboard_undo_names_the_most_recent_undoable_action_when_a_newer_copy_exists()
    {
        using var f = await Fixture.Open();
        var original = await f.CreateEmpty();
        string target = Directory.CreateDirectory(Path.Combine(f.Root, "copy-target")).FullName;
        var newer = f.Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(f.EmptyPath, EntryKind.File)],
            Destination = Location.FileSystem(target),
        });
        await Fixture.Wait(() => newer.State.IsFinished());
        Assert.False(newer.CanUndo);
        var review = f.Vm.ExecuteAsync(CommandIds.Undo);
        await f.WaitButton("Run these inverse actions");
        Assert.Contains(f.Window.GetVisualDescendants().OfType<Thumb>(),
            grip => grip.Name == "DialogResizeGrip" && AutomationProperties.GetName(grip) == "Resize dialog");
        Assert.Contains("Review most recent undoable operation", f.Text);
        Assert.Contains("More recent finished operations are not covered by this Undo", f.Text);
        Assert.DoesNotContain("last operation", f.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(f.EmptyPath, Assert.Single(f.Actions));
        f.Click("Cancel"); await review;
        Assert.True(original.CanUndo);
        Assert.True(File.Exists(f.EmptyPath));
        Assert.True(File.Exists(Path.Combine(target, "created-empty.txt")));
    }

    [AvaloniaFact]
    public async Task Review_is_owned_before_await_duplicate_row_and_keyboard_requests_do_not_stack_and_cancel_releases_it()
    {
        using var f = await Fixture.Open(); var original = await f.CreateEmpty();
        var review = f.Vm.UndoJobAsync(original);
        await f.WaitButton("Run these inverse actions");
        Assert.Equal(UndoAttemptState.Reviewing, original.UndoState); Assert.False(original.CanUndo);
        var actions = f.Actions;
        Assert.Single(actions); Assert.Contains("Remove created empty file", actions[0]); Assert.Contains(f.EmptyPath, actions[0]);
        Assert.Contains($"history limit of {f.Services.Jobs.KeepFinished:N0} finished operations", f.Text);
        Assert.Contains("before clearing its operation or closing FileCat", f.Text);
        Assert.Empty(AccessibilityTests.Unnamed(f.Window));
        await f.Vm.UndoJobAsync(original);
        await f.Vm.ExecuteAsync(CommandIds.Undo);
        Assert.Single(f.DialogButtons, b => b.Content as string == "Run these inverse actions");
        Assert.Single(f.Services.Jobs.Jobs);
        f.Click("Cancel"); await review;
        Assert.True(original.CanUndo); Assert.Equal(UndoAttemptState.Available, original.UndoState);
        Assert.True(File.Exists(f.EmptyPath)); Assert.Single(original.UndoSteps);
    }

    [AvaloniaFact]
    public async Task An_approved_queued_inverse_owns_close_policy_and_survives_clearing_original_history()
    {
        using var f = await Fixture.Open(); var original = await f.CreateEmpty();
        f.Services.Jobs.MaxConcurrent = 0;
        var review = f.Vm.UndoJobAsync(original); await f.WaitButton("Run these inverse actions");
        f.Click("Run these inverse actions"); await review;
        var inverse = Assert.Single(f.Services.Jobs.Jobs, j => j.Kind == JobKind.Undo);
        Assert.Equal(JobState.Queued, inverse.State); Assert.False(f.Vm.CanCloseImmediately());
        await f.Vm.UndoJobAsync(original); await f.Vm.ExecuteAsync(CommandIds.Undo);
        Assert.Equal(2, f.Services.Jobs.Jobs.Count); Assert.False(f.Vm.Dialogs.IsOpen);
        f.Vm.Operations.IsOpen = true;
        await Fixture.Wait(() => f.Vm.Operations.Jobs.Any(j => j.Job == original));
        f.Vm.Operations.Selected = f.Vm.Operations.Jobs.Single(j => j.Job == original);
        f.Window.UpdateLayout();
        f.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Remove history row…")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await f.WaitButton("Remove this history row");
        Assert.Contains("Undo attempt is being reviewed or run", f.Text);
        f.Click("Remove this history row");
        await Fixture.Wait(() => !f.Services.Jobs.Jobs.Contains(original));
        Assert.Same(inverse, Assert.Single(f.Services.Jobs.Jobs)); Assert.False(f.Vm.CanCloseImmediately());
        var close = f.Vm.ConfirmExitWithActiveWorkAsync(); await f.WaitButton("Keep FileCat open");
        Assert.Contains("Undo:", f.Text); f.Click("Keep FileCat open"); Assert.False(await close);
        Assert.Equal(JobState.Queued, inverse.State);
        f.Services.Jobs.MaxConcurrent = 4; f.Services.Jobs.Schedule(); await Fixture.Wait(() => inverse.State.IsFinished());
        Assert.False(File.Exists(f.EmptyPath)); Assert.True(f.Vm.CanCloseImmediately());
        Assert.Equal(1, inverse.UndoReport!.Count(UndoOutcomeKind.Removed));
        var row = new JobViewModel(inverse); row.Refresh(); Assert.True(row.CanShowUndoReport);
        Assert.Contains("removed", row.DetailText);
    }

    [AvaloniaFact]
    public async Task Stop_and_exit_waits_for_a_held_inverse_native_step_before_closing()
    {
        using var f = await Fixture.Open();
        var original = await f.CreateEmpty();
        var inner = f.Services.Jobs.FileOperations;
        using var held = new HeldDeleteFiles(inner, f.EmptyPath);
        var field = typeof(JobManager).GetField("_fs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(f.Services.Jobs, held);
        try
        {
            var review = f.Vm.UndoJobAsync(original);
            await f.WaitButton("Run these inverse actions");
            f.Click("Run these inverse actions");
            await review;
            var inverse = Assert.Single(f.Services.Jobs.Jobs, j => j.Kind == JobKind.Undo);
            await Fixture.Wait(() => held.Entered.IsSet);
            Assert.Equal(JobState.Running, inverse.State);

            var close = f.Vm.ConfirmExitWithActiveWorkAsync();
            await f.WaitButton("Stop them and exit");
            f.Click("Stop them and exit");
            Assert.False(await close);
            Assert.True(f.Window.IsVisible);
            Assert.True(f.Services.Jobs.HasActiveWork);
            Assert.Contains("Stop requested. FileCat will close after the current safe step finishes", f.Text);

            held.Release.Set();
            await Fixture.Wait(() => inverse.State.IsFinished() && !f.Window.IsVisible);
            Assert.False(f.Services.Jobs.HasActiveWork);
        }
        finally
        {
            held.Release.Set();
            field.SetValue(f.Services.Jobs, inner);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_approval_arriving_after_window_close_or_io_shutdown_cannot_admit_an_inverse(bool ioShutdown)
    {
        using var f = await Fixture.Open(); var original = await f.CreateEmpty();
        var review = f.Vm.UndoJobAsync(original); await f.WaitButton("Run these inverse actions");
        var approve = Assert.Single(f.DialogButtons, b => b.Content as string == "Run these inverse actions");
        if (ioShutdown) f.Services.Io.Dispose(); else f.Window.Close();
        approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await review;
        Assert.Single(f.Services.Jobs.Jobs); Assert.True(original.CanUndo); Assert.True(File.Exists(f.EmptyPath));
        await f.Vm.UndoJobAsync(original); Assert.Single(f.Services.Jobs.Jobs);
    }

    [AvaloniaFact]
    public async Task A_late_guarded_keep_is_visible_in_the_complete_report_and_the_report_reopens_and_copies()
    {
        using var f = await Fixture.Open();
        var files = Enumerable.Range(0, 70).Select(i =>
        {
            string folder = Directory.CreateDirectory(Path.Combine(f.Root, "rename", i.ToString("D2"))).FullName;
            string path = Path.Combine(folder, "same.txt"); File.WriteAllText(path, "original contents");
            return ItemRef.ForFileSystemPath(path, EntryKind.File);
        }).ToArray();
        var original = f.Services.Jobs.Submit(new JobRequest { Kind = JobKind.Rename, Sources = files, NewNames = Enumerable.Repeat("renamed.txt", 70).ToArray() });
        await Fixture.Wait(() => original.State.IsFinished()); Assert.True(original.CanUndo);
        string changed = Path.Combine(files[1].Parent.Path, "renamed.txt"); File.WriteAllText(changed, "changed after rename and kept by Undo");
        var review = f.Vm.UndoJobAsync(original); await f.WaitButton("Run these inverse actions");
        Assert.Equal(70, f.Actions.Count); Assert.Contains(f.Actions, a => a.Contains(changed, StringComparison.Ordinal));
        f.Click("Run these inverse actions"); await review;
        var inverse = f.Services.Jobs.Jobs.Last(); await Fixture.Wait(() => inverse.State.IsFinished());
        Assert.Equal(JobState.CompletedWithIssues, inverse.State);
        Assert.Equal(69, inverse.UndoReport!.Count(UndoOutcomeKind.Restored)); Assert.Equal(1, inverse.UndoReport.Count(UndoOutcomeKind.Kept));
        Assert.Equal(70, inverse.UndoReport.Outcomes.Count); Assert.False(original.CanUndo);
        var report = Assert.IsType<ReportWindow>(f.Vm.ShowUndoResults(inverse));
        string shown;
        try
        {
            await report.Reading!; shown = report.Text;
            Assert.Contains(changed, shown); Assert.Contains("69 restored", shown); Assert.Contains("1 kept", shown);
            Assert.True(shown.IndexOf(changed, StringComparison.Ordinal) < shown.IndexOf(files[^1].FileSystemPath!, StringComparison.Ordinal));
            var copy = Assert.Single(report.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Copy all");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Fixture.Wait(() => report.StatusText == "The whole report is on the clipboard.");
            Assert.Equal(shown, await ClipboardExtensions.TryGetTextAsync(report.Clipboard!));
        }
        finally { report.Close(); }
        Assert.NotNull(inverse.UndoReport);
        var reopened = Assert.IsType<ReportWindow>(f.Vm.ShowUndoResults(inverse));
        try { await reopened.Reading!; Assert.Equal(shown, reopened.Text); }
        finally { reopened.Close(); }
        await f.Vm.ShowUndoAffectedAsync(inverse);
        var set = f.Services.ResultSets.Get(f.Vm.ActiveTab!.Location!);
        Assert.NotNull(set); Assert.Equal(70, set.Count);
        Assert.Contains(set.Snapshot(), row => row.Item.FileSystemPath == changed);
    }

    [AvaloniaFact]
    public async Task A_failed_inverse_beyond_the_preview_is_visible_and_in_the_copied_complete_report()
    {
        using var f = await Fixture.Open();
        var steps = Enumerable.Range(0, 70).Select(i => new UndoStep(UndoKind.MoveBack,
            Path.Combine(f.Root, "current", i.ToString("D2"), "same.txt"),
            Path.Combine(f.Root, "original", i.ToString("D2"), "same.txt"), 0, 0)).ToArray();
        var plan = new UndoPlan(Guid.NewGuid(), LocalizedText.Rendered("Seventy inverse actions"), steps, [], 0);
        var outcomes = steps.Select((step, index) => new UndoOutcome(step.Kind, step.From, step.To,
            index == 45 ? UndoOutcomeKind.Failed : UndoOutcomeKind.Restored,
            LocalizedText.Rendered(index == 45 ? "The destination was denied; no inverse was applied." : "Restored."))).ToArray();
        var inverse = new Job(new JobRequest { Kind = JobKind.Undo, UndoPlan = plan }, LocalizedText.Rendered("Undo batch"), "local", [], []);
        inverse.SetUndoReport(new UndoReport(plan, outcomes));

        var report = Assert.IsType<ReportWindow>(f.Vm.ShowUndoResults(inverse));
        try
        {
            await report.Reading!;
            string shown = report.Text;
            string failedPath = steps[45].From;
            Assert.Contains("1 failed", shown);
            Assert.Contains("69 restored", shown);
            Assert.Contains("Failed: “" + failedPath + "”", shown);
            Assert.Contains("The destination was denied", shown);
            Assert.True(shown.IndexOf(failedPath, StringComparison.Ordinal) <
                shown.IndexOf(steps[69].From, StringComparison.Ordinal));

            var copy = Assert.Single(report.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == "Copy all");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Fixture.Wait(() => report.StatusText == "The whole report is on the clipboard.");
            Assert.Equal(shown, await ClipboardExtensions.TryGetTextAsync(report.Clipboard!));
        }
        finally { report.Close(); }
    }

    [AvaloniaFact]
    public async Task Show_affected_keeps_distinct_case_resources_in_the_inventory()
    {
        using var f = await Fixture.Open();
        string source = Directory.CreateDirectory(Path.Combine(f.Root, "case-source")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(f.Root, "case-destination")).FullName;
        string lower = Path.Combine(source, "item.txt"), upper = Path.Combine(source, "Item.txt");
        File.WriteAllText(lower, "lower bytes");
        if (File.Exists(upper)) Assert.Skip("This fixture requires a case-sensitive filesystem.");
        File.WriteAllText(upper, "upper bytes");
        Assert.Equal(2, Directory.GetFiles(source).Length);
        var original = f.Services.Jobs.Submit(new JobRequest { Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(lower, EntryKind.File), ItemRef.ForFileSystemPath(upper, EntryKind.File)], Destination = Location.FileSystem(destination) });
        await Fixture.Wait(() => original.State.IsFinished()); Assert.True(original.CanUndo);
        // Occupied original names are both kept. The result inventory has four different resources.
        File.WriteAllText(lower, "new lower occupant"); File.WriteAllText(upper, "new upper occupant");
        var review = f.Vm.UndoJobAsync(original); await f.WaitButton("Run these inverse actions"); f.Click("Run these inverse actions"); await review;
        var inverse = f.Services.Jobs.Jobs.Last(); await Fixture.Wait(() => inverse.State.IsFinished());
        Assert.Equal(2, inverse.UndoReport!.Count(UndoOutcomeKind.Kept));
        await f.Vm.ShowUndoAffectedAsync(inverse);
        var set = Assert.IsType<Core.Search.ResultSet>(f.Services.ResultSets.Get(f.Vm.ActiveTab!.Location!));
        Assert.Equal(new[] { lower, upper, Path.Combine(destination, "item.txt"), Path.Combine(destination, "Item.txt") }.Order(StringComparer.Ordinal),
            set.Snapshot().Select(row => row.Item.FileSystemPath!).Order(StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public async Task Replacement_move_review_names_the_partial_inverse_and_irreversible_destination_content()
    {
        // Replacement binds to the reviewed destination only through Windows' native adapter; elsewhere it is refused (the
        // owner's policy of 2b62355f), and the headless platform replaces nothing.
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Replacing a destination is Windows' native adapter's.");
        using var f = await Fixture.Open(nativeWindows: true);
        string source = Path.Combine(f.Root, "files", "a.txt"), destination = Directory.CreateDirectory(Path.Combine(f.Root, "replacement")).FullName;
        string target = Path.Combine(destination, "a.txt"); File.WriteAllText(target, "old destination bytes");
        var original = f.Services.Jobs.Submit(new JobRequest { Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)], Destination = Location.FileSystem(destination), Options = new TransferOptions { Conflicts = ConflictPolicy.Replace } });
        await Fixture.Wait(() => original.State.IsFinished()); Assert.True(original.CanUndo);
        var review = f.Vm.UndoJobAsync(original); await f.WaitButton("Run these inverse actions");
        Assert.Contains("overwritten destination contents cannot be restored", f.Text);
        Assert.Contains("Move back: “" + target + "” → “" + source + "”", Assert.Single(f.Actions));
        var actions = f.Window.GetVisualDescendants().OfType<ListBox>()
            .Single(l => AutomationProperties.GetName(l) == "Recorded Undo actions, with full affected paths");
        f.Window.UpdateLayout();
        var actionText = actions.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Single(t => RenderedText(t).StartsWith("Move back:", StringComparison.Ordinal));
        Assert.Equal(TextWrapping.Wrap, actionText.TextWrapping);
        Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(actions));
        var styledPaths = actionText.Inlines!.OfType<Run>()
            .Where(run => run.Foreground is not null && run.FontWeight == FontWeight.SemiBold)
            .Select(run => run.Text ?? "").ToArray();
        Assert.Contains(styledPaths, text => text.Contains(Path.GetDirectoryName(target)!, StringComparison.Ordinal));
        Assert.Contains(styledPaths, text => text.Contains(Path.GetDirectoryName(source)!, StringComparison.Ordinal));
        Assert.True(actionText.Bounds.Height > actionText.FontSize * 1.5,
            $"The full inverse path should occupy multiple visible lines; height was {actionText.Bounds.Height}.");
        double originalWidth = actionText.Bounds.Width, originalHeight = actionText.Bounds.Height;
        var grip = f.Window.GetVisualDescendants().OfType<Thumb>().Single(t => t.Name == "DialogResizeGrip");
        grip.RaiseEvent(new Avalonia.Input.VectorEventArgs
        {
            RoutedEvent = Thumb.DragDeltaEvent,
            Vector = new Avalonia.Vector(160, 40),
        });
        f.Window.UpdateLayout();
        actionText = actions.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Single(t => RenderedText(t).StartsWith("Move back:", StringComparison.Ordinal));
        Assert.True(actionText.Bounds.Width >= originalWidth + 100);
        Assert.True(actionText.Bounds.Height <= originalHeight);
        var remainder = f.Window.GetVisualDescendants().OfType<ListBox>().Single(l => AutomationProperties.GetName(l) == "Effects that Undo cannot reverse");
        Assert.Contains(remainder.ItemsSource!.Cast<string>(), s => s.Contains(target, StringComparison.Ordinal) && s.Contains("will not restore", StringComparison.Ordinal));
        Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(remainder));
        var remainderText = remainder.GetVisualDescendants().OfType<TextBlock>().ToArray();
        Assert.NotEmpty(remainderText);
        Assert.All(remainderText, row => Assert.Equal(TextWrapping.Wrap, row.TextWrapping));
        f.Click("Cancel"); await review; Assert.True(original.CanUndo);
        Assert.Equal("alpha", File.ReadAllText(target)); Assert.False(File.Exists(source));
    }

    private static string RenderedText(TextBlock block) => block.Inlines?.OfType<Run>().Any() == true
        ? string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";

    private sealed class Fixture : IDisposable
    {
        public required AppServices Services; public required MainViewModel Vm; public required MainWindow Window; public required string Root;
        public string EmptyPath => Path.Combine(Root, "created-empty.txt");
        public static async Task<Fixture> Open(bool nativeWindows = false)
        {
            var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: nativeWindows);
            if (typeof(MainWindow).GetField("_interruptedStartup", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(window) is Task startup) await startup;
            return new Fixture { Services = services, Vm = vm, Window = window, Root = root };
        }
        public async Task<Job> CreateEmpty()
        {
            var job = Services.Jobs.Submit(new JobRequest { Kind = JobKind.CreateFile, Destination = Location.FileSystem(Root), NewName = "created-empty.txt" });
            await Wait(() => job.State.IsFinished()); Assert.True(job.CanUndo); return job;
        }
        public IEnumerable<Button> DialogButtons => Window.GetVisualDescendants().OfType<Button>().Where(b => b.GetVisualAncestors().OfType<Border>().Any(p => p.Classes.Contains("backdrop")));
        public IReadOnlyList<string> Actions => Window.GetVisualDescendants().OfType<ListBox>()
            .Single(l => AutomationProperties.GetName(l) == "Recorded Undo actions, with full affected paths").ItemsSource!
            .Cast<LocalizedText>().Select(action => action.ToString()).ToArray();
        public string Text => string.Join("\n", Window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        public Task WaitButton(string text) => Wait(() => DialogButtons.Any(b => b.Content as string == text));
        public void Click(string text) => Assert.Single(DialogButtons, b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        public static async Task Wait(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready()) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "Undo UI checkpoint did not arrive."); await Task.Delay(10, TestContext.Current.CancellationToken); }
            Dispatcher.UIThread.RunJobs();
        }
        public void Dispose() => AccessibilityTests.Close(Services, Window, Root);
    }

    private sealed class HeldDeleteFiles(IFileSystemOperations inner, string heldPath) : PortableFileOperations, IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(false);
        public readonly ManualResetEventSlim Release = new(false);
        public override void DeleteFile(string path)
        {
            if (path == heldPath)
            {
                Entered.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(45))) throw new IOException("Owned inverse hold timed out.");
            }
            inner.DeleteFile(path);
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }
}
