using System.Reflection;
using Avalonia;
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
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Listing;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

public sealed class BackgroundDecisionTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Retired_pause_or_resume_button_returns_focus_to_its_history_row(bool resume)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = new Job(new JobRequest { Kind = JobKind.Delete }, LocalizedText.Rendered("Selected operation"), "local", [], []);
            job.SetState(resume ? JobState.Paused : JobState.Running);
            var selected = new JobViewModel(job);
            selected.Refresh();
            vm.Operations.Jobs.Add(selected);
            vm.Operations.Selected = selected;
            vm.Operations.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var pane = window.GetVisualDescendants().OfType<OperationsView>().Single();
            var history = pane.FindControl<ListBox>("HistoryList")!;
            var details = pane.FindControl<ScrollViewer>("DetailsScroll")!;
            var button = details.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Content as string == (resume ? "Resume" : "Pause") && b.IsEffectivelyVisible);
            Assert.True(button.Focus());

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 4; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Assert.False(button.IsEffectivelyVisible);
            Assert.Same(selected, history.SelectedItem);
            Assert.Same(history.ContainerFromIndex(0), window.FocusManager!.GetFocusedElement());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// GUI audit 2026-12-17: Tab from the selected history row stopped on the transparent history/details splitter,
    /// where focus was invisible and unnamed, before reaching the details. The boundary stays a Tab stop (the arrow keys
    /// are the keyboard's way to resize), but it is named and shows its focus.
    /// </summary>
    [AvaloniaFact]
    public void Tab_stops_at_a_named_visible_boundary_between_history_and_details()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = new Job(new JobRequest { Kind = JobKind.Delete }, LocalizedText.Rendered("Finished operation"), "local", [], []);
            job.SetState(JobState.Completed);
            var selected = new JobViewModel(job);
            selected.Refresh();
            vm.Operations.Jobs.Add(selected);
            vm.Operations.Selected = selected;
            vm.Operations.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var pane = window.GetVisualDescendants().OfType<OperationsView>().Single();
            var history = pane.FindControl<ListBox>("HistoryList")!;
            var details = pane.FindControl<ScrollViewer>("DetailsScroll")!;
            var row = Assert.IsAssignableFrom<Control>(history.ContainerFromIndex(0));
            Assert.True(row.Focus(NavigationMethod.Tab));
            void Tab(RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
            }

            Tab();
            var splitter = Assert.IsType<GridSplitter>(window.FocusManager!.GetFocusedElement());
            Assert.Equal("Boundary between history and details", AutomationProperties.GetName(splitter));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(splitter)));
            window.UpdateLayout();
            var shown = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(splitter.Background);
            Assert.True(shown.Color.A > 0, "The focused boundary shows nothing.");
            var grid = Assert.IsType<Grid>(splitter.Parent);
            double before = grid.ColumnDefinitions[0].ActualWidth;
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.UpdateLayout();
            Assert.True(grid.ColumnDefinitions[0].ActualWidth > before, "Right did not widen the history.");

            Tab();
            var focused = window.FocusManager!.GetFocusedElement() as Visual;
            Assert.True(ReferenceEquals(focused, details) || focused is not null && details.IsVisualAncestorOf(focused),
                "Tab from the boundary went to " + focused);

            Tab(RawInputModifiers.Shift);
            Assert.Same(splitter, window.FocusManager!.GetFocusedElement());
            Tab(RawInputModifiers.Shift);
            Assert.Same(row, window.FocusManager!.GetFocusedElement());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Ctrl_J_with_no_operations_lands_on_the_history_that_says_so()
    {
        // RC test, 18 December 2026: with nothing in the history, Ctrl+J focused the drawer's resize grip, and Orca said
        // only its resize instructions, not that this was Operations or that it was empty.
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            Assert.Empty(vm.Operations.Jobs);
            vm.Operations.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var pane = window.GetVisualDescendants().OfType<OperationsView>().Single();
            var history = pane.FindControl<ListBox>("HistoryList")!;
            Assert.True(pane.FocusForKeyboard());
            Assert.Same(history, window.FocusManager!.GetFocusedElement());
            Assert.Equal(OperationCenterViewModel.EmptyHistoryText, AutomationProperties.GetHelpText(history));

            // Once an operation is listed, the list describes no empty state.
            var job = new Job(new JobRequest { Kind = JobKind.Delete }, LocalizedText.Rendered("Finished operation"), "local", [], []);
            job.SetState(JobState.Completed);
            var row = new JobViewModel(job);
            row.Refresh();
            vm.Operations.Jobs.Add(row);
            Dispatcher.UIThread.RunJobs();
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(history)));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Cancel_returns_focus_to_history_before_the_stopping_button_retires()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = new Job(new JobRequest { Kind = JobKind.Delete }, LocalizedText.Rendered("Selected operation"), "local", [], []);
            job.SetState(JobState.Running);
            var selected = new JobViewModel(job);
            selected.Refresh();
            vm.Operations.Jobs.Add(selected);
            vm.Operations.Selected = selected;
            vm.Operations.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var pane = window.GetVisualDescendants().OfType<OperationsView>().Single();
            var history = pane.FindControl<ListBox>("HistoryList")!;
            var details = pane.FindControl<ScrollViewer>("DetailsScroll")!;
            var cancel = details.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Content as string == "Cancel" && b.IsEffectivelyVisible);
            Assert.True(cancel.Focus());

            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 4; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Assert.Equal(JobState.Stopping, job.State);
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.Same(selected, history.SelectedItem);
            Assert.Same(history.ContainerFromIndex(0), window.FocusManager!.GetFocusedElement());

            job.SetState(JobState.Canceled);
            selected.Refresh();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(cancel.IsEffectivelyVisible);
            Assert.Same(history.ContainerFromIndex(0), window.FocusManager!.GetFocusedElement());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task A_background_conflict_cannot_steal_a_prompt_or_its_queued_Enter()
    {
        // Replace is offered only where it binds to the reviewed destination: through Windows' native adapter.
        bool replaceable = OperatingSystem.IsWindows();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: replaceable);
        try
        {
            string destination = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            File.WriteAllText(Path.Combine(destination, "a.txt"), "keep existing");
            var dialogs = (OverlayDialogService)vm.Dialogs;
            var prompt = dialogs.PromptAsync(new PromptOptions("User's current input", "Owned draft") { Text = "preserved draft" });
            Dispatcher.UIThread.RunJobs();
            var input = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Text == "preserved draft");
            input.CaretIndex = 5;
            var job = services.Jobs.Submit(new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)],
                Destination = Location.FileSystem(destination),
            });
            await Until(() => job.State == JobState.AwaitingDecision);
            Dispatcher.UIThread.RunJobs();
            Assert.True(input.IsFocused);
            Assert.Equal(5, input.CaretIndex);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Replace");
            await vm.ReviewDecisionAsync(job); // even explicit review cannot stack over the unfinished input
            Assert.True(input.IsFocused);
            Assert.False(prompt.IsCompleted);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("preserved draft", (await prompt)!.Text);
            Assert.Equal(JobState.AwaitingDecision, job.State);
            Assert.False(job.Decision!.Task.IsCompleted);
            Assert.Equal("keep existing", File.ReadAllText(Path.Combine(destination, "a.txt")));
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Review decision…" && b.IsVisible);

            var review = vm.ReviewDecisionAsync(job);
            Dispatcher.UIThread.RunJobs();
            var skip = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Skip");
            var replace = window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == "Replace");
            Assert.True(skip.IsDefault);
            Assert.True(skip.IsFocused);
            if (replaceable)
            {
                Assert.NotNull(replace);
                Assert.False(replace.IsDefault);
                Assert.Contains("danger", replace.Classes);
            }
            else Assert.Null(replace);
            await vm.ReviewDecisionAsync(job); // duplicate admission does not create another dialog
            Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Skip");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await review;
            await Until(() => job.State.IsFinished());
            Assert.Equal("keep existing", File.ReadAllText(Path.Combine(destination, "a.txt")));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "files", "a.txt")));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// The decision notice sends keyboard users to Operations with Ctrl+J (NVDA and Orca journeys could not reach "Review
    /// decision…": Ctrl+J only showed the drawer and Tab switched panels). Ctrl+J now takes the keyboard to the waiting
    /// decision; inside Operations Tab stays there, panel keys do not act on the panel's file, Esc returns to the panel, and
    /// Ctrl+J from inside closes Operations.
    /// </summary>
    [AvaloniaFact]
    public async Task Ctrl_J_takes_the_keyboard_to_a_waiting_decision_and_back()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string destination = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            File.WriteAllText(Path.Combine(destination, "a.txt"), "keep existing");
            string source = Path.Combine(root, "files", "a.txt");
            var job = services.Jobs.Submit(new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(destination),
            });
            await Until(() => job.State == JobState.AwaitingDecision);
            Dispatcher.UIThread.RunJobs();
            var pane = window.GetVisualDescendants().OfType<OperationsView>().Single();
            object? Focused() => window.FocusManager!.GetFocusedElement();
            bool InPane() => Focused() is Avalonia.Visual visual && pane.IsVisualAncestorOf(visual);
            async Task Settle() { for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); await Task.Delay(10, TestContext.Current.CancellationToken); } }
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            { window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); }

            Press(Key.J, PhysicalKey.J, RawInputModifiers.Control); await Settle();
            Assert.True(vm.Operations.IsOpen);
            Assert.Equal("Review decision…", Assert.IsType<Button>(Focused()).Content);
            Assert.True(InPane());

            // Panel keys stay out of Operations: Delete here does not ask to delete the panel's file.
            Press(Key.Delete, PhysicalKey.Delete); await Settle();
            Assert.False(vm.Dialogs.IsOpen); Assert.True(File.Exists(source));
            Press(Key.Tab, PhysicalKey.Tab); await Settle();
            Assert.True(InPane(), "Tab left Operations: " + Focused());
            Press(Key.Escape, PhysicalKey.Escape); await Settle();
            Assert.IsType<FileCat.App.Controls.FileListControl>(Focused());
            Assert.True(vm.Operations.IsOpen);

            // Back again, Space opens the decision with its safe first choice focused.
            Press(Key.J, PhysicalKey.J, RawInputModifiers.Control); await Settle();
            Assert.Equal("Review decision…", Assert.IsType<Button>(Focused()).Content);
            Press(Key.Space, PhysicalKey.Space); await Settle();
            var skip = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Skip");
            Assert.True(skip.IsFocused);
            Press(Key.Escape, PhysicalKey.Escape);
            await Until(() => job.State.IsFinished());
            Assert.Equal("keep existing", File.ReadAllText(Path.Combine(destination, "a.txt")));
            await Settle();
            Assert.True(InPane(), "Closing the decision should return to the same operation.");

            // Ctrl+J from inside Operations closes it and gives the keyboard back to the panel.
            Press(Key.J, PhysicalKey.J, RawInputModifiers.Control); await Settle();
            Assert.False(vm.Operations.IsOpen);
            Assert.IsType<FileCat.App.Controls.FileListControl>(Focused());
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// Owner report, 18 December 2026: copying a file over another showed Review decision… without the keyboard, so Space
    /// marked the panel's file and Enter opened it. The operation the user is still waiting for (started from the panel
    /// that keeps the keyboard, no key press or click since) takes the keyboard to its Review decision… once the
    /// starting Enter is released; the review opens only on the next key, and the keyboard then returns to the panel.
    /// </summary>
    [AvaloniaFact]
    public async Task A_conflict_in_the_copy_the_user_waits_for_takes_the_keyboard_to_Review_decision()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var (job, list, destination) = await StartConflictingCopy(services, vm, window, root);
            object? Focused() => window.FocusManager!.GetFocusedElement();
            await Until(() => job.State == JobState.AwaitingDecision);
            await Settle(window);
            Assert.Same(list, Focused()); // not while the Enter that started the copy is held: its repeat would act there
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Settle(window);
            Assert.Equal("StripReviewDecision", Assert.IsType<Button>(Focused()).Name);
            Assert.False(vm.Operations.IsOpen);

            Press(window, Key.Space, PhysicalKey.Space); await Settle(window);
            var skip = Assert.IsType<Button>(Focused());
            Assert.Equal("Skip", skip.Content);
            // The first focused choice says what conflicts: a screen reader otherwise hears only "Skip button".
            string spoken = AutomationProperties.GetHelpText(skip) ?? string.Empty;
            Assert.StartsWith("“a.txt” already exists", spoken);
            Assert.Contains("Incoming: 5 bytes", spoken);
            Assert.Contains("Existing: 13 bytes", spoken);
            Assert.False(job.Decision!.Task.IsCompleted);
            Press(window, Key.Escape, PhysicalKey.Escape);
            await Until(() => job.State.IsFinished());
            await Settle(window);
            Assert.Same(list, Focused());
            Assert.False(vm.Operations.IsOpen);
            Assert.Equal("keep existing", File.ReadAllText(destination));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// A quick Enter: released before the conflict arrives, which can come before the closed Copy dialog has given the
    /// keyboard back to the panel. The decision still takes the keyboard once the panel has it.
    /// </summary>
    [AvaloniaFact]
    public async Task A_quick_Enter_and_an_immediate_conflict_take_the_keyboard_to_Review_decision()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var (job, _, destination) = await StartConflictingCopy(services, vm, window, root, holdEnter: false);
            await Until(() => job.State == JobState.AwaitingDecision);
            await Settle(window);
            Assert.Equal("StripReviewDecision", Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).Name);
            Assert.False(job.Decision!.Task.IsCompleted);
            Assert.Equal("keep existing", File.ReadAllText(destination));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// A release can reach another top level (Shift+F10's context menu is a popup of its own). A key whose release never
    /// came does not hold the decision back for good: once it counts as released, the decision takes the keyboard.
    /// </summary>
    [AvaloniaFact]
    public async Task A_key_released_elsewhere_does_not_hold_the_decision_back()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            window.KeyPress(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null); // its release goes elsewhere
            var (job, _, _) = await StartConflictingCopy(services, vm, window, root, holdEnter: false);
            await Until(() => job.State == JobState.AwaitingDecision);
            await Until(() => window.FocusManager!.GetFocusedElement() is Button { Name: "StripReviewDecision" });
            Assert.False(job.Decision!.Task.IsCompleted);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>A key pressed after the copy started means the user moved on: the decision waits in the strip as before.</summary>
    [AvaloniaFact]
    public async Task A_conflict_after_the_user_moved_on_leaves_the_keyboard_in_the_panel()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var (job, list, destination) = await StartConflictingCopy(services, vm, window, root);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => job.State == JobState.AwaitingDecision);
            await Settle(window);
            Assert.Same(list, window.FocusManager!.GetFocusedElement());
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "StripReviewDecision" && b.IsEffectivelyVisible);
            Assert.False(job.Decision!.Task.IsCompleted);
            Assert.Equal("keep existing", File.ReadAllText(destination));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    // F5 on a.txt toward a folder that already holds one; Enter on the dialog's Copy stays held until the caller releases
    // it, unless it is a quick press.
    private static async Task<(Job Job, FileCat.App.Controls.FileListControl List, string Destination)> StartConflictingCopy(
        AppServices services, MainViewModel vm, MainWindow window, string root, bool holdEnter = true)
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        string destination = Path.Combine(target, "a.txt");
        File.WriteAllText(destination, "keep existing");
        var source = vm.Workspace.Panels[0].ActiveTab!;
        var other = vm.Workspace.Panels[1].ActiveTab!;
        other.Navigate(Location.FileSystem(target));
        vm.Workspace.Activate(source.Panel);
        await Until(() => source.Listing.State == ListingState.Complete && other.Listing.State == ListingState.Complete);
        Assert.True(source.Listing.FocusName("a.txt"));
        vm.View.FocusActivePanel();
        await Settle(window);
        var list = Assert.IsType<FileCat.App.Controls.FileListControl>(window.FocusManager!.GetFocusedElement());
        Press(window, Key.F5, PhysicalKey.F5);
        Button? copy = null;
        await Until(() => (copy = window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => Equals(b.Content, "Copy") && b.IsEffectivelyVisible && b.IsEffectivelyEnabled && vm.Dialogs.IsOpen)) is not null);
        copy!.Focus(NavigationMethod.Tab);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        if (!holdEnter) window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Until(() => services.Jobs.Jobs.Count == 1 && !vm.Dialogs.IsOpen);
        await Settle(window);
        return (services.Jobs.Jobs.Single(), list, destination);
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }

    private static async Task Settle(Window window)
    {
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); await Task.Delay(10, TestContext.Current.CancellationToken); }
    }

    [AvaloniaTheory]
    [InlineData(true, Key.Enter, PhysicalKey.Enter)]
    [InlineData(true, Key.Space, PhysicalKey.Space)]
    [InlineData(false, Key.Enter, PhysicalKey.Enter)]
    [InlineData(false, Key.Space, PhysicalKey.Space)]
    public async Task Opening_an_operation_decision_with_a_held_key_keeps_it_pending(bool drawer, Key key, PhysicalKey physical)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(nativeWindowsOriginMarks: OperatingSystem.IsWindows());
        try
        {
            string destination = Directory.CreateDirectory(Path.Combine(root, "held-key-target")).FullName;
            string path = Path.Combine(destination, "a.txt");
            File.WriteAllText(path, "original bytes");
            byte[] baseline = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
            var job = services.Jobs.Submit(new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(Path.Combine(root, "files", "a.txt"), EntryKind.File)],
                Destination = Location.FileSystem(destination),
            });
            await Until(() => job.State == JobState.AwaitingDecision);
            Dispatcher.UIThread.RunJobs();
            var modifiers = RawInputModifiers.Control | (drawer ? RawInputModifiers.None : RawInputModifiers.Shift);
            window.KeyPress(Key.J, modifiers, PhysicalKey.J, null);
            window.KeyRelease(Key.J, modifiers, PhysicalKey.J, null);
            await Until(() => window.FocusManager?.GetFocusedElement() is Button { Content: "Review decision…" });
            Assert.Equal(drawer, vm.Operations.IsOpen);

            window.KeyPress(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
            for (int repeat = 0; repeat < 3; repeat++)
                window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            await Until(() => vm.Dialogs.IsOpen);
            Dispatcher.UIThread.RunJobs();
            Assert.False(job.Decision!.Task.IsCompleted);
            Assert.Equal(baseline, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal("Skip", Assert.IsType<Button>(window.FocusManager?.GetFocusedElement()).Content);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Until(() => job.State.IsFinished() && !vm.Dialogs.IsOpen);
            Assert.Equal(baseline, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaTheory]
    [InlineData("Moving would lose file metadata", "Move anyway", "metadata-loss")]
    [InlineData("Read-only item", "Delete anyway", "readonly")]
    [InlineData("Encrypted file", "Copy decrypted", "decrypt")]
    public async Task Consequential_confirmations_choose_safe_initial_action_independently_of_order(string title, string label, string kind)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = NewJob();
            var request = new ConfirmRequest(title, "Explicitly review the consequence", "owned.txt", kind,
                [DecisionAction.Proceed, DecisionAction.KeepSource, DecisionAction.Skip, DecisionAction.CancelJob]) { ProceedLabel = label };
            var decision = OperationDialogs.ShowDecisionAsync(vm, new PendingDecision(job, request));
            Dispatcher.UIThread.RunJobs();
            var proceed = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
            var skip = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Skip");
            Assert.Contains("danger", proceed.Classes);
            Assert.False(proceed.IsDefault);
            Assert.True(skip.IsDefault);
            Assert.True(skip.IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(DecisionAction.Skip, (await decision).Action);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// Plan §11.8: an archive review's counts and its collision choice reach a screen reader from the choice focused
    /// first (it reads that button, not the message); a whole-operation review offers no "do the same" option.
    /// </summary>
    [AvaloniaFact]
    public async Task An_archive_review_speaks_its_counts_from_the_focused_choice_and_offers_no_apply_to_all()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = NewJob();
            string message = "• Replace 1 existing entry under 1 name.\n• 2 links, special files or unrepresentable names will be left out of the archive. " +
                "Their originals stay where they are.\n\"docs/a.txt\"\n\"docs/link\"\n… additional names omitted from this preview.";
            var request = new ConfirmRequest("Review this archive change", message, "owned.tar", "archive-review-1", [DecisionAction.CancelJob, DecisionAction.Proceed])
            {
                InitialAction = DecisionAction.CancelJob, ProceedLabel = "Replace 1 existing member and continue", OffersApplyToAll = false,
                Spoken = "Replace 1 existing entry under 1 name. 2 links, special files or unrepresentable names will be left out of the archive. " +
                    "Their originals stay where they are. Example: \"docs/a.txt\"",
            };
            var decision = OperationDialogs.ShowDecisionAsync(vm, new PendingDecision(job, request));
            Dispatcher.UIThread.RunJobs();
            var cancel = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Cancel operation");
            Assert.True(cancel.IsDefault); Assert.True(cancel.IsFocused);
            Assert.Equal("Replace 1 existing entry under 1 name. 2 links, special files or unrepresentable names will be left out of the archive. " +
                "Their originals stay where they are. Example: \"docs/a.txt\"", AutomationProperties.GetHelpText(cancel));
            var proceed = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Replace 1 existing member and continue");
            Assert.Null(AutomationProperties.GetHelpText(proceed));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(DecisionAction.CancelJob, (await decision).Action);

            // An item question still offers to answer the operation's similar questions alike.
            var item = OperationDialogs.ShowDecisionAsync(vm, new PendingDecision(NewJob(),
                new ConfirmRequest("Read-only item", "\"owned.txt\" is read-only. Delete it anyway?", "owned.txt", "readonly",
                    [DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob])));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible && box.Content as string == "Do the same for similar items in this operation");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(DecisionAction.CancelJob, (await item).Action);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [Fact]
    public void A_spoken_question_is_one_line_within_its_bound()
    {
        Assert.Equal("", OverlayDialogService.SpokenMessage(""));
        Assert.Equal("One. Two.", OverlayDialogService.SpokenMessage("One.\r\n\n Two."));
        string longText = new string('a', 598) + "😀" + new string('b', 50);
        string bounded = OverlayDialogService.SpokenMessage(longText);
        Assert.True(bounded.Length <= 600); Assert.EndsWith("…", bounded); Assert.False(char.IsHighSurrogate(bounded[^2]));
    }

    [AvaloniaFact]
    public async Task Canceling_an_operation_retires_its_open_decision()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var job = NewJob();
            var decision = OperationDialogs.ShowDecisionAsync(vm, new PendingDecision(job,
                new ConfirmRequest("Owned decision", "Owned question", "file", "readonly", [DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob])));
            job.Cancel();
            await Until(() => decision.IsCompleted);
            Assert.Equal(DecisionAction.CancelJob, (await decision).Action);
            Assert.False(vm.Dialogs.IsOpen);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static Job NewJob() => (Job)Activator.CreateInstance(typeof(Job), BindingFlags.Instance | BindingFlags.NonPublic,
        null, [new JobRequest { Kind = JobKind.Copy }, LocalizedText.Rendered("Owned decision"), "owned", Array.Empty<string>(), Array.Empty<string>()], null)!;

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition(), "Expected asynchronous state did not arrive.");
    }
}
