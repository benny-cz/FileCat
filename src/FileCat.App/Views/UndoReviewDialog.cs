using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Full paths and actual inverse verbs, with a bounded, virtualized list for large operations.</summary>
internal static class UndoReviewDialog
{
    private static readonly IDataTemplate ActionText = new FuncDataTemplate<LocalizedText>((text, _) =>
        OverlayDialogService.ReviewLine(text));

    public static async Task<bool> ShowAsync(MainViewModel vm, UndoPlan plan, bool mostRecentUndoable, bool newerOperationsExist)
    {
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = plan.OriginalTitle, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (newerOperationsExist)
            content.Children.Add(new TextBlock
            {
                Text = OperationDialogsMsg.MostRecentUndoable,
                TextWrapping = TextWrapping.Wrap,
            });
        content.Children.Add(new TextBlock { Text = OperationDialogsMsg.UndoSteps(plan.Steps.Count), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = OperationDialogsMsg.UndoReportLimit(Math.Max(0, vm.Services.Jobs.KeepFinished)),
            TextWrapping = TextWrapping.Wrap,
        });
        var actions = new ListBox
        {
            ItemsSource = plan.Steps.Reverse().Select(UndoActions.Describe).ToArray(),
            ItemTemplate = ActionText,
            MinHeight = 100, MaxHeight = 260, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(actions, OperationDialogsMsg.UndoActionsName);
        ScrollViewer.SetHorizontalScrollBarVisibility(actions, ScrollBarVisibility.Disabled);
        content.Children.Add(actions);
        if (plan.RemainderCount > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = OperationDialogsMsg.OtherEffectsRemain(plan.RemainderCount),
                TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold,
            });
            var remainder = new ListBox
            {
                ItemsSource = plan.Remainder.Select(r => OperationDialogsMsg.IrreversibleEffect(PathValue.Shown(r.Path), r.Reason)).ToArray(), MaxHeight = 140,
                ItemTemplate = DialogLayout.WrappingListText,
            };
            AutomationProperties.SetName(remainder, OperationDialogsMsg.IrreversibleName);
            ScrollViewer.SetHorizontalScrollBarVisibility(remainder, ScrollBarVisibility.Disabled);
            content.Children.Add(remainder);
            if (plan.RemainderCount > plan.Remainder.Count)
                content.Children.Add(new TextBlock { Text = OperationDialogsMsg.IrreversibleListed(plan.Remainder.Count, plan.RemainderCount - plan.Remainder.Count), TextWrapping = TextWrapping.Wrap });
        }
        return await vm.Dialogs.ShowCustomAsync(mostRecentUndoable ? OperationDialogsMsg.ReviewRecentUndoTitle : OperationDialogsMsg.ReviewUndoTitle, content,
            [new(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new(OperationDialogsMsg.RunInverseActions, true, IsDanger: true)], actions,
            resizable: true, behavior: new DialogBehavior { SizeKey = "undo.review" }) is true;
    }
}
