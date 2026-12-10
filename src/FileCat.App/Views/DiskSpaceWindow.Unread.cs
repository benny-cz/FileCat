using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    /// <summary>
    /// The folder a rescan of an unread item refreshes: the folder itself, or the folder that holds a file. Null for a file
    /// scanned as a location of its own ("Choose files…"), which no captured folder holds (review round 1, #7).
    /// </summary>
    internal static ulong? UnreadRescanFolder(AnalysisDatasetUnreadItem item) =>
        item.Node.Kind == AnalysisKind.Directory ? item.Node.Id : item.Node.ParentId is > 0 and var parent ? parent : null;

    /// <summary>
    /// The folder a branch refresh works on: the one asked for, else the selected one. Review round 1, #7: a request for no
    /// folder (0) refreshes nothing; it never falls back to the selected folder, an unrelated one.
    /// </summary>
    internal static ulong? BranchTarget(ulong? requested, ulong? selected) => requested is { } folder ? folder > 0 ? folder : null : selected;

    /// <summary>Why an unread file scanned as a location of its own cannot be rescanned on its own, in either view.</summary>
    internal const string RootFileRescanRefusal = "This file is a scanned location itself, so no captured folder holds it. Use Rescan all to read it again.";

    /// <summary>
    /// Why the memory view's Rescan of an unread item is unavailable, or null. Review round 2, nit a: in the folder
    /// hierarchy, an item with no folder to refresh is a file scanned as a location of its own, which the reason says,
    /// rather than asking to group by folders.
    /// </summary>
    internal static string? MemoryUnreadRescanRefusal(bool refreshing, bool live, AnalysisGroupingDimension? grouping, bool hasFolder, string? capacity) =>
        refreshing ? "A branch refresh is already running." :
        !live ? "Available from a finished live result after its sources finish closing." :
        grouping != AnalysisGroupingDimension.FolderHierarchy ? "Group the results by folders, or use Rescan all." :
        !hasFolder ? RootFileRescanRefusal : capacity;

    /// <summary>
    /// An unread item's recorded code and state, one hover away. Review round 1, #14: the code is escaped, since an imported
    /// inventory may record any code without NUL, control and format characters included.
    /// </summary>
    internal static string UnreadIssueTip(AnalysisIssue issue) => AnalysisReadFailure.Recorded(issue);

    private sealed partial class SessionView
    {
        /// <summary>
        /// M-05: Coverage details names what the scan could not read: each item's path, why (I-01) and what to do about
        /// it, with Reveal (selects it in a panel), Show in results and Rescan. These are the qualifying issues of the
        /// recipe "Unmeasured and unreadable locations".
        /// </summary>
        private async Task<Control?> UnreadItemsListAsync(DialogCloser closer)
        {
            var (items, total) = await Model.UnreadItemsAsync();
            if (items.IsEmpty || _disposed) return null;
            var rows = new StackPanel { Spacing = 12 };
            AutomationProperties.SetName(rows, "Items the scan could not read");
            foreach (var item in items) rows.Children.Add(UnreadItemRow(item, closer));
            var heading = new TextBlock
            {
                Text = total == 1 ? "1 item couldn't be read" : total.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " items couldn't be read",
                FontWeight = FontWeight.SemiBold
            };
            var list = new StackPanel { Spacing = 8, Children =
            {
                heading,
                new ScrollViewer { Content = rows, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            } };
            if (total > items.Length)
                list.Children.Add(new TextBlock
                {
                    Text = $"Showing {items.Length:N0} of {total:N0}. The recipe “Unmeasured and unreadable locations” lists every one.",
                    TextWrapping = TextWrapping.Wrap
                });
            return list;
        }

        private Control UnreadItemRow(AnalysisUnreadItem item, DialogCloser closer)
        {
            var (reason, advice) = AnalysisReadFailure.Describe(item.Issue.Code);
            string kind = item.IsFolder ? "folder" : "file";
            var path = new TextBlock { Text = item.Path, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
            AutomationProperties.SetName(path, "Unread " + kind + ": " + item.Path);
            var why = new TextBlock { Text = reason + " · " + advice, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(why, "Why " + item.Name + " couldn't be read: " + reason);
            // The recorded code stays one hover away for people who want it.
            ToolTip.SetTip(why, UnreadIssueTip(item.Issue));
            var reveal = UnreadAction("Reveal", "Reveal " + item.Name + " in panel", UnreadRevealRefusal(item),
                "Verify this " + kind + " and open the folder that holds it in the workspace, with it selected.");
            var show = UnreadAction("Show in results", "Show " + item.Name + " in results", UnreadShowRefusal(),
                "Open the folder that holds this " + kind + " in this table, with it focused.");
            var rescan = UnreadAction("Rescan", "Rescan " + item.Name, UnreadRescanRefusal(item),
                item.IsFolder ? "Refresh this folder in a new tab; this result stays as it is."
                    : "Refresh the folder that holds this file in a new tab; this result stays as it is.");
            reveal.Click += (_, _) => closer.Close(new Func<Task>(() => RevealUnreadAsync(item)));
            show.Click += (_, _) => closer.Close(new Func<Task>(() => { Model.ShowInResults(item.Key); return Task.CompletedTask; }));
            rescan.Click += (_, _) => closer.Close(new Func<Task>(() => RescanUnreadAsync(item)));
            return new StackPanel { Spacing = 3, Children =
            {
                path, why, new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { reveal, show, rescan } }
            } };
        }

        private static Button UnreadAction(string content, string name, string? refusal, string help)
        {
            var button = new Button { Content = content };
            ToolTip.SetShowOnDisabled(button, true);
            UpdatePanelCommand(button, refusal, help);
            AutomationProperties.SetName(button, name);
            return button;
        }

        private string? UnreadRevealRefusal(AnalysisUnreadItem item)
        {
            if (Model.HistoryServices?.SelectAnalysisPanelTarget is null) return "The main FileCat workspace is unavailable.";
            if (PanelRevealRefusal(Model.HistoryServices, Model.BranchRuntime, item.NodeId) is { } refusal) return refusal;
            if (item.Node.ParentId == 0) return "This is a scanned location itself. Analyze the folder that holds it to select it there.";
            return item.Node is { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true, ObservedIdentity: not null }
                ? null : "Its identity was not recorded, so FileCat cannot verify it on disk.";
        }

        private string? UnreadShowRefusal() => Model.Tree?.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy
            ? null : "Group the results by folders to show it in the table.";

        /// <summary>The folder a rescan of the item refreshes: the folder itself, or the folder that holds a file.</summary>
        private string? UnreadRescanFolder(AnalysisUnreadItem item)
        {
            if (Model.Tree is not { GroupingDimension: AnalysisGroupingDimension.FolderHierarchy } tree) return null;
            string folder = item.IsFolder ? item.Key : tree.ParentOf(item.Key);
            return tree.Items.GetValueOrDefault(folder) is { Kind: AnalysisKind.Directory, NodeId: not null } ? folder : null;
        }

        private string? UnreadRescanRefusal(AnalysisUnreadItem item) => MemoryUnreadRescanRefusal(_branchRefresh is not null, Model.BranchRuntime is not null,
            Model.Tree?.GroupingDimension, UnreadRescanFolder(item) is not null, _window._admissionPool.HasCapacity ? null : _window._admissionPool.Refusal);

        private async Task RevealUnreadAsync(AnalysisUnreadItem item)
        {
            if (_disposed || _window._dialogs.IsOpen || UnreadRevealRefusal(item) is not null || Model.Tree?.Snapshot.Identity is not { } revision) return;
            using var work = _actualWork.Enter();
            Model.Interaction(true);
            try
            {
                await _window.RevealPathAsync(Model.HistoryServices!, Model.BranchRuntime!, revision, item.NodeId, Model.HistoryLifetime,
                    selectFolder: item.IsFolder);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _actualWork.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus("Reveal unavailable. " + AnalysisNames.Display(error.Message, 380));
            }
            finally { Model.Interaction(false); }
        }

        private async Task RescanUnreadAsync(AnalysisUnreadItem item)
        {
            if (_disposed || UnreadRescanRefusal(item) is not null || UnreadRescanFolder(item) is not { } folder) return;
            // The branch refresh works on the focused folder.
            Model.ShowInResults(folder); Model.Focus(folder);
            await StartBranchRefreshAsync();
        }
    }
}
