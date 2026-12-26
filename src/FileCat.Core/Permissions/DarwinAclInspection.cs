using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Permissions;

/// <summary>Read the selected macOS object's extended ACL against the identity shown in Properties.</summary>
public static class DarwinAclInspection
{
    public static PermissionSnapshot Capture(ItemRef source, FileIdentity expectedObject, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsMacOS()) throw Fault.New<PlatformNotSupportedException>(PermissionsMsg.DarwinAclInspectionRequiresMacOSText);
        string path = source.FileSystemPath ?? throw Fault.New<NotSupportedException>(PermissionsMsg.SelectLocalFileFolderText);
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectRegularLocalFileFolderSymbolicText);
        var subject = new PermissionSubject(source.Parent, path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0),
            source.Kind == EntryKind.File ? PermissionObjectKind.File : PermissionObjectKind.Directory,
            PermissionLinkPolicy.NoFollow, ExpectedObject: expectedObject);
        using var inspection = new DarwinPermissionService().Inspect(subject,
            PermissionSections.Owner | PermissionSections.Group | PermissionSections.Mode |
            PermissionSections.Access | PermissionSections.Flags, cancellation);
        return inspection.Snapshot;
    }
}
