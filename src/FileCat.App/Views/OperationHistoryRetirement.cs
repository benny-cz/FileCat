using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Snapshot of the finished rows a history action may retire after its review completes.</summary>
internal sealed class OperationHistoryRetirement
{
    internal IReadOnlyList<Job> Jobs { get; }
    internal int AvailableUndoCount { get; }
    internal int ActiveUndoCount { get; }
    internal int ReportCount { get; }
    internal bool NeedsConfirmation => AvailableUndoCount > 0 || ActiveUndoCount > 0 || ReportCount > 0;

    internal OperationHistoryRetirement(IEnumerable<Job> jobs)
    {
        Jobs = jobs.Where(j => j.State.IsFinished()).Distinct().ToArray();
        AvailableUndoCount = Jobs.Count(j => j.CanUndo);
        ActiveUndoCount = Jobs.Count(j => j.UndoState is UndoAttemptState.Reviewing or UndoAttemptState.Attempting);
        ReportCount = Jobs.Count(HasReviewableReport);
    }

    internal static bool HasReviewableReport(Job job) =>
        job.UndoReport is not null || job.VerificationReport is not null ||
        job.IssueTotals is { Warning: > 0 } or { Error: > 0 } or { Omitted: > 0 } ||
        job.ItemsFailed > 0 || job.State is JobState.Failed or JobState.Interrupted or JobState.Canceled;

    internal async Task<bool> ConfirmAsync(MainViewModel main, [DisplayText] string action)
    {
        if (Jobs.Count == 0) return false;
        if (!NeedsConfirmation) return true;

        var body = new StackPanel { Spacing = 9 };
        body.Children.Add(new TextBlock
        {
            Text = OperationDialogsMsg.RemoveHistoryQuestion(Jobs.Count),
            FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        var spokenConsequence = Fmt.Sentences(OperationDialogsMsg.ClearingRemovesText(AvailableUndoCount),
            ActiveUndoCount > 0 ? OperationDialogsMsg.RunningUndoContinuesText : null, OperationDialogsMsg.KeepingPreservesText);
        var keyPoints = new StackPanel { Spacing = 5 };
        keyPoints.Children.Add(new TextBlock
        {
            Text = OperationDialogsMsg.ImportantEffects, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        keyPoints.Children.Add(OverlayDialogService.ReviewLine(OperationDialogsMsg.UnusedUndoRemovedText(AvailableUndoCount)));
        keyPoints.Children.Add(OverlayDialogService.ReviewLine(OperationDialogsMsg.ReportsLeaveText));
        keyPoints.Children.Add(OverlayDialogService.ReviewLine(OperationDialogsMsg.FileChangesNoneText));
        if (ActiveUndoCount > 0) keyPoints.Children.Add(OverlayDialogService.ReviewLine(OperationDialogsMsg.ActiveUndoContinuesText));
        body.Children.Add(new Border { Classes = { "reviewWarnings" }, Child = keyPoints });
        body.Children.Add(new TextBlock
        {
            Text = OperationDialogsMsg.RemovedWithRows(Fmt.Clauses(
                OperationDialogsMsg.UnusedUndoRecordsText(AvailableUndoCount), OperationDialogsMsg.OperationsWithReportsText(ReportCount))),
            TextWrapping = TextWrapping.Wrap,
        });
        if (ActiveUndoCount > 0)
            body.Children.Add(new TextBlock
            {
                Text = OperationDialogsMsg.UndoRunsOn(ActiveUndoCount),
                TextWrapping = TextWrapping.Wrap,
            });
        body.Children.Add(new TextBlock
        {
            Text = OperationDialogsMsg.HistoryLimit(Math.Max(0, main.Services.Jobs.KeepFinished)),
            TextWrapping = TextWrapping.Wrap,
        });
        var rows = new ListBox
        {
            ItemsSource = Jobs.Select(job => Describe(job).ToString()).ToArray(), MinHeight = 80, MaxHeight = 230,
            ItemTemplate = DialogLayout.WrappingListText,
        };
        AutomationProperties.SetName(rows, OperationDialogsMsg.RowsToRemoveName);
        AutomationProperties.SetHelpText(rows, spokenConsequence);
        ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
        body.Children.Add(rows);
        return await main.Dialogs.ShowCustomAsync(OperationDialogsMsg.RemoveHistoryTitle, body,
            [new(OperationDialogsMsg.KeepHistory, false, IsDefault: true, IsCancel: true) { HelpText = spokenConsequence },
             new(action, true, IsDanger: true)], rows,
            resizable: true, behavior: new DialogBehavior { SizeKey = "operations.remove-history" }) is true;
    }

    private static LocalizedText Describe(Job job)
    {
        var state = Fmt.Clauses(job.CanUndo ? OperationDialogsMsg.UnusedUndoAvailableText : null,
            job.UndoState is UndoAttemptState.Reviewing or UndoAttemptState.Attempting ? OperationDialogsMsg.UndoInProgressText : null,
            HasReviewableReport(job) ? OperationDialogsMsg.ReportOrProblemsText : null);
        return OperationDialogsMsg.HistoryRowText(job.TitleText, state.IsEmpty ? OperationDialogsMsg.FinishedText : state);
    }
}
