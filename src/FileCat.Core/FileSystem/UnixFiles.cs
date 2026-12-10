using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>What <c>stat</c> says about a file on Linux or macOS, links not followed.</summary>
public readonly record struct UnixStat(ulong Device, ulong Inode, bool IsLink, bool IsDirectory, long Size,
    long ChangeSeconds, long ChangeNanoseconds, bool HasChangeTime, bool IsRegular)
{
    /// <summary>The identity as the hex editor and its journal record it (the inode in the first 8 of 16 bytes).</summary>
    public FileIdentity Identity => new(Device, Inode.ToString("X16") + new string('0', 16));

    /// <summary>The owner's user ID.</summary>
    public uint Owner { get; init; }

    /// <summary>The permission bits (the low 12 bits of the mode: set-ID, sticky, and read, write and execute).</summary>
    public uint Mode { get; init; }

    /// <summary>The file type bits of the mode (S_IFMT): 0x1000 FIFO, 0x2000 character device, 0x4000 directory,
    /// 0x6000 block device, 0x8000 regular file, 0xA000 symbolic link, 0xC000 socket.</summary>
    public uint FileType { get; init; }

    /// <summary>The owning group's ID.</summary>
    public uint Group { get; init; }

    /// <summary>The kernel-reported hard-link count (zero can describe an open anonymous file).</summary>
    public uint LinkCount { get; init; }
}

/// <summary>
/// File facts Linux and macOS give only through their C libraries (P9): identity (device and inode), whether a path is a
/// link, a full flush to the medium, and which mount holds a path. The structure layouts are fixed per platform:
/// statx on Linux (one layout for every architecture), and the 64-bit-inode struct stat on macOS.
/// </summary>
public static unsafe partial class UnixFiles
{
    private const int AtFdCwd = -100, AtSymlinkNoFollow = 0x100, AtEmptyPath = 0x1000;
    private const uint StatxType = 0x1, StatxMode = 0x2, StatxNlink = 0x4, StatxUid = 0x8, StatxCtime = 0x80, StatxIno = 0x100, StatxSize = 0x200;
    private const uint StatxGid = 0x10;
    private const uint StatxWanted = StatxType | StatxMode | StatxNlink | StatxUid | StatxGid | StatxCtime | StatxIno | StatxSize;
    private const int TypeMask = 0xF000, TypeLink = 0xA000, TypeDirectory = 0x4000, TypeRegular = 0x8000;

