using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        private readonly Button _copyCapturedPath = new() { Content = DiskUsageWindow2Msg.CopyPath, IsEnabled = false };
        private string? _clipboardPath;
        private LocalizedText? _clipboardRefusal;

        private void SetClipboardInspection(AnalysisExplorerInspection? detail)
        {
            if (detail is null) _inspectionReading.IsVisible = false;
            (string? path, LocalizedText? refusal) = detail switch
            {
                null => (null, DiskUsageMsg.ChooseEntryWithPathText),
                { AncestorsComplete: false } => (null, DiskUsageWindowMsg.AncestryExceedsInspectorLimitText),
                _ when _explorer.Descriptor.Roots.SingleOrDefault(root => root.Id == detail.Row.Path.RootId) is { } root =>
                    AnalysisClipboardPath.Format(root, ClipboardAncestry(detail)),
                _ => (default(string), DiskUsageMsg.NoLocationRecordedText)
            };
            _clipboardPath = path; _clipboardRefusal = path is null ? refusal : null;
            RefreshClipboardButton();
        }

        // M-16: it says why there is no path to copy.
        private void RefreshClipboardButton() => Offer(_copyCapturedPath, _disposed ? DiskUsageMsg.ThisAnalysisClosedText :
            _focus == 0 ? DiskUsageWindowMsg.SelectEntryChartListFirstText :
            _shownInspection?.Row.Path.Id != _focus ? DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText :
            _clipboardPath is null ? _clipboardRefusal ?? DiskUsageWindowMsg.ThisEntryHasNoRecordedPathText : null, DiskUsageWindowMsg.CopyLiteralPathFromCapturedInventory);

        private async Task CopyCapturedPathAsync()
        {
            if (!_copyCapturedPath.IsEnabled || _shownInspection?.Row.Path.Id != _focus || _clipboardPath is not { } path) return;
            await CopyCapturedTextAsync(path, AnalysisCopied.Path);
        }

        /// <param name="what">What is copied, for the status line's confirmation (L-17).</param>
        private async Task CopyCapturedTextAsync(string? text, AnalysisCopied what)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;
            using var work = _actualWork.Enter();
            if (_window.Clipboard is { } clipboard)
            {
                await CopyAsync(clipboard, text, what);
                // L-17: the status line says that the clipboard changed, and with what.
                if (!_disposed) _status.Text = CopiedMessage(what);
            }
            else _inspectorStatus.Text = DiskUsageWindow2Msg.ClipboardUnavailable;
        }

        private static IEnumerable<AnalysisClipboardPath.Part> ClipboardAncestry(AnalysisExplorerInspection detail)
        {
            var leaf = detail.Row.Path;
            yield return new(leaf.Name, leaf.NameEncoding, leaf.RawName, leaf.ParentId == 0);
            for (int index = detail.Ancestors.Length - 1; index >= 0; index--)
            {
                var part = detail.Ancestors[index];
                yield return new(part.Name, part.NameEncoding, part.RawName, part.ParentId == 0);
            }
        }
    }
}
