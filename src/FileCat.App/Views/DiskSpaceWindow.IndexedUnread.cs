using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        /// <summary>
        /// M-05 in the private-index view: Coverage details names what the scan could not read, as the memory view does:
        /// each item's path and reason (I-01), with Reveal (selects it in a panel), Show in results and Rescan. The items
        /// come from the recorded issues, read when the details open.
        /// </summary>
        private async Task<Control?> UnreadItemsListAsync(DialogCloser closer)
        {
            if (_disposed || _actualWork.HasUnconfirmedClose) return null;
            AnalysisDatasetUnreadItems unread;
            try { unread = await _source.ReadUnreadItemsAsync(DiskSpaceViewModel.UnreadItemsShown, _selectionLifetime.Token); }
            catch (OperationCanceledException) { return null; }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                return new TextBlock { Text = "The items this scan could not read are unavailable: " + AnalysisNames.Display(error.Message, 300), TextWrapping = TextWrapping.Wrap };
            }
            if (_disposed || unread.Items.IsEmpty) return null;
            var rows = new StackPanel { Spacing = 12 };
            AutomationProperties.SetName(rows, "Items the scan could not read");
            foreach (var item in unread.Items.Select(item => (Item: item, Path: UnreadPath(item))).OrderBy(row => row.Item.Node.Kind == AnalysisKind.Directory ? 0 : 1)
                .ThenBy(row => row.Path, StringComparer.CurrentCultureIgnoreCase))
                rows.Children.Add(UnreadItemRow(item.Item, item.Path, closer));
            var list = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock
                {
                    Text = unread.Total == 1 ? "1 item couldn't be read" : unread.Total.ToString("N0", CultureInfo.CurrentCulture) + " items couldn't be read",
                    FontWeight = FontWeight.SemiBold
                },
                new ScrollViewer { Content = rows, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            } };
            if (unread.Total > unread.Items.Length)
                list.Children.Add(new TextBlock { Text = $"Showing {unread.Items.Length:N0} of {unread.Total:N0}. The recipe “Unmeasured and unreadable locations” lists every one.", TextWrapping = TextWrapping.Wrap });
            if (unread.SampledIssues)
                list.Children.Add(new TextBlock { Text = "This capture keeps a sample of its issues, so more items may not have been read.", TextWrapping = TextWrapping.Wrap });
            return list;
        }

        /// <summary>The item's recorded path, from its location's display path and its ancestors' names.</summary>
        private string UnreadPath(AnalysisDatasetUnreadItem item)
        {
            var root = _source.Descriptor.Roots.FirstOrDefault(binding => binding.Id == item.Node.RootId);
            if (root is null) return AnalysisNames.DisplayName(item.Node, 256);
            var parts = new[] { item.Node }.Concat(item.Ancestors)
                .Select(node => new AnalysisClipboardPath.Part(node.Name, node.NameEncoding, node.RawName, node.ParentId == 0));
            var (path, refusal) = AnalysisClipboardPath.Format(root, parts);
            return path is not null ? DiskSpaceViewModel.WithoutLongPathPrefix(AnalysisNames.DisplayPath(path, root.NameRules))
                : AnalysisNames.DisplayName(item.Node, 256) + " · " + refusal;
        }

        private Control UnreadItemRow(AnalysisDatasetUnreadItem item, string shownPath, DialogCloser closer)
        {
            var (reason, advice) = AnalysisReadFailure.Describe(item.Issue.Code);
            bool folder = item.Node.Kind == AnalysisKind.Directory;
            string kind = folder ? "folder" : "file", name = AnalysisNames.DisplayName(item.Node, 256);
            var path = new TextBlock { Text = shownPath, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
            AutomationProperties.SetName(path, "Unread " + kind + ": " + shownPath);
            var why = new TextBlock { Text = reason + " · " + advice, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(why, "Why " + name + " couldn't be read: " + reason);
            ToolTip.SetTip(why, UnreadIssueTip(item.Issue));
            var reveal = UnreadAction("Reveal", "Reveal " + name + " in panel", UnreadRevealRefusal(item),
                "Verify this " + kind + " and open the folder that holds it in the workspace, with it selected.");
            var show = UnreadAction("Show in results", "Show " + name + " in results", _actualWork.HasUnconfirmedClose ? "Source cleanup could not be verified." : null,
                "Open the captured folder that holds this " + kind + " in this view, with it selected.");
            var rescan = UnreadAction("Rescan", "Rescan " + name, UnreadRescanRefusal(item),
                folder ? "Refresh this folder in a new tab; this result stays as it is." : "Refresh the folder that holds this file in a new tab; this result stays as it is.");
            reveal.Click += (_, _) => closer.Close(new Func<Task>(() => RevealUnreadAsync(item)));
            show.Click += (_, _) => closer.Close(new Func<Task>(() => ShowCapturedFolderAsync(item.Node.Id, inParent: true)));
            rescan.Click += (_, _) => closer.Close(new Func<Task>(() => StartBranchRefreshAsync(UnreadRescanFolder(item) ?? 0)));
            return new StackPanel { Spacing = 3, Children =
            {
                path, why, new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { reveal, show, rescan } }
            } };
        }

        private static Button UnreadAction(string content, string name, string? refusal, string help)
        {
            var button = new Button { Content = content };
            Offer(button, refusal, help);
            AutomationProperties.SetName(button, name);
            return button;
        }

        private string? UnreadRevealRefusal(AnalysisDatasetUnreadItem item)
        {
            if (_services?.SelectAnalysisPanelTarget is null) return "The main FileCat workspace is unavailable.";
            if (PanelRevealRefusal(_services, _runtimeAcquisition, item.Node.Id) is { } refusal) return refusal;
            if (item.Node.ParentId == 0) return "This is a scanned location itself. Analyze the folder that holds it to select it there.";
            return item.Node is { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true, ObservedIdentity: not null }
                ? null : "Its identity was not recorded, so FileCat cannot verify it on disk.";
        }

        private string? UnreadRescanRefusal(AnalysisDatasetUnreadItem item) =>
            UnreadRescanFolder(item) is null ? RootFileRescanRefusal :
            _runtimeBranchCancel is not null || _runtimeRescanCancel is not null ? "An analysis refresh is already running." :
            _runtimeAcquisition is not { HasRuntimeBranchContext: true } ? "Available from a finished live result after its sources finish closing." :
            _actualWork.HasUnconfirmedClose ? "Source cleanup could not be verified." :
            !_window._admissionPool.HasCapacity ? _window._admissionPool.Refusal : null;

        private async Task RevealUnreadAsync(AnalysisDatasetUnreadItem item)
        {
            if (_disposed || _window._dialogs.IsOpen || UnreadRevealRefusal(item) is not null) return;
            using var work = _actualWork.Enter();
            Interaction(true);
            try
            {
                await _window.RevealPathAsync(_services!, _runtimeAcquisition!, _source.Descriptor.Identity, item.Node.Id, _selectionLifetime.Token,
                    selectFolder: item.Node.Kind == AnalysisKind.Directory);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _inspectorStatus.Text = "Reveal unavailable. " + AnalysisNames.Display(error.Message, 380);
            }
            finally { Interaction(false); }
        }
    }
}
