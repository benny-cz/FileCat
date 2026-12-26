using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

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
                return new TextBlock { Text = DiskUsageWindowMsg.UnreadItemsUnavailable(ErrorText.ForPeople(error)), TextWrapping = TextWrapping.Wrap };
            }
            if (_disposed || unread.Items.IsEmpty) return null;
            var rows = new StackPanel { Spacing = 12 };
            AutomationProperties.SetName(rows, DiskUsageWindowMsg.ItemsScanCouldNotRead);
            foreach (var item in unread.Items.Select(item => (Item: item, Path: UnreadPath(item))).OrderBy(row => row.Item.Node.Kind == AnalysisKind.Directory ? 0 : 1)
                .ThenBy(row => row.Path, StringComparer.CurrentCultureIgnoreCase))
                rows.Children.Add(UnreadItemRow(item.Item, item.Path, closer));
            var list = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock
                {
                    Text = DiskUsageWindowMsg.CountItemsCouldntRead(unread.Total),
                    FontWeight = FontWeight.SemiBold
                },
                new ScrollViewer { Content = rows, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            } };
            if (unread.Total > unread.Items.Length)
                list.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.ShowingSomeUnreadItems(unread.Items.Length, unread.Total), TextWrapping = TextWrapping.Wrap });
            if (unread.SampledIssues)
                list.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.ThisCaptureKeepsSampleItsIssues, TextWrapping = TextWrapping.Wrap });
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
                : Fmt.Parts(DialogText.WholeName(AnalysisNames.DisplayName(item.Node, 256)), refusal);
        }

        private Control UnreadItemRow(AnalysisDatasetUnreadItem item, string shownPath, DialogCloser closer)
        {
            var (reason, advice) = AnalysisReadFailure.Describe(item.Issue.Code);
            bool folder = item.Node.Kind == AnalysisKind.Directory;
            var kind = folder ? AnalysisKind.Directory : AnalysisKind.File; string name = AnalysisNames.DisplayName(item.Node, 256);
            var path = new TextBlock { Text = shownPath, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
            AutomationProperties.SetName(path, DiskUsageWindowMsg.UnreadItemName(kind, PathValue.Shown(shownPath)));
            var why = new TextBlock { Text = Fmt.Parts(reason, advice), TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(why, DiskUsageWindowMsg.WhyUnread(name, reason));
            ToolTip.SetTip(why, UnreadIssueTip(item.Issue));
            var reveal = UnreadAction(DiskUsageWindowMsg.RevealItem, DiskUsageWindowMsg.RevealItemName(name), UnreadRevealRefusal(item), DiskUsageWindowMsg.RevealItemHelp(kind));
            var show = UnreadAction(DiskUsageWindowMsg.ShowInResults, DiskUsageWindowMsg.ShowItemInResults(name), _actualWork.HasUnconfirmedClose ? DiskUsageWindowMsg.SourceCleanupCouldNotVerifiedText : null, DiskUsageWindowMsg.ShowInViewHelp(kind));
            var rescan = UnreadAction(DiskUsageWindowMsg.RescanItem, DiskUsageWindowMsg.RescanItemName(name), UnreadRescanRefusal(item), DiskUsageWindowMsg.RescanItemHelp(kind));
            reveal.Click += (_, _) => closer.Close(new Func<Task>(() => RevealUnreadAsync(item)));
            show.Click += (_, _) => closer.Close(new Func<Task>(() => ShowCapturedFolderAsync(item.Node.Id, inParent: true)));
            rescan.Click += (_, _) => closer.Close(new Func<Task>(() => StartBranchRefreshAsync(UnreadRescanFolder(item) ?? 0)));
            return new StackPanel { Spacing = 3, Children =
            {
                path, why, new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { reveal, show, rescan } }
            } };
        }

        private static Button UnreadAction(string content, string name, LocalizedText? refusal, string help)
        {
            var button = new Button { Content = content };
            Offer(button, refusal, help);
            AutomationProperties.SetName(button, name);
            return button;
        }

        private LocalizedText? UnreadRevealRefusal(AnalysisDatasetUnreadItem item)
        {
            if (_services?.SelectAnalysisPanelTarget is null) return DiskUsageWindowMsg.MainFileCatWorkspaceUnavailableText;
            if (PanelRevealRefusal(_services, _runtimeAcquisition, item.Node.Id) is { } refusal) return refusal;
            if (item.Node.ParentId == 0) return DiskUsageWindowMsg.ThisScannedLocationItselfAnalyzeFolderText;
            return item.Node is { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true, ObservedIdentity: not null }
                ? null : DiskUsageWindowMsg.ItsIdentityNotRecordedSoFileCatText;
        }

        private LocalizedText? UnreadRescanRefusal(AnalysisDatasetUnreadItem item) =>
            UnreadRescanFolder(item) is null ? RootFileRescanRefusal :
            _runtimeBranchCancel is not null || _runtimeRescanCancel is not null ? DiskUsageWindowMsg.AnalysisRefreshAlreadyRunningText :
            _runtimeAcquisition is not { HasRuntimeBranchContext: true } ? DiskUsageWindowMsg.AvailableFromFinishedLiveResultAfterText :
            _actualWork.HasUnconfirmedClose ? DiskUsageWindowMsg.SourceCleanupCouldNotVerifiedText :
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
                if (!_disposed) _inspectorStatus.Text = DiskUsageWindowMsg.RevealUnavailable(ErrorText.ForPeople(error));
            }
            finally { Interaction(false); }
        }
    }
}
