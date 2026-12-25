using Avalonia.Platform.Storage;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.App.Messages;
using System.Globalization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task<T> StorageHistoryIoAsync<T>(InterruptedJob job, RecoveryActionScope scope, Func<CancellationToken, T> work)
    {
        using var interactive = await StorageAccounting.EnterInteractiveAsync(scope.StopSource.Token);
        return await Services.Io.RunOwned(PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), IoPriority.Interactive,
            ct => { scope.Check(); return work(ct); }, scope.StopSource.Token);
    }

    private async Task<ReportWindow?> ShowStorageHistoryReportAsync(InterruptedJob job)
    {
        if (!TryBeginRecoveryAction(job, out var scope)) return null;
        try
        {
            scope.SetPhase(RecoveryActionPhase.Reviewing, StorageHistoryMsg.ReadingHistory);
            var status = await StorageHistoryIoAsync(job, scope,
                ct => Services.Jobs.ReadStorageReview(job.StorageJournalLeaf ?? Path.GetFileName(job.JournalPath), ct));
            scope.Check();
            InvalidateStorageAccounting();
            if (!status.ReviewPending)
            {
                var pending = Operations.Interrupted.FirstOrDefault(r => r.Job.JournalPath == job.JournalPath);
                if (pending is not null) Operations.Interrupted.Remove(pending);
                if (status.Acknowledgment is not null) Operations.AddReviewedRecovery(RecoveryReviewRecord.OfStorage(job.JournalPath, job.TitleText,
                    status.Acknowledgment.AcknowledgedUtc, "Verified retained storage review", confirmed: true) with { StorageAcknowledgment = status.Acknowledgment });
                Operations.UpdateSummary();
            }
            // Evidence handles are closed; the current observation takes the native lane on its own owned delegate.
            scope.SetPhase(RecoveryActionPhase.Reviewing, StorageHistoryMsg.Observing);
            var (current, observedUtc) = await ObserveStorageObjectsAsync(status.Current.History, scope);
            scope.Check();
            string report = StorageHistoryReport.Format(status, current, observedUtc);
            // The acknowledgment keeps the same review in English, whatever language the window has.
            string recorded = RecoveryReviewRecord.Capture(() => StorageHistoryReport.Format(status, current, observedUtc));
            var window = new ReportWindow(StorageHistoryMsg.SnapshotTitleText, job.TitleText,
                _ => Task.FromResult(report), Services.Jobs);
            window.ConfigureStorageReview(report, () => SaveStorageCallDetailsAsync(job, status.Current), status.ReviewPending
                ? async () => { if (await AcknowledgeStorageHistoryAsync(job, status, recorded)) window.Close(); } : null);
            ConfigureInactiveStorageCalls(window, job.TitleText.ToString(), status.Current);
            window.Show();
            return window;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { if (EditSessionsActive) Notify(StorageHistoryMsg.NotReviewedText(ErrorText.ForPeople(ex)), true); return null; }
        finally { EndRecoveryAction(scope); }
    }

    /// <summary>The recorded roots and the last call's object, read now (§6.5.2); each is released before the report shows.</summary>
    private async Task<(IReadOnlyList<StorageCurrentObservation> Current, DateTime ObservedUtc)> ObserveStorageObjectsAsync(
        StorageHistorySnapshot history, RecoveryActionScope scope)
    {
        var objects = history.Roots.Select(r => (r.Path, r.Observation.IsDirectory)).ToList();
        if (history.LastCall is { } call && objects.All(o => o.Path != call.Path)) objects.Add((call.Path, call.Before.IsDirectory));
        if (objects.Count == 0) return ([], DateTime.UtcNow);
        var observed = await Services.Io.RunOwned(PathUtil.GetDeviceKey(objects[0].Path), IoPriority.Interactive,
            ct => { scope.Check(); return Services.Jobs.ObserveStorageObjects(objects, ct); }, scope.StopSource.Token);
        return (observed, DateTime.UtcNow);
    }

    internal async Task<ReportWindow?> ShowRetainedStorageHistoryAsync(RecoveryReviewRecord row)
    {
        if (row.StorageRetainedLeaf is not { } leaf || !EditSessionsActive) return null;
        try
        {
            using var interactive = await StorageAccounting.EnterInteractiveAsync(Services.Io.StoppingToken);
            var snapshot = await Services.Io.RunOwned(PathUtil.GetDeviceKey(Services.Paths.JournalDirectory), IoPriority.Interactive,
                ct => Services.Jobs.ReadRetainedStorageReview(leaf, ct), Services.Io.StoppingToken);
            if (!EditSessionsActive) return null;
            StorageAccounting.Invalidate();
            var ack = snapshot.Acknowledgment;
            string text = RetainedReviewReport(snapshot);
            Operations.AddReviewedRecovery(row with { JournalPath = ack.Reviewed.JournalLeaf, CapturedUtc = ack.AcknowledgedUtc, StorageAcknowledgment = ack });
            var window = new ReportWindow(StorageHistoryMsg.RetainedTitleText, row.ShownTitle,
                _ => Task.FromResult(text), Services.Jobs);
            if (snapshot.JournalPresent) ConfigureInactiveStorageCalls(window, row.ShownTitle.ToString(), snapshot.Report.Reviewed);
            window.Show(); return window;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { if (EditSessionsActive) Notify(StorageHistoryMsg.RetainedNotVerifiedText(ErrorText.ForPeople(ex)), true); }
        return null;
    }

    /// <summary>What FileCat kept of a review: what is known today, in the language of the window, then the kept English document.</summary>
    internal static string RetainedReviewReport(StorageRetainedReviewSnapshot snapshot)
    {
        var ack = snapshot.Acknowledgment;
        LocalizedText?[] today =
        [
            IsUncertain(ack.Reviewed) ? StorageHistoryMsg.EffectUncertainText : StorageHistoryMsg.RetainedSnapshotText,
            Fmt.LanguageLine(), StorageHistoryMsg.AcknowledgedText(ack.AcknowledgedUtc.ToString("O", CultureInfo.InvariantCulture)),
            snapshot.JournalPresent ? StorageHistoryMsg.JournalPresentText : StorageHistoryMsg.JournalGoneText,
        ];
        var report = new System.Text.StringBuilder();
        foreach (var line in today)
            if (line is not null) report.Append(line.ToString()).Append('\n');
        return report.Append('\n').Append(ReportWindow.Recorded(snapshot.Report.ReviewText, ack.AcknowledgedUtc)).ToString();
    }

    private static bool IsUncertain(StorageReviewBinding reviewed) => reviewed.EffectUncertain || reviewed.Damaged || reviewed.LimitReached;

    private void ConfigureInactiveStorageCalls(ReportWindow window, string title, StorageReviewedJournal reviewed)
    {
        if (reviewed.History is { Damaged: false, LimitReached: false, Action: not null } history)
            window.ConfigureStorageCalls(() =>
            {
                ShowStorageCallEvidence(title, reviewed.JournalLeaf, history.Prefix, activeAtCapture: false);
                return Task.CompletedTask;
            });
    }

    private async Task SaveStorageCallDetailsAsync(InterruptedJob job, StorageReviewedJournal reviewed)
    {
        if (View.TopLevel is not { } top || !TryBeginRecoveryAction(job, out var scope)) return;
        try
        {
            using var picked = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = StorageHistoryMsg.SaveCallsTitle, SuggestedFileName = reviewed.JournalLeaf,
                DefaultExtension = "fcj", ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType(StorageHistoryMsg.EvidenceFiles) { Patterns = ["*.fcj"] }],
            });
            scope.Check();
            if (picked is null) return;
            if (picked.TryGetLocalPath() is not { } destination) { Notify(StorageHistoryMsg.ChooseLocalFileText); return; }
            string privateRoot = Path.GetFullPath(Services.Paths.JournalDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(destination).StartsWith(privateRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            { Notify(StorageHistoryMsg.OutsideEvidenceText, true); return; }
            scope.SetPhase(RecoveryActionPhase.Applying, StorageHistoryMsg.SavingEvidence);
            var result = await StorageHistoryIoAsync(job, scope, ct => Services.Jobs.ExportStorageReview(reviewed, destination, ct));
            scope.SetPhase(RecoveryActionPhase.Completed, StorageHistoryMsg.EvidenceSaved);
            Notify(Fmt.Sentences(StorageHistoryMsg.SavedToText(PathValue.Local(result.Destination)), result.Warning));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.ComponentModel.Win32Exception)
        { if (EditSessionsActive) Notify(StorageHistoryMsg.NotExportedText(ErrorText.ForPeople(ex)), true); }
        finally { EndRecoveryAction(scope); }
    }

    private async Task<bool> AcknowledgeStorageHistoryAsync(InterruptedJob job, StorageReviewStatus status, [Technical] string recorded)
    {
        if (Dialogs.IsOpen || !TryBeginRecoveryAction(job, out var scope)) return false;
        try
        {
            scope.SetPhase(RecoveryActionPhase.AwaitingApproval, StorageHistoryMsg.Awaiting);
            var (title, message, accept) = (StorageHistoryMsg.AcknowledgeTitle, StorageHistoryMsg.AcknowledgeBodyText, StorageHistoryMsg.Acknowledge);
            bool approved = Dialogs is OverlayDialogService overlay
                ? await overlay.ConfirmWithCancellationAsync(title, message, accept, true, scope.StopSource.Token)
                : await Dialogs.ConfirmAsync(title, message, accept, danger: true);
            scope.Check(); if (!approved) return false;
            scope.SetPhase(RecoveryActionPhase.Applying, StorageHistoryMsg.SavingSummary);
            var acknowledged = await StorageHistoryIoAsync(job, scope, ct => Services.Jobs.AcknowledgeStorageReview(status.Current,
                recorded, StorageReviewChoice.AcknowledgeReviewedHistory, ct));
            if (acknowledged.ReviewPending || acknowledged.Acknowledgment is null) throw Fault.New<IOException>(StorageHistoryMsg.NotDurableText);
            InvalidateStorageAccounting();
            // Core owns the durable pair. Never send it through generic Save/Close/rewrite recovery.
            Operations.AddReviewedRecovery(RecoveryReviewRecord.OfStorage(job.JournalPath, job.TitleText, DateTime.UtcNow,
                "Acknowledged reviewed storage history", confirmed: true) with { StorageAcknowledgment = acknowledged.Acknowledgment });
            var pending = Operations.Interrupted.FirstOrDefault(row => PathUtil.SafetyComparer.Equals(row.Job.JournalPath, job.JournalPath));
            if (pending is not null) Operations.Interrupted.Remove(pending);
            Operations.UpdateSummary();
            scope.SetPhase(RecoveryActionPhase.Completed, StorageHistoryMsg.AcknowledgedStatus);
            Notify(acknowledged.Current.History.EffectUncertain || acknowledged.Current.History.Damaged || acknowledged.Current.History.LimitReached
                ? StorageHistoryMsg.EffectUncertainText : StorageHistoryMsg.AcknowledgedNoticeText);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { if (EditSessionsActive) Notify(StorageHistoryMsg.RemainsPendingText(ErrorText.ForPeople(ex)), true); return false; }
        finally { EndRecoveryAction(scope); }
    }
}
