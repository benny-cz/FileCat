using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static LocalizedText? CopyReviewRefusal(AnalysisIndexedAcquisition? runtime, int count)
    {
        if (runtime?.CanReviewContentReads != true)
            return DiskUsageWindow2Msg.CopyNeedsLiveNtfsText;
        return count > ReviewedAnalysisCopyOperation.MaximumEntries
            ? DiskUsageWindow2Msg.CopyReviewLimitText(ReviewedAnalysisCopyOperation.MaximumEntries)
            : null;
    }

    private async Task<string?> ChooseReviewedCopyAsync(AnalysisIndexedAcquisition runtime, SessionIdentity identity,
        ImmutableHashSet<ulong> paths, CancellationToken lifetime)
    {
        if (CopyReviewRefusal(runtime, paths.Count) is { } refusal) return refusal;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime, _indexedLifetime.Token);
        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = DiskUsageWindow2Msg.ChooseCopyDestination, AllowMultiple = false });
        using var picked = new PickedStorageItems(items);
        token.ThrowIfCancellationRequested();
        if (items.Count == 0) return null;
        string folder = items[0].TryGetLocalPath() ?? throw Fault.New<NotSupportedException>(DiskUsageWindow2Msg.ChooseLocalNtfsFolderText);

        var preparing = runtime.PrepareReviewedCopyAsync(identity, paths, folder, token);
        if (!preparing.IsCompleted)
        {
            var closer = new DialogCloser();
            using var closeOnExit = token.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
            try
            {
                var cancel = _dialogs.ShowCustomAsync(DiskUsageWindow2Msg.CheckingReviewedCopy,
                    CopyReviewText(DiskUsageWindow2Msg.CheckingCopyBindings),
                    [new(DiskUsageWindow2Msg.CancelKeepFiles, false, IsDefault: true, IsCancel: true)], closer: closer);
                if (await Task.WhenAny(preparing, cancel) == cancel) cancellation.Cancel();
            }
            catch
            {
                cancellation.Cancel();
                try { await using var abandoned = await preparing; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                throw;
            }
            finally { closer.Close(null); }
        }
        await using var review = await preparing;
        if (token.IsCancellationRequested) return null;
        var included = await ReviewCopyChoicesAsync(_dialogs, review.Destination, review.Rows, token);
        if (included is null) return null;
        var job = await review.SubmitAsync(included, token);
        return DiskUsageWindow2Msg.ReviewedCopySubmitted(included.Count, job.ShortId);
    }

    internal static async Task<ImmutableHashSet<ulong>?> ReviewCopyChoicesAsync(IDialogService dialogs, string destination,
        ImmutableArray<AnalysisReviewedCopyRow> rows, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var included = rows.Where(row => row.Refusal is null).Select(row => row.PathId).ToHashSet();
        var count = CopyReviewText("");
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        var conflict = CopyReviewText("");
        AutomationProperties.SetLiveSetting(conflict, AutomationLiveSetting.Polite);
        var confirm = new DialogButtonPresentation(new(DiskUsageWindow2Msg.QueueReviewedCopy));
        var list = new StackPanel { Spacing = 7 };
        foreach (var row in rows)
        {
            if (row.Refusal is { } problem)
            {
                list.Children.Add(CopyReviewText(Fmt.Lines(row.DisplayPath, DiskUsageWindow2Msg.SkippedBecauseText(problem))));
                continue;
            }
            var include = new CheckBox
            {
                IsChecked = true,
                Content = CopyReviewText(Fmt.Lines(row.DisplayPath,
                    Fmt.Parts(DiskSpaceViewModel.ExactBytes((ulong)row.Bytes), DiskUsageWindow2Msg.DataStreamsText(row.Streams))))
            };
            AutomationProperties.SetName(include, DiskUsageWindow2Msg.IncludeCopyOf(row.DisplayPath));
            AutomationProperties.SetHelpText(include, DiskUsageWindow2Msg.ClearToSkipFile);
            include.IsCheckedChanged += (_, _) =>
            {
                if (include.IsChecked == true) included.Add(row.PathId);
                else included.Remove(row.PathId);
                Refresh();
            };
            list.Children.Add(include);
        }
        Refresh();
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        var body = new StackPanel { Spacing = 8, Children =
        {
            CopyReviewText(DiskUsageWindow2Msg.DestinationFolder(PathValue.Local(destination))),
            CopyReviewText(DiskUsageWindow2Msg.CopyReviewExplanation),
            CopyReviewText(DiskUsageWindow2Msg.CopiesKeepAttributes),
            count, conflict,
            new ScrollViewer { Content = list, MaxHeight = 330, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
        } };
        var choice = await dialogs.ShowCustomAsync(DiskUsageWindow2Msg.ConfirmReviewedCopy, body,
            [new(DiskUsageWindow2Msg.CancelKeepFiles, false, IsDefault: true, IsCancel: true),
             new(DiskUsageWindow2Msg.QueueReviewedCopy, true) { Presentation = confirm, IsAvailable = CanQueue }],
            closer: closer, resizable: true, behavior: new DialogBehavior { SizeKey = "analysis.reviewed-copy" });
        return choice is true && CanQueue() ? included.ToImmutableHashSet() : null;

        bool HasDuplicateName() => rows.Where(row => included.Contains(row.PathId)).GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Skip(1).Any());
        bool CanQueue() => !cancellation.IsCancellationRequested && included.Count != 0 && !HasDuplicateName();
        void Refresh()
        {
            count.Text = DiskUsageWindow2Msg.IncludedAndSkipped(included.Count, rows.Length - included.Count);
            conflict.IsVisible = HasDuplicateName();
            conflict.Text = conflict.IsVisible ? DiskUsageWindow2Msg.IncludedShareName : "";
            confirm.Update(new(DiskUsageWindow2Msg.QueueCopyOfFiles(included.Count)));
        }
    }

    private static TextBlock CopyReviewText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
