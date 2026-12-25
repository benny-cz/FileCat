using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task<bool> CleanupArchiveRetainedAsync(InterruptedJob job, RecoveryActionScope scope)
    {
        bool creation = ArchiveCreationCleanupReview.CanOffer(job);
        bool exchange = !creation && Services.ArchiveExchangeRecovery is not null && ArchiveExchangeCleanupReview.CanOffer(job);
        // A change that never reached publication: only FileCat's own unfinished files remain, discarded exactly.
        bool discard = !creation && !exchange && Services.ArchiveDiscardLease is not null && ArchiveDiscardReview.CanOffer(job);
        if (!(creation ? Services.ArchiveCreationCleanupLease is not null
            : exchange || discard || Services.ArchiveCleanupLease is not null && ArchiveCleanupReview.CanOffer(job)))
        { Notify(InterruptedMsg.ArchiveReviewRequiredText, true); return false; }
        IArchiveRetainedCleanupReview? review = null; bool approved = false, closed = false;
        RecoveryReviewRecord? record = null;
        using var account = Services.Jobs.BeginArchiveRecovery();
        scope.BindAuthority(() => account?.Verify());
        try
        {
            scope.SetPhase(RecoveryActionPhase.Reviewing, ArchiveRecoveryMsg.ReviewingArchiveItsRetainedFiles);
            // Retain ownership even if cancellation fires during native acquisition and the IO helper's
            // post-call check throws before returning its result to this method.
            await MutationIoAsync(job.JournalPath, () => review = creation
                ? new ArchiveCreationCleanupReview(Services.ArchiveCreationCleanupLease!(job.JournalPath,
                    job.ArchiveTransactions.Transactions[0].Nonce, scope.StopSource.Token), job.ArchiveTransactions.Transactions[0].ArchivePath)
                : exchange ? new ArchiveExchangeCleanupReview(Services.ArchiveExchangeRecovery!(job.JournalPath,
                    job.ArchiveTransactions.Transactions[0].Nonce, scope.StopSource.Token), scope.StopSource.Token)
                : discard ? new ArchiveDiscardReview(Services.ArchiveDiscardLease!(job.JournalPath,
                    job.ArchiveTransactions.Transactions[0].Nonce, scope.StopSource.Token))
                : new ArchiveCleanupReview(Services.ArchiveCleanupLease!(job.JournalPath,
                    job.ArchiveTransactions.Transactions[0].Nonce, scope.StopSource.Token)), scope.Check);
            if (review is null) throw Fault.New<IOException>(ArchiveRecoveryMsg.NativeArchiveCleanupReviewDidNotText);
            var details = DialogText.Paragraphs(review.ArchiveLine, review.TargetDescription,
                Fmt.Lines(ArchiveRecoveryMsg.PermanentlyRemoveRetainedFilesText(review.FilesToRemove.Count), InterruptedJobText.Bullets(review.FilesToRemove)),
                review.ObservedAbsent.Count == 0 ? null : ArchiveRecoveryMsg.RetainedFilesAbsentText(review.ObservedAbsent.Count));
            LocalizedText[] warnings = review.RemovesBackup ? [ArchiveRecoveryMsg.RemovalIncludesBackupText] : [];
            scope.SetPhase(RecoveryActionPhase.AwaitingApproval, ArchiveRecoveryMsg.AwaitingApprovalToKeepArchiveRemove);
            string action = review.ActionLabel;
            approved = Dialogs is OverlayDialogService overlay
                ? await overlay.ConfirmWithCancellationAsync(review.Title, details, action, danger: true,
                    scope.StopSource.Token, [review.KeepSummary, ArchiveRecoveryMsg.RemoveRetainedFilesText(review.FilesToRemove.Count)],
                    summaryHeading: ArchiveRecoveryMsg.CleanupSummary, detailsHeading: ArchiveRecoveryMsg.ReviewedRetainedFiles, collapseDetails: false, warnings: warnings)
                : await Dialogs.ConfirmAsync(review.Title, DialogText.Paragraphs(details, warnings.FirstOrDefault()), action, danger: true);
            scope.Check(); if (!approved) return false;
            scope.SetPhase(RecoveryActionPhase.Applying, ArchiveRecoveryMsg.CleaningUpReviewedRetainedFilesArchive);
            var location = Location.FileSystem(review.ArchivePath);
            // Once native work may have happened, do not turn a late cancellation into an unreported outcome.
            await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal,
                _ => { account?.Verify(); review.Execute(scope.StopSource.Token); account?.Verify(); return true; });
            record = RecoveryReviewRecord.Of(job, RecoveryReviewAction.ArchiveCleanupCompleted, RecoveryReviewRecord.Capture(() =>
                review.Report(ArchiveRecoveryMsg.CleanupCompletedNotClosedText)));
            await SaveArchiveCleanupReport(record, () => account?.Verify());
            await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal, _ =>
            { account?.Verify(); review.Finish(); closed = true; return true; });
            record = record with { ClosureConfirmed = true, Report = RecoveryReviewRecord.Capture(() =>
                review.Report(ArchiveRecoveryMsg.CleanupCompletedText) + "\n" + ArchiveRecoveryMsg.ClosureConfirmed + "\n") };
            LocalizedText? reportProblem = null;
            try { await SaveArchiveCleanupReport(record, () => account?.Verify()); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            { reportProblem = ErrorText.ForPeople(error); }
            scope.SetPhase(RecoveryActionPhase.Completed, ArchiveRecoveryMsg.ArchiveCleanupFinishedReviewReportRetained);
            Notify(reportProblem is null ? review.CompletedText
                : ArchiveRecoveryMsg.ReportNotUpdatedText(reportProblem), reportProblem is not null);
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or NotSupportedException or
            System.ComponentModel.Win32Exception or InvalidDataException)
        {
            if (approved && review is not null && !closed)
            {
                try
                {
                    record = RecoveryReviewRecord.Of(job, RecoveryReviewAction.ArchiveCleanupStoppedReviewOpen, RecoveryReviewRecord.Capture(() =>
                        review.Report(ArchiveRecoveryMsg.CleanupStoppedOrFailedText)));
                    await SaveArchiveCleanupReport(record, () => account?.Verify());
                }
                catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException or InvalidDataException)
                { if (EditSessionsActive) Notify(ArchiveRecoveryMsg.RecoveryRecordRemainsAvailableButItsText(ErrorText.ForPeople(reportError)), true); }
            }
            if (EditSessionsActive) Notify(error is OperationCanceledException ? ArchiveRecoveryMsg.CleanupStoppedText
                : ArchiveRecoveryMsg.CleanupNotFinishedText(ErrorText.ForPeople(error)), true);
            return closed;
        }
        finally { review?.Dispose(); }
    }

    private async Task SaveArchiveCleanupReport(RecoveryReviewRecord record, Action verify)
    {
        var location = Location.FileSystem(Services.Paths.JournalDirectory);
        await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal, _ =>
        { verify(); RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); verify(); return true; });
        if (EditSessionsActive) Operations.AddReviewedRecovery(record);
    }
}
