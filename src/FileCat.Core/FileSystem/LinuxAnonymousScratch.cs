using System.Runtime.InteropServices;
using FileCat.Core.Jobs;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Open a private unnamed scratch inode for bounded, in-session evidence. Closing it is its cleanup.</summary>
public static partial class LinuxAnonymousScratch
{
    public static SafeFileHandle Open(string directory)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(directory) || directory != Path.GetFullPath(directory))
            throw new IOException("The scratch directory must be absolute and normalized.");
        PathUtil.RefuseAmbiguousUnixName(directory);
        using var parent = LinuxCopyArtifact.OpenAbsoluteDirectory(directory);
        var held = UnixFiles.Stat(parent);
        var named = UnixFiles.Stat(directory);
        ulong? mount = UnixFiles.LinuxMountId(parent);
        if (held is not { IsDirectory: true, IsLink: false } facts ||
            facts.Owner != UnixPermissions.CurrentUserId || (facts.Mode & 0x3f) != 0 ||
            (facts.Mode & 0x1c0) != 0x1c0 || named?.Identity != facts.Identity ||
            mount is null || UnixFiles.LinuxMountId(directory) != mount ||
            !LinuxGuardedStateVolume.Matches(directory, parent))
            throw new IOException("The source-evidence scratch is not a stable private Linux ext4 or Btrfs directory.");
        int flags = 0x400000 /* __O_TMPFILE */ | LinuxOpenFlags.Current.Directory |
            2 /* O_RDWR */ | LinuxOpenFlags.CloseOnExec;
        int fd = OpenAt(checked((int)parent.DangerousGetHandle()), ".", flags, 0x180 /* 0600 */);
        if (fd < 0) throw new IOException("This scratch directory cannot hold unnamed source evidence.", Marshal.GetLastPInvokeError());
        var file = new SafeFileHandle((nint)fd, ownsHandle: true);
        try
        {
            if (UnixFiles.Stat(file) is not { IsRegular: true, LinkCount: 0 } created ||
                created.Owner != facts.Owner || UnixFiles.LinuxMountId(file) != mount ||
                UnixFiles.BtrfsBinding(parent) is { } parentBinding &&
                (UnixFiles.BtrfsBinding(file) is not { } fileBinding ||
                 fileBinding.MountId != parentBinding.MountId ||
                 fileBinding.SubvolumeId != parentBinding.SubvolumeId ||
                 fileBinding.Device != parentBinding.Device))
                throw new IOException("The unnamed source-evidence file could not be identified.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
}
