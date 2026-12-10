using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Dictionary<Control, ContextMenu> _entryMenus = [];
        private readonly Button _toggleMark = new() { Content = "Mark" };

        /// <summary>
        /// M-12: tiles, sunburst segments and table rows share one context menu. It opens on a right-click (on the entry
        /// under the pointer, which becomes the focused entry), on Shift+F10 and on the Menu key, and each item runs the
        /// same command as its toolbar, inspector or marks-panel button, through the same reviewed route.
        /// </summary>
        private void AddEntryMenus()
        {
            AutomationProperties.SetHelpText(_toggleMark, "Mark or unmark the focused entry. Marks are inert references until reviewed.");
            _toggleMark.Click += (_, _) => Model.ToggleFocusedMark();
            foreach (Control target in new Control[] { _treemap, _sunburst, _list })
            {
                var menu = new ContextMenu();
                AutomationProperties.SetName(menu, "Entry actions");
                menu.Opening += (_, args) =>
                {
                    var items = EntryMenuItems(menu);
                    menu.ItemsSource = items;
                    if (items.Count == 0) args.Cancel = true;
                };
                target.ContextMenu = menu; _entryMenus[target] = menu;
                // The entry under the pointer becomes the focused entry before the menu reads it.
                target.AddHandler(ContextRequestedEvent, (_, args) => FocusEntryAt(target, args), RoutingStrategies.Tunnel);
                target.AddHandler(KeyDownEvent, (_, args) =>
                {
                    if (args.Handled || !(args.Key == Key.Apps || args.Key == Key.F10 && args.KeyModifiers == KeyModifiers.Shift)) return;
                    args.Handled = true;
                    OpenEntryMenu(target);
                }, RoutingStrategies.Tunnel);
            }
        }

        /// <summary>Opens the entry menu of a chart or the table for the focused entry, as Shift+F10 does.</summary>
        internal void OpenEntryMenu(Control target)
        {
            if (_disposed || _window._dialogs.IsOpen || !_entryMenus.TryGetValue(target, out var menu)) return;
            // Opening in code raises no Opening event; build the items for the focused entry here.
            var items = EntryMenuItems(menu);
            if (items.Count == 0) return;
            menu.ItemsSource = items;
            menu.Open(target);
        }

        /// <summary>
        /// The entry under the pointer becomes the focused entry, the way a click makes it: a tile below the table's top
        /// level opens its folders in the table (I-03). Review round 1, #2: where the pointer is over no entry (empty
        /// space, the sunburst's centre, "Other small items"), no menu opens, rather than one for the entry focused before.
        /// </summary>
        private void FocusEntryAt(Control target, ContextRequestedEventArgs args)
        {
            if (_disposed || Model.Tree is not { } tree || !args.TryGetPosition(target, out var point)) return;
            string? key = target switch
            {
                AnalysisChartControl chart => chart.KeyAt(point),
                ListBox list => (list.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is AnalysisTreeItem row ? row.Key : null,
                _ => null
            };
            if (key is null || !tree.Items.ContainsKey(key)) { args.Handled = true; return; }
            if (key != Model.Selection.Focus) ActivateItem(key, false, false);
        }

        private List<Control> EntryMenuItems(ContextMenu menu)
        {
            var items = new List<Control>();
            if (_disposed || Model.Tree is not { } tree || Model.Selection.Focus is not { } focus || !tree.Items.TryGetValue(focus, out var entry)) return items;
            _toggleMark.Content = entry.NodeId is { } id && Model.Selection.Marks.Contains(id) ? "Unmark" : "Mark";
            _toggleMark.IsEnabled = entry.NodeId.HasValue;
            Control[][] groups =
            [
                [_previewFile, _revealInPanel, _openPanelResults, _bindCurrentSource],
                [_copyPath, _copyDetails],
                [_toggleMark, _markMatches, _markMembers, _addToReview],
                [_showHierarchy, _refreshBranch, _reviewCleanup],
            ];
            foreach (var group in groups)
            {
                var shown = group.Select(command => AnalysisCommandMenu.Mirror(command, () => menu.Close())).OfType<MenuItem>().ToArray();
                if (shown.Length == 0) continue;
                if (items.Count != 0) items.Add(new Separator());
                items.AddRange(shown);
            }
            return items;
        }
    }
}
