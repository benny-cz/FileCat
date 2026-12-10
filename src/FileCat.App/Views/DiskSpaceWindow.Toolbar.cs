using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        /// <summary>
        /// M-01: a column header orders the table by its column; clicking the current one reverses the order. Names
        /// start ascending, amounts descending (largest first).
        /// </summary>
        private void SortBy(AnalysisTableSort order)
        {
            if (_disposed || _updating) return;
            if (Model.Sort == order) Model.SortDescending = !Model.SortDescending;
            else { Model.Sort = order; Model.SortDescending = order != AnalysisTableSort.Name; }
            RefreshSortHeaders();
            _ = Model.RebuildAsync(true);
        }

        private readonly List<(Button Button, string Content, string Label, string Icon)> _compactButtons = [];
        private bool? _compactToolbar;

        /// <summary>Gives a toolbar button the icon it shows below 640 px (M-01).</summary>
        private void CompactWith(Button button, string icon)
        {
            string label = AutomationProperties.GetName(button) is { Length: > 0 } name ? name : button.Content as string ?? "";
            _compactButtons.Add((button, button.Content as string ?? "", label, icon));
            // An icon alone needs its name in a tooltip.
            if (ToolTip.GetTip(button) is null) ToolTip.SetTip(button, label);
        }

        /// <summary>
        /// M-01: below 640 px, where the window shows the table only, the toolbar's buttons show their icons; their names
        /// stay in their tooltips and accessible names, and every button keeps its place.
        /// </summary>
        private void ApplyCompactToolbar(bool compact)
        {
            if (_compactToolbar == compact) return;
            _compactToolbar = compact;
            foreach (var (button, content, label, icon) in _compactButtons)
            {
                button.Content = compact ? MenuIconFactory.Create(icon) : content;
                AutomationProperties.SetName(button, label);
            }
        }

        /// <summary>Shows which column orders the table, and which way, in the headers and their accessible names.</summary>
        private void RefreshSortHeaders()
        {
            foreach (var (order, header, label, title) in _sortHeaders)
            {
                // M-03: the value column is named after the measure it shows; the share column orders as it does (I-03).
                string shown = title == "Measure" ? DiskSpaceViewModel.MeasureHeading(Model.Tree?.Projection.Metric ?? Model.Metric) : title;
                bool current = Model.Sort == order;
                string text = shown + (current ? Model.SortDescending ? " ▼" : " ▲" : "");
                if (label.Text != text) label.Text = text;
                AutomationProperties.SetName(header, "Order by " + shown + (current ? Model.SortDescending ? ", now descending" : ", now ascending" : ""));
            }
        }
    }
}
