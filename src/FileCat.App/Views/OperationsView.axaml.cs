using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.App.Messages;

namespace FileCat.App.Views;

public partial class OperationsView : UserControl
{
    private const double MinimumDrawerHeight = 140;
    private bool _historyReviewOpen;
    private Window? _drawerOwner;
    private Grid? _workspaceHost;
    private double _preferredDrawerHeight = 300;
    private bool _userSizedDrawer;
    private bool _heightRefreshQueued;
    private OperationCenterViewModel? _observedCenter;
    private JobViewModel? _observedSelected;
    private double _nonDrawerHeight = 150;
    private bool _drawerHeightChanged;
    private IPointer? _resizePointer;
    private double _resizeStartY;
    private double _resizeStartHeight;

    public OperationsView()
    {
        InitializeComponent();
        WireKeyboard();
        AutomationProperties.SetHelpText(DrawerResizeHandle, MainWindowMsg.ResizeDrawerHelp());
        AutomationProperties.SetHelpText(HistoryBoundary, MainWindowMsg.HistoryBoundaryHelp());
        AutomationProperties.SetHelpText(DetailsScroll, MainWindowMsg.DetailsHelp());
        AutomationProperties.SetHelpText(ReviewedReports, MainWindowMsg.ReviewedReportsHelp());
        DescribeSpeedHistory(expanded: false);
        ShowKeys();
        AttachedToVisualTree += (_, _) => ShowKeys();
        ReviewedReports.AddHandler(KeyDownEvent, OnReviewedRecoveryKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => ObserveCenter(Center);
        // While the selected recovery action can be stopped, Stop is kept in view when the recovery area's content or size
        // changes: the action starting, a status line wrapping, the window settling around the drawer.
        RecoveryScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty)
            { RevealStop(null); RevealRecoveryAction(); }
        };
        DetailsDrawer.PropertyChanged += (_, e) =>
        {
            if (e.Property != Visual.IsVisibleProperty || !DetailsDrawer.IsVisible) return;
            // Wait until the reopened drawer has measured its list before revealing the selected job.
            Dispatcher.UIThread.Post(() =>
            {
                if (Center is { IsOpen: true, Selected: not null } && HistoryList.SelectedIndex >= 0)
                    HistoryList.ScrollIntoView(HistoryList.SelectedIndex);
            }, DispatcherPriority.Loaded);
        };
        DrawerResizeHandle.PointerPressed += (_, e) =>
        {
            if (_drawerOwner is null || !e.GetCurrentPoint(DrawerResizeHandle).Properties.IsLeftButtonPressed) return;
            _resizePointer = e.Pointer;
            _resizeStartY = e.GetPosition(_drawerOwner).Y;
            _resizeStartHeight = DetailsDrawer.Height;
            e.Pointer.Capture(DrawerResizeHandle);
            e.Handled = true;
        };
        DrawerResizeHandle.PointerMoved += (_, e) =>
        {
            if (!ReferenceEquals(_resizePointer, e.Pointer) || _drawerOwner is null) return;
            SetDrawerHeight(_resizeStartHeight + _resizeStartY - e.GetPosition(_drawerOwner).Y, userChoice: true);
            e.Handled = true;
        };
        DrawerResizeHandle.PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(_resizePointer, e.Pointer)) return;
            _resizePointer = null;
            e.Pointer.Capture(null);
            SaveDrawerHeight();
            e.Handled = true;
        };
        DrawerResizeHandle.PointerCaptureLost += (_, _) =>
        {
            _resizePointer = null;
            SaveDrawerHeight();
        };
        DrawerResizeHandle.KeyDown += (_, e) =>
        {
            // A smaller window may clamp the displayed drawer below the saved
            // preference. Relative keys must start from what the user sees.
            double displayedHeight = DetailsDrawer.Height;
            double? next = e.Key switch
            {
                Key.Up => displayedHeight + 16,
                Key.Down => displayedHeight - 16,
                Key.PageUp => displayedHeight + 64,
                Key.PageDown => displayedHeight - 64,
                Key.Home => 0,
                Key.End => double.MaxValue,
                _ => null,
            };
            if (next is null) return;
            SetDrawerHeight(next.Value, userChoice: true);
            e.Handled = true;
        };
        DrawerResizeHandle.KeyUp += (_, _) => SaveDrawerHeight();
        DrawerResizeHandle.LostFocus += (_, _) => SaveDrawerHeight();
        AttachedToVisualTree += (_, _) =>
        {
            _drawerOwner = TopLevel.GetTopLevel(this) as Window;
            if (_drawerOwner is null) return;
            _drawerOwner.SizeChanged += OnOwnerSizeChanged;
            // l10n: technical (the name of a control)
            _workspaceHost = (_drawerOwner as MainWindow)?.FindControl<Grid>("WorkspaceHost");
            if (_workspaceHost is not null) _workspaceHost.SizeChanged += OnOwnerSizeChanged;
            double saved = Main?.Services.Settings.OperationsDrawerHeight ?? 300;
            _preferredDrawerHeight = double.IsFinite(saved) ? Math.Clamp(saved, MinimumDrawerHeight, 720) : 300;
            // The existing 300-DIP default means no explicit resize preference. A stored
            // nondefault height remains the user's choice and is never auto-shrunk.
            _userSizedDrawer = Math.Abs(_preferredDrawerHeight - 300) >= .5;
            ObserveCenter(Center);
            RefreshDrawerHeight();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _resizePointer?.Capture(null);
            _resizePointer = null;
            if (_workspaceHost is not null) _workspaceHost.SizeChanged -= OnOwnerSizeChanged;
            _workspaceHost = null;
            if (_drawerOwner is not null) _drawerOwner.SizeChanged -= OnOwnerSizeChanged;
            _drawerOwner = null;
            ObserveCenter(null);
        };
    }

    private void ObserveCenter(OperationCenterViewModel? center)
    {
        if (ReferenceEquals(_observedCenter, center)) return;
        if (_observedCenter is { } old)
        {
            old.PropertyChanged -= OnCenterChanged;
            old.Jobs.CollectionChanged -= OnDrawerCollectionChanged;
            old.SelectedIssues.CollectionChanged -= OnDrawerCollectionChanged;
            old.Interrupted.CollectionChanged -= OnDrawerCollectionChanged;
            old.ReviewedRecovery.CollectionChanged -= OnDrawerCollectionChanged;
        }
        ObserveSelected(null);
        _observedCenter = center;
        if (center is not null)
        {
            center.PropertyChanged += OnCenterChanged;
            center.Jobs.CollectionChanged += OnDrawerCollectionChanged;
            center.SelectedIssues.CollectionChanged += OnDrawerCollectionChanged;
            center.Interrupted.CollectionChanged += OnDrawerCollectionChanged;
            center.ReviewedRecovery.CollectionChanged += OnDrawerCollectionChanged;
            ObserveSelected(center.Selected);
        }
        QueueDrawerHeightRefresh();
    }

    private void ObserveSelected(JobViewModel? selected)
    {
        if (ReferenceEquals(_observedSelected, selected)) return;
        if (_observedSelected is not null) _observedSelected.PropertyChanged -= OnSelectedChanged;
        _observedSelected = selected;
        if (selected is not null) selected.PropertyChanged += OnSelectedChanged;
    }

    private void OnCenterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OperationCenterViewModel.Selected))
            ObserveSelected(Center?.Selected);
        if (e.PropertyName is nameof(OperationCenterViewModel.Selected) or nameof(OperationCenterViewModel.IsOpen)
            or nameof(OperationCenterViewModel.HasInterrupted) or nameof(OperationCenterViewModel.HasReviewedRecovery)
            or nameof(OperationCenterViewModel.SelectedInterrupted) or nameof(OperationCenterViewModel.CanStopStorageHistory)
            or nameof(OperationCenterViewModel.StorageAccountingStatus))
            QueueDrawerHeightRefresh();
    }

    private void OnSelectedChanged(object? sender, PropertyChangedEventArgs e) => QueueDrawerHeightRefresh();

    private void OnDrawerCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueDrawerHeightRefresh();

    private void QueueDrawerHeightRefresh()
    {
        if (_heightRefreshQueued || _drawerOwner is null) return;
        _heightRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _heightRefreshQueued = false;
            RefreshDrawerHeight();
            Dispatcher.UIThread.Post(RevealRecoveryAction, DispatcherPriority.Loaded);
        }, DispatcherPriority.Background);
    }

    private void OnOwnerSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(RefreshDrawerHeight, DispatcherPriority.Background);
    }

    private double MaximumDrawerHeight()
    {
        if (_drawerOwner is not { ClientSize.Height: > 0 } window) return 720;
        // Remember the surrounding chrome while the workspace still has measurable space. After a
        // sudden window shrink the workspace can momentarily measure zero; its current height then
        // cannot be used to recover the available drawer height.
        if (DetailsDrawer.IsVisible && (window as MainWindow)?.WorkspaceViewport is { Height: > 0 } workspace)
            _nonDrawerHeight = Math.Clamp(window.ClientSize.Height - DetailsDrawer.Bounds.Height - workspace.Height,
                0, window.ClientSize.Height);
        return Math.Clamp(window.ClientSize.Height - _nonDrawerHeight - 100, MinimumDrawerHeight, 720);
    }

    private void RefreshDrawerHeight()
    {
        if (_drawerOwner is null) return;
        double requested = _userSizedDrawer ? _preferredDrawerHeight : ContentFitDrawerHeight();
        ApplyDrawerHeight(Math.Clamp(requested, MinimumDrawerHeight, MaximumDrawerHeight()));
    }

    private double ContentFitDrawerHeight()
    {
        if (Center is not { IsOpen: true } center) return _preferredDrawerHeight;
        // The list and selected report share the same row. Size for whichever side needs
        // more room, but keep both list and issue detail scrollable once they grow long.
        double heading = HistoryHeading.Bounds.Height > 0 ? HistoryHeading.Bounds.Height : 32;
        double row = HistoryList.ContainerFromIndex(0)?.Bounds.Height ?? 0;
        row = Math.Max(44, row);
        // Three history rows are enough to scan recent work without letting a long
        // session take over the workspace; the ListBox scrolls to older entries.
        double history = heading + (center.Jobs.Count == 0 ? 34 : Math.Min(center.Jobs.Count, 3) * row);
        double details = center.Selected is null ? 0 : SelectedDetails.Children
            .Where(child => DockPanel.GetDock(child) == Dock.Top && child.IsVisible)
            .Sum(child => child.Bounds.Height) + Math.Min(center.SelectedIssues.Count, 4) * 48;
        double recovery = center.HasInterrupted || center.HasReviewedRecovery ?
            Math.Max(300, RecoveryScroll.Bounds.Height + Math.Max(history, details) + 8) : 0;
        // History, recovery and details all scroll. Keep the ordinary automatic drawer
        // compact; an expanded speed graph gets enough room to become visible at once.
        double requested = Math.Max(recovery, Math.Max(history, details) + 12);
        return SpeedHistoryGraph.IsEffectivelyVisible ? requested : Math.Min(324, requested);
    }

    private void ApplyDrawerHeight(double height)
    {
        DetailsDrawer.Height = height;
        // With no history to scan, give archive review/reports the space otherwise spent on an empty list.
        // Other recovery/history combinations retain their compact allocation.
        RecoveryScroll.MaxHeight = Center is { Jobs.Count: 0 } center &&
            (center.SelectedInterrupted?.CanReviewArchiveCleanup == true || center.HasReviewedRecovery)
            ? Math.Clamp(height - 60, 35, 400) : Math.Clamp(height * .25, 35, 180);
    }

    private void SetDrawerHeight(double requested, bool userChoice)
    {
        double next = Math.Clamp(requested, MinimumDrawerHeight, MaximumDrawerHeight());
        ApplyDrawerHeight(next);
        if (userChoice) _userSizedDrawer = true;
        if (!userChoice || Math.Abs(next - _preferredDrawerHeight) < .5) return;
        _preferredDrawerHeight = next;
        _drawerHeightChanged = true;
    }

    private void SaveDrawerHeight()
    {
        if (!_drawerHeightChanged || Main is not { } main) return;
        _drawerHeightChanged = false;
        main.Services.Settings.OperationsDrawerHeight = _preferredDrawerHeight;
        main.Services.SaveSettings();
    }

    private void OnFitDrawerHeight(object? sender, RoutedEventArgs e)
    {
        _userSizedDrawer = false;
        _preferredDrawerHeight = 300;
        _drawerHeightChanged = false;
        if (Main is { } main)
        {
            main.Services.Settings.OperationsDrawerHeight = 300;
            main.Services.SaveSettings();
        }
        QueueDrawerHeightRefresh();
    }

    /// <summary>The button that opens this pane names its key; shown again when a person changed the keys.</summary>
    internal void ShowKeys() =>
        DetailsButton.Content = Main?.Services.Keymap.GetGestureText(CommandIds.Operations) is not null
            ? MainWindowMsg.OperationDetailsKey() : MainWindowMsg.OperationDetails;

    private void DescribeSpeedHistory(bool expanded)
    {
        SpeedHistoryDisclosure.Content = (expanded ? "▾ " : "▸ ") + MainWindowMsg.SpeedHistory;
        AutomationProperties.SetName(SpeedHistoryDisclosure,
            expanded ? MainWindowMsg.HideSpeedHistoryName : MainWindowMsg.ShowSpeedHistoryName);
    }

    private void OnToggleSpeedHistory(object? sender, RoutedEventArgs e)
    {
        bool expanded = !SpeedHistoryGraph.IsVisible;
        SpeedHistoryGraph.IsVisible = expanded;
        DescribeSpeedHistory(expanded);
        QueueDrawerHeightRefresh();
        if (expanded)
            Dispatcher.UIThread.Post(() =>
            {
                if (SpeedHistoryGraph.IsVisible) SpeedHistoryGraph.BringIntoView();
            }, DispatcherPriority.Background);
    }

    private OperationCenterViewModel? Center => DataContext as OperationCenterViewModel;

    /// <summary>Whether keyboard focus is on a control of Operations (the strip or the open drawer).</summary>
    internal bool ContainsFocus(object? focused) => focused is Visual visual && (ReferenceEquals(visual, this) || this.IsVisualAncestorOf(visual));

    /// <summary>
    /// Ctrl+J focuses a waiting decision, the selected pending storage review, or the operations history.
    /// Opening a specific blocker skips the pending history so the blocker remains selected.
    /// </summary>
    internal bool FocusForKeyboard(bool prioritizeStorageReview = true)
    {
        _decisionReturnPanel = null; // the user chose Operations: a review opened from here returns here
        if (Center is not { } center) return false;
        if (center.Jobs.FirstOrDefault(job => job.NeedsDecision) is { } waiting)
        {
            center.Selected = waiting;
            UpdateLayout();
            if (DetailsReviewDecision is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } review && review.Focus(NavigationMethod.Tab))
                return true;
        }
        if (prioritizeStorageReview && center.SelectedInterrupted is { IsStorage: true, IsActionBusy: false } storage &&
            FindStorageReviewButton(storage) is { IsEffectivelyEnabled: true } reviewStorage &&
            reviewStorage.Focus(NavigationMethod.Tab))
        {
            reviewStorage.BringIntoView();
            return true;
        }
        if (HistoryList is { IsEffectivelyVisible: true, ItemCount: > 0 } list && Controls.ListKeys.Focus(list)) return true;
        // No operations yet: the history list itself, whose description says so, not the first focusable part of the
        // view (the drawer's resize grip, of which Orca said only its instructions; RC test, 18 December 2026).
        if (HistoryList is { IsEffectivelyVisible: true, ItemCount: 0 } empty && empty.Focus(NavigationMethod.Tab)) return true;
        return this.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(element => element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled) is { } first &&
            first.Focus(NavigationMethod.Tab);
    }

    private MainViewModel? Main => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;

    private static JobViewModel? JobOf(object? sender) => (sender as Control)?.DataContext as JobViewModel;

    private void OnPause(object? sender, RoutedEventArgs e)
    {
        var restore = CaptureReturnFocus(sender as Control);
        var job = JobOf(sender);
        job?.Job.Pause();
        job?.Refresh();
        RestoreRetiredAction(sender, restore);
    }

    private void OnResume(object? sender, RoutedEventArgs e)
    {
        var restore = CaptureReturnFocus(sender as Control);
        var job = JobOf(sender);
        job?.Job.Resume();
        job?.Refresh();
        Center?.Manager.Schedule();
        RestoreRetiredAction(sender, restore);
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        // A running job remains "Stopping" until its worker retires. Move focus to its row
        // now, before the still-visible Cancel button disappears on the later state change.
        var restore = CaptureReturnFocus(sender as Control, preferHistoryRow: true);
        var job = JobOf(sender);
        job?.Job.Cancel();
        job?.Refresh();
        RestoreRetiredAction(sender, restore);
    }

    private static SyncGroup? SyncGroupOf(object? sender) => ((sender as Button)?.Tag as SyncGroupViewModel)?.Group;

    private void OnStopSyncGroup(object? sender, RoutedEventArgs e)
    {
        if (SyncGroupOf(sender) is not { } group) return;
        group.Stop();
        Main?.Notify(MainWindowMsg.SyncStoppingText);
    }

    private void OnSkipSyncRemovals(object? sender, RoutedEventArgs e)
    {
        if (SyncGroupOf(sender)?.SkipRemovals() == true)
            Main?.Notify(MainWindowMsg.RemovalsSkippedText);
    }

    private void OnListSyncRemovals(object? sender, RoutedEventArgs e)
    {
        if (SyncGroupOf(sender) is not { } group || Main is not { } main) return;
        new ReportWindow(MainWindowMsg.PendingRemovalsTitleText, group.Target, ct => Task.Run(() => PendingRemovalsText(group, ct), ct),
            main.Services.Jobs).Show();
    }

    /// <summary>Everything that waits for a decision, with whole paths. The report has no title line, so its language stands first.</summary>
    [DisplayText]
    internal static string PendingRemovalsText(SyncGroup group, CancellationToken ct)
    {
        var report = new System.Text.StringBuilder();
        if (Fmt.LanguageLine() is { } language) report.AppendLine(language);
        report.AppendLine(MainWindowMsg.PendingPlanText(group.ReviewedPlan));
        report.AppendLine(MainWindowMsg.PendingSourceText(PathValue.Shown(group.Source)));
        report.AppendLine(MainWindowMsg.PendingTargetText(PathValue.Shown(group.Target)));
        report.AppendLine(MainWindowMsg.PendingPathCount(group.PendingRemovalPaths.Count));
        report.AppendLine(MainWindowMsg.PendingPathsRule);
        report.AppendLine();
        foreach (string path in group.PendingRemovalPaths)
        {
            ct.ThrowIfCancellationRequested();
            report.AppendLine(Formatters.SafeName(path));
        }
        return report.ToString();
    }

    private async void OnReviewSyncRemovals(object? sender, RoutedEventArgs e)
    {
        if (SyncGroupOf(sender) is not { PendingRemovalReview: true } group || Main is not { } main) return;
        if (main.Dialogs.IsOpen)
        {
            main.Notify(MainWindowMsg.FinishDialogForRemovalsText);
            return;
        }
        var steps = Fmt.Bullets(group.Steps.Select(job => MainWindowMsg.SyncStepRowText(job.TitleText, job.State.Describe(), job.SummaryText)));
        int more = group.PendingRemovalPaths.Count - 8;
        LocalizedText?[] paths = [MainWindowMsg.RemovalPathsHeadingText(group.PendingRemovalPaths.Count),
            .. group.PendingRemovalPaths.Take(8).Select(DialogText.ShownPath), more > 0 ? MainWindowMsg.MoreRemovalsText(more) : null];
        bool permanent = group.Steps.Any(job => job.Kind == JobKind.Delete);
        bool approved = await main.Dialogs.ConfirmAsync(MainWindowMsg.RemovalsTitle, DialogText.Paragraphs(
                Fmt.Lines(MainWindowMsg.PendingSourceText(PathValue.Shown(group.Source)), MainWindowMsg.PendingTargetText(PathValue.Shown(group.Target)),
                    MainWindowMsg.PendingPlanText(group.ReviewedPlan)),
                MainWindowMsg.RemovalsQuestionText, Fmt.Lines(paths), steps),
            MainWindowMsg.RunRemovals, danger: permanent);
        if (approved && !group.ContinueRemovals())
            main.Notify(MainWindowMsg.RemovalsGoneText);
    }

    private async void OnReviewDecision(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } j && Main is { } main) await main.ReviewDecisionAsync(j.Job);
    }

    private async void OnUndo(object? sender, RoutedEventArgs e)
    {
        // The button undoes the job on its own row, never whichever operation happens to be newest.
        if (JobOf(sender) is { } j && Main is { } main) await main.UndoJobAsync(j.Job);
    }

    private void OnShowUndoReport(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } j && Main is { } main) main.ShowUndoResults(j.Job);
    }

    private async void OnShowUndoAffected(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } j && Main is { } main) await main.ShowUndoAffectedAsync(j.Job);
    }

    private async void OnRetryElevated(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } j && Main is { } main) await main.RetryElevatedAsync(j.Job);
    }

    private async void OnOpenArchive(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } j && Main is { } main) await main.OpenCreatedArchiveAsync(j.Job);
    }

    private async void OnShowResults(object? sender, RoutedEventArgs e)
    {
        // The results of the check on this row (and of the check started with it), as they opened when it ended.
        if (JobOf(sender) is { } j && Main is { } main) await main.ShowVerificationResultsAsync(j.Job);
    }

    private async void OnIssueDetails(object? sender, RoutedEventArgs e)
    {
        if (Center?.Selected is { } selected && Center.SelectedIssue is { } issue && Main is { } main)
            await OperationIssueDialog.ShowAsync(main, selected.Job, issue);
    }

    private void OnOpenReport(object? sender, RoutedEventArgs e)
    {
        if (Center?.Selected?.Job is not { } job || Main is not { } main) return;
        var snapshot = OperationReport.Capture(job);
        var report = new ReportWindow(MainWindowMsg.ReportTitleText, job.Title, ct => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return OperationReport.ForClipboard(snapshot) ?? MainWindowMsg.ReportTooLong;
        }, ct), main.Services.Jobs);
        if (job.Kind == FileCat.Core.Jobs.JobKind.StorageTransform && snapshot.Storage?.DurablePrefix is { } prefix)
        {
            report.ConfigureStorageCalls(() =>
            {
                main.ShowStorageCallEvidence(job, prefix, !snapshot.State.IsFinished()); return Task.CompletedTask;
            });
            report.ConfigureStorageCallExport(ct => main.SaveStorageCallsAsync(
                FileCat.Core.Jobs.StorageJournalPolicy.FileName(job.CreatedUtc, job.Id), prefix, ct));
        }
        report.Show();
    }

    private async void OnCopyReport(object? sender, RoutedEventArgs e)
    {
        if (Center?.Selected?.Job is not { } job || Main is not { } main) return;
        try
        {
            var snapshot = OperationReport.Capture(job);
            string? report = await Task.Run(() => OperationReport.ForClipboard(snapshot));
            if (report is null)
            {
                main.Notify(MainWindowMsg.ReportTooLongToCopyText, true);
                return;
            }
            if (main.View.Clipboard is not { } clipboard)
            {
                main.Notify(MainWindowMsg.NoClipboardText, true);
                return;
            }
            await TextClipboard.SetTextAsync(clipboard, report);
            main.Notify(MainWindowMsg.ReportCopiedText(job.TitleText, snapshot.Issues.Retained));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            main.Notify(MainWindowMsg.ReportNotCopiedText(ErrorText.ForPeople(ex)), true);
        }
    }

    private async void OnSaveReport(object? sender, RoutedEventArgs e)
    {
        if (Center?.Selected?.Job is not { } job || Main is not { } main || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = MainWindowMsg.SaveReportTitle,
                SuggestedFileName = MainWindowMsg.ReportFileName(job.ShortId, ".txt"),
                DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType(FileListMsg.TextFiles) { Patterns = ["*.txt"] }],
            });
            if (picked is null) return;
            if (picked.TryGetLocalPath() is not { } path)
            {
                main.Notify(MainWindowMsg.ChooseLocalFileText, true);
                return;
            }
            var snapshot = OperationReport.Capture(job);
            var warning = await Task.Run(() => OperationReport.SaveAtomic(path, snapshot,
                CancellationToken.None, main.Services.Jobs));
            main.Notify(warning ?? MainWindowMsg.ReportSavedText(job.TitleText, PathValue.Local(path)), warning is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   NotSupportedException or ObjectDisposedException)
        {
            main.Notify(MainWindowMsg.ReportNotSavedText(ErrorText.ForPeople(ex)), true);
        }
    }

    private void OnToggleDetails(object? sender, RoutedEventArgs e)
    {
        if (Center is { } c) c.IsOpen = !c.IsOpen;
    }

    private async void OnClearFinished(object? sender, RoutedEventArgs e)
    {
        if (_historyReviewOpen || Center is not { } center || Main is not { } main) return;
        var review = new OperationHistoryRetirement(center.Jobs.Select(j => j.Job));
        if (review.Jobs.Count == 0) return;
        if (review.NeedsConfirmation && main.Dialogs.IsOpen)
        {
            main.Notify(MainWindowMsg.FinishDialogForClearingText);
            return;
        }
        _historyReviewOpen = true;
        try
        {
            if (await review.ConfirmAsync(main, MainWindowMsg.ClearFinishedTitle)) center.RemoveFinished(review.Jobs);
        }
        finally { _historyReviewOpen = false; }
    }

    private async void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (_historyReviewOpen || JobOf(sender) is not { } row || Center is not { } center || Main is not { } main) return;
        var review = new OperationHistoryRetirement([row.Job]);
        if (review.Jobs.Count == 0) return;
        if (review.NeedsConfirmation && main.Dialogs.IsOpen)
        {
            main.Notify(MainWindowMsg.FinishDialogForRemovingText);
            return;
        }
        _historyReviewOpen = true;
        try
        {
            if (await review.ConfirmAsync(main, MainWindowMsg.RemoveRowTitle)) center.RemoveFinished(review.Jobs);
        }
        finally { _historyReviewOpen = false; }
    }

    private void OnMoveUp(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is not { } j || Center is not { } center) return;
        if (center.Manager.MoveInQueue(j.Job, -1))
            Main?.Notify(MainWindowMsg.MovedInQueueText(j.Job.TitleText));
        else
            center.UpdateSummary(); // The job may have started between drawing the button and clicking it.
    }

    private async void OnLimit(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is not { CanLimitSpeed: true } j || Main is not { } main) return;
        string initial = RateLimitInput.Format(j.Job.RateLimit);
        string? ValidateRate(string text) => text == initial ? null
            : RateLimitInput.TryParse(text, out _, out var error) ? null : error;
        var r = await main.Dialogs.PromptAsync(new PromptOptions(MainWindowMsg.LimitTitle, MainWindowMsg.LimitPrompt)
        {
            Text = initial,
            Validate = ValidateRate,
        });
        if (r is null) return;
        if (j.Job.State.IsFinished())
        {
            main.Notify(MainWindowMsg.LimitTooLateText);
            return;
        }
        // A formatted MB/s decimal cannot represent every possible integer byte rate exactly.
        if (r.Text == initial) return;
        if (RateLimitInput.TryParse(r.Text, out var rate, out _)) j.Job.RateLimit = rate;
    }

    private async void OnCleanupInterrupted(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not InterruptedJobViewModel item || Main is not { } main || Center is not { } c) return;
        if (!await main.CleanupInterruptedAsync(item.Job)) return;
        c.Interrupted.Remove(item);
        c.UpdateSummary();
    }

    private void OnStopInterruptedReview(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is InterruptedJobViewModel item && Main is { } main)
            main.StopInterruptedReview(item.Job);
    }

    private void OnRunAgainInterrupted(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not InterruptedJobViewModel item || Main is not { } main || Center is not { } c) return;
        // Release the native button/AT action before any source or journal probe.
        // Some accessibility backends serialize queries behind an active action;
        // posting the review lets them observe its busy state and Stop control.
        Dispatcher.UIThread.Post(async () =>
        {
            var review = main.RunInterruptedAgainAsync(item.Job);
            RevealRecoveryReview(item);
            if (!await review) return;
            c.Interrupted.Remove(item);
            c.UpdateSummary();
        }, DispatcherPriority.Background);
    }

    internal void RevealRecoveryReview(InterruptedJobViewModel item)
    {
        // The bounded recovery viewport can hide the action row at a high
        // display scale. Reveal the current Stop control immediately when the
        // caller has already measured the busy row, then repeat after layout
        // settles for the production path that starts the review and reveals
        // it in the same dispatcher turn. This does not change the user's
        // saved drawer size.
        RevealStop(item);
        Dispatcher.UIThread.Post(() => RevealStop(item), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Scrolls the recovery area just enough to show the selected item's Stop, when it can be stopped (with
    /// <paramref name="item"/>, only when that item is the selected one). Stop is brought into view itself, not the
    /// end of the area, which the reviewed reports follow; a Stop already in view is left where it is.
    /// </summary>
    private void RevealStop(InterruptedJobViewModel? item)
    {
        if (Center is not { IsOpen: true, SelectedInterrupted: { CanStopReview: true } selected } ||
            item is not null && !ReferenceEquals(item, selected)) return;
        // l10n: technical (a style class of the button)
        var stop = RecoveryScroll.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("stopReview") && ReferenceEquals(b.Tag, selected) && b.IsEffectivelyVisible);
        if (stop?.TranslatePoint(default, RecoveryScroll) is not { } top) return;
        double bottom = top.Y + stop.Bounds.Height, viewport = RecoveryScroll.Viewport.Height;
        var offset = RecoveryScroll.Offset;
        if (bottom > viewport) RecoveryScroll.Offset = offset.WithY(offset.Y + Math.Min(bottom - viewport, top.Y));
        else if (top.Y < 0) RecoveryScroll.Offset = offset.WithY(offset.Y + top.Y);
    }

    private void RevealRecoveryAction()
    {
        if (Center is not { IsOpen: true } center) return;
        if (center.Jobs.Count > 0 && center.SelectedInterrupted?.IsStorage != true && !center.CanStopStorageHistory) return;
        var buttons = RecoveryScroll.GetVisualDescendants().OfType<Button>();
        // l10n: technical (the name and a style class of the buttons)
        var action = center.CanStopStorageHistory && center.SelectedInterrupted?.CanStopReview != true
            ? buttons.FirstOrDefault(button => button.Name == "StorageHistoryStop" && button.IsEffectivelyVisible)
            : center.SelectedInterrupted is { IsStorage: true, IsActionBusy: false } storage
            ? FindStorageReviewButton(storage)
            : center.SelectedInterrupted is { CanReviewArchiveCleanup: true, IsActionBusy: false } selected
            ? buttons.FirstOrDefault(button => ReferenceEquals(button.Tag, selected) && button.Classes.Contains("reviewCleanup") && button.IsEffectivelyVisible)
            : center.SelectedInterrupted is null && center.HasReviewedRecovery
                ? buttons.FirstOrDefault(button => button.Tag is RecoveryReviewRecord && button.IsEffectivelyVisible) : null;
        if (action?.TranslatePoint(default, RecoveryScroll) is not { } top) return;
        double bottom = top.Y + action.Bounds.Height, viewport = RecoveryScroll.Viewport.Height;
        if (bottom > viewport) RecoveryScroll.Offset = RecoveryScroll.Offset.WithY(RecoveryScroll.Offset.Y + Math.Min(bottom - viewport, top.Y));
        else if (top.Y < 0) RecoveryScroll.Offset = RecoveryScroll.Offset.WithY(RecoveryScroll.Offset.Y + top.Y);
    }

    // l10n: technical (a style class of the button)
    private Button? FindStorageReviewButton(InterruptedJobViewModel storage) =>
        RecoveryScroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            ReferenceEquals(button.Tag, storage) && button.Classes.Contains("reviewReport") && button.IsEffectivelyVisible);

    private void OnHideInterrupted(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not InterruptedJobViewModel item || Center is not { } c || Main is not { } main) return;
        c.Interrupted.Remove(item);
        c.UpdateSummary();
        main.Notify(MainWindowMsg.RecoveryNoticeHiddenText);
    }

    private async void OnReviewNewInterrupted(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not InterruptedJobViewModel item || Main is not { } main || Center is not { } c) return;
        if (!await main.ReviewNewInterruptedTransferAsync(item.Job)) return;
        c.Interrupted.Remove(item);
        c.UpdateSummary();
    }

    private async void OnInterruptedReport(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is InterruptedJobViewModel item && Main is { } main)
            await main.ShowInterruptedReportAsync(item.Job);
    }

    private async void OnReviewStorageChanges(object? sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is not { } row || Main is not { } main || Center is not { } center) return;
        var candidate = center.Manager.StorageHistoryCandidate(row.Job);
        if (center.ReviewedRecovery.FirstOrDefault(r => PathUtil.SafetyComparer.Equals(r.JournalPath, candidate.JournalPath) && r.StorageRetainedLeaf is not null) is { } reviewed)
        {
            await main.ShowRetainedStorageHistoryAsync(reviewed);
            return;
        }
        center.AddInterrupted(candidate);
        center.SelectedInterrupted = center.Interrupted.First(r => PathUtil.SafetyComparer.Equals(r.Job.JournalPath, candidate.JournalPath));
        center.IsOpen = true;
        await main.ShowInterruptedReportAsync(center.SelectedInterrupted.Job);
    }

    private async void OnMarkInterruptedReviewed(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not InterruptedJobViewModel item || Main is not { } main || Center is not { } center) return;
        if (!await main.MarkInterruptedReviewedAsync(item.Job)) return;
        center.Interrupted.Remove(item);
        center.UpdateSummary();
    }

    private async void OnReviewedRecoveryReport(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is RecoveryReviewRecord record) await OpenReviewedRecoveryReportAsync(record);
    }

    private async void OnReviewedRecoveryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is Button)
            return;
        var focused = TopLevel.GetTopLevel(ReviewedReports)?.FocusManager?.GetFocusedElement();
        var record = (focused as ListBoxItem)?.DataContext as RecoveryReviewRecord ??
            ReviewedReports.SelectedItem as RecoveryReviewRecord;
        if (record is null) return;
        e.Handled = true;
        await OpenReviewedRecoveryReportAsync(record);
    }

    private async Task OpenReviewedRecoveryReportAsync(RecoveryReviewRecord record)
    {
        if (Main is not { } main) return;
        if (record.IsStorage)
        {
            await main.ShowRetainedStorageHistoryAsync(record);
            return;
        }
        new ReportWindow(MainWindowMsg.ReviewedReportTitleText, record.ShownTitle,
            _ => Task.FromResult(ReportWindow.Recorded(record.Report, record.RecordedUtc)), main.Services.Jobs).Show();
    }

    private async void OnMoreStorageHistory(object? sender, RoutedEventArgs e) { if (Main is { } main) await main.LoadStorageHistoryPageAsync(); }
    private async void OnRefreshStorageHistory(object? sender, RoutedEventArgs e) { if (Main is { } main) await main.LoadStorageHistoryPageAsync(restart: true); }
    private void OnStopStorageHistory(object? sender, RoutedEventArgs e) => Main?.StopStorageHistoryDiscovery();
}