    /// <summary>
    /// The path's own entry (a link is reported as a link), or with <paramref name="followLinks"/> what a link at its end
    /// leads to; null when it does not exist or cannot be read. Links on the way to the last part are always followed.
    /// </summary>
    public static UnixStat? Stat(string path, bool followLinks = false)
    {
        if (OperatingSystem.IsWindows() || PathUtil.HasAmbiguousUnixName(path)) return null;
        byte* buffer = stackalloc byte[256];
        try
        {
            if (OperatingSystem.IsLinux())
                return Statx(AtFdCwd, path, followLinks ? 0 : AtSymlinkNoFollow, StatxWanted, buffer) == 0 ? FromStatx(buffer) : null;
            if (OperatingSystem.IsMacOS())
            {
                bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
                int result = followLinks
                    ? arm ? MacStat(path, buffer) : MacStatInode64(path, buffer)
                    : arm ? MacLstat(path, buffer) : MacLstatInode64(path, buffer);
                return result == 0 ? FromMacStat(buffer) : null;
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }
        return null;
    }

    /// <summary>The full path with every link resolved (realpath), or null when it does not exist or cannot be read.</summary>
    public static string? RealPath(string path) => RealPath(path, out _);

    internal static string? RealPath(string path, out int error)
    {
        error = 0;
        if (OperatingSystem.IsWindows() || PathUtil.HasAmbiguousUnixName(path)) return null;
        // PATH_MAX is 4096 on Linux and 1024 on macOS, the terminating zero included.
        byte* buffer = stackalloc byte[4096 + 1];
        try
        {
            if (RealPathNative(path, buffer) is null)
            {
                error = Marshal.GetLastPInvokeError();
                return null;
            }
            string? resolved = Marshal.PtrToStringUTF8((nint)buffer);
            return resolved is not null && !PathUtil.HasAmbiguousUnixName(resolved) ? resolved : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The file an open handle refers to, or null when the system cannot say.</summary>
    public static UnixStat? Stat(SafeFileHandle handle) => StatHandle(handle);

    /// <summary>The Linux mount instance reported by statx, independent of the device and inode.</summary>
    public static ulong? LinuxMountId(string path)
    {
        if (!OperatingSystem.IsLinux() || PathUtil.HasAmbiguousUnixName(path)) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        return Statx(AtFdCwd, path, AtSymlinkNoFollow, 0x1000, buffer) == 0 &&
            (*(uint*)buffer & 0x1000) != 0 && *(ulong*)(buffer + 144) != 0
            ? *(ulong*)(buffer + 144) : null;
    }

    /// <summary>The Linux mount instance containing an already opened object.</summary>
    internal static ulong? LinuxMountId(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsLinux()) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int fd = checked((int)handle.DangerousGetHandle());
            return Statx(fd, string.Empty, AtEmptyPath | AtSymlinkNoFollow, 0x1000, buffer) == 0 &&
                (*(uint*)buffer & 0x1000) != 0 && *(ulong*)(buffer + 144) != 0
                ? *(ulong*)(buffer + 144) : null;
        }
        finally { if (added) handle.DangerousRelease(); }
    }

    /// <summary>A Linux file's creation timestamp from statx, bound to the opened inode. This is stable while
    /// copy contents and metadata change. Missing birth time is never inferred from ctime or mtime.</summary>
    internal static string? LinuxBirthStamp(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsLinux()) return null;
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int fd = checked((int)handle.DangerousGetHandle());
            // struct statx: stx_btime begins at byte 80; the mask reports whether it is actually available.
            if (Statx(fd, string.Empty, AtEmptyPath | AtSymlinkNoFollow, 0x800, buffer) != 0 ||
                (*(uint*)buffer & 0x800) == 0) return null;
            long seconds = *(long*)(buffer + 80);
            uint nanoseconds = *(uint*)(buffer + 88);
            return seconds > 0 && nanoseconds < 1_000_000_000
                ? $"{seconds:X16}{nanoseconds:X8}" : null;
        }
        finally { if (added) handle.DangerousRelease(); }
    }

    internal static UnixStat? StatHandle(SafeHandle handle)
    {
        if (OperatingSystem.IsWindows()) return null;
        byte* buffer = stackalloc byte[256];
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            int fd = (int)handle.DangerousGetHandle();
            if (OperatingSystem.IsLinux())
                return Statx(fd, string.Empty, AtEmptyPath | AtSymlinkNoFollow, StatxWanted, buffer) == 0 ? FromStatx(buffer) : null;
            if (OperatingSystem.IsMacOS())
                return (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? MacFstat(fd, buffer) : MacFstatInode64(fd, buffer)) == 0
                    ? FromMacStat(buffer) : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
        return null;
    }

    /// <summary>Open a regular Unix file without waiting on a FIFO or device. The type check uses the opened descriptor.</summary>
    public static SafeFileHandle OpenRegularFileForRead(string path, bool noFollow = false)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        PathUtil.RefuseAmbiguousUnixName(path);
        int flags = OperatingSystem.IsMacOS() ? 4 | 16777216 : 2048 | 524288; // O_RDONLY(0) | O_NONBLOCK | O_CLOEXEC
        if (noFollow) flags |= OperatingSystem.IsMacOS() ? 0x100 : LinuxOpenFlags.Current.NoFollow;
        int fd = OpenReadOnly(path, flags);
        if (fd < 0)
        {
            // Say why (the third review: "could not be opened" alone): no permission, gone, or a link not followed.
            int errno = Marshal.GetLastPInvokeError();
            string why = errno switch
            {
                1 or 13 => "permission denied",
                2 => "it no longer exists",
                40 or 62 when noFollow => "it is a link, which is not followed",
                _ => "error " + errno.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            throw new IOException("The input file could not be opened: " + why + ".", errno);
        }
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            if (Stat(handle) is { IsRegular: true }) return handle;
            throw new IOException("The input is not a regular file.");
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // struct statx: u32 returned mask at 0, u16 mode at 28, u64 ino at 32, u64 size at 40, ctime seconds/nanoseconds at 96/104,
    // u32 dev_major at 136, u32 dev_minor at 140.
    private static UnixStat FromStatx(byte* b)
    {
        int type = *(ushort*)(b + 28) & TypeMask;
        ulong device = ((ulong)*(uint*)(b + 136) << 32) | *(uint*)(b + 140);
        return new UnixStat(device, *(ulong*)(b + 32), type == TypeLink, type == TypeDirectory,
            (long)*(ulong*)(b + 40), *(long*)(b + 96), *(uint*)(b + 104), (*(uint*)b & StatxCtime) != 0,
            type == TypeRegular)
        {
            Owner = *(uint*)(b + 20), Group = *(uint*)(b + 24), Mode = (uint)(*(ushort*)(b + 28) & 0xFFF),
            FileType = (uint)type, LinkCount = *(uint*)(b + 16),
        };
    }

    // struct stat (64-bit inodes): i32 dev at 0, u16 mode at 4, u64 ino at 8, u32 uid at 16, ctimespec at 64, i64 size at 96.
    private static UnixStat FromMacStat(byte* b)
    {
        int type = *(ushort*)(b + 4) & TypeMask;
        return new UnixStat((uint)*(int*)b, *(ulong*)(b + 8), type == TypeLink, type == TypeDirectory,
            *(long*)(b + 96), *(long*)(b + 64), *(long*)(b + 72), true, type == TypeRegular)
        {
            Owner = *(uint*)(b + 16), Group = *(uint*)(b + 20), Mode = (uint)(*(ushort*)(b + 4) & 0xFFF),
            FileType = (uint)type, LinkCount = *(ushort*)(b + 6),
        };
    }

    /// <summary>
    /// Writes a file's data through to the medium: fsync, and on macOS F_FULLFSYNC, since there fsync leaves the data
    /// in the drive's cache.
    /// </summary>
    public static void FullSync(SafeFileHandle handle)
    {
        RandomAccess.FlushToDisk(handle);
        if (!OperatingSystem.IsMacOS()) return;
        const int FullFsync = 51;
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            // A file system without F_FULLFSYNC has had its fsync above.
            _ = Fcntl((int)handle.DangerousGetHandle(), FullFsync);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }

    /// <summary>The mounted file system that holds <paramref name="fullPath"/> (the longest mount point above it).</summary>
    public static DriveInfo? MountOf(string fullPath)
    {
        DriveInfo? best = null;
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                string root = drive.Name.EndsWith('/') ? drive.Name : drive.Name + "/";
                bool holds = drive.Name == "/" || fullPath == drive.Name || fullPath.StartsWith(root, StringComparison.Ordinal);
                if (holds && (best is null || drive.Name.Length > best.Name.Length)) best = drive;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return best;
    }

    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial byte* RealPathNative(string path, byte* resolved);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenReadOnly(string path, int flags);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, byte* buffer);

    [LibraryImport("libc", EntryPoint = "lstat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacLstat(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "stat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacStat(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "stat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacStatInode64(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "lstat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacLstatInode64(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat")]
    private static partial int MacFstat(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64")]
    private static partial int MacFstatInode64(int fd, byte* buffer);

    // fcntl is variadic; F_FULLFSYNC passes no argument, so the fixed two-argument form is the same call.
    [LibraryImport("libc", EntryPoint = "fcntl")]
    private static partial int Fcntl(int fd, int command);
}
