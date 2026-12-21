using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;

namespace FileCat.App.Views;

public partial class OperationsView
{
    private (Button Button, Key Key)? _decisionActivation;

    private void WireKeyboard()
    {
        foreach (var list in new[] { HistoryList, IssueList, InterruptedChoices, ReviewedReports })
        {
            list.AddHandler(GotFocusEvent, (_, e) =>
            {
                if (ReferenceEquals(list, HistoryList) && e.NavigationMethod == NavigationMethod.Unspecified ||
                    e.Source is not Visual source) return;
                var row = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
                if (row is not null && list.IsVisualAncestorOf(row) && row.DataContext is { } item && list.Items.Contains(item))
                    list.SelectedItem = item;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Visual visual && DetailsDrawer.IsVisualAncestorOf(visual) && Center is { } center)
                center.HoldHistorySelection = true;
            if (e.Source is Control control && e.NavigationMethod != NavigationMethod.Pointer)
                control.BringIntoView();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        DetailsScroll.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Source is not Visual source ||
                source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() is not null) return;
            double? top = e.Key switch
            {
                Key.PageUp => DetailsScroll.Offset.Y - DetailsScroll.Viewport.Height,
                Key.PageDown => DetailsScroll.Offset.Y + DetailsScroll.Viewport.Height,
                Key.Up when ReferenceEquals(source, DetailsScroll) => DetailsScroll.Offset.Y - 24,
                Key.Down when ReferenceEquals(source, DetailsScroll) => DetailsScroll.Offset.Y + 24,
                Key.Home when ReferenceEquals(source, DetailsScroll) => 0,
                Key.End when ReferenceEquals(source, DetailsScroll) => DetailsScroll.Extent.Height,
                _ => null,
            };
            if (top is not { } offset) return;
            DetailsScroll.Offset = DetailsScroll.Offset.WithY(Math.Clamp(offset, 0,
                Math.Max(0, DetailsScroll.Extent.Height - DetailsScroll.Viewport.Height)));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    internal bool FocusCompactForKeyboard()
    {
        _decisionReturnPanel = null;
        return CompactStrip.IsEffectivelyVisible &&
            (CanFocusAction(StripReviewDecision) ? StripReviewDecision.Focus(NavigationMethod.Tab) :
                CompactStrip.GetVisualDescendants().OfType<Button>().FirstOrDefault(CanFocusAction)?.Focus(NavigationMethod.Tab) == true);
    }

    // The panel whose keyboard went to the strip's Review decision… on its own operation's behalf.
    private WeakReference<Control>? _decisionReturnPanel;

    /// <summary>
    /// Gives the keyboard to the strip's Review decision… for <paramref name="job"/>, which the user started from
    /// <paramref name="panel"/> and is still waiting for. After the review, the keyboard returns to that panel unless
    /// the same operation waits again.
    /// </summary>
    internal bool FocusDecisionFromPanel(Job job, Control panel)
    {
        if (!CompactStrip.IsEffectivelyVisible || !CanFocusAction(StripReviewDecision) ||
            JobOf(StripReviewDecision) is not { NeedsDecision: true } waiting || !ReferenceEquals(waiting.Job, job) ||
            !StripReviewDecision.Focus(NavigationMethod.Tab)) return false;
        _decisionReturnPanel = new(panel);
        return true;
    }

    private Func<IInputElement?>? CapturePanelDecisionReturn(IInputElement? origin)
    {
        if (!ReferenceEquals(origin, StripReviewDecision) || _decisionReturnPanel is not { } weak || !weak.TryGetTarget(out var panel)) return null;
        return () =>
        {
            if (CanFocusAction(StripReviewDecision) && JobOf(StripReviewDecision) is { NeedsDecision: true }) return StripReviewDecision;
            _decisionReturnPanel = null;
            return CanFocusAction(panel) ? panel : null;
        };
    }

    private static bool CanFocusAction(Control control) => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
        TopLevel.GetTopLevel(control) is not null;

    // Let the focused Avalonia button handle its first press (or Space release). A repeat must not reach the new dialog.
    internal bool GuardDecisionKeyDown(KeyEventArgs e, IInputElement? focused)
    {
        if (_decisionActivation is { } active && e.Key == active.Key) return true;
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space && focused is Button button &&
            (ReferenceEquals(button, StripReviewDecision) || ReferenceEquals(button, DetailsReviewDecision)))
            _decisionActivation = (button, e.Key);
        return false;
    }

    internal bool GuardDecisionKeyUp(KeyEventArgs e, IInputElement? focused)
    {
        if (_decisionActivation is not { } active || active.Key != e.Key) return false;
        _decisionActivation = null;
        return !ReferenceEquals(active.Button, focused);
    }

    internal Func<IInputElement?>? CaptureReturnFocus(IInputElement? origin, bool preferHistoryRow = false)
    {
        if (CapturePanelDecisionReturn(origin) is { } toPanel) return toPanel;
        if (origin is not Control control || !ContainsFocus(control) || Center is not { } center) return null;
        var row = control as ListBoxItem ?? control.FindAncestorOfType<ListBoxItem>();
        object? binding = control.DataContext;
        object? identity = row?.DataContext ?? (control as Button)?.Tag ?? binding;
        if (identity is not (JobViewModel or JobIssue or InterruptedJobViewModel or RecoveryReviewRecord)) identity = center.Selected;
        var jobAtOpen = center.Selected;
        int historyIndex = Math.Max(0, HistoryList.SelectedIndex);
        int recoveryIndex = Math.Max(0, InterruptedChoices.SelectedIndex);
        int reportIndex = Math.Max(0, ReviewedReports.SelectedIndex);
        int issueIndex = Math.Max(0, IssueList.SelectedIndex);
        return () =>
        {
            if (!ReferenceEquals(Center, center)) return null;
            if (!preferHistoryRow && CanFocusAction(control) && ReferenceEquals(binding, control.DataContext) &&
                (row is null || ReferenceEquals(row.DataContext, identity))) return control;
            if (identity is InterruptedJobViewModel interrupted && center.Interrupted.Count > 0)
            {
                center.SelectedInterrupted = center.Interrupted.FirstOrDefault(item => item.Job.JournalPath == interrupted.Job.JournalPath) ??
                    center.Interrupted[Math.Min(recoveryIndex, center.Interrupted.Count - 1)];
                return InterruptedChoices;
            }
            if (identity is RecoveryReviewRecord reviewed && center.ReviewedRecovery.Count > 0)
            {
                center.SelectedReviewedRecovery = center.ReviewedRecovery.FirstOrDefault(item => OperationCenterViewModel.SameReview(item, reviewed)) ??
                    center.ReviewedRecovery[Math.Min(reportIndex, center.ReviewedRecovery.Count - 1)];
                return ReviewedReports;
            }
            if (center.Jobs.Count == 0) return null;
            var job = (identity as JobViewModel ?? jobAtOpen)?.Job;
            center.IsOpen = true;
            center.Selected = center.Jobs.FirstOrDefault(item => ReferenceEquals(item.Job, job)) ??
                center.Jobs[Math.Min(historyIndex, center.Jobs.Count - 1)];
            if (identity is JobIssue issue && ReferenceEquals(center.Selected.Job, job) && center.SelectedIssues.Count > 0)
            {
                center.SelectedIssue = center.SelectedIssues.FirstOrDefault(current => ReferenceEquals(current, issue)) ??
                    center.SelectedIssues[Math.Min(issueIndex, center.SelectedIssues.Count - 1)];
                return IssueList;
            }
            return HistoryList;
        };
    }

    private void RestoreRetiredAction(object? sender, Func<IInputElement?>? returnFocus)
    {
        if (sender is not Control control || returnFocus is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            var current = _drawerOwner?.FocusManager?.GetFocusedElement();
            // Hiding the invoked button can move focus to the window itself. That is not a new
            // user choice: return to the same job's row. Respect a different, usable control
            // if the user moved focus before this deferred callback ran.
            if (Main?.Dialogs.IsOpen == true ||
                (current is Control active && !ReferenceEquals(active, control) && active is not TopLevel &&
                 active.Focusable && CanFocusAction(active))) return;
            if (returnFocus() is Control target) ListKeys.Focus(target);
        }, DispatcherPriority.Loaded);
    }
}
