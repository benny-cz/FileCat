using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

public static unsafe partial class UnixFiles
{
    /// <summary>One fixed leaf relative to a held directory, without following the leaf's link.</summary>
    internal static UnixStat? StatChild(SafeFileHandle parent, [Technical] string leaf)
    {
        if (string.IsNullOrEmpty(leaf) || leaf is "." or ".." || leaf.Contains('/') || leaf.Contains('\0')) throw Fault.New<ArgumentException>(FileSystemMsg.SingleUnixLeafRequiredText);
        byte* buffer = stackalloc byte[256]; bool added = false;
        try
        {
            parent.DangerousAddRef(ref added); int fd = checked((int)parent.DangerousGetHandle());
            if (OperatingSystem.IsLinux()) return Statx(fd, leaf, AtSymlinkNoFollow, StatxWanted, buffer) == 0 ? FromStatx(buffer) : null;
            if (OperatingSystem.IsMacOS())
                return (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? MacFstatAt(fd, leaf, buffer, 0x20) : MacFstatAtInode64(fd, leaf, buffer, 0x20)) == 0 ? FromMacStat(buffer) : null;
            return null;
        }
        finally { if (added) parent.DangerousRelease(); }
    }

    /// <summary>The Linux mount instance of one leaf relative to its held parent, without following a link.</summary>
    internal static ulong? LinuxMountIdChild(SafeFileHandle parent, string leaf)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(leaf) || leaf is "." or ".." ||
            leaf.Contains('/') || leaf.Contains('\0')) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool added = false;
        try
        {
            parent.DangerousAddRef(ref added);
            int fd = checked((int)parent.DangerousGetHandle());
            return Statx(fd, leaf, AtSymlinkNoFollow, 0x1000, buffer) == 0 &&
                (*(uint*)buffer & 0x1000) != 0 && *(ulong*)(buffer + 144) != 0
                ? *(ulong*)(buffer + 144) : null;
        }
        finally { if (added) parent.DangerousRelease(); }
    }
    [LibraryImport("libc", EntryPoint = "fstatat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacFstatAt(int parent, string leaf, byte* buffer, int flags);
    [LibraryImport("libc", EntryPoint = "fstatat$INODE64", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacFstatAtInode64(int parent, string leaf, byte* buffer, int flags);
}
