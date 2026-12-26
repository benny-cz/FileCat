using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>One bounded history page; rows are inert facts and every action obtains fresh runtime ownership.</summary>
internal static class AnalysisHistoryBrowser
{
    private enum Action { Close, Refresh, Previous, Next, Inspect, Open, Pin, Delete, Restore, Recover, RemoveOpaque }
    private sealed record Choice(Action Action, AnalysisHistoryRow? Row);
    internal static async Task ShowAsync(AppServices services, IDialogService dialogs, CancellationToken cancellation = default)
    {
        int offset = 0; string? notice = null; Guid? selectedId = null;
        while (!cancellation.IsCancellationRequested)
        {
            AnalysisHistoryPage page;
            try { page = await ProgressAsync(DiskUsageDialogsMsg.ReadingHistory, dialogs, token => services.AnalysisHistory.ReadHistoryPageAsync(offset, token), cancellation); }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (Expected(error)) { await dialogs.AlertAsync(DiskUsageDialogsMsg.HistoryUnavailable, DisplayError(error)); return; }
            offset = page.Offset;
            var list = new ListBox { ItemsSource = page.Rows, MinHeight = 140, MaxHeight = 300 };
            AutomationProperties.SetName(list, DiskUsageDialogsMsg.RollingHistoryEntries);
            list.SelectedItem = page.Rows.FirstOrDefault(row => row.InventoryId == selectedId);
            var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = page.Total == 0 ? DiskUsageDialogsMsg.NoRollingHistory
                : DiskUsageDialogsMsg.ShowingEntries(offset + 1, offset + page.Rows.Length, page.Total) };
            var body = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = DiskUsageDialogsMsg.RollingHistoryFolder(PathValue.Local(services.Paths.AnalysisHistoryDirectory)), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Fmt.Sentences(services.AnalysisHistory.Policy.Enabled ? DiskUsageDialogsMsg.HistoryIsEnabledText : DiskUsageDialogsMsg.HistoryIsOffText,
                    DiskUsageDialogsMsg.HistoryBrowserExplanationText), TextWrapping = TextWrapping.Wrap },
                summary, list,
                new TextBlock { Text = notice ?? services.AnalysisHistory.LastMaintenance?.Detail ?? DiskUsageDialogsMsg.SelectHistoryEntry, TextWrapping = TextWrapping.Wrap }
            } };
            AnalysisHistoryRow? Selected() => list.SelectedItem as AnalysisHistoryRow;
            var browserCloser = new DialogCloser();
            var navigation = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            Button Button(string label, Action action) { var button = new Button { Content = label }; button.Click += (_, _) => browserCloser.Close(new Choice(action, Selected())); return button; }
            navigation.Children.Add(Button(DiskUsageDialogsMsg.RefreshHistory, Action.Refresh));
            if (offset > 0) navigation.Children.Add(Button(DiskUsageWindowMsg.PreviousEntries, Action.Previous));
            if (page.HasMore) navigation.Children.Add(Button(DiskUsageWindowMsg.NextEntries, Action.Next));
            var commands = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            var inspect = Button(DiskUsageDialogsMsg.InspectHistoryEntry, Action.Inspect); var open = Button(DiskUsageWindowMsg.OpenObservations, Action.Open); var pinCommand = Button(DiskUsageDialogsMsg.PinNamedCopy, Action.Pin);
            var remove = Button(DiskUsageDialogsMsg.ReviewRemoval, Action.Delete); var restoreCommand = Button(DiskUsageDialogsMsg.RestoreHistoryEntry, Action.Restore); var recover = Button(DiskUsageDialogsMsg.InspectRecovery, Action.Recover);
            var opaque = Button(DiskUsageDialogsMsg.ReviewDamagedRemoval, Action.RemoveOpaque);
            foreach (var command in new[] { inspect, open, pinCommand, remove, restoreCommand, recover, opaque }) commands.Children.Add(command);
            void SelectionChanged()
            {
                var state = Selected()?.State;
                inspect.IsVisible = state is AnalysisHistoryRowState.Saved or AnalysisHistoryRowState.PendingPresent;
                open.IsVisible = pinCommand.IsVisible = state == AnalysisHistoryRowState.Saved;
                remove.IsVisible = state is AnalysisHistoryRowState.Saved or AnalysisHistoryRowState.PendingPresent or AnalysisHistoryRowState.PendingAbsent;
                restoreCommand.IsVisible = state == AnalysisHistoryRowState.PendingPresent; recover.IsVisible = state == AnalysisHistoryRowState.Unindexed;
                opaque.IsVisible = state is AnalysisHistoryRowState.Saved or AnalysisHistoryRowState.PendingPresent or AnalysisHistoryRowState.Unindexed;
            }
            list.SelectionChanged += (_, _) => SelectionChanged(); SelectionChanged();
            body.Children.Insert(3, navigation); body.Children.Add(commands);
            using var closeOnCancel = cancellation.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => browserCloser.Close(Action.Close)));
            var result = await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.AnalysisHistory, body,
                [new DialogButton(DialogContractsMsg.Close, Action.Close, IsDefault: true, IsCancel: true)], initialFocus: list, closer: browserCloser);
            if (result is not Choice choice) return;
            var action = choice.Action;
            if (action == Action.Previous) { offset = Math.Max(0, offset - 128); continue; }
            if (action == Action.Next) { offset += page.Rows.Length; continue; }
            if (action == Action.Refresh) continue;
            if (choice.Row is not { } row) continue;
            selectedId = row.InventoryId;
            try
            {
                switch (action)
                {
                    case Action.Inspect:
                        var details = await ProgressAsync(DiskUsageDialogsMsg.InspectingHistory, dialogs, token => services.AnalysisHistory.InspectHistoryAsync(row, token), cancellation);
                        notice = Fmt.Sentences(DiskUsageWindowMsg.AsSentenceText(Fmt.Parts(DiskUsageDialogsMsg.VerifiedChecksumText, DiskSpaceViewModel.ExactBytes((UInt128)details.Bytes),
                                DiskUsageWindowMsg.ObservedIntervalText(DiskSpaceViewModel.LocalInterval(details.StartedUtc, details.ObservedUtc)))),
                            details.Entry.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageDialogsMsg.CompleteUnderRecordedPolicyText : DiskUsageDialogsMsg.PartialObservationsText,
                            DiskUsageDialogsMsg.HistoricalPathsUnverifiedText);
                        break;
                    case Action.Open:
                        var source = await ProgressAsync(DiskUsageDialogsMsg.OpeningHistory, dialogs, token => services.AnalysisHistory.OpenHistoryAsync(row, token), cancellation);
                        // M-26: a tab of the managed Disk usage window, not a separate window FileCat does not track.
                        await services.DiskSpace.OpenHistoryAsync(source, cancellation);
                        notice = DiskUsageDialogsMsg.HistoryOpenedAsTab;
                        break;
                    case Action.Pin:
                        var filename = new TextBox { Text = DiskUsageDialogsMsg.ProposedPinnedName(DiskSpaceViewModel.FileStamp(DateTime.Now), ".fcdsa"), MaxLength = 120 };
                        AutomationProperties.SetName(filename, DiskUsageDialogsMsg.PinnedFilename);
                        var pin = await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.PinNamedAnalysis, new StackPanel { Spacing = 8, Children =
                        {
                            new TextBlock { Text = DiskUsageDialogsMsg.PinExplanation(PathValue.Local(services.Paths.AnalysisSnapshotsDirectory)), TextWrapping = TextWrapping.Wrap }, filename
                        } }, [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.PrepareNamedCopy, true) { IsAvailable = () => ValidName(filename.Text) }], filename);
                        if (pin is true)
                        {
                            // Pin may show the prepared replacement review; do not nest it behind a progress modal.
                            var pinned = await services.AnalysisHistory.PinHistoryAsync(row, filename.Text!, dialogs, cancellation);
                            notice = pinned.Detail;
                        }
                        break;
                    case Action.Delete:
                    case Action.Restore:
                        await using (var captured = await ProgressAsync(DiskUsageDialogsMsg.CheckingHistoryRemoval, dialogs, token => services.AnalysisHistory.PrepareHistoryMaintenanceAsync(row, token), cancellation))
                        {
                            bool restore = action == Action.Restore;
                            if (await ConfirmMaintenanceAsync(dialogs, captured.Review, services.Paths.AnalysisHistoryDirectory, restore))
                            {
                                var changed = await ProgressAsync(restore ? DiskUsageDialogsMsg.RestoringHistoryEntry : DiskUsageDialogsMsg.RemovingHistoryEntry, dialogs,
                                    token => services.AnalysisHistory.ChangeHistoryAsync(captured, restore, token), cancellation);
                                notice = restore ? DiskUsageDialogsMsg.HistoryEntryRestored : changed.Detail;
                            }
                            else notice = DiskUsageDialogsMsg.HistoryCopyKept;
                        }
                        break;
                    case Action.Recover:
                        await using (var captured = await ProgressAsync(DiskUsageDialogsMsg.ValidatingHistoryCopy, dialogs, token => services.AnalysisHistory.PrepareHistoryRecoveryAsync(row, token), cancellation))
                        {
                            var recoveryChoice = await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.RecoverHistoryCopy, new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                                DiskUsageDialogsMsg.RecoverHistoryExplanation(row.Name, captured.Review.Bytes) },
                                [new DialogButton(DiskUsageDialogsMsg.LeaveUnindexed, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.RecoverHistoryEntry, true, IsDanger: true)]);
                            if (recoveryChoice is true)
                            {
                                var recovered = await ProgressAsync(DiskUsageDialogsMsg.RecoveringHistoryCatalog, dialogs, token => services.AnalysisHistory.RecoverHistoryAsync(captured, token), cancellation);
                                notice = recovered.Detail;
                            }
                            else notice = DiskUsageDialogsMsg.CopyKeptUnindexed;
                        }
                        break;
                    case Action.RemoveOpaque:
                        await using (var captured = await ProgressAsync(DiskUsageDialogsMsg.CheckingHistoryBytes, dialogs, token => services.AnalysisHistory.PrepareOpaqueHistoryRemovalAsync(row, token), cancellation))
                        {
                            if (await ConfirmOpaqueRemovalAsync(dialogs, captured.Review, services.Paths.AnalysisHistoryDirectory))
                            {
                                var removed = await ProgressAsync(DiskUsageDialogsMsg.RemovingHistoryCopy, dialogs, token => services.AnalysisHistory.RemoveOpaqueHistoryAsync(captured, token), cancellation);
                                notice = removed.Detail;
                            }
                            else notice = DiskUsageDialogsMsg.PrivateHistoryCopyKept;
                        }
                        break;
                }
            }
            catch (Exception error) when (Expected(error)) { services.AnalysisHistory.RecordHistoryFailure(error); notice = DisplayError(error); }
        }
    }
    internal static async Task<bool> ConfirmOpaqueRemovalAsync(IDialogService dialogs, AnalysisRollingOpaqueDeleteReview review, string directory)
    {
        return await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.RemoveDamagedCopy, new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Fmt.Lines(
            DiskUsageDialogsMsg.RemoveExactBytesText, DiskUsageDialogsMsg.NameLineText(review.Name), DiskUsageDialogsMsg.FolderLineText(PathValue.Local(directory)),
            DiskUsageDialogsMsg.ActualSizeText(review.Bytes), DiskUsageDialogsMsg.Sha256LineText(review.Sha256), DiskUsageDialogsMsg.OtherHistoryUnchangedText) },
            [new DialogButton(DiskUsageDialogsMsg.KeepPrivateCopy, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.RemovePrivateCopy, true, IsDanger: true)]) is true;
    }
    private static async Task<bool> ConfirmMaintenanceAsync(IDialogService dialogs, OwnedAnalysisDeleteReview review, string directory, bool restore)
    {
        var body = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Fmt.Lines(
            restore ? DiskUsageDialogsMsg.RestoreRollingEntryText : review.PayloadPresent ? DiskUsageDialogsMsg.RemoveRollingInventoryText : DiskUsageDialogsMsg.FinishRollingCleanupText,
            DiskUsageDialogsMsg.NameLineText(review.Entry.Name), DiskUsageDialogsMsg.FolderLineText(PathValue.Local(directory)),
            DiskUsageDialogsMsg.RecordedSizeSavedText(review.Entry.Bytes, DiskSpaceViewModel.LocalTime(review.Entry.SavedUtc)), DiskUsageDialogsMsg.NamedCopiesUnchangedText) };
        return await dialogs.ShowCustomAsync(restore ? DiskUsageDialogsMsg.RestoreHistoryEntryTitle : DiskUsageDialogsMsg.RemoveHistoryEntryTitle, body,
            restore ? [new DialogButton(DiskUsageDialogsMsg.LeavePending, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.RestoreHistoryEntry, true)]
                : [new DialogButton(DiskUsageDialogsMsg.KeepHistoryEntry, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.RemoveHistoryEntry, true, IsDanger: true)]) is true;
    }
    internal static async Task<T> ProgressAsync<T>(string title, IDialogService dialogs, Func<CancellationToken, Task<T>> operation, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var task = operation(stop.Token); if (task.IsCompleted) return await task;
        var closer = new DialogCloser();
        var dismissed = dialogs.ShowCustomAsync(title, new TextBlock { Text = DiskUsageDialogsMsg.WorkingInHistoryStore, TextWrapping = TextWrapping.Wrap },
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
        try
        {
            if (await Task.WhenAny(task, dismissed) == dismissed) stop.Cancel();
            var result = await task;
            if (stop.IsCancellationRequested && result is IAsyncDisposable owned)
            { await owned.DisposeAsync(); throw new OperationCanceledException(stop.Token); }
            return result;
        }
        finally { closer.Close(null); }
    }
    private static bool ValidName(string? name) { try { AnalysisPrivateInventoryStore.ValidateName(name ?? ""); return true; } catch (ArgumentException) { return false; } }
    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException or OperationCanceledException;
    private static LocalizedText DisplayError(Exception error) => error switch
    {
        AnalysisHistoryPinException pin => DiskUsageDialogsMsg.PinnedCopyUnconfirmedText(pin.Receipt.Name),
        AnalysisRollingCaptureException recovery => recovery.Outcome.Detail,
        OwnedAnalysisDeletionException removal => removal.Outcome.Detail,
        OperationCanceledException => DiskUsageDialogsMsg.HistoryCanceledText,
        _ => ErrorText.ForPeople(error)
    };
}
