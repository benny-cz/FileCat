using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>One statx observation, including the Btrfs subvolume that owns an inode.</summary>
internal readonly record struct LinuxBtrfsBinding(ulong Device, ulong Inode, ulong MountId, ulong SubvolumeId);

public static unsafe partial class UnixFiles
{
    private const uint StatxSubvolume = 0x8000;
    private const uint StatxMount = 0x1000;

    internal static LinuxBtrfsBinding? BtrfsBinding(string path)
    {
        if (!OperatingSystem.IsLinux() || PathUtil.HasAmbiguousUnixName(path)) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        return Statx(AtFdCwd, path, AtSymlinkNoFollow, StatxWanted | StatxMount | StatxSubvolume, buffer) == 0
            ? BtrfsBindingFromStatx(buffer) : null;
    }

    internal static LinuxBtrfsBinding? BtrfsBinding(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsLinux()) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool retained = false;
        try
        {
            handle.DangerousAddRef(ref retained);
            int fd = checked((int)handle.DangerousGetHandle());
            return Statx(fd, string.Empty, AtEmptyPath | AtSymlinkNoFollow,
                StatxWanted | StatxMount | StatxSubvolume, buffer) == 0
                ? BtrfsBindingFromStatx(buffer) : null;
        }
        finally { if (retained) handle.DangerousRelease(); }
    }

    internal static LinuxBtrfsBinding? BtrfsBindingChild(SafeFileHandle parent, string leaf)
    {
        if (!OperatingSystem.IsLinux() || PathUtil.HasAmbiguousUnixName(leaf) ||
            leaf.Length == 0 || leaf is "." or ".." || leaf.Contains('/')) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool retained = false;
        try
        {
            parent.DangerousAddRef(ref retained);
            int fd = checked((int)parent.DangerousGetHandle());
            return Statx(fd, leaf, AtSymlinkNoFollow,
                StatxWanted | StatxMount | StatxSubvolume, buffer) == 0
                ? BtrfsBindingFromStatx(buffer) : null;
        }
        finally { if (retained) parent.DangerousRelease(); }
    }

    private static LinuxBtrfsBinding? BtrfsBindingFromStatx(byte* buffer)
    {
        const uint required = StatxIno | StatxMount | StatxSubvolume;
        if ((*(uint*)buffer & required) != required) return null;
        ulong mount = *(ulong*)(buffer + 144);
        ulong subvolume = *(ulong*)(buffer + 160);
        ulong inode = *(ulong*)(buffer + 32);
        if (mount == 0 || subvolume == 0 || inode == 0) return null;
        ulong device = ((ulong)*(uint*)(buffer + 136) << 32) | *(uint*)(buffer + 140);
        return new LinuxBtrfsBinding(device, inode, mount, subvolume);
    }
}
