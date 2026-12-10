using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Compare;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>
/// The platform facts of local folders for name equivalence (C-02). Linux: the file system's statfs type, the folder's
/// casefold flag (FS_IOC_GETFLAGS), xfs's ascii-ci feature (XFS_IOC_FSGEOMETRY), and cifs's serverino; macOS: statfs and
/// pathconf(_PC_CASE_SENSITIVE); Windows: the volume's file system and the folder's case-sensitive flag. The lookup is an
/// exact-name open that follows no link and rewrites no name: statx or fstatat with AT_SYMLINK_NOFOLLOW relative to the
/// held folder, or CreateFileW with backup semantics, FILE_FLAG_OPEN_REPARSE_POINT and a \\?\ path, so that Win32
/// neither expands patterns nor strips trailing dots and spaces; never a pattern API such as FindFirstFileW.
/// </summary>
public sealed unsafe partial class LocalFolderNameFacts : IFolderNameFacts
{
    public static LocalFolderNameFacts Instance { get; } = new();

    public FolderFacts Describe(Location folder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (OperatingSystem.IsWindows()) return DescribeWindows(folder.Path);
            if (OperatingSystem.IsLinux()) return DescribeLinux(folder.Path);
            if (OperatingSystem.IsMacOS()) return DescribeMac(folder.Path);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or IOException or UnauthorizedAccessException)
        {
        }
        return new FolderFacts(FolderClass.Unknown) { TypeName = "unknown" };
    }

    public INameLookupSession OpenLookups(Location folder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows()) return new WindowsSession(Extended(folder.Path));
        return new UnixSession(folder.Path);
    }

    public string? RefuseName(string name)
    {
        if (PathUtil.ValidateNewName(name) is { } problem) return problem;
        // A Unix name is written as UTF-8: half a surrogate pair would be written as U+FFFD, which its lookup did not check.
        if (!OperatingSystem.IsWindows() && HasUnpairedSurrogate(name)) return "The name is not valid Unicode, so it cannot be written as it is.";
        return null;
    }

    private static bool HasUnpairedSurrogate(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1])) { i++; continue; }
            if (char.IsSurrogate(name[i])) return true;
        }
        return false;
    }

    // ---- Windows --------------------------------------------------------------------------------------------------

    private const uint ReadAttributes = 0x80, ShareAll = 0x7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const int FileIdInfoClass = 18, ErrorFileNotFound = 2;

    /// <summary>A path Win32 passes on as it is: <c>\\?\C:\…</c> or <c>\\?\UNC\server\share\…</c>.</summary>
    internal static string Extended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return path;
        string full = Path.IsPathFullyQualified(path) ? path.Replace('/', '\\') : Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static FolderFacts DescribeWindows(string folder)
    {
        bool network = PathUtil.IsOnNetwork(folder);
        using var handle = CreateFile(Extended(folder), ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (handle.IsInvalid)
            return new FolderFacts(FolderClass.Unknown) { TypeName = network ? "network" : "unknown", Network = network };
        // CreateFile followed the folder's links: where the opened folder is decides, not how its path reads. A local
        // link can lead to \\server\share, whose lookups a server answers (C2 review).
        network |= OpensOnServer(handle);
        uint serial = 0;
        char* name = stackalloc char[64];
        string? type = GetVolumeInformationByHandle(handle, null, 0, &serial, null, null, name, 64) ? new string(name) : null;
        bool? caseSensitive = WindowsCaseSensitivity.ReadDirectoryFlag(handle, out bool flag) == 0 ? flag : null;
        // No volume answer, no device: "00000000" would be one probe-cache key shared by every such volume.
        string? device = type is null ? null : serial.ToString("X8", CultureInfo.InvariantCulture);
        // A share reports its server's file system: what decides here is that a server answers the lookups. The Windows
        // redirector's file IDs are not known to name the stored file, so they do not count.
        if (network)
            return new FolderFacts(FolderClass.Unknown) { TypeName = "network (" + (type ?? "?") + ")", CaseSensitive = caseSensitive, Network = true };
        var kind = type?.ToUpperInvariant() switch
        {
            "NTFS" or "REFS" => FolderClass.Windows,
            "FAT" or "FAT32" or "VFAT" => FolderClass.Fat,
            "EXFAT" => FolderClass.ExFat,
            _ => FolderClass.Unknown,
        };
        // File IDs count only where the file system is known to give each stored file its own (NTFS, ReFS, FAT, exFAT).
        return new FolderFacts(kind)
        {
            TypeName = type, CaseSensitive = caseSensitive, Device = device, FileIdsCount = kind != FolderClass.Unknown,
            OneCaseRule = kind == FolderClass.Unknown,
        };
    }

    /// <summary>Whether a handle's folder is on a server: its final path is <c>\\?\UNC\…</c> (a share, a mapped drive, or a
    /// local link to either).</summary>
    private static bool OpensOnServer(SafeFileHandle handle)
    {
        uint needed = GetFinalPathNameByHandle(handle, null, 0, 0);
        if (needed == 0) return false;
        var path = new char[needed];
        uint length;
        fixed (char* buffer = path) length = GetFinalPathNameByHandle(handle, buffer, needed, 0);
        return length > 0 && length < needed && path.AsSpan(0, (int)length).StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WindowsSession(string folder) : INameLookupSession
    {
        private readonly string _prefix = folder.TrimEnd('\\') + "\\";

        public NameLookup Lookup(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var handle = CreateFile(_prefix + name, ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                return error == ErrorFileNotFound ? NameLookup.NotFound : NameLookup.Failure(new System.ComponentModel.Win32Exception(error).Message);
            }
            byte* info = stackalloc byte[52];
            if (!GetFileInformationByHandle(handle, info))
                return NameLookup.Failure(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()).Message);
            uint attributes = *(uint*)info;
            long modified = (long)(((ulong)*(uint*)(info + 24) << 32) | *(uint*)(info + 20));
            long size = (long)(((ulong)*(uint*)(info + 32) << 32) | *(uint*)(info + 36));
            string? id = null;
            byte* wide = stackalloc byte[24];
            if (GetFileInformationByHandleEx(handle, FileIdInfoClass, wide, 24))
            {
                var bytes = new ReadOnlySpan<byte>(wide + 8, 16);
                if (bytes.IndexOfAnyExcept((byte)0) >= 0) id = (*(ulong*)wide).ToString("X16", CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(bytes);
            }
            else
            {
                ulong index = ((ulong)*(uint*)(info + 44) << 32) | *(uint*)(info + 48);
                if (index != 0) id = (*(uint*)(info + 28)).ToString("X8", CultureInfo.InvariantCulture) + ":" + index.ToString("X16", CultureInfo.InvariantCulture);
            }
            bool directory = (attributes & 0x10) != 0;
            return new NameLookup(NameLookupOutcome.Found)
            {
                FileId = id,
                IsDirectory = directory,
                IsLink = (attributes & 0x400) != 0,
                Size = directory ? -1 : size,
                ModifiedTicks = modified > 0 ? DateTime.FromFileTimeUtc(modified).Ticks : 0,
            };
        }

        public void Dispose() { }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, byte* information);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, byte* information, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle handle, char* path, uint size, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandle(SafeFileHandle handle, char* label, uint labelSize, uint* serial,
        uint* componentLength, uint* flags, char* fileSystem, uint fileSystemSize);

    // ---- Linux and macOS ------------------------------------------------------------------------------------------

    private const int ErrorNoEntry = 2, ErrorNoIoctl = 25, ErrorInvalid = 22, ErrorNotSupported = 95;
    // AT_NO_AUTOMOUNT: lstat and fstatat imply it, statx does not, and an autofs entry looked up without it is mounted
    // (or a mount is attempted for a name that does not exist), and a mount point reports the mounted root (C2 review).
    private const int LinuxSymlinkNoFollow = 0x100, LinuxNoAutomount = 0x800, LinuxEmptyPath = 0x1000, MacSymlinkNoFollow = 0x20;
    private const uint StatxWanted = 0x1 | 0x2 | 0x40 | 0x100 | 0x200; // type, mode, mtime, ino, size
    private const uint CaseFoldFlag = 0x40000000; // FS_CASEFOLD_FL
    private const nuint GetFlags = 0x80086601; // FS_IOC_GETFLAGS (a long on the 64-bit ABIs)
    private const nuint XfsGeometryV1 = 0x80705864; // XFS_IOC_FSGEOMETRY_V1: struct xfs_fsop_geom_v1, 112 bytes on 64-bit ABIs
    private const uint XfsAsciiCaseInsensitive = 0x1000; // XFS_FSOP_GEOM_FLAGS_DIRV2CI

    /// <summary>Linux statfs magic numbers: the class, whether file IDs count, whether one case rule holds per device.</summary>
    private static (FolderClass Class, string Name, bool Ids, bool Network, bool OneRule) LinuxType(long magic) => (uint)magic switch
    {
        0xEF53 => (FolderClass.Ext, "ext4", true, false, true),
        0xF2F52010 => (FolderClass.F2fs, "f2fs", true, false, true),
        0x01021994 => (FolderClass.Tmpfs, "tmpfs", true, false, true),
        0x9123683E => (FolderClass.Btrfs, "btrfs", true, false, true),
        0x58465342 => (FolderClass.Xfs, "xfs", true, false, true),
        0x4D44 => (FolderClass.Fat, "vfat", true, false, true),
        0x2011BAB0 => (FolderClass.ExFat, "exfat", true, false, true),
        0x6969 => (FolderClass.Unknown, "nfs", true, true, false),
        0xFF534D42 => (FolderClass.Unknown, "cifs", false, true, false),
        0xFE534D42 => (FolderClass.Unknown, "smb2", false, true, false),
        0x517B => (FolderClass.Unknown, "smb", false, true, false),
        0x01021997 => (FolderClass.Unknown, "9p", false, true, false),
        0x65735546 => (FolderClass.Unknown, "fuse", false, true, false),
        0x00C36400 => (FolderClass.Unknown, "ceph", false, true, false),
        0x5346414F => (FolderClass.Unknown, "afs", false, true, false),
        0x73757245 => (FolderClass.Unknown, "coda", false, true, false),
        0x7366746E => (FolderClass.Unknown, "ntfs3", true, false, true),
        0x5346544E => (FolderClass.Unknown, "ntfs", true, false, true),
        0x482B => (FolderClass.Unknown, "hfsplus", true, false, true),
        0x4244 => (FolderClass.Unknown, "hfs", true, false, true),
        0x2FC12FC1 => (FolderClass.Unknown, "zfs", true, false, true),
        0x9660 => (FolderClass.Unknown, "iso9660", true, false, true),
        0x15013346 => (FolderClass.Unknown, "udf", true, false, true),
        0x73717368 => (FolderClass.Unknown, "squashfs", true, false, true),
        0xE0F5E1E2 => (FolderClass.Unknown, "erofs", true, false, true),
        0x3153464A => (FolderClass.Unknown, "jfs", true, false, true),
        0x858458F6 => (FolderClass.Unknown, "ramfs", true, false, true),
        // bcachefs has casefold folders and overlayfs spans file systems: each folder is probed.
        0xCA451A4E => (FolderClass.Unknown, "bcachefs", true, false, false),
        0x794C7630 => (FolderClass.Unknown, "overlay", false, false, false),
        _ => (FolderClass.Unknown, "0x" + ((uint)magic).ToString("X", CultureInfo.InvariantCulture), false, false, false),
    };

    private static FolderFacts DescribeLinux(string folder)
    {
        var (directoryFlag, _) = LinuxOpenFlags.Current;
        int fd = Open(folder, directoryFlag | LinuxOpenFlags.CloseOnExec);
        if (fd < 0) throw new IOException("The folder could not be opened.");
        try
        {
            byte* statfs = stackalloc byte[128];
            if (Fstatfs(fd, statfs) != 0) throw new IOException("The folder's file system could not be read.");
            long magic = *(long*)statfs;
            var (kind, name, ids, network, oneRule) = LinuxType(magic);
            byte* statx = stackalloc byte[256];
            new Span<byte>(statx, 256).Clear();
            string? device = Statx(fd, "", LinuxEmptyPath, StatxWanted, statx) == 0
                ? (*(uint*)(statx + 136)).ToString(CultureInfo.InvariantCulture) + ":" + (*(uint*)(statx + 140)).ToString(CultureInfo.InvariantCulture)
                : null;
            bool? caseFold = null;
            if (kind is FolderClass.Ext or FolderClass.F2fs or FolderClass.Tmpfs)
            {
                ulong flags = 0;
                if (Ioctl(fd, GetFlags, &flags) == 0) caseFold = ((uint)flags & CaseFoldFlag) != 0;
                // tmpfs without FS_IOC_GETFLAGS (before Linux 6.0) has no casefold folders either (those came in 6.13).
                else if (kind == FolderClass.Tmpfs && Marshal.GetLastPInvokeError() is ErrorNoIoctl or ErrorInvalid or ErrorNotSupported) caseFold = false;
            }
            else if (kind == FolderClass.Xfs)
            {
                byte* geometry = stackalloc byte[256];
                new Span<byte>(geometry, 256).Clear();
                if (Ioctl(fd, XfsGeometryV1, geometry) == 0) caseFold = (*(uint*)(geometry + 92) & XfsAsciiCaseInsensitive) != 0;
            }
            // cifs counts file IDs only with the server's own inode numbers (serverino), which its mount options state.
            if (name is "cifs" or "smb2" && device is not null) ids = LinuxMountOption(device, "serverino");
            if (name == "fuse" && device is not null) name = LinuxMountType(device) ?? name;
            return new FolderFacts(kind) { TypeName = name, CaseFold = caseFold, Device = device, FileIdsCount = ids, Network = network, OneCaseRule = oneRule };
        }
        finally { _ = Close(fd); }
    }

    /// <summary>Whether the mount with this device (major:minor) has <paramref name="option"/> among its super options.</summary>
    private static bool LinuxMountOption(string device, string option)
    {
        foreach (var fields in LinuxMounts(device))
        {
            int dash = Array.IndexOf(fields, "-");
            if (dash < 0 || dash + 3 >= fields.Length) continue;
            if (fields[dash + 3].Split(',').Contains(option, StringComparer.Ordinal)) return true;
        }
        return false;
    }

    private static string? LinuxMountType(string device)
    {
        foreach (var fields in LinuxMounts(device))
        {
            int dash = Array.IndexOf(fields, "-");
            if (dash >= 0 && dash + 1 < fields.Length) return fields[dash + 1];
        }
        return null;
    }

    private static IEnumerable<string[]> LinuxMounts(string device)
    {
        string[] lines;
        try { lines = File.ReadAllLines("/proc/self/mountinfo"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            if (fields.Length > 2 && fields[2] == device) yield return fields;
        }
    }

    private static FolderFacts DescribeMac(string folder)
    {
        const int MacDirectory = 0x100000, MacCloseOnExec = 0x1000000, CaseSensitiveName = 11, MountLocal = 0x1000;
        int fd = Open(folder, MacDirectory | MacCloseOnExec);
        if (fd < 0) throw new IOException("The folder could not be opened.");
        try
        {
            bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
            byte* statfs = stackalloc byte[2168];
            if ((arm ? MacFstatfs(fd, statfs) : MacFstatfsInode64(fd, statfs)) != 0) throw new IOException("The folder's file system could not be read.");
            string type = Encoding.UTF8.GetString(new ReadOnlySpan<byte>(statfs + 72, 16)).TrimEnd('\0');
            bool local = (*(uint*)(statfs + 64) & MountLocal) != 0;
            byte* stat = stackalloc byte[144];
            string? device = (arm ? MacFstat(fd, stat) : MacFstatInode64(fd, stat)) == 0
                ? (*(int*)stat).ToString(CultureInfo.InvariantCulture) : null;
            long sensitive = Fpathconf(fd, CaseSensitiveName);
            bool? caseSensitive = sensitive switch { 1 => true, 0 => false, _ => null };
            var kind = type switch
            {
                "apfs" => FolderClass.Apfs,
                "hfs" => FolderClass.Hfs,
                "msdos" => FolderClass.Fat,
                "exfat" => FolderClass.ExFat,
                _ => FolderClass.Unknown,
            };
            bool network = !local || type is "smbfs" or "nfs" or "afpfs" or "webdav" or "ftp" || type.Contains("fuse", StringComparison.Ordinal);
            // macOS's smbfs is not known to report the server's own file numbers: its IDs do not count.
            bool ids = kind != FolderClass.Unknown || type == "nfs" || !network;
            return new FolderFacts(kind)
            {
                TypeName = type, CaseSensitive = caseSensitive, Device = device, FileIdsCount = ids, Network = network,
                OneCaseRule = !network && kind == FolderClass.Unknown,
            };
        }
        finally { _ = Close(fd); }
    }

    private sealed class UnixSession : INameLookupSession
    {
        private readonly int _fd;

        public UnixSession(string folder)
        {
            int flags = OperatingSystem.IsMacOS() ? 0x100000 | 0x1000000 : LinuxOpenFlags.Current.Directory | LinuxOpenFlags.CloseOnExec;
            _fd = Open(folder, flags);
            if (_fd < 0) throw new IOException("The folder could not be opened for lookups.");
        }

        public NameLookup Lookup(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (name.Length == 0 || name.Contains('/') || name.Contains('\0') || name is "." or "..")
                return NameLookup.Failure("Not a single name.");
            if (OperatingSystem.IsLinux())
            {
                byte* buffer = stackalloc byte[256];
                new Span<byte>(buffer, 256).Clear();
                if (Statx(_fd, name, LinuxSymlinkNoFollow | LinuxNoAutomount, StatxWanted, buffer) != 0) return Failed(Marshal.GetLastPInvokeError());
                int type = *(ushort*)(buffer + 28) & 0xF000;
                ulong inode = *(ulong*)(buffer + 32);
                string device = (*(uint*)(buffer + 136)).ToString(CultureInfo.InvariantCulture) + ":" + (*(uint*)(buffer + 140)).ToString(CultureInfo.InvariantCulture);
                return Found(type, inode, device, (long)*(ulong*)(buffer + 40), *(long*)(buffer + 112), *(uint*)(buffer + 120));
            }
            byte* stat = stackalloc byte[144];
            bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
            if ((arm ? MacFstatAt(_fd, name, stat, MacSymlinkNoFollow) : MacFstatAtInode64(_fd, name, stat, MacSymlinkNoFollow)) != 0)
                return Failed(Marshal.GetLastPInvokeError());
            return Found(*(ushort*)(stat + 4) & 0xF000, *(ulong*)(stat + 8), (*(int*)stat).ToString(CultureInfo.InvariantCulture),
                *(long*)(stat + 96), *(long*)(stat + 48), *(long*)(stat + 56));
        }

        private static NameLookup Failed(int error) => error == ErrorNoEntry ? NameLookup.NotFound
            : NameLookup.Failure(new System.ComponentModel.Win32Exception(error).Message);

        private static NameLookup Found(int type, ulong inode, string device, long size, long seconds, long nanoseconds)
        {
            bool directory = type == 0x4000;
            long ticks = seconds > 0 || nanoseconds > 0 ? DateTime.UnixEpoch.Ticks + seconds * TimeSpan.TicksPerSecond + nanoseconds / 100 : 0;
            return new NameLookup(NameLookupOutcome.Found)
            {
                FileId = inode == 0 ? null : device + ":" + inode.ToString(CultureInfo.InvariantCulture),
                IsDirectory = directory,
                IsLink = type == 0xA000,
                Size = directory ? -1 : size,
                ModifiedTicks = ticks,
            };
        }

        public void Dispose() => _ = Close(_fd);
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int Fstatfs(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int directory, string path, int flags, uint mask, byte* buffer);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(int fd, nuint request, void* argument);

    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int MacFstatfs(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstatfs$INODE64", SetLastError = true)]
    private static partial int MacFstatfsInode64(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int MacFstat(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int MacFstatInode64(int fd, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstatat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacFstatAt(int fd, string name, byte* buffer, int flags);

    [LibraryImport("libc", EntryPoint = "fstatat$INODE64", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MacFstatAtInode64(int fd, string name, byte* buffer, int flags);

    [LibraryImport("libc", EntryPoint = "fpathconf", SetLastError = true)]
    private static partial long Fpathconf(int fd, int name);
}
