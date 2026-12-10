using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        private readonly Button _copyCapturedPath = new() { Content = "Copy path", IsEnabled = false };
        private string? _clipboardPath, _clipboardRefusal;

        private void SetClipboardInspection(AnalysisExplorerInspection? detail)
        {
            if (detail is null) _inspectionReading.IsVisible = false;
            (string? path, string refusal) = detail switch
            {
                null => (null, "Choose a captured entry with a literal path."),
                { AncestorsComplete: false } => (null, "The full captured ancestry exceeds the inspector limit. The inventory retains its raw names."),
                _ when _explorer.Descriptor.Roots.SingleOrDefault(root => root.Id == detail.Row.Path.RootId) is { } root =>
                    AnalysisClipboardPath.Format(root, ClipboardAncestry(detail)),
                _ => (null, "No location was recorded for this entry.")
            };
            _clipboardPath = path; _clipboardRefusal = path is null ? refusal : null;
            RefreshClipboardButton();
        }

        // M-16: it says why there is no path to copy.
        private void RefreshClipboardButton() => Offer(_copyCapturedPath, _disposed ? "This analysis is closed." :
            _focus == 0 ? "Select an entry in the chart or the list first." :
            _shownInspection?.Row.Path.Id != _focus ? "The selected entry's details are being read." :
            _clipboardPath is null ? _clipboardRefusal ?? "This entry has no recorded path to copy." : null, "Copy the literal path from the captured inventory.");

        private async Task CopyCapturedPathAsync()
        {
            if (!_copyCapturedPath.IsEnabled || _shownInspection?.Row.Path.Id != _focus || _clipboardPath is not { } path) return;
            await CopyCapturedTextAsync(path, "the path");
        }

        /// <param name="what">What is copied, for the status line's confirmation (L-17).</param>
        private async Task CopyCapturedTextAsync(string? text, string what)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;
            using var work = _actualWork.Enter();
            if (_window.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                // L-17: the status line says that the clipboard changed, and with what.
                if (!_disposed) _status.Text = CopiedMessage(what);
            }
            else _inspectorStatus.Text = "The clipboard is unavailable.";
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
