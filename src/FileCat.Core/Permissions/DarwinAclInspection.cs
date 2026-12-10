using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Permissions;

/// <summary>Read the selected macOS object's extended ACL against the identity shown in Properties.</summary>
public static class DarwinAclInspection
{
    public static PermissionSnapshot Capture(ItemRef source, FileIdentity expectedObject, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Darwin ACL inspection requires macOS.");
        string path = source.FileSystemPath ?? throw new NotSupportedException("Select a local file or folder.");
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw new NotSupportedException("Select a regular local file or folder; a symbolic link is not an ACL target.");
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
