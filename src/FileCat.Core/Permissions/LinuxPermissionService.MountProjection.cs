using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Network;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Permissions;

internal sealed partial class LinuxPermissionService
{
    internal static PermissionMountObservation? ObserveMountProjection(string fileSystem, string source, string root, string options)
    {
        string[] settings = options.Split(',');
        switch (fileSystem)
        {
            case "vfat":
            case "msdos":
            case "exfat":
                return new(PermissionMountPresentation.Synthetic, PublicMountSource(source), root, null, null, false,
                    PermissionsMsg.ThisFormatPresentsMountDerivedIDsText);
            case "cifs":
            case "smb3":
                return new(PermissionMountPresentation.Translated,
                    source.StartsWith("//", StringComparison.Ordinal) ? PublicMountSource(source) : null, root,
                    LocalizedText.Of(MessageArg.Code(MountProtocol(settings, "SMB"))),
                    settings.Contains("noperm") ? PermissionsMsg.CifsClientSkipsItsUnixPermissionText
                    : PermissionsMsg.CifsClientServerCanEachEnforceText, true,
                    PermissionsMsg.FileCatHasNoVerifiedServerAclWriterText);
            case "nfs":
            case "nfs4":
                return ObserveNfsMount(fileSystem, source, root, settings);
            case "zfs":
                return ObserveZfsMount(source, root, settings);
            case "fuse.gvfsd-fuse":
            case "fuse.sshfs":
                return new(PermissionMountPresentation.Translated, null, root, null,
                    PermissionsMsg.UserspaceMountPresentsTheseFieldsMountedText, true,
                    PermissionsMsg.FileCatHasNoVerifiedServerAclText);
            default:
                return IsFuseMount(fileSystem) ? new(PermissionMountPresentation.Unidentified, null, root, null,
                    PermissionsMsg.UserspaceFilesystemDeterminesWhichPermissionText, false,
                    PermissionsMsg.MountedFilesystemsPermissionModelCouldNotText) : null;
        }
    }

    private static bool IsFuseMount(string type) => type is "fuse" or "fuseblk" ||
        type.StartsWith("fuse.", StringComparison.Ordinal) || type.StartsWith("fuseblk.", StringComparison.Ordinal);

    private static string? PublicMountSource(string source) =>
        source is { Length: > 0 and <= 4096 } && source.IndexOfAny(['@', '?', '#']) < 0 && !source.Any(char.IsControl)
            ? source : null;

    private static PermissionMountObservation ObserveZfsMount(string source, string root, string[] settings)
    {
        bool posix = settings.Contains("posixacl");
        bool disabled = settings.Contains("noacl");
        var policy = (posix, disabled) switch
        {
            (true, false) => PermissionsMsg.KernelReportsPosixACLsThisZfsText,
            (false, true) => PermissionsMsg.KernelReportsACLsDisabledThisZfsText,
            _ => PermissionsMsg.KernelDidNotEstablishEffectiveAclText
        };
        return new(posix != disabled ? PermissionMountPresentation.Native : PermissionMountPresentation.Unidentified,
            PublicMountSource(source), root, null, Fmt.Sentences(policy, PermissionsMsg.DatasetModeInheritancePoliciesUnverifiedText),
            false, PermissionsMsg.FileCatHasNoVerifiedPermissionEditorText);
    }

    private static PermissionMountObservation ObserveNfsMount(string fileSystem, string source, string root, string[] settings)
    {
        string protocol = MountProtocol(settings, "NFS");
        bool versionFour = fileSystem == "nfs4" || protocol == "NFS 4" || protocol.StartsWith("NFS 4.", StringComparison.Ordinal);
        string? security = settings.FirstOrDefault(option => option.StartsWith("sec=", StringComparison.Ordinal));
        var credentials = security switch
        {
            "sec=sys" => PermissionsMsg.ClientUsesAuthsysNumericalUserGroupText,
            "sec=krb5" => PermissionsMsg.ClientUsesKerberosAuthenticationText,
            "sec=krb5i" => PermissionsMsg.ClientUsesKerberosAuthenticationIntegrityText,
            "sec=krb5p" => PermissionsMsg.ClientUsesKerberosAuthenticationPrivacyText,
            "sec=none" => PermissionsMsg.MountReportsUnauthenticatedRpcRequestsText,
            _ => PermissionsMsg.RpcSecurityFlavorUnverifiedText
        };
        return new(PermissionMountPresentation.Translated, source.Contains(":/", StringComparison.Ordinal) ? PublicMountSource(source) : null,
            root, LocalizedText.Of(MessageArg.Code(protocol)),
            Fmt.Sentences(credentials, PermissionsMsg.ServersExportPolicyIdentityMappingGovernText), true,
            versionFour ? PermissionsMsg.FullNFSv4AclInspectionEditingRequireText
                : PermissionsMsg.FileCatHasNoVerifiedAclWriterText);
    }

