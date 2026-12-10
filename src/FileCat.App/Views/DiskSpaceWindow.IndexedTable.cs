using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        /// <summary>M-07: each listed row's share of its level, in tenths of a percent.</summary>
        private ImmutableDictionary<string, int> _listShares = ImmutableDictionary<string, int>.Empty;
        /// <summary>
        /// The level's total in the rows' own measure (On disk counts identity-unverified bytes too) when the list shows only
        /// a page of it; its rows' shares are then rounded alone.
        /// </summary>
        private UInt128? _listLevelTotal;
        private readonly TextBlock _measureHeading = new() { FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Right };

        /// <summary>
        /// The shares of the rows about to be listed. When the list holds the whole level, its rows and the level's
        /// accounting buckets (directory allocation, shared hard-linked files) share 100%, rounded by largest remainder so
        /// the shown figures add up; a page of a longer level shows each row against the level's total in the rows' own
        /// measure (review round 2, M1).
        /// </summary>
        private void RefreshListShares(IEnumerable<AnalysisTreeItem> rows, bool wholeLevel, IEnumerable<AnalysisTreeItem> buckets, UInt128? levelTotal)
        {
            var shown = rows.ToArray();
            _listShares = wholeLevel ? DiskSpaceViewModel.Shares([.. shown, .. buckets]) : ImmutableDictionary<string, int>.Empty;
            _listLevelTotal = wholeLevel ? null : levelTotal;
            RefreshIndexedSortHeaders();
        }

        private int? ListShare(AnalysisTreeItem item)
        {
            if (_listShares.TryGetValue(item.Key, out int tenths)) return tenths;
            if (_listLevelTotal is { } total && total > 0 && DiskSpaceViewModel.HasAmount(item))
                return (int)UInt128.Min(1000, (item.Value * 1000 + total / 2) / total);
            return null;
        }

        /// <summary>
        /// A bucket button's caption: its title, amount and, where the list holds the whole level, its share of it, so the
        /// level's shares add up where they are shown. Review round 1, #6: built with the button, after the level's shares
        /// (they were added to the previous page's buttons, which the page then replaced).
        /// </summary>
        private string BucketCaption(string title, string amount, AnalysisTreeItem bucket) =>
            title + " · " + amount + (_listShares.TryGetValue(bucket.Key, out int tenths) ? " · " + DiskSpaceViewModel.ShareText(tenths) : "");

        /// <summary>
        /// L-07: the indexed table's column headers order it, as the memory table's do: a click orders by the column, a
        /// second click reverses it. The order is kept in <see cref="_sort"/> and <see cref="_descending"/>, which saved
        /// views and the rest of the view read; they are no longer shown as a combo box and a check box of their own.
        /// </summary>
        private readonly List<(AnalysisHierarchySort Order, Button Header, TextBlock Label, string Title)> _indexedSortHeaders = [];

        /// <summary>The column names, over the same columns as the rows (the memory table's).</summary>
        private Control IndexedTableHeader()
        {
            var header = new RankedColumns(header: true) { Margin = new Thickness(8, 3, 24, 3) };
            _measureHeading.Text = DiskSpaceViewModel.MeasureHeading(_explorer.Metric);
            string[] names = ["", "Name", "Measure", "% of parent", "File size", "Files", "State"];
            // A share orders as the amount it divides.
            AnalysisHierarchySort?[] orders = [null, AnalysisHierarchySort.Name, AnalysisHierarchySort.Metric, AnalysisHierarchySort.Metric,
                AnalysisHierarchySort.FileSize, AnalysisHierarchySort.Files, AnalysisHierarchySort.MetadataState];
            for (int column = 1; column < names.Length; column++)
            {
                bool numeric = column is >= 2 and <= 5;
                var label = column == 2 ? _measureHeading : new TextBlock { Text = names[column], FontWeight = FontWeight.SemiBold };
                label.TextAlignment = numeric ? TextAlignment.Right : TextAlignment.Left;
                var order = orders[column]!.Value;
                var sort = new Button
                {
                    Content = label, Padding = default, MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = default,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left
                };
                ToolTip.SetTip(sort, new RichTip("Order by " + names[column], detail: "Click again to reverse the order."));
                sort.Click += (_, _) => SortIndexedBy(order);
                _indexedSortHeaders.Add((order, sort, label, names[column]));
                Grid.SetColumn(sort, column); header.Children.Add(sort);
            }
            AutomationProperties.SetName(header, "Indexed table columns");
            RefreshIndexedSortHeaders();
            return header;
        }

        /// <summary>A header click: the column's order, descending for amounts and ascending for names; again, the reverse.</summary>
        private void SortIndexedBy(AnalysisHierarchySort order)
        {
            if (_disposed || _publishing) return;
            if (_sort.SelectedIndex == (int)order) _descending.IsChecked = _descending.IsChecked != true;
            else
            {
                // One order change, published once: the direction first, quietly, then the column.
                _publishing = true;
                try { _descending.IsChecked = order != AnalysisHierarchySort.Name; }
                finally { _publishing = false; }
                _sort.SelectedIndex = (int)order;
            }
        }

        /// <summary>The headers name the measure and mark the column the table is ordered by, and which way.</summary>
        private void RefreshIndexedSortHeaders()
        {
            var metric = _grouping?.Metric ?? _explorer.Metric;
            foreach (var (order, header, label, title) in _indexedSortHeaders)
            {
                string shown = title == "Measure" ? DiskSpaceViewModel.MeasureHeading(metric) : title;
                bool current = _sort.SelectedIndex == (int)order;
                bool descending = _descending.IsChecked == true;
                string text = shown + (current ? descending ? " ▼" : " ▲" : "");
                if (label.Text != text) label.Text = text;
                AutomationProperties.SetName(header, "Order by " + shown + (current ? descending ? ", now descending" : ", now ascending" : ""));
            }
        }

        /// <summary>One row: mark box, icon and name, measure, share of the level, file size, files and a state badge.</summary>
        private Control IndexedRow(object row, AnalysisTreeItem item)
        {
            var metric = _grouping?.Metric ?? _explorer.Metric;
            var grid = new RankedColumns(header: false) { MinHeight = 32, Margin = new Thickness(2, 2) };
            string? rawName = row is AnalysisHierarchyRow hierarchy ? hierarchy.Path.Name : null;
            string caption = item.Name + (HasMacPackageName(item, _explorer.Descriptor.Policy, rawName) ? " (package)" : "");
            if (item.NodeId is { } id)
            {
                var check = new CheckBox { Tag = id, IsChecked = _selection.Marks.Contains(id), VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(check, "Mark captured entry " + item.Name + " [" + id + "]");
                check.IsCheckedChanged += (_, _) => { if (!_updatingMarks && !_disposed && check.IsChecked != _selection.Marks.Contains(id)) ToggleMark(id); };
                grid.Children.Add(check);
            }
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children =
            {
                EntryIcon(item),
                new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
            } };
            Grid.SetColumn(name, 1); grid.Children.Add(name);
            void Number(string? text, int column)
            {
                if (text is null) return;
                var cell = new TextBlock { Text = KeepMeasurementUnits(text), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(cell, column); grid.Children.Add(cell);
            }
            Number(DiskSpaceViewModel.AmountCell(item, metric), 2);
            int? share = ListShare(item);
            string shareText = share is { } known ? DiskSpaceViewModel.ShareText(known) : item.Unknown && item.Value == 0 ? "unknown" : "";
            grid.Children.Add(ShareCell(share, shareText));
            Number(DiskSpaceViewModel.SizeCell(item), 4);
            Number(DiskSpaceViewModel.FilesCell(item), 5);
            if (DiskSpaceViewModel.StateBadge(item) is { } badge) grid.Children.Add(StateBadge(badge));
            // M-19: the row reads its name, the measure and value, its share, then what is not plain about it.
            string status = DiskSpaceViewModel.StatusText(item);
            string rowName = caption + ", " + DiskSpaceViewModel.MeasureHeading(metric) + " " + DiskSpaceViewModel.ValueText(item, metric) +
                (shareText.Length == 0 ? "" : ", " + (share is null ? "share " + shareText : shareText + " of parent")) +
                ", file size " + DiskSpaceViewModel.LogicalText(item) + ", " + DiskSpaceViewModel.FilesPhrase(item) +
                (status == "Observed" ? "" : ", " + status);
            AutomationProperties.SetName(grid, rowName);
            string? explanation = DiskSpaceViewModel.EntryExplanation(item);
            ToolTip.SetTip(grid, new RichTip(item.Name, detail: $"{DiskSpaceViewModel.MeasureHeading(metric)}: {DiskSpaceViewModel.ValueText(item, metric)} · File size: {DiskSpaceViewModel.LogicalText(item)} · File paths: {DiskSpaceViewModel.FilePathsText(item)} · {status}" +
                (explanation is null ? "" : "\n" + explanation)));
            return grid;
        }
    }
}
