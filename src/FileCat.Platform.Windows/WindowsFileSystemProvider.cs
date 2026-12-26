using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using static FileCat.Platform.Windows.Native.NativeMethods;

namespace FileCat.Platform.Windows;

/// <summary>
/// Windows file-system provider: device keys per volume or SMB server (queues and hang isolation, §6.3)
/// and Recycle Bin availability per location (none on UNC shares and most removable media, §5.3).
/// </summary>
public sealed partial class WindowsFileSystemProvider : LocalFileSystemProvider
{
    [return: Technical]
    public override string GetDeviceKey(Location location)
    {
        var path = location.Path;
        if (PathUtil.IsUncPath(path)) return PathUtil.GetDeviceKey(path);
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return "local";
        // Mapped network drives share the server's queue; local drives get their own.
        if (root.Length >= 2 && root[1] == ':' && GetDriveType(root) == DRIVE_REMOTE && WindowsNetwork.GetRemoteName(root[..2]) is { } unc)
            return PathUtil.GetDeviceKey(unc);
        return root.TrimEnd('\\').ToUpperInvariant();
    }

    protected override bool CanRecycle(Location location) => WindowsFileOperations.RecycleBinExists(location.Path);
}

/// <summary>Drive list with Windows drive types and mapped-drive remote names.</summary>
public sealed class WindowsComputerProvider : ComputerProvider
{
    protected override DriveTag QueryDrive(string root)
    {
        var tag = base.QueryDrive(root);
        uint type = GetDriveType(root);
        var kind = type switch
        {
            DRIVE_REMOVABLE => DriveKind.Removable,
            DRIVE_FIXED => DriveKind.Fixed,
            DRIVE_REMOTE => DriveKind.Network,
            DRIVE_CDROM => DriveKind.CDRom,
            DRIVE_RAMDISK => DriveKind.Ram,
            _ => tag.Kind,
        };
        string? remote = type == DRIVE_REMOTE ? WindowsNetwork.GetRemoteName(root.TrimEnd('\\')) : null;
        return tag with { Kind = kind, RemoteName = remote, Label = tag.Label ?? remote };
    }
}