    [return: Technical]
    private static string MountProtocol(string[] settings, [Technical] string protocol)
    {
        string? version = settings.FirstOrDefault(option => option.StartsWith("vers=", StringComparison.Ordinal));
        return version is { Length: >= 6 and <= 10 } && version[5..].Split('.').All(
            component => component.Length > 0 && component.All(char.IsAsciiDigit)) ? $"{protocol} {version[5..]}" : protocol;
    }

    internal static PermissionMountObservation ProjectionForPath(PermissionMountObservation observation, string fileSystem,
        string mountedAt, string path)
    {
        if (fileSystem != "fuse.gvfsd-fuse") return observation;
        string prefix = mountedAt.EndsWith('/') ? mountedAt : mountedAt + "/";
        string relative = observation.Root != "/" ? observation.Root.TrimStart('/') :
            path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : "";
        string component = relative.Split('/', 2)[0];
        if (SmbTools.ParseGvfsName(component) is not { } share ||
            share.Server.Length == 0 || share.Share.Length == 0 ||
            share.Server.IndexOfAny(['/', '\\']) >= 0 || share.Share.IndexOfAny(['/', '\\']) >= 0 ||
            PublicMountSource($"//{share.Server}/{share.Share}") is not { } source)
            return observation;
        // Several account-specific shares can sit under the same GVfs FUSE mount and display the same server and share.
        return observation with
        {
            Source = source, Protocol = PermissionsMsg.SmbViaGvfsText,
            ConnectionKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(component)))
        };
    }

    private static unsafe ulong ReadProjectedMountInstance(SafeFileHandle file, Stamp expected)
    {
        const uint fields = Type | Inode | UniqueMountId;
        byte* data = stackalloc byte[256];
        new Span<byte>(data, 256).Clear();
        if (Statx(file, "", AtEmptyPath | AtStatxDontSync, fields, data) != 0)
            throw Failure(PermissionStep.ReadProjectedMountIdentity, Marshal.GetLastPInvokeError());
        ulong mount = *(ulong*)(data + 144);
        if ((*(uint*)data & fields) != fields || mount == 0)
            throw new ReadFailure(PermissionReadStatus.Incomplete, PermissionsMsg.StatxDidNotEstablishUniqueMountText);
        ulong device = ((ulong)*(uint*)(data + 136) << 32) | *(uint*)(data + 140);
        if (device != expected.Device || *(ulong*)(data + 32) != expected.Inode || (*(ushort*)(data + 28) & 0xf000) != expected.FileKind)
            throw new ReadFailure(PermissionReadStatus.Stale, PermissionsMsg.ProjectedObjectsIdentityChangedWhileReadingText);
        return mount;
    }

    [return: Technical]
    private static string MountSource(bool serverProjection) => serverProjection
        ? "Linux mountinfo and held statx (client cache allowed)" : "Linux mountinfo and held statx";

    private static PermissionSnapshot ReadProjectedMount(PermissionSubject subject, PermissionBinding binding, Stamp stamp,
        PermissionMountObservation observation, PermissionSections sections)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string authoritySource = MountSource(observation.IsServerProjection);
        subject = subject with { LastMountObservation = now };
        var snapshot = PermissionSnapshots.Create(subject, PermissionModel.Projected, binding, sections, now, authoritySource,
            missingReason: PermissionsMsg.ThisMountDoesNotExposeVerifiedText) with
        {
            Mount = observation
        };
        if ((sections & PermissionSections.Owner) != 0)
            snapshot = snapshot with { Owner = Principal(stamp, Uid, stamp.User, PrincipalKind.UnixUser, subject.Authority.Id, now, authoritySource) };
        if ((sections & PermissionSections.Group) != 0)
            snapshot = snapshot with { Group = Principal(stamp, Gid, stamp.Group, PrincipalKind.UnixGroup, subject.Authority.Id, now, authoritySource) };
        if ((sections & PermissionSections.Mode) != 0)
            snapshot = snapshot with { Mode = (stamp.Valid & Mode) != 0
                ? new(PermissionReadStatus.Present, authoritySource, now, (ushort)(stamp.Mode & 0xfff))
                : new(PermissionReadStatus.Incomplete, authoritySource, now, Reason: PermissionsMsg.StatxDidNotReturnPermissionBitsText) };
        return snapshot;
    }
}
