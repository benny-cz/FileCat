using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

public sealed class DialogFocusOwnershipTests
{
    [AvaloniaFact]
    public async Task Persistent_action_uses_one_guard_for_enter_click_closer_and_window_close()
    {
        var (window, host, fallback, dialogs) = Open();
        var viewer = new DialogCloser();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, implicitDismissals = 0;
        dialogs.OperationsRegion = fallback;
        try
        {
            var option = new CheckBox { Content = "Permission option" };
            var result = dialogs.ShowCustomAsync("Permission review", option,
                [new("Apply", "apply", IsDefault: true) { InvokeAsync = async () => { calls++; await release.Task; returned.SetResult(); } },
                 new("Close", "close", IsCancel: true)], initialFocus: option, closer: viewer,
                behavior: new DialogBehavior { ConfirmOnOptionEnter = false, KeepOperationsUsableDuringAction = true,
                    OnImplicitDismiss = () => implicitDismissals++ });
            Dispatcher.UIThread.RunJobs();
            option.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(0, calls);
            viewer.Close("apply");
            var card = Assert.Single(host.GetVisualDescendants().OfType<DialogCard>());
            var apply = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => button.Content as string == "Apply");
            Assert.False(apply.IsEnabled);
            Assert.True(dialogs.OperationsUsable);
            Assert.Equal("Close and detach", AutomationProperties.GetName(card.CloseButton));
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            viewer.Close("apply");
            option.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(1, calls);
            Assert.False(result.IsCompleted);
            dialogs.CancelAll();
            Assert.Equal("close", await result);
            Assert.False(returned.Task.IsCompleted);
            Assert.Equal(0, implicitDismissals);
            release.SetResult();
            await returned.Task;
            Assert.False(dialogs.IsOpen);
        }
        finally { release.TrySetResult(); dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Persistent_action_keeps_its_dialog_open_for_results_and_restores_header_state()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            int calls = 0;
            var close = new DialogButtonPresentation(new("Discard draft", HelpText: "Discard the current draft."));
            var result = dialogs.ShowCustomAsync("Permission review", new TextBox(),
                [new("Apply", "apply", IsDefault: true) { InvokeAsync = () => { calls++; return Task.CompletedTask; } },
                 new("Close", "close", IsCancel: true)], behavior: new DialogBehavior { ClosePresentation = close });
            Dispatcher.UIThread.RunJobs();
            var card = Assert.Single(host.GetVisualDescendants().OfType<DialogCard>());
            var apply = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => button.Content as string == "Apply");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls);
            Assert.False(result.IsCompleted);
            Assert.True(apply.IsEnabled);
            Assert.Equal("Discard draft", AutomationProperties.GetName(card.CloseButton));
            close.Update(new("Close review"));
            Assert.Equal("Close review", AutomationProperties.GetName(card.CloseButton));
            dialogs.CancelAll();
            Assert.Equal("close", await result);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    private static string ReviewText(TextBlock block) => block.Inlines is { Count: > 0 } inlines
        ? string.Concat(inlines.OfType<Run>().Select(run => run.Text))
        : block.Text ?? string.Empty;

    [AvaloniaFact]
    public async Task Long_confirmation_puts_explicit_key_points_before_copyable_full_details_and_keeps_safe_default()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            const string details = "The source can change while mounted.\n\nRecover files to a different disk.";
            var confirmation = dialogs.ConfirmReviewAsync("Recover deleted files", LocalizedText.Rendered(details),
                ["Source: sample disk", "Read only scan", "Recover to another disk"], "Scan", danger: true);
            Dispatcher.UIThread.RunJobs();
            var card = Assert.Single(host.GetVisualDescendants().OfType<DialogCard>());
            var summary = Assert.Single(card.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("reviewHighlights"));
            Assert.Contains(summary.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Key points");
            var points = summary.GetVisualDescendants().OfType<SelectableTextBlock>().Select(ReviewText).ToArray();
            Assert.Equal(["Source: sample disk", "Read only scan", "Recover to another disk"], points);
            var full = card.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(block => !summary.IsVisualAncestorOf(block)).Select(ReviewText).ToArray();
            Assert.Equal(["The source can change while mounted.", "Recover files to a different disk."], full);
            Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Full details");
            Assert.Equal("Recover deleted files content", AutomationProperties.GetName(
                Assert.Single(card.GetVisualDescendants().OfType<ScrollViewer>())));
            var cancel = Assert.Single(card.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Cancel");
            var scan = Assert.Single(card.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Scan");
            Assert.True(cancel.IsDefault);
            Assert.False(scan.IsDefault);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.False(await confirmation);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirm_initial_focus_and_Enter_follow_the_explicit_consequence(bool danger)
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            var confirmation = dialogs.ConfirmAsync("Owned confirmation", "Review these exact changes", "Continue", danger);
            Dispatcher.UIThread.RunJobs();
            var cancel = Assert.Single(host.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Cancel");
            var proceed = Assert.Single(host.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Continue");
            Assert.Equal(danger, cancel.IsDefault); Assert.Equal(!danger, proceed.IsDefault);
            Assert.True((danger ? cancel : proceed).IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(!danger, await confirmation);

            // The fallback for Enter from selectable review text must make the same safe decision.
            var fromText = dialogs.ConfirmAsync("Owned confirmation", "Review these exact changes", "Continue", danger);
            Dispatcher.UIThread.RunJobs();
            var text = Assert.Single(host.GetVisualDescendants().OfType<SelectableTextBlock>());
            text.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(!danger, await fromText);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public void Open_and_close_before_dispatch_cannot_focus_a_retired_prompt_or_steal_the_new_prompt()
    {
        var (window, host, fallback, dialogs) = Open();
        try
        {
            var first = dialogs.PromptAsync(new PromptOptions("First", "First draft"));
            dialogs.CancelAll();
            var second = dialogs.PromptAsync(new PromptOptions("Second", "Second draft") { Text = "second" });
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.IsCompletedSuccessfully);
            Assert.False(second.IsCompleted);
            var box = host.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(box.IsFocused);
            Assert.Equal("second", box.Text);
            Assert.False(fallback.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Restored_row_is_announced_only_after_the_last_modal_releases_its_focus()
    {
        using var f = new FileListFixture("b.txt");
        await f.Load();
        var content = Assert.IsAssignableFrom<Control>(f.Window.Content);
        f.Window.Content = null;
        var host = new Grid();
        f.Window.Content = new Grid { Children = { content, host } };
        f.List.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.True(f.List.IsFocused);
        var announced = new List<string>();
        var dialogs = new OverlayDialogService(host, () => f.List,
            list => announced.Add(list.DescribeFocus()));
        try
        {
            var first = dialogs.PromptAsync(new PromptOptions("First", "Name"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(f.List.IsFocused);
            dialogs.CancelAll();
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.IsCompletedSuccessfully);
            Assert.True(f.List.IsFocused);
            Assert.Single(announced);
            Assert.Contains("b.txt", announced[0]);

            var retired = dialogs.PromptAsync(new PromptOptions("Retired", "Name"));
            Dispatcher.UIThread.RunJobs();
            dialogs.CancelAll();
            var current = dialogs.PromptAsync(new PromptOptions("Current", "Name"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(retired.IsCompletedSuccessfully);
            Assert.False(current.IsCompleted);
            Assert.Single(announced);
            Assert.False(f.List.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); }
    }

    [AvaloniaFact]
    public void Closing_an_inner_prompt_returns_to_the_outer_input_and_preserves_its_caret()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            var outer = dialogs.PromptAsync(new PromptOptions("Outer", "Outer draft") { Text = "unchanged draft" });
            Dispatcher.UIThread.RunJobs();
            var outerBox = host.GetVisualDescendants().OfType<TextBox>().Single();
            outerBox.SelectionStart = outerBox.SelectionEnd = 3;
            var inner = dialogs.ShowCustomAsync("Inner", new TextBlock { Text = "Inner message" }, [new DialogButton("Close", "close", IsCancel: true)]);
            var innerLayer = host.Children.Last();
            Assert.False(host.Children.First().IsEnabled);
            innerLayer.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Close")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(inner.IsCompletedSuccessfully);
            Assert.False(outer.IsCompleted);
            Assert.True(outerBox.IsFocused);
            Assert.Equal(3, outerBox.CaretIndex);
            Assert.True(host.Children.Single().IsEnabled);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public void Closing_an_inner_prompt_cannot_restore_focus_over_a_newer_prompt()
    {
        var (window, host, fallback, dialogs) = Open();
        try
        {
            var outer = dialogs.PromptAsync(new PromptOptions("Outer", "Outer draft") { Text = "outer" });
            Dispatcher.UIThread.RunJobs();
            var outerBox = Assert.Single(host.GetVisualDescendants().OfType<TextBox>());
            Assert.True(outerBox.IsFocused);

            var inner = dialogs.ShowCustomAsync("Inner", new TextBlock { Text = "Inner message" },
                [new DialogButton("Close", "close", IsCancel: true)]);
            var innerLayer = host.Children.Last();
            innerLayer.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Close")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            // The inner restore is still queued when a newer modal becomes current.
            var newer = dialogs.PromptAsync(new PromptOptions("Newer", "Newer draft") { Text = "newer" });
            Dispatcher.UIThread.RunJobs();

            Assert.True(inner.IsCompletedSuccessfully);
            Assert.False(outer.IsCompleted);
            Assert.False(newer.IsCompleted);
            var newerBox = host.Children.Last().GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(newerBox.IsFocused);
            Assert.Equal("newer", newerBox.Text);
            Assert.False(outerBox.IsFocused);
            Assert.False(fallback.IsFocused);
            Assert.False(host.Children.First().IsEnabled);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public void Deliberate_outer_focus_after_inner_close_wins_over_queued_restoration()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            var outer = dialogs.PromptAsync(new PromptOptions("Outer", "Outer draft") { Text = "outer" });
            Dispatcher.UIThread.RunJobs();
            var outerBox = Assert.Single(host.GetVisualDescendants().OfType<TextBox>());
            var inner = dialogs.ShowCustomAsync("Inner", new TextBlock { Text = "Inner message" },
                [new DialogButton("Close", "close", IsCancel: true)]);
            var innerLayer = host.Children.Last();
            innerLayer.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Close")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var outerCancel = host.Children.Single().GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == "Cancel");
            outerCancel.Focus();
            Dispatcher.UIThread.RunJobs();

            Assert.True(inner.IsCompletedSuccessfully);
            Assert.False(outer.IsCompleted);
            Assert.True(outerCancel.IsFocused);
            Assert.False(outerBox.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public void Deliberate_focus_before_queued_initial_focus_is_preserved()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            _ = dialogs.PromptAsync(new PromptOptions("Prompt", "Draft") { Text = "leave caret alone" });
            var cancel = host.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Cancel");
            cancel.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(cancel.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaFact]
    public void Modal_reclaims_focus_left_on_invoking_command_field_before_and_after_initial_dispatch()
    {
        var (window, host, _, dialogs) = Open();
        try
        {
            var search = new TextBox { Text = "Review marked items" };
            Assert.IsType<Grid>(window.Content).Children.Insert(0, search);
            search.Focus();
            var inside = new Button { Content = "Review item" };
            _ = dialogs.ShowCustomAsync("Review marked items", inside,
                [new DialogButton("Close", true, IsCancel: true)], inside);

            // A popup or accessibility bridge can report focus on the command
            // field again while the modal's initial-focus dispatch is queued.
            search.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(inside.IsFocused);
            Assert.False(search.IsFocused);

            // A later background focus event must not strand keyboard input
            // behind the modal either.
            search.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(inside.IsFocused);
            Assert.False(search.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_disabled_or_removed_return_target_uses_the_current_fallback(bool disable)
    {
        var (window, host, fallback, dialogs) = Open();
        try
        {
            var layout = Assert.IsType<Grid>(window.Content);
            var original = new TextBox { Text = "original" };
            layout.Children.Insert(0, original); original.Focus();
            _ = dialogs.PromptAsync(new PromptOptions("Prompt", "Draft"));
            Dispatcher.UIThread.RunJobs();
            if (disable) original.IsEnabled = false; else layout.Children.Remove(original);
            dialogs.CancelAll(); Dispatcher.UIThread.RunJobs();
            Assert.True(fallback.IsFocused);
            Assert.False(original.IsFocused);
        }
        finally { dialogs.CancelAll(); Dispatcher.UIThread.RunJobs(); window.Close(); }
    }

    private static (Window, Grid, TextBox, OverlayDialogService) Open()
    {
        var fallback = new TextBox { Text = "fallback" };
        var host = new Grid();
        var layout = new Grid { Children = { fallback, host } };
        var window = new Window { Content = layout, Width = 900, Height = 650 };
        window.Show(); fallback.Focus();
        return (window, host, fallback, new OverlayDialogService(host, () => fallback));
    }
}
