using System.Runtime.InteropServices;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Local storage admitted for the installed terminal's private state and held copy cleanup.</summary>
internal static unsafe partial class LinuxGuardedStateVolume
{
    internal static bool Matches(string path, SafeFileHandle held) =>
        JournalRecovery.IsLocalExt4(path, held) || IsLocalBtrfs(path, held);

    private static bool IsLocalBtrfs(string path, SafeFileHandle held)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            var first = UnixFiles.BtrfsBinding(held);
            if (first is null || UnixFiles.BtrfsBinding(path) != first) return false;
            bool retained = false;
            try
            {
                held.DangerousAddRef(ref retained);
                byte* stat = stackalloc byte[256];
                new Span<byte>(stat, 256).Clear();
                if (FStatFs(checked((int)held.DangerousGetHandle()), stat) != 0 ||
                    *(ulong*)stat != 0x9123683e /* BTRFS_SUPER_MAGIC */ ||
                    (*(ulong*)(stat + 80) & 1) != 0 /* ST_RDONLY */)
                    return false;
            }
            finally { if (retained) held.DangerousRelease(); }
            if (UnixArchiveVolume.LinuxFileSystem(UnixArchiveVolume.ReadMountInfo(), first.Value.MountId) != "btrfs")
                return false;
            return UnixFiles.BtrfsBinding(held) == first && UnixFiles.BtrfsBinding(path) == first;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            ArchiveWriteException or OverflowException or ObjectDisposedException)
        { return false; }
    }

    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int FStatFs(int fd, byte* stat);
}
