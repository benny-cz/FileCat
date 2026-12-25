using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal enum SavedAnalysisMaintenanceAction { Delete, Restore, Replacement }

internal static class SavedAnalysisMaintenanceDialog
{
    internal static async Task<bool> ConfirmAsync(IDialogService dialogs, OwnedAnalysisDeleteReview review, string directory, bool restore)
    {
        var entry = review.Entry;
        var body = new StackPanel { Spacing = 8 };
        void Text(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Text(restore ? DiskUsageDialogsMsg.RestoreToCatalog : review.PayloadPresent ? DiskUsageDialogsMsg.DeleteSavedInventory : DiskUsageDialogsMsg.FinishRemovingRecord);
        Text(DiskUsageDialogsMsg.NameLine(entry.Name));
        Text(DiskUsageDialogsMsg.LocationLine(PathValue.Local(Path.Combine(directory, entry.Name))));
        Text(DiskUsageDialogsMsg.CapturedInventorySize(entry.Bytes, entry.Bytes));
        Text(DiskUsageDialogsMsg.SavedAt(AnalysisHumanReport.Stamp(entry.SavedUtc)));
        if (entry.Taint.HasFlag(AnalysisTaint.PrivilegedDerived)) Text(DiskUsageDialogsMsg.ContainsPrivilegedObservations);
        if (!restore) Text(DiskUsageDialogsMsg.DeletionNotErasureMetadata);
        var result = await dialogs.ShowCustomAsync(restore ? DiskUsageDialogsMsg.RestoreNamedAnalysisTitle : DiskUsageDialogsMsg.DeleteNamedAnalysis, body,
            restore ? [new DialogButton(DiskUsageDialogsMsg.LeavePending, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.RestoreNamedAnalysis, true)]
                : [new DialogButton(DiskUsageDialogsMsg.KeepAnalysis, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.DeleteAnalysis, true, IsDanger: true)]);
        return result is true;
    }
}
