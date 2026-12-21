using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives.Unix;

/// <summary>Observed development filesystem route for one held object, not release/package or power-loss qualification.</summary>
internal sealed unsafe partial record UnixArchiveVolume(string FileSystem, ulong Flags, ulong? MountId,
    ulong? SubvolumeId = null, ulong? Device = null)
{
    /// <summary>
    /// The filesystem route of a held object. Archive folders must be on a writable mount; FileCat's own installed bundle,
    /// which the confined worker only reads and runs, may be on a read-only one (<paramref name="writable"/> false), as
    /// NixOS keeps every package in its read-only store.
    /// </summary>
    internal static UnixArchiveVolume Observe(SafeFileHandle handle, bool writable = true)
    {
        UnixArchiveNative.RequirePlatform(); bool retained = false;
        try
        {
            handle.DangerousAddRef(ref retained); int fd = UnixArchiveNative.Fd(handle);
            byte* bytes = stackalloc byte[4096]; new Span<byte>(bytes, 4096).Clear();
            if (UnixArchiveNative.Mac)
            {
                if ((RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? MacStatFs(fd, bytes) : MacStatFs64(fd, bytes)) != 0)
                    throw UnixArchiveNative.Unavailable();
                string name = Encoding.ASCII.GetString(new ReadOnlySpan<byte>(bytes + 72, 16)).TrimEnd('\0');
                uint flags = *(uint*)(bytes + 64);
                if (name != "apfs" || (flags & 0x1000) == 0 || writable && (flags & 0x1) != 0) throw UnixArchiveNative.Unavailable();
                return new(name, flags, null);
            }
            if (StatFs(fd, bytes) != 0 || writable && (*(ulong*)(bytes + 80) & 1) != 0)
                throw UnixArchiveNative.Unavailable();
            string expected = *(ulong*)bytes switch
            {
                0xef53 => "ext4",
                0x9123683e => "btrfs",
                _ => throw UnixArchiveNative.Unavailable(),
            };
            ulong first = LinuxMountId(fd);
            // ext2/ext3 share the ext4 statfs magic. The held mount ID binds the kernel-reported filesystem type;
            // Btrfs also needs a subvolume ID because distinct snapshots can contain equal inode numbers.
            string mountInfo = ReadMountInfo(); string type = LinuxFileSystem(mountInfo, first, writable);
            if (first != LinuxMountId(fd) || type != expected) throw UnixArchiveNative.Unavailable();
            if (type == "btrfs")
            {
                var binding = UnixFiles.BtrfsBinding(handle);
                if (binding is not { } exact || exact.MountId != first) throw UnixArchiveNative.Unavailable();
                return new(type, *(ulong*)(bytes + 80), first, exact.SubvolumeId, exact.Device);
            }
            return new(type, *(ulong*)(bytes + 80), first);
        }
        finally { if (retained) handle.DangerousRelease(); }
    }
    /// <summary>
    /// Whether a held descriptor is still on this observed volume, without reading mountinfo again. An open descriptor pins
    /// its mount, and the kernel frees a mount ID only when that mount is destroyed, so the statx mount ID of a held directory
    /// cannot come to name another filesystem: the type read from mountinfo when this volume was observed still applies.
    /// The statfs type and flags are rechecked on both platforms (AT18: a namespace recheck per input observation read and
    /// parsed all of mountinfo into a fresh 1 MiB buffer).
    /// </summary>
    internal bool Matches(SafeFileHandle handle)
    {
        UnixArchiveNative.RequirePlatform(); bool retained = false;
        try
        {
            handle.DangerousAddRef(ref retained); int fd = UnixArchiveNative.Fd(handle);
            byte* bytes = stackalloc byte[4096]; new Span<byte>(bytes, 4096).Clear();
            if (UnixArchiveNative.Mac)
            {
                if ((RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? MacStatFs(fd, bytes) : MacStatFs64(fd, bytes)) != 0) return false;
                return MountId is null && Encoding.ASCII.GetString(new ReadOnlySpan<byte>(bytes + 72, 16)).TrimEnd('\0') == FileSystem &&
                    *(uint*)(bytes + 64) == Flags;
            }
            if (MountId is not { } mount || StatFs(fd, bytes) != 0 || *(ulong*)(bytes + 80) != Flags)
                return false;
            if (FileSystem == "ext4") return *(ulong*)bytes == 0xef53 && LinuxMountId(fd) == mount;
            if (FileSystem != "btrfs" || *(ulong*)bytes != 0x9123683e ||
                SubvolumeId is not { } subvolume || Device is not { } device) return false;
            var binding = UnixFiles.BtrfsBinding(handle);
            return binding is { } exact && exact.MountId == mount && exact.SubvolumeId == subvolume &&
                exact.Device == device;
        }
        finally { if (retained) handle.DangerousRelease(); }
    }
    internal static string LinuxFileSystem(string mountInfo, ulong mountId, bool writable = true)
    {
        if (mountId == 0 || mountInfo.Length > 1 << 20) throw UnixArchiveNative.Unavailable();
        string? result = null; int count = 0;
        foreach (string line in mountInfo.Split('\n'))
        {
            if (line.Length == 0) continue;
            if (++count > 16_384) throw UnixArchiveNative.Unavailable();
            int firstSpace = line.IndexOf(' ');
            if (firstSpace <= 0 || !ulong.TryParse(line.AsSpan(0, firstSpace), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id))
                throw UnixArchiveNative.Unavailable();
            if (id != mountId) continue;
            string[] fields = line.Split(' ', StringSplitOptions.None); int separator = Array.IndexOf(fields, "-");
            string[] options = fields[5].Split(',');
            bool readOnly = options.Contains("ro", StringComparer.Ordinal), readWrite = options.Contains("rw", StringComparer.Ordinal);
            if (result is not null || fields.Any(f => f.Length == 0) || separator < 6 || separator + 3 != fields.Length - 1 ||
                readOnly == readWrite || writable && readOnly)
                throw UnixArchiveNative.Unavailable();
            result = fields[separator + 1];
        }
        return result ?? throw UnixArchiveNative.Unavailable();
    }
    private static ulong LinuxMountId(int fd)
    {
        byte* stat = stackalloc byte[256]; new Span<byte>(stat, 256).Clear();
        if (Statx(fd, string.Empty, 0x1000, 0x1000 /* MNT_ID */, stat) != 0 || (*(uint*)stat & 0x1000) == 0 || *(ulong*)(stat + 144) == 0)
            throw UnixArchiveNative.Unavailable();
        return *(ulong*)(stat + 144);
    }
    internal static string ReadMountInfo()
    {
        int fd = Open("/proc/self/mountinfo", UnixArchiveNative.SafeOpen); using var handle = UnixArchiveNative.Handle(fd);
        byte* stat = stackalloc byte[256];
        if (StatFs(fd, stat) != 0 || *(ulong*)stat != 0x9fa0 /* actual procfs */) throw UnixArchiveNative.Unavailable();
        // Ordinary mount tables are a few kilobytes: grow from 64 KiB to the 1 MiB bound only when needed.
        byte[] bytes = new byte[64 << 10]; int total = 0;
        while (true)
        {
            int read = RandomAccess.Read(handle, bytes.AsSpan(total), total); if (read == 0) break; total += read;
            if (total == bytes.Length)
            {
                if (bytes.Length > 1 << 20) break;
                Array.Resize(ref bytes, Math.Min(bytes.Length * 4, (1 << 20) + 1));
            }
        }
        if (total > 1 << 20) throw UnixArchiveNative.Unavailable();
        try { return UnixArchiveNative.Utf8.GetString(bytes, 0, total); }
        catch (DecoderFallbackException) { throw UnixArchiveNative.Unavailable(); }
    }
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int StatFs(int fd, byte* bytes);
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int MacStatFs(int fd, byte* bytes);
    [LibraryImport("libc", EntryPoint = "fstatfs$INODE64", SetLastError = true)]
    private static partial int MacStatFs64(int fd, byte* bytes);
    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int fd, string path, int flags, uint mask, byte* bytes);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);
}
