using FileCat.App.Messages;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowRecentNotificationsAsync()
    {
        var report = new StringBuilder();
        foreach (var item in RecentNotifications.Reverse())
        {
            if (report.Length > 0) report.AppendLine().AppendLine();
            var time = item.LastAt.ToLocalTime().DateTime;
            report.Append(Fmt.Parts(item.IsError ? NotificationsMsg.ErrorAtText(time) : NotificationsMsg.NoticeAtText(time),
                item.Occurrences > 1 ? UserNotificationMsg.RepeatedText(item.Occurrences) : null)).AppendLine().Append(item.Message);
            if (item.ActionCommandId is { } action)
                report.AppendLine().Append(NotificationsMsg.ActionText(Services.Commands.Get(action)?.Title ?? LocalizedText.Of(MessageArg.Code(action))));
        }
        var text = new TextBox
        {
            Text = report.Length == 0 ? NotificationsMsg.NoneYet : report.ToString(),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MinWidth = 240,
            MinHeight = 200,
            MaxHeight = 400,
        };
        AutomationProperties.SetName(text, NotificationsMsg.BoxName());
        await Dialogs.ShowCustomAsync(NotificationsMsg.Title, text,
            [new DialogButton(DialogContractsMsg.Close, true, IsDefault: true, IsCancel: true)], text,
            resizable: true, behavior: new DialogBehavior { SizeKey = "notifications.recent" });
    }
}
