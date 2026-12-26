using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Fresh user intent over a displayed policy. This result is not a persisted approval or a storage capability.</summary>
internal static class AnalysisRollingHistoryPolicyDialog
{
    internal static async Task<bool> ConfirmAsync(IDialogService dialogs, AnalysisRollingHistoryPolicy current,
        AnalysisRollingHistoryPolicy proposed, string directory)
    {
        ArgumentNullException.ThrowIfNull(dialogs); ArgumentNullException.ThrowIfNull(current); ArgumentNullException.ThrowIfNull(proposed);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory); current.Validate(); proposed.Validate();
        if (current == proposed) return false;
        var body = new StackPanel { Spacing = 8 };
        void Text(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Text(DiskUsageDialogsMsg.HistoryPolicyExplanation);
        Text(DiskUsageDialogsMsg.FolderLine(PathValue.Local(directory)));
        Text(Describe(DiskUsageDialogsMsg.CurrentPolicyText, current)); Text(Describe(DiskUsageDialogsMsg.ProposedPolicyText, proposed));
        if (proposed.Enabled)
            Text(DiskUsageDialogsMsg.PruningExplanation);
        else
            Text(Fmt.Sentences(current.Enabled ? DiskUsageDialogsMsg.HistoryWillBeOffText : DiskUsageDialogsMsg.HistoryStaysOffText, DiskUsageDialogsMsg.CaptureAndPruningStopText));
        Text(DiskUsageDialogsMsg.OnlyRollingHistoryAffected);
        string preserve = current.Enabled ? DiskUsageDialogsMsg.KeepCurrentPolicy : DiskUsageDialogsMsg.LeaveHistoryOff;
        string apply = proposed.Enabled ? (current.Enabled ? DiskUsageDialogsMsg.ApplyRetention : DiskUsageDialogsMsg.EnableHistoryAndPruning)
            : current.Enabled ? DiskUsageDialogsMsg.TurnOffHistory : DiskUsageDialogsMsg.UpdateLimitsLeaveOff;
        string title = proposed.Enabled ? (current.Enabled ? DiskUsageDialogsMsg.ChangeRollingHistory : DiskUsageDialogsMsg.EnableRollingHistory)
            : current.Enabled ? DiskUsageDialogsMsg.TurnOffRollingHistory : DiskUsageDialogsMsg.UpdateDisabledLimits;
        var result = await dialogs.ShowCustomAsync(title, body,
            [new DialogButton(preserve, false, IsDefault: true, IsCancel: true), new DialogButton(apply, true, IsDanger: proposed.Enabled)]);
        return result is true;
    }

    private static LocalizedText Describe(LocalizedText label, AnalysisRollingHistoryPolicy policy) => Fmt.LabelValue(label, Fmt.Parts(
        policy.Enabled ? DiskUsageDialogsMsg.HistoryEnabledText : DiskUsageDialogsMsg.HistoryOffText, DiskUsageDialogsMsg.UpToAnalysesText(policy.MaximumEntries),
        DiskUsageDialogsMsg.DaysCountText(policy.MaximumAgeDays), DiskUsageDialogsMsg.SizeWhicheverFirstText(policy.MaximumBytes, policy.MaximumBytes)));
}
