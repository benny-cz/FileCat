using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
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
    private static Button PrimaryPreviewButton()
    {
        var button = new Button { Content = DiskUsageWindowMsg.PreviewFile, IsEnabled = false };
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private static LocalizedText? PreviewRefusal(ulong? path, AnalysisIndexedAcquisition? runtime)
    {
        if (!path.HasValue) return DiskUsageWindowMsg.FocusFileToPreviewText;
        if (!OperatingSystem.IsWindows()) return new AnalysisCapabilities().For(AnalysisVerb.Preview).Reason;
        return runtime?.CanReviewContentReads == true ? null : DiskUsageWindowMsg.PreviewNeedsLiveNtfsText;
    }

    private static void UpdatePreviewButton(Button button, LocalizedText? refusal)
    {
        // M-16: as every command, it says why it is unavailable.
        Offer(button, refusal, DiskUsageWindowMsg.PreviewFileHelp(AnalysisPrimaryContentTarget.PreviewBytes));
    }

    private async Task ShowPrimaryPreviewAsync(AnalysisIndexedAcquisition runtime, SessionIdentity identity, ulong path, CancellationToken lifetime)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var preview = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.ReadingSelectedFile,
            token => runtime.PreviewPrimaryAsync(identity, path, token), cancel.Token,
            DiskUsageWindowMsg.ReadingSelectedFileHelp);
        cancel.Token.ThrowIfCancellationRequested();
        var size = preview.Item.Target.Bytes == 0 ? DiskUsageWindowMsg.ReviewedFileEmptyText : Fmt.Parts(
            preview.BytesShown == preview.Item.Target.Bytes ? DiskUsageWindowMsg.WholeFileShownText(preview.BytesShown)
                : DiskUsageWindowMsg.FirstBytesShownText(preview.BytesShown, preview.Item.Target.Bytes),
            preview.Format);
        var content = new TextBox
        {
            Text = preview.Content, IsReadOnly = true, AcceptsReturn = true, MinHeight = 140, MaxHeight = 460,
            TextWrapping = TextWrapping.Wrap, FontFamily = FontFamily.Parse("monospace"), IsVisible = preview.BytesShown != 0
        };
        AutomationProperties.SetName(content, DiskUsageWindowMsg.LiveFilePreview);
        ScrollViewer.SetVerticalScrollBarVisibility(content, ScrollBarVisibility.Auto);
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = ExactDuplicatePath(preview.Item), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = size, TextWrapping = TextWrapping.Wrap },
                content
            }
        };
        var closer = new DialogCloser();
        using var close = cancel.Token.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        cancel.Token.ThrowIfCancellationRequested();
        try
        {
            await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.FilePreview, body,
                [new DialogButton(DiskUsageDialogsMsg.ClosePreview, false, IsDefault: true, IsCancel: true)], closer: closer, resizable: true,
                behavior: new DialogBehavior { SizeKey = "analysis.file-preview" });
        }
        finally { content.Text = ""; }
    }

    private sealed partial class SessionView
    {
        private readonly Button _previewFile = PrimaryPreviewButton();
        private ulong? FocusedPreviewPath => Model.Selection.Focus is { } key &&
            Model.Tree?.Items.GetValueOrDefault(key) is { Kind: AnalysisKind.File, Synthetic: false, NodeId: { } id } ? id : null;

        private Task PreviewFocusedAsync() => PreviewAsync(FocusedPreviewPath, Model.Tree?.Snapshot.Identity);

        private async Task PreviewAsync(ulong? path, SessionIdentity? identity)
        {
            if (_disposed || _window._dialogs.IsOpen || Model.Comparison is not null) return;
            var runtime = Model.BranchRuntime;
            if (PreviewRefusal(path, runtime) is { } reason) { Model.SetStatus(reason); return; }
            if (identity is null || identity != Model.Tree?.Snapshot.Identity)
            { Model.SetStatus(DiskUsageWindowMsg.RevisionChangedChooseFile); return; }
            using var work = _actualWork.Enter();
            var lifetime = Model.HistoryLifetime;
            Model.Interaction(true);
            try { await _window.ShowPrimaryPreviewAsync(runtime!, identity, path!.Value, lifetime); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _actualWork.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.PreviewUnavailable(ErrorText.ForPeople(error)));
            }
            finally { Model.Interaction(false); }
        }
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _previewFile = PrimaryPreviewButton();
        private ulong? FocusedPreviewPath => _focus != 0 &&
            _shownInspection?.Row.Path is { Kind: AnalysisKind.File } path && path.Id == _focus ? _focus : null;

        private async Task PreviewFocusedAsync()
        {
            if (_disposed || _window._dialogs.IsOpen) return;
            var path = FocusedPreviewPath;
            var runtime = _runtimeAcquisition;
            if (PreviewRefusal(path, runtime) is { } reason) { _status.Text = reason; return; }
            using var work = _actualWork.Enter();
            Interaction(true);
            try { await _window.ShowPrimaryPreviewAsync(runtime!, _source.Descriptor.Identity, path!.Value, _selectionLifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _status.Text = DiskUsageWindowMsg.PreviewUnavailable(ErrorText.ForPeople(error));
            }
            finally { Interaction(false); }
        }
    }
}
