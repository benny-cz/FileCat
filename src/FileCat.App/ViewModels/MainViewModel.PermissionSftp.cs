using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Threading;
using FileCat.Remote.Sftp;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using System.Globalization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task ShowSftpPermissionEditorAsync(IDialogService dialogs, InspectedPermission item, Func<string, Task>? copy,
        PermissionSelection? origin)
    {
        var source = item.Source!;
        string device = Services.SftpProvider.GetDeviceKey(source.Parent);
        try
        {
            using var preparation = origin is null ? null : new PreparationScope(origin.Tab, Services.Io);
            if (origin is { IsCurrent: false }) throw new OperationCanceledException();
            using var edit = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => Services.SftpProvider.BeginSftpPermissionEdit(item.Snapshot, source, ct), preparation?.Stop.Token ?? default);
            preparation?.Check();
            if (origin is { IsCurrent: false } || Services.Io.IsStopped) throw new OperationCanceledException();
            preparation?.Detach();
            await ShowBoundPermissionEditorAsync(dialogs, item, copy, "sftp", origin, edit);
        }
        catch (OperationCanceledException)
        {
            if (!Services.Io.IsStopped) Notify(PermissionSftpMsg.SelectionChangedText);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!Services.Io.IsStopped) await dialogs.AlertAsync(PermissionSftpMsg.SftpUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private static List<LocalizedText> DescribeSftpPlan(SftpPermissionEdit edit, SftpPermissionPlan plan)
    {
        var rows = new List<LocalizedText>();
        foreach (var stage in plan.Stages)
        {
            if (stage.Before == stage.After) continue;
            if (stage.Change is AssignPermissionPrincipal)
            {
                uint owner = stage.Before.UserId!.Value;
                uint paired = edit.PairedUser(owner);
                rows.Add(PermissionSftpMsg.ServerGroupChangeText(Id(stage.Before.GroupId), Id(stage.After.GroupId)));
                rows.Add(paired == uint.MaxValue ? PermissionSftpMsg.PairedUidKeepsOwnerText(Id(paired), Id(owner)) : PermissionSftpMsg.PairedUidIsOwnerText(Id(paired)));
                rows.Add(PermissionSftpMsg.CapabilitiesMayClearText);
            }
            else
            {
                string before = UnixPermissions.Octal((UnixFileMode)(stage.Before.Permissions!.Value & 0xfff));
                string after = UnixPermissions.Octal((UnixFileMode)(stage.After.Permissions!.Value & 0xfff));
                rows.Add(PermissionEditorMsg.ModeChangeText(before, after));
            }
        }
        if (plan.NeedsSetIdConsent)
            rows.Add(PermissionSftpMsg.ServerMayClearSetIdText);
        return rows;

        static string Id(uint? id) => id?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
