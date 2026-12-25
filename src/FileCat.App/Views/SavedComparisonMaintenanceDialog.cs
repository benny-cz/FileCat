using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal static class SavedComparisonMaintenanceDialog
{
    internal static async Task<bool> ConfirmAsync(IDialogService dialogs, OwnedAnalysisComparisonDeleteReview review, string directory,
        CancellationToken cancellation = default)
    {
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => closer.Close(false)));
        var body = new StackPanel { Spacing = 8 };
        void Text(string value) => body.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Text(DiskUsageDialogsMsg.DeleteComparisonBundle);
        Text(DiskUsageDialogsMsg.NameLine(review.Name));
        Text(DiskUsageDialogsMsg.LocationLine(PathValue.Local(Path.Combine(directory, review.Name))));
        Text(DiskUsageDialogsMsg.ComparisonSize(review.Bytes, review.Bytes));
        Text(DiskUsageDialogsMsg.SavedAt(AnalysisHumanReport.Stamp(review.SavedUtc)));
        if (review.Taint.HasFlag(AnalysisTaint.PrivilegedDerived)) Text(DiskUsageDialogsMsg.ContainsPrivilegedObservations);
        Text(DiskUsageDialogsMsg.DeletionNotErasureInspect);
        return await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.DeleteSavedComparison, body,
            [new DialogButton(DiskUsageDialogsMsg.KeepComparison, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageDialogsMsg.DeleteComparison, true, IsDanger: true)], closer: closer) is true;
    }
}
