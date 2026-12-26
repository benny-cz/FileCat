using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private Button ResourceLimitsButton(string? scratchDirectory, Func<long?> reservedBytes)
    {
        var button = ActionButton(DiskUsageWindowMsg.ResourceLimits, () => _ = ShowResourceLimitsAsync(scratchDirectory, reservedBytes()),
            DiskUsageWindowMsg.ResourceLimitsHelp);
        AutomationProperties.SetAutomationId(button, "OpenAnalysisResourceLimits");
        return button;
    }

    private Task ShowResourceLimitsAsync(string? scratchDirectory, long? reservedBytes)
    {
        var body = new StackPanel { Spacing = 10 };
        void Add(string heading, string description)
        {
            body.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        }

        Add(DiskUsageWindowMsg.ScratchReserved, reservedBytes is { } reserved ? DiskUsageWindowMsg.ScratchReservedAmount(reserved) : DiskUsageWindowMsg.NoScratchReserved);
        if (scratchDirectory is not null)
        {
            Add(DiskUsageWindowMsg.ScratchFolder, DialogText.WholePath(scratchDirectory));
            Add(DiskUsageWindowMsg.OtherScratchDisk, DiskUsageWindowMsg.OtherScratchDiskHelp("--analysis-scratch", "--data"));
        }
        Add(DiskUsageWindowMsg.StandardScans, DiskUsageWindowMsg.StandardScansLimits(AnalysisLimits.Roots));
        Add(DiskUsageWindowMsg.SharedCapacity, DiskUsageWindowMsg.SharedCapacityLimits(DiskUsageWindowMsg.OpenTabsCountText(AnalysisLimits.Sessions),
            DiskUsageWindowMsg.ActiveScansCountText(AnalysisLimits.ActiveScans)));
        Add(DiskUsageWindowMsg.TraversalAndDisplay, Fmt.Sentences(DiskUsageWindowMsg.TraversalCapText(AnalysisLimits.Depth), DiskUsageWindowMsg.ChartLeavesCapText(AnalysisLimits.ChartLeaves),
            DiskUsageWindowMsg.IssueRowsCapText(AnalysisLimits.Issues)));
        Add(DiskUsageWindowMsg.PrivateIndexes, DiskUsageWindowMsg.PrivateIndexLimits(AnalysisLimits.ScratchBytes, AnalysisLimits.ProfileScratchBytes));

        return _dialogs.ShowCustomAsync(DiskUsageWindowMsg.ResourceLimitsTitle, body,
            [new DialogButton(DialogContractsMsg.Close, true, IsDefault: true, IsCancel: true)]);
    }
}
