using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal static class SavedAnalysisReplacementDialog
{
    internal static async Task<bool> ConfirmAsync(IDialogService dialogs, OwnedAnalysisReplacementReview review, string directory, DialogCloser? closer = null)
    {
        var body = new StackPanel { Spacing = 8 };
        void Text(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Text(DiskUsageDialogsMsg.ReplaceExplanation);
        Text(DiskUsageDialogsMsg.NameLine(review.Previous.Entry.Name));
        Text(DiskUsageDialogsMsg.LocationLine(PathValue.Local(Path.Combine(directory, review.Previous.Entry.Name))));
        Text(Version(DiskUsageDialogsMsg.PreviousVersionText, review.Previous.Bytes, review.Previous.StartedUtc, review.Previous.ObservedUtc, review.Previous.Entry.Coverage, review.Previous.Entry.Taint));
        Text(Version(DiskUsageDialogsMsg.IncomingVersionText, review.Incoming.Bytes, review.Incoming.StartedUtc, review.Incoming.ObservedUtc, review.Incoming.Coverage, review.Incoming.Taint));
        Text(DiskUsageDialogsMsg.KeepExistingExplanation);
        var result = await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.ReplaceNamedAnalysis, body,
            [new DialogButton(DiskUsageDialogsMsg.KeepExisting, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.ReplaceAnalysis, true, IsDanger: true)], closer: closer);
        return result is true;
    }
    internal static LocalizedText Version(LocalizedText label, long bytes, DateTimeOffset started, DateTimeOffset observed, NamespaceCoverage coverage, AnalysisTaint taint) => Fmt.Sentences(
        DiskUsageWindowMsg.AsSentenceText(Fmt.LabelValue(label, Fmt.Parts(DiskUsageDialogsMsg.SizeInBothFormsText(bytes, bytes),
            DiskUsageDialogsMsg.ObservedPartText(AnalysisHumanReport.Stamp(started), AnalysisHumanReport.Stamp(observed)),
            coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageDialogsMsg.CompleteUnderPolicyPartText : DiskUsageServicesMsg.PartialObservationsText))),
        taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageDialogsMsg.SensitiveObservationsText : null,
        taint.HasFlag(AnalysisTaint.ImportedUnverified) ? DiskUsageChartMsg.ImportedObservationsText : null);
}

internal static class SavedAnalysisRecoveryDialog
{
    internal static async Task<(OwnedAnalysisRecoveryAction Action, string? Name)?> ReviewAsync(IDialogService dialogs,
        OwnedAnalysisReplacementRecoveryReview review, string directory, Func<DialogCloser?>? closer = null)
    {
        if (await ChooseAsync(dialogs, review, directory, closer?.Invoke()) is not OwnedAnalysisRecoveryAction action) return null;
        if (action != OwnedAnalysisRecoveryAction.CopyPrevious) return (action, null);
        var name = new TextBox { Text = DiskUsageDialogsMsg.ProposedRecoveredName(DiskSpaceViewModel.FileStamp(DateTime.Now), ".fcdsa"), MaxLength = 120 };
        AutomationProperties.SetName(name, DiskUsageDialogsMsg.RecoveryFilename);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        name.TextChanged += (_, _) => error.Text = Error(name.Text) ?? "";
        var body = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = DiskUsageDialogsMsg.CopyPreviousExplanation, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = DiskUsageDialogsMsg.FolderLine(PathValue.Local(directory)), TextWrapping = TextWrapping.Wrap }, name, error
        } };
        var result = await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.CopyPreviousInventory, body,
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.SaveRecoveryCopy, true) { IsAvailable = () => Error(name.Text) is null }], name, closer: closer?.Invoke());
        return result is true ? (action, name.Text!) : null;
        static string? Error(string? value)
        {
            try { AnalysisPrivateInventoryStore.ValidateName(value ?? ""); return null; }
            catch (ArgumentException) { return DiskUsageDialogsMsg.UseNewPortableFilename(".fcdsa", 120); }
        }
    }
    internal static Task<object?> ChooseAsync(IDialogService dialogs, OwnedAnalysisReplacementRecoveryReview review, string directory, DialogCloser? closer = null)
    {
        var body = new StackPanel { Spacing = 8 };
        void Text(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Text(DiskUsageDialogsMsg.ReplacementPendingExplanation);
        Text(DiskUsageDialogsMsg.NameLine(review.Pending.Previous.Name));
        Text(DiskUsageDialogsMsg.LocationLine(PathValue.Local(Path.Combine(directory, review.Pending.Previous.Name))));
        File(DiskUsageDialogsMsg.AtOriginalNameText, review.Original); File(DiskUsageDialogsMsg.IncomingPreparedCopyText, review.Incoming); File(DiskUsageDialogsMsg.PreviousBackupText, review.Previous);
        if (review.BlockedReason is { } problem) Text(problem);
        Text(DiskUsageDialogsMsg.RecoveryChoices);
        if (review.Pending.Current is null) Text(DiskUsageDialogsMsg.ReconstructedRecordView);
        if (review.CopySource is not null) Text(DiskUsageDialogsMsg.CopyPreviousKeeps);
        return dialogs.ShowCustomAsync(DiskUsageDialogsMsg.ReviewPendingReplacement, body,
            [new DialogButton(DiskUsageDialogsMsg.LeavePending, false, IsDefault: true, IsCancel: true),
             new DialogButton(DiskUsageDialogsMsg.RestorePreviousAnalysis, OwnedAnalysisRecoveryAction.RestorePrevious, IsDanger: true) { IsAvailable = () => review.CanRestorePrevious },
             new DialogButton(DiskUsageDialogsMsg.KeepIncomingAndFinish, OwnedAnalysisRecoveryAction.FinishIncoming, IsDanger: true) { IsAvailable = () => review.CanFinishIncoming },
             new DialogButton(DiskUsageDialogsMsg.CopyPreviousToNewName, OwnedAnalysisRecoveryAction.CopyPrevious) { IsAvailable = () => review.CopySource is not null }], closer: closer);

        void File(LocalizedText label, OwnedAnalysisRecoveryFile file)
        {
            if (file.Inventory is { } value)
            {
                Text(SavedAnalysisReplacementDialog.Version(label, value.Bytes, value.StartedUtc, value.ObservedUtc, value.Coverage, value.Taint));
                if (file.Problem is { } problem) Text(Fmt.LabelValue(label, problem));
            }
            else Text(Fmt.LabelValue(label, file.Present ? Fmt.Sentences(DiskUsageDialogsMsg.VersionUnavailableText, file.Problem) : DiskUsageDialogsMsg.VersionAbsentText));
        }
    }
}
