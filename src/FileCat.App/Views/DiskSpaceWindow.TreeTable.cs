using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static readonly Geometry CollapsedGlyph = Geometry.Parse("M3,1 L8,6 L3,11");
    private static readonly Geometry ExpandedGlyph = Geometry.Parse("M1,3 L6,8 L11,3");

    private sealed partial class SessionView
    {
        /// <summary>I-03: how far a row sits in from its folder's row.</summary>
        private const double TreeIndent = 16;
        private const double TreeExpanderSize = 16;
        /// <summary>
        /// Review round 1, #13: the arrow's hit area, 24 px square (WCAG 2.5.8), over the 16 px room it takes in the row, so
        /// names line up as before and the arrow reaches into the spacing around it.
        /// </summary>
        internal const double TreeExpanderTarget = 24;

        /// <summary>
        /// I-03: a folder row's arrow, pointing right while it is closed and down while it is open; a click opens or closes
        /// it without moving the selection. Other rows keep the arrow's room, so names at one depth line up.
        /// </summary>
        private Control TreeExpander(AnalysisTreeItem item, LocalizedText caption, AnalysisTableRow? place)
        {
            if (place is not { Expandable: true } row) return new Border { Width = TreeExpanderSize };
            var glyph = new Avalonia.Controls.Shapes.Path
            {
                Data = row.Expanded ? ExpandedGlyph : CollapsedGlyph, Width = 9, Height = 9, Stretch = Stretch.Uniform,
                Stroke = new SolidColorBrush(Color.Parse(ThemeManager.Current.TextMuted)), StrokeThickness = 1.6,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var arrow = new Button
            {
                Content = glyph, Width = TreeExpanderTarget, Height = TreeExpanderTarget, MinWidth = 0, MinHeight = 0, Padding = default,
                Margin = new Thickness(-(TreeExpanderTarget - TreeExpanderSize) / 2),
                Background = Brushes.Transparent, BorderThickness = default, Focusable = false, IsTabStop = false,
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            string action = row.Expanded ? DiskUsageWindow2Msg.CollapseEntry(caption) : DiskUsageWindow2Msg.ExpandEntry(caption);
            AutomationProperties.SetName(arrow, action);
            ToolTip.SetTip(arrow, action);
            arrow.Click += (_, e) => { e.Handled = true; Model.SetExpanded(item.Key, !Model.IsExpanded(item.Key)); };
            return arrow;
        }

        /// <summary>
        /// I-03: Right opens the focused folder row, and on an open one goes to its first row; Left closes an open row, and on
        /// a closed one goes to its folder's row. On the scope's own entries Left stays: the selection never leaves the table
        /// for its scope or the root.
        /// </summary>
        private bool TreeKey(bool right)
        {
            if (Model.Tree is not { } tree || Model.Selection.Focus is not { } focus || !tree.Items.TryGetValue(focus, out var item) ||
                Model.TableRow(item) is not { } row) return false;
            if (right)
            {
                if (row.Expandable && !row.Expanded) Model.SetExpanded(focus, true);
                else if (row.Expanded && Model.FirstTableChild(focus) is { } child) FocusRow(child);
            }
            else if (row.Expanded) Model.SetExpanded(focus, false);
            else if (Model.TableParent(item) is { } parent) FocusRow(parent);
            return true;
        }

        /// <summary>Selects a shown row and gives it the keyboard focus, so Up and Down go on from it.</summary>
        private void FocusRow(AnalysisTreeItem item)
        {
            Model.Focus(item.Key);
            if (_list.SelectedIndex < 0) return;
            _list.ScrollIntoView(_list.SelectedIndex);
            if (_list.ContainerFromIndex(_list.SelectedIndex) is { } container) { container.Focus(); return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && Model.Selection.Focus == item.Key && _list.SelectedIndex >= 0 && _list.ContainerFromIndex(_list.SelectedIndex) is { } later)
                    later.Focus();
            }, DispatcherPriority.Loaded);
        }
    }
}
