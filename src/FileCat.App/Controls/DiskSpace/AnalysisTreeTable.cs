using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;

namespace FileCat.App.Controls.DiskSpace;

/// <summary>
/// I-03: the memory table's list, whose rows form a tree. Each row tells assistive technology its level in the tree and,
/// through the expand and collapse pattern, whether it is open; a screen reader can open and close it there too. The rows
/// stay virtualized: only the rows in view have containers.
/// </summary>
internal sealed class AnalysisTreeTable : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>The row's place in the tree, for an item of this list.</summary>
    internal Func<object?, AnalysisTableRow?>? RowState { get; set; }

    /// <summary>Opens (true) or closes (false) the item's row.</summary>
    internal Action<object?, bool>? ExpandRow { get; set; }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new Row(this);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (RowState?.Invoke(item) is not { } row) return;
        AutomationProperties.SetPositionInSet(container, row.Position);
        AutomationProperties.SetSizeOfSet(container, row.Siblings);
    }

    /// <summary>"Level 2, expanded": the row's level in the tree (1 for the scope's entries) and, for a folder, its state.</summary>
    internal static LocalizedText LevelStatus(AnalysisTableRow row) => DiskUsageChartMsg.EntryLevelText(row.Depth + 1,
        !row.Expandable ? ExpandCollapseState.LeafNode : row.Expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);

    private sealed class Row(AnalysisTreeTable table) : ListBoxItem
    {
        internal AnalysisTreeTable Table { get; } = table;
        protected override Type StyleKeyOverride => typeof(ListBoxItem);
        protected override AutomationPeer OnCreateAutomationPeer() => new RowPeer(this);
    }

    private sealed class RowPeer(Row owner) : ListItemAutomationPeer(owner), IExpandCollapseProvider
    {
        private AnalysisTableRow? State => owner.Table.RowState?.Invoke(owner.Content);

        public ExpandCollapseState ExpandCollapseState => State is not { Expandable: true } row ? ExpandCollapseState.LeafNode
            : row.Expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public bool ShowsMenu => false;

        public void Expand() { if (State is { Expandable: true }) owner.Table.ExpandRow?.Invoke(owner.Content, true); }

        public void Collapse() { if (State is { Expandable: true }) owner.Table.ExpandRow?.Invoke(owner.Content, false); }

        protected override string? GetItemStatusCore() => State is { } row ? LevelStatus(row) : base.GetItemStatusCore();
    }
}
