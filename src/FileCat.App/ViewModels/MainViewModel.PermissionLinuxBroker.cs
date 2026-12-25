using Avalonia.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Recovery.Unix;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool CanInspectWithLinuxAuthorization(InspectedPermission item) =>
        Services.LinuxBroker is not null && Services.Permissions is LinuxPermissionService &&
        item.Snapshot.Binding is { FileSystem: "ext4", Identity.Kind: PermissionObjectKind.File or PermissionObjectKind.Directory } &&
        item.Source?.FileSystemPath == item.Snapshot.Subject.RawLocator;

    private async Task ShowAuthorizedLinuxPermissionsAsync(IDialogService dialogs, InspectedPermission item,
        Func<string, Task>? copy, PermissionSelection? origin)
    {
        if (!CanInspectWithLinuxAuthorization(item) || Services.Io.IsStopped || origin is { IsCurrent: false }) return;
        var broker = Services.LinuxBroker!;
        using var cancellation = new CancellationTokenSource();
        var closer = new DialogCloser();
        var waiting = ShowAuthorizationWaitAsync(dialogs, Formatters.SafeName(item.Snapshot.Subject.DisplayPath),
            PermissionLinuxBrokerMsg.SystemAsks, closer);

        // An administrator may take time to answer. Keep this off the filesystem I/O queue.
        var inspect = Task.Run(() => LinuxAuthorizedPermissionEdit.Inspect(broker, item.Inspection, cancellation.Token));
        try
        {
            if (await Task.WhenAny(waiting, inspect) == waiting) cancellation.Cancel();
            else closer.Close("done");
            await waiting;
            using var authorized = await inspect;
            if (cancellation.IsCancellationRequested || Services.Io.IsStopped || origin is { IsCurrent: false }) return;
            var actions = new List<PermissionInspectorAction>();
            void Offer([DisplayText] string text, [Technical] string command, PermissionInspectorArea area)
            {
                if (authorized.CanEdit(command)) actions.Add(new(text, command, area, _ => true));
            }
            Offer(PermissionEditorMsg.ChangeOwner, "owner", PermissionInspectorArea.Ownership);
            Offer(PermissionEditorMsg.ChangeGroup, "group", PermissionInspectorArea.Ownership);
            Offer(PermissionEditorMsg.EditMode, "mode", PermissionInspectorArea.Mode);
            Offer(PermissionEditorMsg.EditProtection, "protection", PermissionInspectorArea.Flags);
            Offer(PermissionEditorMsg.EditAccessAcl, "acl", PermissionInspectorArea.Access);
            Offer(PermissionEditorMsg.EditDefaultAcl, "defaults", PermissionInspectorArea.Defaults);
            var inspectorCloser = new DialogCloser();
            var view = new PermissionInspectorView([(item.Name, authorized.Snapshot)], copy,
                principalNames: Services.PermissionPrincipalNames, actions: actions, closer: inspectorCloser);
            var choice = await dialogs.ShowCustomAsync(PermissionLinuxBrokerMsg.AuthorizedTitle, view, [view.CloseButton()],
                closer: inspectorCloser, resizable: true,
                behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(860, 640), SizeKey = "permissions.authorized" });
            if (choice is string commandChoice && authorized.CanEdit(commandChoice) && !Services.Io.IsStopped &&
                origin is not { IsCurrent: false })
                await ShowBoundPermissionEditorAsync(dialogs, item, copy, commandChoice, origin, authorizedLinux: authorized);
        }
        catch (OperationCanceledException) { }
        catch (DBusException refusal) when (refusal.Name == "System.Error.ECANCELED") { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Net.Sockets.SocketException)
        {
            if (!Services.Io.IsStopped && !cancellation.IsCancellationRequested)
                await dialogs.AlertAsync(PermissionLinuxBrokerMsg.AuthorizedUnavailableTitle,
                    error is DBusException refusal ? refusal.PermissionsRefusal : ErrorText.ForPeople(error));
        }
    }

    private static List<LocalizedText> DescribeAuthorizedLinuxChange(PermissionSnapshot before, PermissionSnapshot after, PermissionDelta change)
    {
        if (change is ChangePermissionFlags) return DescribeProtectionDiff(before, after);
        var diff = DescribePermissionDiff(before, after, change is ChangePosixAcl { IsDefault: true });
        if (change is not AssignPermissionPrincipal principal) return diff;
        var oldPrincipal = principal.IsOwner ? before.Owner.Value : before.Group.Value;
        var lines = new List<LocalizedText>
        {
            principal.IsOwner ? PermissionLinuxBrokerMsg.OwnerUidChangeText(oldPrincipal?.Id ?? string.Empty, principal.Principal.Id)
                : PermissionLinuxBrokerMsg.GroupGidChangeText(oldPrincipal?.Id ?? string.Empty, principal.Principal.Id)
        };
        lines.AddRange(diff);
        if (before.FileCapabilities?.Status == PermissionReadStatus.Present && after.FileCapabilities?.Status == PermissionReadStatus.Absent)
            lines.Add(PermissionLinuxBrokerMsg.ClearCapabilitiesText);
        return lines;
    }
}
