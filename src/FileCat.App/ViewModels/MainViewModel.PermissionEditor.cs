using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;
using FileCat.Recovery.Unix;
using FileCat.Remote.Sftp;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed record InspectedPermission(string Name, ItemRef? Source, PermissionInspection Inspection)
    {
        internal PermissionSnapshot Snapshot => Inspection.Snapshot;
    }

    private async Task ShowPermissionInspectorAsync(IDialogService dialogs, InspectedPermission[] inspected, Func<string, Task>? copy,
        PermissionSelection? origin = null)
    {
        // An administrator window (or root) inspects read-only: every subject carries that note and no change is offered.
        LocalizedText? readOnly = PermissionChangeRefusal();
        var refusals = inspected.Select(item => readOnly ?? (item.Source?.FileSystemPath == item.Snapshot.Subject.RawLocator ? Services.Permissions switch
        {
            LinuxPermissionService => LinuxPermissionService.ModeReviewRefusal(item.Snapshot),
            DarwinPermissionService => DarwinPermissionService.ModeRefusal(item.Snapshot),
            WindowsPermissionService windows => WindowsPermissionService.EditRefusal(item.Snapshot, windows.QualifiedWrites),
            _ => PermissionEditorMsg.NoEditingText
        } : PermissionEditorMsg.NoEditingText)).ToArray();
        bool AclAvailable(int index) => refusals[index] is null && (Services.Permissions is LinuxPermissionService linux && linux.CanEditAccessAcl(inspected[index].Snapshot) ||
            Services.Permissions is DarwinPermissionService && DarwinPermissionService.CanEditAcl(inspected[index].Snapshot) ||
            Services.Permissions is WindowsPermissionService &&
            inspected[index].Snapshot.Access.Value?.Acl is WindowsDacl { Form: WindowsDaclForm.Entries, Revision: 2 or 4 });
        bool DefaultsAvailable(int index) => refusals[index] is null && Services.Permissions is LinuxPermissionService linux &&
            linux.CanEditDefaults(inspected[index].Snapshot);
        bool GroupAvailable(int index) => refusals[index] is null && (Services.Permissions is LinuxPermissionService linux &&
            linux.CanEditGroup(inspected[index].Snapshot) || Services.Permissions is DarwinPermissionService &&
            DarwinPermissionService.CanEditGroup(inspected[index].Snapshot));
        bool ModeTreeAvailable(int index) => refusals[index] is null && inspected[index].Source is not null && CanReviewModeTree(inspected[index].Snapshot);
        bool DarwinAclTreeAvailable(int index) => refusals[index] is null && inspected[index].Source is not null &&
            Services.Permissions is DarwinPermissionService darwin && darwin.CanEditAclTree(inspected[index].Snapshot);
        bool ResetTreeAvailable(int index) => DarwinAclTreeAvailable(index) || refusals[index] is null && inspected[index].Source is not null &&
            Services.Permissions is LinuxPermissionService linux && linux.CanResetAclTree(inspected[index].Snapshot);
        bool AccessCheckAvailable(int index) => inspected[index].Source is not null && (Services.Permissions switch
        {
            LinuxPermissionService linux => linux.CanCheckAccess(inspected[index].Snapshot),
            DarwinPermissionService darwin => darwin.CanCheckAccess(inspected[index].Snapshot),
            _ => false
        });
        bool SftpReviewAvailable(int index) => inspected[index].Source is not null &&
            inspected[index].Snapshot is { Sftp.ChangeRefusal: null, ServerState: not null };
        bool WindowsEstimateAvailable(int index) => inspected[index].Source is not null &&
            Services.Permissions is WindowsPermissionService windows && windows.CanEstimateAccess(inspected[index].Snapshot);
        bool WindowsPropagationAvailable(int index) => inspected[index].Source is { Kind: EntryKind.Directory } source &&
            source.FileSystemPath == inspected[index].Snapshot.Subject.RawLocator &&
            Services.Permissions is WindowsPermissionService windows && windows.CanReviewNativePropagation(inspected[index].Snapshot);
        bool WindowsAccessTreeAvailable(int index, PermissionObjectKind kind) => inspected[index].Source is { Kind: EntryKind.Directory } source &&
            source.FileSystemPath == inspected[index].Snapshot.Subject.RawLocator &&
            Services.Permissions is WindowsPermissionService windows && windows.CanReviewAccessTree(inspected[index].Snapshot, kind);
        bool WindowsFolderOnlyAvailable(int index, bool volumeRoot) => inspected[index].Source is { Kind: EntryKind.Directory } source &&
            source.FileSystemPath == inspected[index].Snapshot.Subject.RawLocator &&
            Services.Permissions is WindowsPermissionService windows &&
            (volumeRoot ? windows.CanReviewVolumeRoot(inspected[index].Snapshot) : windows.CanReviewFolderOnly(inspected[index].Snapshot));
        bool WindowsConversionAvailable(int index) => inspected[index].Source is { } source &&
            source.FileSystemPath == inspected[index].Snapshot.Subject.RawLocator &&
            Services.Permissions is WindowsPermissionService windows && windows.CanReviewInheritanceConversion(inspected[index].Snapshot);
        bool WindowsResetAvailable(int index) => inspected[index].Source is { Kind: EntryKind.Directory } source &&
            source.FileSystemPath == inspected[index].Snapshot.Subject.RawLocator &&
            Services.Permissions is WindowsPermissionService windows && windows.CanReviewAclReset(inspected[index].Snapshot);
        bool ProtectionAvailable(int index) => refusals[index] is null && Services.Permissions switch
        {
            DarwinPermissionService => DarwinPermissionService.CanEditProtection(inspected[index].Snapshot),
            LinuxPermissionService => LinuxPermissionService.CanEditProtection(inspected[index].Snapshot),
            _ => false
        };
        var estimates = inspected.Select((item, index) => Services.Permissions is LinuxPermissionService && AccessCheckAvailable(index)
            ? PosixAclEvaluation.FromSnapshot(item.Snapshot) : null).ToArray();
        // Windows: the item's folder (a folder itself) in an administrator window, where the inspector reads every section,
        // read-only (G-PRIV). Resolved once: its volume is asked of Windows.
        var administratorFolders = inspected.Select(item => OperatingSystem.IsWindows() && !Services.Shell.IsElevated &&
            item.Snapshot.Subject.Authority.Kind == PermissionAuthorityKind.Local && item.Source?.FileSystemPath is { } path &&
            (item.Snapshot.Subject.Kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot || item.Source.Kind == EntryKind.Directory
                ? path : Path.GetDirectoryName(path)) is { } folder && AdministratorWindow.LocalVolume(folder) is { } volume
            ? ((string Folder, string Volume)?)(folder, volume) : null).ToArray();
        // Each action sits in the section it changes, offered while any subject could use it and enabled for the one shown.
        var actions = new List<PermissionInspectorAction>();
        bool anyEditable = refusals.Any(refusal => refusal is null);
        void Offer([DisplayText] string text, [Technical] string result, PermissionInspectorArea area, Func<int, bool> available)
        {
            if (readOnly is null && Enumerable.Range(0, inspected.Length).Any(available)) actions.Add(new(text, result, area, available));
        }
        if (anyEditable && Services.Permissions is WindowsPermissionService)
            Offer(PermissionEditorMsg.ChangeOwner, "owner", PermissionInspectorArea.Ownership, index => refusals[index] is null);
        if (anyEditable) Offer(PermissionEditorMsg.ChangeGroup, "group", PermissionInspectorArea.Ownership, GroupAvailable);
        if (anyEditable && Services.Permissions is LinuxPermissionService or DarwinPermissionService)
            Offer(PermissionEditorMsg.EditMode, "mode", PermissionInspectorArea.Mode, index => refusals[index] is null);
        if (anyEditable) Offer(PermissionEditorMsg.ReviewTreeMode, "mode-tree", PermissionInspectorArea.Mode, ModeTreeAvailable);
        if (anyEditable) Offer(PermissionEditorMsg.EditProtection, "protection", PermissionInspectorArea.Flags, ProtectionAvailable);
        if (anyEditable) Offer(PermissionEditorMsg.EditAccessAcl, "acl", PermissionInspectorArea.Access, AclAvailable);
        Offer(PermissionEditorMsg.EditFolderRules, "windows-folder-only", PermissionInspectorArea.Access,
            index => WindowsFolderOnlyAvailable(index, volumeRoot: false));
        Offer(PermissionEditorMsg.EditVolumeRootRules, "windows-volume-root", PermissionInspectorArea.Access,
            index => WindowsFolderOnlyAvailable(index, volumeRoot: true));
        Offer(PermissionEditorMsg.EstimateWindowsAccess, "windows-estimate", PermissionInspectorArea.Access, WindowsEstimateAvailable);
        Offer(PermissionEditorMsg.EstimatePosixAccess, "estimate-access", PermissionInspectorArea.Access, index => estimates[index] is not null);
        Offer(PermissionEditorMsg.CheckCurrentAccess, "current-access", PermissionInspectorArea.Access, AccessCheckAvailable);
        if (anyEditable) Offer(PermissionEditorMsg.ResetDescendants, "reset-tree", PermissionInspectorArea.Access, ResetTreeAvailable);
        if (anyEditable) Offer(PermissionEditorMsg.RefreshInherited, "inherit-tree", PermissionInspectorArea.Access, DarwinAclTreeAvailable);
        if (anyEditable) Offer(PermissionEditorMsg.EditDefaultAcl, "defaults", PermissionInspectorArea.Defaults, DefaultsAvailable);
        Offer(PermissionEditorMsg.ReviewInheritance, "windows-propagation", PermissionInspectorArea.Inheritance, WindowsPropagationAvailable);
        Offer(PermissionEditorMsg.ConvertInheritance, "windows-convert", PermissionInspectorArea.Inheritance, WindowsConversionAvailable);
        Offer(PermissionEditorMsg.AddRuleToFiles, "windows-file-tree", PermissionInspectorArea.Inheritance,
            index => WindowsAccessTreeAvailable(index, PermissionObjectKind.File));
        Offer(PermissionEditorMsg.AddRuleToFolders, "windows-folder-tree", PermissionInspectorArea.Inheritance,
            index => WindowsAccessTreeAvailable(index, PermissionObjectKind.Directory));
        Offer(PermissionEditorMsg.ResetWindowsDescendants, "windows-reset-tree", PermissionInspectorArea.Inheritance, WindowsResetAvailable);
        Offer(PermissionEditorMsg.ReviewSftp, "sftp", PermissionInspectorArea.Server, SftpReviewAvailable);
        Offer(PermissionEditorMsg.InspectWithAuthorization, "authorized-linux", PermissionInspectorArea.Summary,
            index => CanInspectWithLinuxAuthorization(inspected[index]));
        Offer(PermissionEditorMsg.InspectWithAuthorization, "authorized-windows", PermissionInspectorArea.Summary,
            index => CanInspectWithWindowsAuthorization(inspected[index]));
        Offer(PermissionEditorMsg.OpenFolderAsAdministrator, "administrator-window", PermissionInspectorArea.Summary,
            index => administratorFolders[index] is not null);

        var closer = new DialogCloser();
        // Read-only, the window's note stands for every subject (an unreadable one too), in place of per-subject refusals.
        var view = new PermissionInspectorView(inspected.Select(item => (item.Name, item.Snapshot)).ToArray(), copy,
            readOnly is not null ? null : refusals.Select((refusal, index) => WindowsFolderOnlyAvailable(index, volumeRoot: false) ||
                WindowsFolderOnlyAvailable(index, volumeRoot: true) || WindowsResetAvailable(index) ? null : refusal).ToArray(),
            Services.PermissionPrincipalNames, actions, closer, notice: readOnly);
        var answer = await dialogs.ShowCustomAsync(PermissionEditorMsg.PermissionsTitle, view, [view.CloseButton()],
            closer: closer, resizable: true,
            behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(860, 640), SizeKey = "permissions.inspector" });
        if (answer is "authorized-linux")
            await ShowAuthorizedLinuxPermissionsAsync(dialogs, inspected[view.SelectedSubject], copy, origin);
        else if (answer is "authorized-windows")
            await ShowAuthorizedWindowsPermissionsAsync(dialogs, inspected[view.SelectedSubject], copy, origin);
        else if (answer is "administrator-window" && administratorFolders[view.SelectedSubject] is { } administratorFolder)
            await OpenAdministratorWindowAsync(folder: administratorFolder);
        else if (answer is "sftp" && SftpReviewAvailable(view.SelectedSubject) && !Services.Io.IsStopped)
            await ShowSftpPermissionEditorAsync(dialogs, inspected[view.SelectedSubject], copy, origin);
        else if (answer is "current-access" && AccessCheckAvailable(view.SelectedSubject) && !Services.Io.IsStopped)
            await ShowCurrentAccessReportAsync(dialogs, inspected[view.SelectedSubject]);
        else if (answer is "windows-estimate" && WindowsEstimateAvailable(view.SelectedSubject) && !Services.Io.IsStopped &&
            Services.Permissions is WindowsPermissionService windows)
            await ShowWindowsAclEstimateAsync(dialogs, inspected[view.SelectedSubject], windows);
        else if (answer is "windows-propagation" && WindowsPropagationAvailable(view.SelectedSubject) && !Services.Io.IsStopped)
            await ShowWindowsPropagationEditorAsync(dialogs, inspected[view.SelectedSubject], copy, origin);
        else if (answer is "windows-file-tree" or "windows-folder-tree" && !Services.Io.IsStopped &&
            Services.Permissions is WindowsPermissionService windowsTree)
        {
            var kind = answer is "windows-file-tree" ? PermissionObjectKind.File : PermissionObjectKind.Directory;
            if (WindowsAccessTreeAvailable(view.SelectedSubject, kind))
                await ShowWindowsAccessTreeAsync(dialogs, inspected[view.SelectedSubject], windowsTree, kind, origin);
        }
        else if (answer is "windows-folder-only" or "windows-volume-root" && !Services.Io.IsStopped)
        {
            if (WindowsFolderOnlyAvailable(view.SelectedSubject, volumeRoot: answer is "windows-volume-root"))
                await ShowBoundPermissionEditorAsync(dialogs, inspected[view.SelectedSubject], copy, "acl", origin, windowsFolderOnly: true);
        }
        else if (answer is "windows-convert" && WindowsConversionAvailable(view.SelectedSubject) && !Services.Io.IsStopped &&
            Services.Permissions is WindowsPermissionService windowsConvert)
            await ShowWindowsInheritanceConversionAsync(dialogs, inspected[view.SelectedSubject], windowsConvert, origin);
        else if (answer is "windows-reset-tree" && WindowsResetAvailable(view.SelectedSubject) && !Services.Io.IsStopped &&
            Services.Permissions is WindowsPermissionService windowsReset)
            await ShowWindowsAclResetAsync(dialogs, inspected[view.SelectedSubject], windowsReset, origin);
        else if ((answer is "mode-tree" && ModeTreeAvailable(view.SelectedSubject) || answer is "reset-tree" && ResetTreeAvailable(view.SelectedSubject) ||
            answer is "inherit-tree" && DarwinAclTreeAvailable(view.SelectedSubject)) &&
            !Services.Io.IsStopped)
        {
            var selected = inspected[view.SelectedSubject];
            foreach (var item in inspected)
                if (!ReferenceEquals(item, selected)) item.Inspection.Dispose();
            if (answer is "reset-tree" && Services.Permissions is LinuxPermissionService linux)
                await ShowReviewedAclResetAsync(dialogs, selected, linux, origin);
            else if (answer is "reset-tree" or "inherit-tree" && Services.Permissions is DarwinPermissionService darwin)
                await ShowReviewedDarwinAclTreeAsync(dialogs, selected, darwin, reset: answer is "reset-tree", origin);
            else await ShowReviewedModeTreeAsync(dialogs, selected, origin);
        }
        else if (answer is "estimate-access" && estimates[view.SelectedSubject] is { } estimate)
            await dialogs.ShowCustomAsync(PermissionEditorMsg.EstimatePosixTitle, new PosixAccessEstimateView(inspected[view.SelectedSubject].Snapshot, estimate),
                [new(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)], resizable: true,
                behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(700, 590), SizeKey = "permissions.posix-estimate" });
        else if (answer is string command && command is "mode" or "acl" or "owner" or "defaults" or "group" or "protection" &&
            refusals[view.SelectedSubject] is null && (command != "defaults" || DefaultsAvailable(view.SelectedSubject)) &&
            (command != "acl" || AclAvailable(view.SelectedSubject)) &&
            (command != "protection" || ProtectionAvailable(view.SelectedSubject)) &&
            (command != "group" || GroupAvailable(view.SelectedSubject)) && !Services.Io.IsStopped)
            await ShowBoundPermissionEditorAsync(dialogs, inspected[view.SelectedSubject], copy, command, origin);
    }

    private async Task ShowWindowsPropagationEditorAsync(IDialogService dialogs, InspectedPermission item, Func<string, Task>? copy,
        PermissionSelection? origin)
    {
        try
        {
            var device = Services.Providers.For(item.Source!.Parent).GetDeviceKey(item.Source.Parent);
            var boundary = await Services.Io.RunOwned(device, IoPriority.Interactive,
                ct => WindowsPermissionService.CapturePropagationBoundary(item.Snapshot, ct));
            WindowsInheritanceOptions? options = null;
            if (Services.Permissions is WindowsPermissionService service && service.CanReviewInheritanceChange(item.Snapshot))
            {
                options = new(null, null);
                if (item.Snapshot.Inheritance.Value?.IsProtected == true)
                {
                    try
                    {
                        var parent = await Services.Io.RunOwned(device, IoPriority.Interactive,
                            ct => WindowsPermissionService.CaptureInheritanceParent(item.Snapshot, boundary, ct));
                        options = new(parent, null);
                    }
                    catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException)
                    {
                        options = new(null, ErrorText.ForPeople(error));
                    }
                }
            }
            if (!Services.Io.IsStopped)
                await ShowBoundPermissionEditorAsync(dialogs, item, copy, "acl", origin, windowsPropagation: boundary, windowsInheritance: options);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!Services.Io.IsStopped)
                await dialogs.AlertAsync(PermissionEditorMsg.InheritanceUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private sealed record WindowsInheritanceOptions(WindowsPermissionService.InheritanceParent? Parent, LocalizedText? Reason);

    private async Task ShowWindowsAclEstimateAsync(IDialogService dialogs, InspectedPermission item, WindowsPermissionService windows)
    {
        var snapshot = item.Snapshot;
        var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding!.Identity, ListedSize = null, ListedModifiedUtcTicks = null };
        var content = new StackPanel { Spacing = 7 };
        content.Children.Add(Wrapped(Formatters.SafeName(subject.DisplayPath)));
        try
        {
            var source = item.Source!;
            var device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
            var report = await Services.Io.RunOwned(device, IoPriority.Interactive, ct => windows.EstimateAccess(subject, ct));
            if (Services.Io.IsStopped) return;
            content.Children.Add(Wrapped(PermissionEditorMsg.Estimated(report.CheckedAt.ToLocalTime().DateTime, report.UserSid)));
            content.Children.Add(Wrapped(Fmt.Parts(PermissionEditorMsg.ProcessTokenText, PermissionEditorMsg.EnabledGroupsText(report.EnabledGroups),
                report.Restricted ? PermissionEditorMsg.RestrictedSidsText : PermissionEditorMsg.NoRestrictedSidsText)));
            if (report.GrantedMask is { } mask)
                content.Children.Add(Wrapped(Fmt.Parts(PermissionEditorMsg.GrantMaskText, ReportValues.Code($"0x{mask:X8}"))));
            content.Children.Add(Wrapped(Fmt.Parts(PermissionEditorMsg.MandatoryIntegrityText,
                LabelPolicy(report.ObjectPolicy) is { } policy ? PermissionEditorMsg.ObjectIntegrityWithPolicyText(IntegrityName(report.ObjectIntegrity), policy)
                    : PermissionEditorMsg.ObjectIntegrityText(IntegrityName(report.ObjectIntegrity)),
                PermissionEditorMsg.ProcessIntegrityText(IntegrityName(report.ProcessIntegrity)))));
            if (report.Reason is { } reason) content.Children.Add(Wrapped(reason));
            if (report.NativeError is { } code) content.Children.Add(Wrapped(Fmt.Parts(PermissionEditorMsg.AuthzStatusText, ReportValues.Plain(code))));
            foreach (var check in report.Checks)
            {
                var status = check.Status switch
                {
                    PermissionReadStatus.Present => PermissionEditorMsg.GrantedByAclText,
                    PermissionReadStatus.Denied when report.MandatoryRefusals.Contains(check.Right) => PermissionEditorMsg.RefusedByLabelText,
                    PermissionReadStatus.Denied => PermissionEditorMsg.NoGrantText,
                    _ => PermissionEditorMsg.UnknownText
                };
                content.Children.Add(Wrapped(Fmt.Parts(check.Right, status)));
            }
            content.Children.Add(Wrapped(PermissionEditorMsg.AccessAlsoDependsOn));

            static LocalizedText IntegrityName(uint level) => level switch
            {
                0 => PermissionEditorMsg.IntegrityUntrustedText, 0x1000 => PermissionEditorMsg.IntegrityLowText, 0x2000 => PermissionEditorMsg.IntegrityMediumText, 0x2100 => PermissionEditorMsg.IntegrityMediumPlusText, 0x3000 => PermissionEditorMsg.IntegrityHighText,
                0x4000 => PermissionEditorMsg.IntegritySystemText, 0x5000 => PermissionEditorMsg.IntegrityProtectedText, _ => ReportValues.Hex(level)
            };
            static LocalizedText? LabelPolicy(uint policy)
            {
                var parts = new List<LocalizedText>(3);
                if ((policy & 1) != 0) parts.Add(PermissionEditorMsg.NoWriteUpText);
                if ((policy & 2) != 0) parts.Add(PermissionEditorMsg.NoReadUpText);
                if ((policy & 4) != 0) parts.Add(PermissionEditorMsg.NoExecuteUpText);
                return parts.Count == 0 ? null : Fmt.List(parts, ListKind.Plain);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            content.Children.Add(Wrapped(ErrorText.ForPeople(error)));
        }
        await dialogs.ShowCustomAsync(PermissionEditorMsg.EstimateWindowsTitle, content, [new(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)],
            resizable: true, behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(700, 535), SizeKey = "permissions.windows-estimate" });
    }

    private async Task ShowCurrentAccessReportAsync(IDialogService dialogs, InspectedPermission item)
    {
        var source = item.Source!;
        var snapshot = item.Snapshot;
        var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding!.Identity, ListedSize = null, ListedModifiedUtcTicks = null };
        try
        {
            var device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
            var content = new StackPanel { Spacing = 7 };
            content.Children.Add(Wrapped(Formatters.SafeName(subject.DisplayPath)));
            ImmutableArray<PermissionAccessCheck> checks;
            if (Services.Permissions is DarwinPermissionService darwin)
            {
                var report = await Services.Io.RunOwned(device, IoPriority.Interactive, ct => darwin.CheckEffectiveAccess(subject, ct));
                if (Services.Io.IsStopped) return;
                content.Children.Add(Wrapped(PermissionEditorMsg.CheckedOnMount(report.CheckedAt.ToLocalTime().DateTime, report.Identity.MountInstance.ToString(CultureInfo.InvariantCulture))));
                content.Children.Add(Wrapped(PermissionEditorMsg.MacCredentials(Id(report.RealUid), Id(report.RealGid), Id(report.EffectiveUid), Id(report.EffectiveGid))));
                AddGroups(PermissionEditorMsg.MacGroupsText, report.Groups.Select(Id), report.Groups.Length);
                AddMountRestrictions(report.ReadOnly, report.NoExecute, report.NoSetId);
                if (!report.HonorsOwnership) content.Children.Add(Wrapped(PermissionEditorMsg.OwnershipIgnored));
                if ((report.FileFlags & DarwinPermissionService.UserLocked) != 0) content.Children.Add(Wrapped(PermissionEditorMsg.FinderLockedSet));
                if ((report.FileFlags & DarwinPermissionService.UserAppendOnly) != 0) content.Children.Add(Wrapped(PermissionEditorMsg.UserAppendOnlySet));
                if ((report.FileFlags & DarwinPermissionService.SystemImmutable) != 0) content.Children.Add(Wrapped(PermissionEditorMsg.SystemImmutableSet));
                if ((report.FileFlags & DarwinPermissionService.SystemAppendOnly) != 0) content.Children.Add(Wrapped(PermissionEditorMsg.SystemAppendOnlySet));
                checks = report.Checks;
            }
            else if (Services.Permissions is LinuxPermissionService linux)
            {
                var report = await Services.Io.RunOwned(device, IoPriority.Interactive, ct => linux.CheckEffectiveAccess(subject, ct));
                if (Services.Io.IsStopped) return;
                content.Children.Add(Wrapped(PermissionEditorMsg.CheckedOnMount(report.CheckedAt.ToLocalTime().DateTime, report.Identity.MountInstance.ToString(CultureInfo.InvariantCulture))));
                content.Children.Add(Wrapped(PermissionEditorMsg.LinuxCredentials(report.EffectiveUid, report.EffectiveGid, "0x" + report.EffectiveCapabilities)));
                if (report.FileSystemUid != report.EffectiveUid || report.FileSystemGid != report.EffectiveGid)
                    content.Children.Add(Wrapped(PermissionEditorMsg.FileSystemCredentials(report.FileSystemUid, report.FileSystemGid)));
                AddGroups(PermissionEditorMsg.SupplementaryGroupsText, report.SupplementaryGroups, report.SupplementaryGroups.Length);
                AddMountRestrictions(report.ReadOnly, report.NoExecute, report.NoSetId);
                checks = report.Checks;
            }
            else return;
            foreach (var check in checks)
            {
                var status = check.Status switch
                {
                    PermissionReadStatus.Present => PermissionEditorMsg.AllowedNowText,
                    PermissionReadStatus.Denied => PermissionEditorMsg.DeniedNowText,
                    _ => PermissionEditorMsg.UnknownText
                };
                if (check.NativeError is { } code) status = PermissionEditorMsg.StatusWithErrnoText(status, code);
                content.Children.Add(Wrapped(Fmt.Parts(check.Right, status)));
            }
            content.Children.Add(Wrapped(PermissionEditorMsg.AccessResultsScope));
            await dialogs.ShowCustomAsync(PermissionEditorMsg.CurrentAccessTitle, content, [new(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)], resizable: true,
                behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(700, 535), SizeKey = "permissions.current-access" });

            static string Id(uint id) => id.ToString(CultureInfo.InvariantCulture);

            void AddGroups(LocalizedText label, IEnumerable<string> ids, int count) => content.Children.Add(Wrapped(Fmt.Parts(label,
                count == 0 ? PermissionEditorMsg.NoGroupsText : Fmt.List(ids.Select(ReportValues.Code), ListKind.Plain, 64, count - 64))));

            void AddMountRestrictions(bool readOnly, bool noExecute, bool noSetId)
            {
                if (readOnly) content.Children.Add(Wrapped(PermissionEditorMsg.MountReadOnly));
                if (noExecute) content.Children.Add(Wrapped(PermissionEditorMsg.MountNoExecute));
                if (noSetId) content.Children.Add(Wrapped(PermissionEditorMsg.MountNoSetId));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!Services.Io.IsStopped) await dialogs.AlertAsync(PermissionEditorMsg.AccessCheckUnavailableTitle, ErrorText.ForPeople(error));
        }
    }

    private async Task ShowBoundPermissionEditorAsync(IDialogService dialogs, InspectedPermission item, Func<string, Task>? copy,
        [Technical] string command, PermissionSelection? origin, SftpPermissionEdit? sftpEdit = null, LinuxAuthorizedPermissionEdit? authorizedLinux = null,
        nint windowsAuthorizationOwner = 0, WindowsPermissionService.PropagationBoundary? windowsPropagation = null,
        WindowsInheritanceOptions? windowsInheritance = null, bool windowsFolderOnly = false)
    {
        var snapshot = authorizedLinux?.Snapshot ?? item.Snapshot;
        var source = item.Source ?? throw Fault.New<InvalidOperationException>(PermissionEditorMsg.NoOriginalSourceText);
        bool windows = snapshot.Model == PermissionModel.WindowsDescriptor;
        bool authorizedWindows = windowsAuthorizationOwner != 0;
        bool windowsVolumeRoot = (windowsFolderOnly || authorizedWindows) && snapshot.Binding?.Identity.Kind == PermissionObjectKind.VolumeRoot;
        bool darwin = snapshot.Model == PermissionModel.DarwinAcl;
        bool linux = Services.Permissions is LinuxPermissionService && sftpEdit is null;
        bool defaults = command == "defaults";
        bool changeGroup = command == "group";
        bool changeProtection = command == "protection";
        bool editDarwinAcl = darwin && command == "acl";
        var effect = darwin && (changeGroup || editDarwinAcl) ? DarwinPermissionService.AccessChangeSections :
            changeGroup ? LinuxPermissionService.GroupChangeSections(snapshot) :
            defaults ? PermissionSections.Defaults : windows ? WindowsPermissionService.AuthorizedRevisionSections(
                command == "audit" ? PermissionSections.Audit : PermissionSections.Access) :
            snapshot.Model == PermissionModel.UnixMode ? PermissionSections.Mode :
                PermissionSections.Mode | PermissionSections.Access | (changeProtection ? PermissionSections.Flags : PermissionSections.None);
        ushort originalMode = snapshot.Mode.Value ?? 0;
        var originalRevision = PermissionRevision.Read(snapshot, effect);
        var device = Services.Providers.For(source.Parent).GetDeviceKey(source.Parent);
        var acl = !windows && !darwin && (command is "acl" or "defaults") ? new PosixAccessEditor(snapshot, copy, defaults) : null;
        var darwinAcl = editDarwinAcl ? new DarwinAccessEditor(snapshot, copy) : null;
        var mode = editDarwinAcl || command is "mode" or "sftp" || (authorizedLinux is null && command is "group" or "protection")
            ? new UnixPermissionModeEditor(bit => (originalMode & (ushort)bit) != 0,
            snapshot.Access.Value?.Acl is PosixAcl original && original.Entries.Any(row => row.Tag == PosixAclTag.Mask)) : null;
        var windowsAcl = windows && command == "acl" && snapshot.Access.Value?.Acl is WindowsDacl dacl
            ? new WindowsAccessEditor(dacl, snapshot.Subject.Authority.Id, copy, directory: windowsFolderOnly || windowsVolumeRoot || windowsPropagation is not null) : null;
        (string Label, WindowsInheritanceAction? Action)[] inheritanceChoices = windowsInheritance is null ? [] :
            snapshot.Inheritance.Value?.IsProtected == true
            ? [(PermissionEditorMsg.EditAccessRules, null), (PermissionEditorMsg.EnableInheritance, WindowsInheritanceAction.Enable)]
            : [(PermissionEditorMsg.EditAccessRules, null), (PermissionEditorMsg.ProtectAndCopy, WindowsInheritanceAction.ProtectCopy),
                (PermissionEditorMsg.ProtectAndRemove, WindowsInheritanceAction.ProtectRemove)];
        var inheritanceChoice = windowsInheritance is not null && windowsAcl is not null
            ? new ComboBox { ItemsSource = inheritanceChoices.Select(choice => choice.Label).ToArray(), SelectedIndex = 0 }
            : null;
        if (inheritanceChoice is not null) AutomationProperties.SetName(inheritanceChoice, PermissionEditorMsg.InheritanceAction);
        var windowsAudit = authorizedWindows && command == "audit" && snapshot.Audit.Value?.Acl is WindowsSacl sacl
            ? new WindowsAuditEditor(sacl, snapshot.Subject.Authority.Id) : null;
        ComboBox? owner = null;
        IReadOnlyList<Principal>? ownerChoices = null;
        ComboBox? group = null;
        Principal[] groupChoices = [];
        LinuxGroupAuthority? groupAuthority = null;
        DarwinGroupAuthority? darwinGroupAuthority = null;
        if (windows && command == "owner")
        {
            try
            {
                ownerChoices = await Services.Io.RunOwned(device, IoPriority.Interactive,
                    ct =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return WindowsPermissionService.OwnerChoices(snapshot.Subject.Authority);
                    });
                if (Services.Io.IsStopped) return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
            {
                await dialogs.AlertAsync(PermissionEditorMsg.OwnerChoicesTitle, ErrorText.ForPeople(error));
                return;
            }
            owner = new ComboBox { ItemsSource = ownerChoices.Select(choice => Formatters.SafeName(choice.Id)).ToArray(),
                SelectedIndex = ownerChoices.ToList().FindIndex(choice => choice == snapshot.Owner.Value) };
            AutomationProperties.SetName(owner, PermissionEditorMsg.OwnerSid);
        }
        StackPanel? groupFields = null;
        LocalizedText? optionalGroupProblem = null;
        if (authorizedLinux is null && (changeGroup || editDarwinAcl && DarwinPermissionService.CanEditGroup(snapshot)))
        {
            try
            {
                if (darwin)
                {
                    darwinGroupAuthority = await Services.Io.RunOwned(device, IoPriority.Interactive, DarwinPermissionService.ReadGroupAuthority);
                    groupChoices = darwinGroupAuthority.Choices(snapshot.Subject.Authority);
                }
                else
                {
                    groupAuthority = await Services.Io.RunOwned(device, IoPriority.Interactive, LinuxPermissionService.ReadGroupAuthority);
                    groupChoices = groupAuthority.Choices(snapshot.Subject.Authority);
                }
                if (Services.Io.IsStopped) return;
                groupChoices = groupChoices.Where(choice => choice != snapshot.Group.Value).ToArray();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
            {
                if (changeGroup)
                {
                    await dialogs.AlertAsync(PermissionEditorMsg.GroupChoicesTitle, ErrorText.ForPeople(error));
                    return;
                }
                optionalGroupProblem = ErrorText.ForPeople(error);
            }

            if (changeGroup && groupChoices.Length == 0)
            {
                await dialogs.AlertAsync(PermissionEditorMsg.GroupChoicesTitle, PermissionEditorMsg.NoOtherGroup);
                return;
            }
            if (groupChoices.Length > 0)
            {
                var ids = groupChoices.Select(choice => choice.Id);
                group = new ComboBox { ItemsSource = (editDarwinAcl ? ids.Prepend(PermissionEditorMsg.KeepGroup) : ids).ToArray(),
                    SelectedIndex = editDarwinAcl ? 0 : -1 };
                AutomationProperties.SetName(group, PermissionEditorMsg.AssignableGroup);
                groupFields = new StackPanel { Spacing = 8, Children =
                    { Wrapped(PermissionEditorMsg.CurrentGroup(snapshot.Group.Value?.Id ?? string.Empty)), new Label { Content = PermissionEditorMsg.NewGroup, Target = group }, group } };
                if (!editDarwinAcl) groupFields.Children.Add(mode!);
            }
        }
        TextBox? authorizedPrincipal = null;
        if (authorizedLinux is not null && command is "owner" or "group")
        {
            bool changingOwner = command == "owner";
            string newId = changingOwner ? PermissionEditorMsg.NewOwnerUid : PermissionEditorMsg.NewGroupGid;
            var currentId = changingOwner ? snapshot.Owner.Value?.Id : snapshot.Group.Value?.Id;
            authorizedPrincipal = new TextBox { MaxLength = 10, Text = currentId };
            AutomationProperties.SetName(authorizedPrincipal, newId);
            groupFields = new StackPanel { Spacing = 8, Children =
                { Wrapped(changingOwner ? PermissionEditorMsg.CurrentOwnerUid(currentId ?? string.Empty) : PermissionEditorMsg.CurrentGroupGid(currentId ?? string.Empty)),
                    new Label { Content = newId, Target = authorizedPrincipal }, authorizedPrincipal } };
        }
        TextBox? serverGroup = null;
        if (sftpEdit is not null)
        {
            serverGroup = new TextBox { MaxLength = 32, PlaceholderText = PermissionEditorMsg.KeepGroup };
            AutomationProperties.SetName(serverGroup, PermissionEditorMsg.NewServerGroup);
            mode!.IsEnabled = !sftpEdit.ModeWritesRefused;
            var remoteFields = new StackPanel { Spacing = 8, Children =
            {
                Wrapped(PermissionEditorMsg.ServerOwnerAndGroup(snapshot.Owner.Value?.Id ?? string.Empty, snapshot.Group.Value?.Id ?? string.Empty)),
                new Label { Content = PermissionEditorMsg.NewServerGroup, Target = serverGroup }, serverGroup,
                Wrapped(PermissionEditorMsg.EnterGroupId), mode
            } };
            if (!mode.IsEnabled) remoteFields.Children.Add(Wrapped(PermissionEditorMsg.ServerRefusedMode));
            groupFields = remoteFields;
        }
        uint lockBit = darwin ? DarwinPermissionService.UserLocked : LinuxPermissionService.ImmutableInode;
        uint appendBit = darwin ? DarwinPermissionService.UserAppendOnly : LinuxPermissionService.AppendOnlyInode;
        CheckBox? lockedFlag = null, appendOnly = null;
        if (changeProtection || authorizedLinux is null && ((changeGroup || editDarwinAcl) && darwin && DarwinPermissionService.CanEditProtection(snapshot) ||
            linux && (changeGroup || acl is not null) && LinuxPermissionService.CanEditProtection(snapshot)))
        {
            ulong originalFlags = snapshot.Flags.Value!.Value.Bits;
            lockedFlag = new CheckBox { Content = darwin ? PermissionEditorMsg.FinderLocked : PermissionEditorMsg.Immutable, IsChecked = (originalFlags & lockBit) != 0 };
            appendOnly = new CheckBox { Content = PermissionEditorMsg.AppendOnly, IsChecked = (originalFlags & appendBit) != 0 };
            if (!editDarwinAcl)
            {
                if (groupFields is null)
                {
                    groupFields = new StackPanel { Spacing = 8, Children = { lockedFlag, appendOnly } };
                    if (((Control?)acl ?? mode) is { } accessFields) groupFields.Children.Add(accessFields);
                }
                else
                {
                    groupFields.Children.Insert(groupFields.Children.Count - 1, lockedFlag);
                    groupFields.Children.Insert(groupFields.Children.Count - 1, appendOnly);
                }
            }
        }
        if (darwinAcl is not null)
        {
            var optional = groupFields ?? new StackPanel { Spacing = 8 };
            if (optionalGroupProblem is not null) optional.Children.Add(Wrapped(optionalGroupProblem));
            optional.Children.Add(mode!);
            if (lockedFlag is not null) optional.Children.Add(lockedFlag);
            if (appendOnly is not null) optional.Children.Add(appendOnly);
            bool locked = (snapshot.Flags.Value.GetValueOrDefault().Bits & DarwinPermissionService.UserProtection) != 0;
            groupFields = new StackPanel { Spacing = 8, Children = { darwinAcl,
                new Expander { Header = PermissionEditorMsg.BsdExpander, Content = optional, IsExpanded = locked } } };
        }
        Control fields = groupFields ?? (Control?)acl ?? (Control?)mode ?? (Control?)windowsAcl ?? (Control?)windowsAudit ?? owner
            ?? throw Fault.New<NotSupportedException>(PermissionEditorMsg.NoEditorText);
        if (inheritanceChoice is not null)
            fields = new StackPanel { Spacing = 8, Children =
                { new Label { Content = PermissionEditorMsg.RuleOrInheritance, Target = inheritanceChoice }, inheritanceChoice, fields } };
        var problem = PermissionNotice();
        var result = PermissionNotice();
        var preview = new Controls.CountedListBox { MaxHeight = 180, IsVisible = false, ItemsPanel = PermissionInspectorView.AllRows(), ItemTemplate =
            new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }) };
        AutomationProperties.SetName(preview, PermissionEditorMsg.ReviewedChanges);
        var accept = new CheckBox
        {
            Content = windowsPropagation is not null ? PermissionEditorMsg.AllowDescendants :
                windowsVolumeRoot ? PermissionEditorMsg.ApproveVolumeRoot :
                changeGroup || editDarwinAcl || sftpEdit is not null ? PermissionEditorMsg.AcceptSetIdEffects :
                PermissionsMsg.AcceptSetIdClear,
            IsVisible = false
        };
        var stop = new Button { Content = PermissionsMsg.StopOperation, IsVisible = false };
        var current = new Button { Content = PermissionsMsg.ReviewCurrentState, IsVisible = false };
        var footer = new DialogButtonPresentation(new(DialogContractsMsg.Cancel));
        var close = new DialogButtonPresentation(new(PermissionEditorMsg.CloseEditor));
        var closer = new DialogCloser();
        var layout = new StackPanel { Spacing = 8, Children =
        {
            Wrapped(Formatters.SafeName(snapshot.Subject.DisplayPath)),
            Wrapped(windowsPropagation is not null ? PermissionEditorMsg.ScopeInheritance :
                windowsVolumeRoot ? PermissionEditorMsg.ScopeVolumeRoot :
                windowsFolderOnly ? PermissionEditorMsg.ScopeFolder :
                defaults ? PermissionEditorMsg.ScopeDefaults : PermissionEditorMsg.ScopeObject),
            new TextBlock { Text = PermissionEditorMsg.OwnerChoicesOrigin, IsVisible = owner is not null },
            fields, preview, accept, problem, result, stop, current
        } };
        if (darwin) layout.Children.Insert(2, Wrapped(snapshot.Binding?.DarwinRoute == DarwinBindingRoute.Descriptor
            ? DarwinPermissionService.HeldDescriptorReviewNotice : DarwinPermissionService.ParentRelativeReviewNotice));
        if (authorizedLinux is not null || authorizedWindows)
            layout.Children.Insert(2, Wrapped(PermissionEditorMsg.NeedsApproval));
        if (windowsAudit is not null)
            layout.Children.Insert(3, Wrapped(PermissionEditorMsg.AuditPolicyDecides));
        if (windowsFolderOnly || windowsVolumeRoot)
        {
            layout.Children.Insert(2, Wrapped(PermissionEditorMsg.Volume(PathValue.Shown(snapshot.Binding!.MountRoot))));
            layout.Children.Insert(3, Wrapped(windowsVolumeRoot
                ? PermissionEditorMsg.VolumeRootEffect
                : PermissionEditorMsg.FolderEffect));
        }
        if (windowsPropagation is { } boundary)
        {
            layout.Children.Insert(2, Wrapped(PermissionEditorMsg.Volume(PathValue.Shown(boundary.Root.MountRoot))));
            layout.Children.Insert(3, Wrapped(PermissionEditorMsg.InspectedPaths(boundary.Members.Length)));
            layout.Children.Insert(4, Wrapped(PermissionEditorMsg.PropagationEffect));
            if (windowsInheritance?.Parent is { } parent)
                layout.Children.Insert(5, Wrapped(PermissionEditorMsg.InheritanceParent(PathValue.Shown(parent.Locator))));
        }
        if (sftpEdit is not null)
        {
            layout.Children.Insert(2, Wrapped(PermissionEditorMsg.Connection(snapshot.Sftp!.Connection ?? source.Parent.Session ?? string.Empty)));
            layout.Children.Insert(3, Wrapped(PermissionEditorMsg.ServerPathRisk));
        }

        bool active = false, consumed = false, confirmingDiscard = false, dirty = false, canApply = false;
        Task? applying = null;
        Job? submitted = null;
        using var lifetime = new CancellationTokenSource();
        CancellationToken cancellation = lifetime.Token;
        stop.Click += (_, _) => { submitted?.Cancel(); stop.IsEnabled = false; };
        current.Click += async (_, _) =>
        {
            if (!current.IsEnabled || cancellation.IsCancellationRequested) return;
            current.IsEnabled = false;
            try
            {
                using var observation = await Services.Io.RunOwned(device, IoPriority.Interactive, ct =>
                {
                    var subject = snapshot.Subject with { ExpectedIdentity = snapshot.Binding?.Identity, ListedSize = null, ListedModifiedUtcTicks = null };
                    if (sftpEdit is null) return Services.Permissions.Inspect(subject, PermissionReadSections, ct);
                    var observed = Services.SftpProvider.InspectSftpPermissions(source.Parent, [subject], ct)[0];
                    if (observed.ServerState?.Target != snapshot.ServerState!.Target)
                        throw new PermissionBindingConflictException(PermissionEditorMsg.ServerPathNotCorroboratedText);
                    return new PermissionInspection(observed);
                }, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (authorizedLinux is not null && observation.Snapshot.Binding is not null)
                {
                    await ShowAuthorizedLinuxPermissionsAsync(dialogs, new(item.Name, source, observation), copy, origin: null);
                    return;
                }
                if (authorizedWindows && CanInspectWithWindowsAuthorization(new(item.Name, source, observation)))
                {
                    await ShowAuthorizedWindowsPermissionsAsync(dialogs, new(item.Name, source, observation), copy, origin: null);
                    return;
                }
                var inspector = new PermissionInspectorView([(item.Name, observation.Snapshot)], copy,
                    principalNames: Services.PermissionPrincipalNames);
                await dialogs.ShowCustomAsync(PermissionEditorMsg.CurrentPermissionsTitle, inspector, [inspector.CloseButton()], resizable: true,
                    behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Avalonia.Size(860, 640), SizeKey = "permissions.current" });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (!cancellation.IsCancellationRequested) ShowResult(ErrorText.ForPeople(error));
            }
            finally { if (!cancellation.IsCancellationRequested) current.IsEnabled = true; }
        };
        if (acl is not null) acl.Changed += DraftChanged;
        if (darwinAcl is not null) darwinAcl.Changed += DraftChanged;
        if (mode is not null) mode.Changed += DraftChanged;
        if (windowsAcl is not null) windowsAcl.Changed += DraftChanged;
        if (inheritanceChoice is not null)
            inheritanceChoice.SelectionChanged += (_, _) =>
            {
                windowsAcl!.IsVisible = inheritanceChoice.SelectedIndex == 0;
                DraftChanged();
            };
        if (windowsAudit is not null) windowsAudit.Changed += DraftChanged;
        if (owner is not null) owner.SelectionChanged += (_, _) => DraftChanged();
        if (group is not null) group.SelectionChanged += (_, _) => DraftChanged();
        if (serverGroup is not null) serverGroup.TextChanged += (_, _) => DraftChanged();
        if (authorizedPrincipal is not null) authorizedPrincipal.TextChanged += (_, _) => DraftChanged();
        if (lockedFlag is not null) lockedFlag.IsCheckedChanged += (_, _) => DraftChanged();
        if (appendOnly is not null) appendOnly.IsCheckedChanged += (_, _) => DraftChanged();
        accept.IsCheckedChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        try
        {
            await dialogs.ShowCustomAsync(windowsPropagation is not null ? PermissionEditorMsg.ReviewInheritanceTitle : command switch
                { "acl" => PermissionEditorMsg.EditAccessAclTitle, "audit" => PermissionEditorMsg.EditAuditRulesTitle, "defaults" => PermissionEditorMsg.EditDefaultAclTitle, "owner" => PermissionEditorMsg.ChangeOwnerTitle, "group" => PermissionEditorMsg.ChangeGroupTitle,
                    "sftp" => PermissionEditorMsg.ReviewSftpTitle, "protection" => PermissionEditorMsg.EditProtectionTitle, _ => PermissionEditorMsg.EditModeTitle }, layout,
                [new(DialogContractsMsg.Cancel, "close", IsCancel: true) { Presentation = footer, Validate = CanClose },
                 new(authorizedLinux is not null || authorizedWindows ? PermissionEditorMsg.ApplyWithAuthorization : DialogContractsMsg.Apply, "apply", IsDefault: true)
                     { IsAvailable = () => canApply, InvokeAsync = () => applying = ApplyAsync() }],
                initialFocus: FirstField(fields), resizable: true, closer: closer, behavior: new DialogBehavior
                {
                    DismissOnBackdrop = false, KeepOperationsUsableDuringAction = true, ConfirmOnOptionEnter = false, ConfirmOnListItemEnter = false,
                    ClosePresentation = close, PreferredSize = new Avalonia.Size(760, 665),
                    SizeKey = windowsPropagation is not null ? "permissions.windows-inheritance" : "permissions.editor." + command,
                    OnImplicitDismiss = () => { if (CanClose()) closer.Close("close"); }
                });
        }
        finally
        {
            lifetime.Cancel();
            if (applying is not null) await applying;
        }

        void DraftChanged() { accept.IsChecked = false; UpdatePreview(); }

        bool CanClose()
        {
            if (!dirty || consumed) return true;
            if (!confirmingDiscard) _ = ConfirmDiscardAsync();
            return false;
        }

        async Task ConfirmDiscardAsync()
        {
            confirmingDiscard = true;
            try
            {
                if (await dialogs.ConfirmAsync(PermissionsMsg.DiscardTitle, PermissionEditorMsg.DiscardQuestion, DialogContractsMsg.Discard, cancelText: DialogContractsMsg.KeepEditing))
                    closer.Close("close");
            }
            finally { confirmingDiscard = false; }
        }

        void UpdatePreview()
        {
            canApply = false;
            if (active || consumed) return;
            var draft = ReadDraft(out var projected, out var changePlan, out var sftpPlan, out LocalizedText? error);
            List<LocalizedText> rows = sftpPlan is not null ? DescribeSftpPlan(sftpEdit!, sftpPlan) :
                projected is null ? [] : changePlan is not null ? DescribePermissionPlan(snapshot, changePlan) :
                authorizedLinux is not null ? DescribeAuthorizedLinuxChange(snapshot, projected, draft!.Changes[0]) :
                windows ? DescribeWindowsPermissionDiff(snapshot, projected, draft!.Changes[0]) :
                changeProtection && darwin ? DescribeProtectionDiff(snapshot, projected) :
                // A Darwin mode edit changes only the BSD mode; the POSIX ACL rows cannot describe a Darwin ACL.
                darwin ? DescribePermissionDiff(snapshot.Mode.Value!.Value, projected.Mode.Value!.Value, [], []) :
                DescribePermissionDiff(snapshot, projected, defaults);
            preview.ItemsSource = rows.Select(row => row.ToString()).ToArray();
            preview.IsVisible = rows.Count > 0;
            accept.IsVisible = windowsPropagation is not null || windowsVolumeRoot ? draft is not null :
                sftpPlan?.NeedsSetIdConsent ?? changePlan?.NeedsSetIdConsent ??
                (projected?.Mode.Value is { } newMode && (originalMode & 0xc00 & ~newMode) != 0);
            if (accept.IsVisible && accept.IsChecked != true)
                error ??= windowsPropagation is not null ? PermissionEditorMsg.ApproveInheritanceFirstText :
                    windowsVolumeRoot ? PermissionEditorMsg.ApproveVolumeRootFirstText :
                    changeGroup || editDarwinAcl || sftpEdit is not null ? PermissionEditorMsg.AcceptSetIdEffectsFirstText :
                    PermissionEditorMsg.AcceptSetIdClearanceFirstText;
            problem.Text = error;
            problem.IsVisible = error is not null;
            dirty = draft is not null || error is not null || changeGroup && mode?.HasChanges == true;
            canApply = draft is not null && error is null;
        }

        ChangePermissionFlags? ReadProtectionFlags()
        {
            if (lockedFlag is null || appendOnly is null) return null;
            ulong originalFlags = snapshot.Flags.Value!.Value.Bits & (lockBit | appendBit);
            ulong requestedFlags = (lockedFlag.IsChecked == true ? lockBit : 0u) |
                (appendOnly.IsChecked == true ? appendBit : 0u);
            ulong touched = originalFlags ^ requestedFlags;
            return touched == 0 ? null : new(requestedFlags & touched, touched);
        }

        PermissionDraft? ReadDraft(out PermissionSnapshot? projected, out PermissionChangePlan? changePlan, out SftpPermissionPlan? sftpPlan, out LocalizedText? error)
        {
            projected = null;
            changePlan = null;
            sftpPlan = null;
            error = null;
            if (authorizedLinux is not null) return ReadAuthorizedDraft(out projected, out error);
            if (changeProtection)
            {
                if (!mode!.TryGetChange(out var modeChange))
                {
                    error = PermissionEditorMsg.CorrectOctalText;
                    return null;
                }
                var changes = ImmutableArray.CreateBuilder<PermissionDelta>(2);
                if (ReadProtectionFlags() is { } flags) changes.Add(flags);
                if (((originalMode ^ modeChange.Bits) & modeChange.TouchedBits) != 0) changes.Add(modeChange);
                if (changes.Count == 0) return null;
                var draft = new PermissionDraft(PermissionScope.Objects, changes.ToImmutable());
                try
                {
                    if (darwin) projected = DarwinPermissionService.PreviewProtection(snapshot, draft.Changes);
                    else if (changes.Any(change => change is ChangePermissionFlags))
                    {
                        changePlan = LinuxPermissionService.PreviewProtection(snapshot, draft, null);
                        projected = changePlan.Expected;
                    }
                    else
                    {
                        LinuxPermissionService.RequireUnprotected(snapshot);
                        projected = LinuxPermissionService.PreviewAccessChange(snapshot, modeChange);
                    }
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
                {
                    error = ErrorText.ForPeople(failure);
                    return null;
                }
                return draft;
            }
            if (sftpEdit is not null)
            {
                if (!mode!.TryGetChange(out var modeChange))
                {
                    error = PermissionEditorMsg.CorrectOctalText;
                    return null;
                }
                var changes = ImmutableArray.CreateBuilder<PermissionDelta>(2);
                if (serverGroup!.Text is { Length: > 0 } id)
                {
                    if (!SftpPermissionMutation.TryGroupId(id, out _))
                    {
                        error = SftpPermissionMutation.GroupIdRefusal;
                        return null;
                    }
                    changes.Add(new AssignPermissionPrincipal(false, new Principal(PrincipalKind.UnixGroup, id, snapshot.Subject.Authority.Id)));
                }
                if (modeChange.TouchedBits != 0) changes.Add(modeChange);
                if (changes.Count == 0) return null;
                var draft = new PermissionDraft(PermissionScope.Objects, changes.ToImmutable());
                try
                {
                    var plan = sftpEdit.Preview(draft);
                    if (plan.Stages.All(stage => stage.Before == stage.After)) return null;
                    sftpPlan = plan;
                    return draft;
                }
                catch (RefusedOperationException refusal)
                {
                    error = ErrorText.ForPeople(refusal);
                    return null;
                }
            }
            if (changeGroup || darwinAcl is not null)
            {
                if (!mode!.TryGetChange(out var modeChange))
                {
                    error = PermissionEditorMsg.CorrectOctalText;
                    return null;
                }
                var changes = ImmutableArray.CreateBuilder<PermissionDelta>();
                if (changeGroup && group!.SelectedIndex < 0) return null;
                int selectedGroup = (group?.SelectedIndex ?? -1) - (editDarwinAcl ? 1 : 0);
                if (selectedGroup >= 0) changes.Add(new AssignPermissionPrincipal(false, groupChoices[selectedGroup]));
                if (darwinAcl is not null)
                {
                    var (aclChange, aclError) = darwinAcl.ReadChange();
                    if (aclError is not null) { error = aclError; return null; }
                    if (aclChange is not null) changes.Add(aclChange);
                }
                if (modeChange.TouchedBits != 0) changes.Add(modeChange);
                if (ReadProtectionFlags() is { } flags) changes.Add(flags);
                if (changes.Count == 0) return null;
                var draft = new PermissionDraft(PermissionScope.Objects, changes.ToImmutable());
                try
                {
                    changePlan = darwin ? DarwinPermissionService.PreviewAccessChanges(snapshot, draft, darwinGroupAuthority)
                        : draft.Changes.Any(change => change is ChangePermissionFlags)
                            ? LinuxPermissionService.PreviewProtection(snapshot, draft, groupAuthority)
                            : LinuxPermissionService.PreviewGroupChange(snapshot, draft, groupAuthority!);
                    if (changePlan.Stages.IsEmpty) return null;
                    projected = changePlan.Expected;
                    return draft;
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
                {
                    error = ErrorText.ForPeople(failure);
                    return null;
                }
            }
            if (acl?.PendingEntry == true)
            {
                error = PermissionEditorMsg.AddNamedEntryFirstText;
                return null;
            }
            PermissionDelta? change;
            if (owner is not null)
            {
                if (owner.SelectedIndex < 0) return null;
                change = new AssignPermissionPrincipal(true, ownerChoices![owner.SelectedIndex]);
            }
            else if (windowsAcl is not null)
            {
                int inheritanceIndex = inheritanceChoice?.SelectedIndex ?? 0;
                if (inheritanceIndex > 0 && inheritanceChoices[inheritanceIndex].Action is { } action)
                {
                    if (action == WindowsInheritanceAction.Enable && windowsInheritance?.Parent is null)
                    {
                        error = windowsInheritance?.Reason ?? PermissionEditorMsg.ParentAclRequiredText;
                        return null;
                    }
                    change = new ChangeWindowsInheritance(action);
                }
                else (change, error) = windowsAcl.ReadChange();
                if (change is null) return null;
            }
            else if (windowsAudit is not null)
            {
                (change, error) = windowsAudit.ReadChange();
                if (change is null) return null;
            }
            else if (acl is not null) change = acl.Change;
            else
            {
                if (!mode!.TryGetChange(out var modeChange))
                {
                    error = PermissionEditorMsg.CorrectOctalText;
                    return null;
                }
                change = modeChange;
            }
            try
            {
                var expected = snapshot.Model switch
                {
                    PermissionModel.WindowsDescriptor when authorizedWindows => WindowsPermissionService.PreviewAuthorizedChange(snapshot, change),
                    PermissionModel.WindowsDescriptor when windowsPropagation is not null =>
                        WindowsPermissionService.PreviewPropagation(snapshot, change, windowsInheritance?.Parent),
                    PermissionModel.WindowsDescriptor when windowsFolderOnly => WindowsPermissionService.PreviewFolderOnly(snapshot, change),
                    PermissionModel.WindowsDescriptor => WindowsPermissionService.PreviewChange(snapshot, change),
                    PermissionModel.DarwinAcl when change is ChangePermissionMode changeMode => DarwinPermissionService.PreviewMode(snapshot, changeMode),
                    _ => LinuxPermissionService.PreviewAccessChange(snapshot, change)
                };
                bool changesAccess = PermissionRevision.Read(expected, effect) != originalRevision;
                if (linux && ReadProtectionFlags() is { } flags)
                {
                    var draft = changesAccess
                        ? new PermissionDraft(defaults ? PermissionScope.DefaultsForNewChildren : PermissionScope.Objects, [flags, change])
                        : new PermissionDraft(PermissionScope.Objects, [flags]);
                    changePlan = LinuxPermissionService.PreviewProtection(snapshot, draft, null);
                    projected = changePlan.Expected;
                    return draft;
                }
                if (!changesAccess) return null;
                if (linux) LinuxPermissionService.RequireUnprotected(snapshot);
                projected = expected;
                return new(windowsPropagation is not null ? PermissionScope.NativePropagation :
                    defaults ? PermissionScope.DefaultsForNewChildren : PermissionScope.Objects, [change]);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or OverflowException or ArgumentException)
            {
                error = ErrorText.ForPeople(failure);
                return null;
            }
        }

        PermissionDraft? ReadAuthorizedDraft(out PermissionSnapshot? projected, out LocalizedText? error)
        {
            projected = null;
            error = null;
            PermissionDelta? change;
            if (authorizedPrincipal is not null)
            {
                if (!uint.TryParse(authorizedPrincipal.Text, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out uint id) || id == uint.MaxValue)
                {
                    error = PermissionEditorMsg.EnterAccountIdText(uint.MaxValue - 1);
                    return null;
                }
                bool isOwner = command == "owner";
                change = new AssignPermissionPrincipal(isOwner, new Principal(isOwner ? PrincipalKind.UnixUser : PrincipalKind.UnixGroup,
                    id.ToString(System.Globalization.CultureInfo.InvariantCulture), snapshot.Subject.Authority.Id));
            }
            else if (changeProtection) change = ReadProtectionFlags();
            else if (acl is not null)
            {
                if (acl.PendingEntry)
                {
                    error = PermissionEditorMsg.AddNamedEntryFirstText;
                    return null;
                }
                change = acl.Change;
            }
            else
            {
                if (!mode!.TryGetChange(out var modeChange))
                {
                    error = PermissionEditorMsg.CorrectOctalText;
                    return null;
                }
                change = modeChange;
            }
            if (change is null) return null;
            try
            {
                var edit = authorizedLinux!;
                var expected = edit.Preview(change);
                var sections = edit.SectionsFor(change);
                var before = PermissionRevision.Read(snapshot, sections);
                var after = PermissionRevision.Read(expected, sections);
                if (before is null || after is null)
                {
                    error = PermissionEditorMsg.UnreadMetadataText;
                    return null;
                }
                if (after == before) return null;
                projected = expected;
                return new(defaults ? PermissionScope.DefaultsForNewChildren : PermissionScope.Objects, [change]);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or ArgumentException)
            {
                error = ErrorText.ForPeople(failure);
                return null;
            }
        }

        void CheckWindowsAuthorizationOrigin()
        {
            if (authorizedWindows && (windowsAuthorizationOwner != WindowsPermissionOwner() || origin is { IsCurrent: false }))
                throw new PermissionBindingConflictException(PermissionEditorMsg.WorkspaceChangedText);
        }

        async Task ApplyAsync()
        {
            if (!canApply || cancellation.IsCancellationRequested) return;
            var draft = ReadDraft(out var projected, out var acceptedPlan, out var sftpPlan, out _);
            if (draft is null || (projected is null && sftpPlan is null) || (accept.IsVisible && accept.IsChecked != true)) return;
            bool linuxProtection = linux && draft.Changes.Any(change => change is ChangePermissionFlags);
            var acceptedSections = authorizedLinux?.SectionsFor(draft.Changes[0]) ??
                (linuxProtection ? LinuxPermissionService.ProtectionChangeSections(snapshot, draft) : effect);
            var acceptedRevision = projected is null ? null : PermissionRevision.Read(projected, acceptedSections);
            bool acceptClear = accept.IsChecked == true;
            active = true;
            canApply = false;
            fields.IsEnabled = false;
            accept.IsEnabled = false;
            var completion = new TaskCompletionSource<Job>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Finished(Job job) { if (ReferenceEquals(Volatile.Read(ref submitted), job)) completion.TrySetResult(job); }
            try
            {
                ShowResult(PermissionEditorMsg.CheckingObject);
                if (sftpEdit is not null && origin is { IsCurrent: false })
                    throw new PermissionBindingConflictException(PermissionEditorMsg.SelectionChangedSftpText);
                if (authorizedLinux is not null && origin is { IsCurrent: false })
                    throw new PermissionBindingConflictException(PermissionEditorMsg.SelectionChangedAuthorizationText);
                CheckWindowsAuthorizationOrigin();
                using var review = await Services.Io.RunOwned(device, IoPriority.Interactive, ct =>
                {
                    if (authorizedLinux is not null) return authorizedLinux.Prepare(source, draft, acceptClear, acceptedRevision!.Value, ct);
                    if (authorizedWindows) return WindowsPermissionService.PrepareAuthorizedChange(item.Inspection, source, draft, acceptedRevision!.Value,
                        Services.Paths.IsPortable, Services.Paths.ElevationExchangeDirectory, windowsAuthorizationOwner, ct,
                        approveVolumeRoot: windowsVolumeRoot && acceptClear);
                    if (sftpEdit is not null) return sftpEdit.Prepare(draft, sftpPlan!, acceptClear, ct);
                    var prepared = snapshot.Model switch
                    {
                        PermissionModel.WindowsDescriptor when windowsPropagation is not null && Services.Permissions is WindowsPermissionService windowsService
                            => windowsService.PrepareNativePropagation(item.Inspection, source, draft, windowsPropagation, ct, windowsInheritance?.Parent),
                        PermissionModel.WindowsDescriptor when windowsFolderOnly && Services.Permissions is WindowsPermissionService folderService
                            => folderService.PrepareFolderOnly(item.Inspection, source, draft, ct, approveVolumeRoot: windowsVolumeRoot && acceptClear),
                        PermissionModel.WindowsDescriptor => WindowsPermissionService.Prepare(item.Inspection, source, draft, ct,
                            (Services.Permissions as WindowsPermissionService)?.QualifiedWrites ?? WindowsQualifiedWrites.None),
                        PermissionModel.DarwinAcl => DarwinPermissionService.Prepare(item.Inspection, source, draft, acceptClear, ct, darwinGroupAuthority),
                        _ => LinuxPermissionService.Prepare(item.Inspection, source, draft, acceptClear, ct, groupAuthority)
                    };
                    var steps = prepared.Review.Targets[0].Components;
                    bool verifyStages = linuxProtection || darwin && draft.Changes.Any(change => change is DarwinAclDelta or AssignPermissionPrincipal);
                    bool sequenceMatches = !verifyStages || acceptedPlan is null ||
                        steps.Length == acceptedPlan.Stages.Length && steps.Zip(acceptedPlan.Stages).All(pair =>
                            pair.First.Change.Section == pair.Second.Change.Section && pair.First.NativeCall == pair.Second.NativeCall &&
                            pair.First.Expected == PermissionRevision.Read(pair.Second.Expected, acceptedSections));
                    if (sequenceMatches && PermissionRevision.Read(prepared.Expected, acceptedSections) == acceptedRevision) return prepared.Review;
                    prepared.Review.Dispose();
                    throw new PermissionBindingConflictException(PermissionEditorMsg.ExpectedPermissionsChangedText);
                }, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (sftpEdit is not null && origin is { IsCurrent: false })
                    throw new PermissionBindingConflictException(PermissionEditorMsg.SelectionChangedSftpText);
                if (authorizedLinux is not null && origin is { IsCurrent: false })
                    throw new PermissionBindingConflictException(PermissionEditorMsg.SelectionChangedAuthorizationText);
                CheckWindowsAuthorizationOrigin();
                Services.Jobs.JobFinished += Finished;
                try
                {
                    Services.Jobs.SubmitPermissions(review, job =>
                    {
                        Volatile.Write(ref submitted, job);
                        if (origin is not null && sftpEdit is null) _permissionOrigins[job] = origin;
                    });
                }
                catch
                {
                    if (submitted is not null) _permissionOrigins.Remove(submitted);
                    throw;
                }
                ShowResult(authorizedLinux is not null || authorizedWindows
                    ? PermissionEditorMsg.WaitingForApproval : PermissionsMsg.ApplyingChanges);
                stop.IsVisible = true;
                var finished = await completion.Task.WaitAsync(cancellation);
                ShowResult(DescribePermissionJobResult(finished));
                consumed = true;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or InvalidDataException)
            {
                consumed = true;
                if (!cancellation.IsCancellationRequested) ShowResult(ErrorText.ForPeople(failure));
            }
            finally
            {
                Services.Jobs.JobFinished -= Finished;
                active = false;
                if (!cancellation.IsCancellationRequested)
                {
                    stop.IsVisible = false;
                    current.IsVisible = consumed;
                    footer.Update(new(DialogContractsMsg.Close));
                }
            }
        }

        void ShowResult(string text) { result.Text = text; result.IsVisible = true; }
    }

    // The rules in the words of the editors' lists.
    private static LocalizedText Rule(WindowsAce entry) => WindowsAccessEditor.Describe(entry);
    private static LocalizedText Rule(WindowsAuditAce? entry) => WindowsAuditEditor.Describe(entry);
    private static LocalizedText InspectedRule(WindowsAce entry) => PermissionInspectorView.WindowsRule(entry);
    private static LocalizedText InspectedRule(DarwinAce entry, bool directory) => PermissionInspectorView.DarwinRule(entry, directory);
    private static LocalizedText EntryLabel(PosixAclEntry row) => PosixAccessEditor.PrincipalLabel(row);
    private static LocalizedText EntryRights(PosixAclEntry row, byte mask) => PosixAccessEditor.DescribeRights(row, mask);

    private static List<LocalizedText> DescribeWindowsPermissionDiff(PermissionSnapshot original, PermissionSnapshot expected, PermissionDelta change) => change switch
    {
        ChangeWindowsInheritance inheritance => DescribeWindowsInheritance(original, expected, inheritance.Action),
        ConvertWindowsInheritance => [PermissionEditorMsg.StoreAutomaticText, .. DescribeWindowsConversion(original, expected)],
        AssignPermissionPrincipal owner => [Fmt.Parts(PermissionEditorMsg.OwnerText, Fmt.Route(
            original.Owner.Value is { } before ? ReportValues.Code(before.Id) : PermissionEditorMsg.UnavailableText, ReportValues.Code(owner.Principal.Id)))],
        ChangeWindowsAce { Replacement: null } removed when expected.Access.Value?.Acl is WindowsDacl { Entries.IsEmpty: true } =>
            [Fmt.Parts(PermissionEditorMsg.RemoveEntryText(removed.Occurrence + 1), Rule(removed.Expected)), PermissionEditorMsg.EmptyAclText],
        ChangeWindowsAce { Replacement: null } removed => [Fmt.Parts(PermissionEditorMsg.RemoveEntryText(removed.Occurrence + 1), Rule(removed.Expected))],
        ChangeWindowsAce edited => [Fmt.Parts(PermissionEditorMsg.EntryText(edited.Occurrence + 1), Fmt.Route(Rule(edited.Expected), Rule(edited.Replacement!)))],
        AddWindowsAce added => [PermissionEditorMsg.AddExplicitText(Rule(added.Entry)), PermissionEditorMsg.PlacedLastText],
        ChangeWindowsAuditAce { Occurrence: int index, Replacement: null } removed =>
            [Fmt.Parts(PermissionEditorMsg.RemoveAuditEntryText(index + 1), Rule(removed.Expected))],
        ChangeWindowsAuditAce { Occurrence: int index } edited =>
            [Fmt.Parts(PermissionEditorMsg.AuditEntryText(index + 1), Fmt.Route(Rule(edited.Expected), Rule(edited.Replacement)))],
        ChangeWindowsAuditAce added => [Fmt.Parts(PermissionEditorMsg.AddAuditEntryText, Rule(added.Replacement)), PermissionEditorMsg.AuditPlacedAfterText],
        _ => []
    };

    private static List<LocalizedText> DescribeWindowsInheritance(PermissionSnapshot original, PermissionSnapshot expected, WindowsInheritanceAction action)
    {
        var before = (WindowsDacl)original.Access.Value!.Value.Acl;
        var after = (WindowsDacl)expected.Access.Value!.Value.Acl;
        var rows = new List<LocalizedText> { action == WindowsInheritanceAction.Enable ? PermissionEditorMsg.EnableFromParentText : PermissionEditorMsg.ProtectAclText };
        for (int index = 0; index < before.Entries.Length; index++)
        {
            var entry = before.Entries[index];
            if ((entry.Flags & 0x10) == 0) continue;
            rows.Add(action == WindowsInheritanceAction.ProtectCopy
                ? Fmt.Parts(PermissionEditorMsg.RuleBecomesExplicitText(index + 1), InspectedRule(after.Entries[index]))
                : Fmt.Parts(PermissionEditorMsg.RemoveInheritedRuleText(index + 1), InspectedRule(entry)));
        }
        if (action == WindowsInheritanceAction.Enable)
            for (int index = 0; index < after.Entries.Length; index++)
                if ((after.Entries[index].Flags & 0x10) != 0)
                    rows.Add(Fmt.Parts(PermissionEditorMsg.InheritedFromParentText, InspectedRule(after.Entries[index])));
        if (after.Entries.IsEmpty) rows.Add(PermissionEditorMsg.EmptyAclText);
        return rows;
    }

    private static List<LocalizedText> DescribeProtectionDiff(PermissionSnapshot original, PermissionSnapshot expected)
    {
        ulong before = original.Flags.Value!.Value.Bits, after = expected.Flags.Value!.Value.Bits;
        bool darwin = original.Model == PermissionModel.DarwinAcl;
        uint locked = darwin ? DarwinPermissionService.UserLocked : LinuxPermissionService.ImmutableInode;
        uint append = darwin ? DarwinPermissionService.UserAppendOnly : LinuxPermissionService.AppendOnlyInode;
        var rows = new List<LocalizedText>();
        if (((before & ~after) & locked) != 0) rows.Add(darwin ? PermissionEditorMsg.ClearFinderLockedText : PermissionEditorMsg.ClearImmutableText);
        if (((before & ~after) & append) != 0) rows.Add(PermissionEditorMsg.ClearAppendOnlyText);
        if (darwin) rows.AddRange(DescribePermissionDiff(original.Mode.Value!.Value, expected.Mode.Value!.Value, [], []));
        if (((after & ~before) & locked) != 0) rows.Add(darwin ? PermissionEditorMsg.SetFinderLockedText : PermissionEditorMsg.SetImmutableText);
        if (((after & ~before) & append) != 0) rows.Add(PermissionEditorMsg.SetAppendOnlyText);
        return rows;
    }

    private static List<LocalizedText> DescribeDarwinAclEdit(PermissionSnapshot original, PermissionSnapshot expected, DarwinAclDelta change)
    {
        bool directory = original.Binding!.Identity.Kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot;
        LocalizedText Describe(DarwinAce entry) => InspectedRule(entry, directory);
        var after = expected.Access.Value?.Acl as DarwinAcl;
        return change switch
        {
            AddDarwinAce insert => [Fmt.Parts(PermissionEditorMsg.InsertEntryText(insert.Index + 1), Describe(after!.Entries[insert.Index]))],
            ChangeDarwinAce { Replacement: null } last when after is { Entries.IsEmpty: true } =>
                [Fmt.Parts(PermissionEditorMsg.RemoveEntryText(last.Index + 1), Describe(last.Expected)), PermissionEditorMsg.ZeroEntriesText],
            ChangeDarwinAce { Replacement: null } remove => [Fmt.Parts(PermissionEditorMsg.RemoveEntryText(remove.Index + 1), Describe(remove.Expected))],
            ChangeDarwinAce edit => [Fmt.Parts(PermissionEditorMsg.EntryText(edit.Index + 1), Fmt.Route(Describe(edit.Expected), Describe(after!.Entries[edit.Index])))],
            RemoveDarwinAcl => [PermissionEditorMsg.RemoveExtendedAclText],
            _ => []
        };
    }

    private static List<LocalizedText> DescribePermissionPlan(PermissionSnapshot original, PermissionChangePlan plan)
    {
        var rows = new List<LocalizedText>();
        var before = original;
        bool assignedGroup = false;
        bool changesGroup = plan.Stages.Any(stage => stage.Change is AssignPermissionPrincipal);
        foreach (var step in plan.Stages)
        {
            var after = step.Expected;
            if (step.Change is ChangePermissionFlags flags)
            {
                rows.AddRange(DescribeProtectionDiff(before, after));
                if (plan.Stages.Length > 1 && flags.Bits == 0)
                    rows.Add(PermissionEditorMsg.ClearingFirstText);
                before = after;
                continue;
            }
            if (step.Change is DarwinAclDelta acl)
            {
                rows.AddRange(DescribeDarwinAclEdit(before, after, acl));
                before = after;
                continue;
            }
            if (step.Change is ChangePosixAcl posix)
            {
                rows.AddRange(DescribePermissionDiff(before, after, posix.IsDefault));
                before = after;
                continue;
            }
            if (step.Change is AssignPermissionPrincipal)
            {
                rows.Add(PermissionEditorMsg.ChangeGroupIdText(before.Group.Value?.Id ?? string.Empty, after.Group.Value?.Id ?? string.Empty));
                if (before.FileCapabilities?.Status == PermissionReadStatus.Present && after.FileCapabilities?.Status == PermissionReadStatus.Absent)
                    rows.Add(PermissionEditorMsg.CapabilitiesClearedText);
                rows.AddRange(DescribeMode(before, after));
                assignedGroup = true;
            }
            else
            {
                var phase = changesGroup ? assignedGroup ? PermissionEditorMsg.AfterGroupText : PermissionEditorMsg.BeforeGroupText :
                    original.Model == PermissionModel.DarwinAcl ? PermissionEditorMsg.BsdModeText : PermissionEditorMsg.ModeText;
                rows.AddRange(DescribeMode(before, after).Select(row => Fmt.Parts(phase, row)));
            }
            if (original.Model == PermissionModel.DarwinAcl)
            {
                int cleared = before.Mode.Value!.Value & ~after.Mode.Value!.Value;
                if ((cleared & 0x800) != 0) rows.Add(PermissionEditorMsg.ClearSetUserIdText);
                if ((cleared & 0x400) != 0) rows.Add(PermissionEditorMsg.ClearSetGroupIdText);
            }
            before = after;
        }
        if (plan.NeedsSetIdConsent && (plan.Expected.Mode.Value.GetValueOrDefault() & 0xc00) != 0)
            rows.Add(PermissionEditorMsg.ReviewSetIdText);
        return rows;

        List<LocalizedText> DescribeMode(PermissionSnapshot beforeState, PermissionSnapshot afterState) =>
            original.Model == PermissionModel.DarwinAcl
                ? DescribePermissionDiff(beforeState.Mode.Value!.Value, afterState.Mode.Value!.Value, [], [])
                : DescribePermissionDiff(beforeState, afterState, defaults: false);
    }

    private static List<LocalizedText> DescribePermissionDiff(PermissionSnapshot before, PermissionSnapshot after, bool defaults)
        => DescribePermissionDiff(before.Mode.Value!.Value, after.Mode.Value!.Value,
            defaults ? PosixAccessDraft.DefaultRows(before) : LinuxPermissionAcl.AccessRows(before),
            defaults ? PosixAccessDraft.DefaultRows(after) : LinuxPermissionAcl.AccessRows(after));

    private static List<LocalizedText> DescribePermissionDiff(ushort oldMode, ushort newMode,
        ImmutableArray<PosixAclEntry> oldRows, ImmutableArray<PosixAclEntry> newRows)
    {
        var lines = new List<LocalizedText>();
        if (oldMode != newMode)
            lines.Add(PermissionEditorMsg.ModeChangeText(UnixPermissions.Octal((UnixFileMode)oldMode), UnixPermissions.Octal((UnixFileMode)newMode)));
        byte oldMask = PosixAccessDraft.Mask(oldRows), newMask = PosixAccessDraft.Mask(newRows);
        var previous = oldRows.ToDictionary(row => (row.Tag, row.Principal));
        foreach (var row in newRows)
        {
            var label = EntryLabel(row);
            var updated = EntryRights(row, newMask);
            if (!previous.Remove((row.Tag, row.Principal), out var prior)) lines.Add(Fmt.Parts(PermissionEditorMsg.AddEntryForText(label), updated));
            else if (row.Rights != prior.Rights || PosixAccessDraft.EffectiveRights(row, newMask) != PosixAccessDraft.EffectiveRights(prior, oldMask))
                lines.Add(Fmt.Parts(label, Fmt.Route(EntryRights(prior, oldMask), updated)));
        }
        foreach (var row in previous.Values)
            lines.Add(Fmt.Parts(PermissionEditorMsg.RemoveEntryOfText(EntryLabel(row)), EntryRights(row, oldMask)));
        return lines;
    }
}
