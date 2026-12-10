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
    /// <summary>How long a right-click's entry menu waits for its captured entry to be read; tests shorten it.</summary>
    internal static TimeSpan IndexedEntryMenuWait { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>
    /// Review round 3, n4: what the inspector's status says when the menu gives up waiting for its entry. Review round 4,
    /// nit 3: there, not in the analysis status, so the read replaces it when it ends and the analysis status keeps its
    /// own notices (the persistence notice among them).
    /// </summary>
    internal const string EntryMenuStillReading = "The selected entry is still being read, so its menu did not open. Press Shift+F10 once its details show.";
    /// <summary>
    /// Review round 4, L-D: what the inspector's status says when a right-clicked group could not be read. The entry
    /// selected before stays inspected, so a menu would act on it; none opens, and the inspector shows the read's error.
    /// </summary>
    internal const string EntryMenuUnreadGroup = "The group could not be read, so its menu did not open. The reason is shown below.";

    private sealed partial class IndexedSessionView
    {
        private readonly Dictionary<Control, ContextMenu> _entryMenus = [];
        /// <summary>The inspection the last focus change started; the entry menu opens once it has read the entry.</summary>
        private Task _inspecting = Task.CompletedTask;

        /// <summary>
        /// M-12 (review round 2, L5): the private-index view's tiles, sunburst segments and table rows share the memory
        /// view's entry menu. It opens on a right-click (on the entry under the pointer, which becomes the selected entry as
        /// a click makes it), on Shift+F10 and on the Menu key, and each item runs the same command as its button. The
        /// captured entry is read before the menu opens, so its items are enabled as their buttons are for that entry.
        /// Over no entry ("Other small items", an accounting bucket, the sunburst's centre, empty space) no menu opens.
        /// </summary>
        private void AddEntryMenus()
        {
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
                target.AddHandler(ContextRequestedEvent, (_, args) =>
                {
                    // The pointer's entry is selected first, and read, before the menu opens.
                    if (!args.TryGetPosition(target, out var point)) return;
                    args.Handled = true;
                    if (FocusEntryAt(target, point)) _ = OpenEntryMenuWhenReadAsync(target);
                }, RoutingStrategies.Tunnel);
                target.AddHandler(KeyDownEvent, (_, args) =>
                {
                    if (args.Handled || !(args.Key == Key.Apps || args.Key == Key.F10 && args.KeyModifiers == KeyModifiers.Shift)) return;
                    args.Handled = true;
                    OpenEntryMenu(target);
                }, RoutingStrategies.Tunnel);
            }
        }

        /// <summary>Opens the entry menu of a chart or the table for the selected entry, as Shift+F10 does.</summary>
        internal void OpenEntryMenu(Control target)
        {
            if (_disposed || _window._dialogs.IsOpen || !_entryMenus.TryGetValue(target, out var menu)) return;
            // Opening in code raises no Opening event; build the items for the selected entry here.
            var items = EntryMenuItems(menu);
            if (items.Count == 0) return;
            menu.ItemsSource = items;
            menu.Open(target);
        }

        private async Task OpenEntryMenuWhenReadAsync(Control target)
        {
            var reading = _inspecting;
            try { await reading.WaitAsync(IndexedEntryMenuWait); }
            catch (TimeoutException)
            {
                // Review round 3, n4: a slow private index leaves the entry selected but unread; say why no menu opened.
                if (!_disposed && ReferenceEquals(reading, _inspecting)) _inspectorStatus.Text = EntryMenuStillReading;
                return;
            }
            catch (OperationCanceledException) { return; }
            if (!ReferenceEquals(reading, _inspecting)) return;
            // Review round 4, L-D: a group that the table's page does not list is inspected only once it is read
            // (InspectChartGroupAsync); its read tells why it failed.
            if (reading is Task<string?> { Result: not null }) { if (!_disposed) _inspectorStatus.Text = EntryMenuUnreadGroup; return; }
            OpenEntryMenu(target);
        }

        /// <summary>
        /// Selects the captured entry under the pointer as a click does, without opening it; false over no entry. A tile
        /// or segment stands for a captured path or group; a row for the path, group or member it lists.
        /// </summary>
        private bool FocusEntryAt(Control target, Point point)
        {
            if (_disposed || _window._dialogs.IsOpen) return false;
            if (target is AnalysisChartControl chart)
            {
                if (chart.KeyAt(point) is not { } key) return false;
                if (_grouping is not null)
                {
                    // Review round 3, M2: a group is a synthetic item with its definition, and an entry of the menu like a
                    // member; remainders and the shared-charge tile have neither, and open none.
                    if (_groupPage is not { } page || !page.Chart.Items.TryGetValue(key, out var grouped) ||
                        grouped.GroupDefinition is null && grouped.NodeId is null) return false;
                }
                else if (_shownChart is not { } shown || !shown.Items.TryGetValue(key, out var item) || item.Synthetic || item.NodeId is null) return false;
                ActivateChart(key, false, false);
                return true;
            }
            if ((_list.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is not { } container ||
                _list.ItemFromContainer(container) is not { } row) return false;
            if (!ReferenceEquals(_list.SelectedItem, row)) _list.SelectedItem = row;
            container.Focus();
            return true;
        }

        private List<Control> EntryMenuItems(ContextMenu menu)
        {
            var items = new List<Control>();
            if (_disposed || _focus == 0 && _groupFocus is null && _list.SelectedItem is null) return items;
            Control[][] groups =
            [
                [_previewFile, _revealInPanel, _showCapturedFolder, _bindIndexedSource],
                [_copyCapturedPath, _copyInspectorDetails],
                [_markFocused, _markMatches, _markMembers, _stageBasket],
                [_runtimeBranch, _reviewCleanup],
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
