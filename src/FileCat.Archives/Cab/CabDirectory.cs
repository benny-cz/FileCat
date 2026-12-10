using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Cab;

// A directory handle, used for both enumeration and relative opens of one leaf.
internal sealed unsafe partial class CabDirectory : IDisposable
{
    private const uint ShareAll = 7, ReadFile = 0x00100081;
    private const uint WindowsDirectory = 0x10, WindowsReparsePoint = 0x400;
    private const uint WindowsDisk = 1;
    private const int WindowsExtendedDirectoryInfo = 19, WindowsExtendedDirectoryRestartInfo = 20;
    private const int WindowsBothDirectoryInfo = 10, WindowsBothDirectoryRestartInfo = 11;
    private const int WindowsDirectoryEnd = 18, WindowsEntryNameOffset = 88, WindowsBothNameOffset = 104;
    private const int ErrorInvalidFunction = 1, ErrorNotSupported = 50, ErrorInvalidParameter = 87;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly SafeFileHandle handle;
    private readonly ulong volume;
    private readonly bool mac = OperatingSystem.IsMacOS();
    private readonly bool fallback;

    /// <param name="fallback">
    /// Use, on any volume, what FileCat uses on volumes without 128-bit file IDs or a change time (FAT32, exFAT, UDF): the
    /// 64-bit file index, the directory listing with 64-bit file IDs and the last-write time. For tests on NTFS.
    /// </param>
    internal CabDirectory(string path, bool fallback = false)
    {
        Path = path;
        this.fallback = fallback;
        handle = OpenDirectory(path);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var identity = WindowsIdentity(handle, fallback);
                if ((WindowsAttributes(handle) & WindowsDirectory) == 0)
                    throw new IOException(CabSetResolver.DirectoryUnavailable);
                volume = identity.VolumeSerial;
                Identity = identity.ToString();
            }
            else
            {
                if (UnixFiles.Stat(handle) is not { IsDirectory: true } stat)
                    throw new IOException(CabSetResolver.DirectoryUnavailable);
                Identity = stat.Identity.ToString();
            }
        }
        catch { handle.Dispose(); throw; }
    }

    internal string Path { get; }
    internal string Identity { get; }

    internal SafeFileHandle OpenRegular(string leaf, bool followFinalLink)
    {
        if (leaf.Length == 0 || leaf is "." or ".." || leaf.AsSpan().IndexOfAny("/\\:\0") >= 0)
            throw new IOException("A cabinet neighbour must be one file name.");
        var file = OperatingSystem.IsWindows() ? WindowsOpenRelative(leaf, followFinalLink) : UnixOpenRelative(leaf, followFinalLink);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                uint denied = WindowsDirectory | (followFinalLink ? 0 : WindowsReparsePoint);
                if (GetFileType(file) != WindowsDisk || (WindowsAttributes(file) & denied) != 0)
                    throw new IOException("The cabinet neighbour is not a regular file.");
            }
            else if (UnixFiles.Stat(file) is not { IsRegular: true })
                throw new IOException("The cabinet neighbour is not a regular file.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal Dictionary<string, CabLeafState> ReadNames(CancellationToken ct)
    {
        var names = new Dictionary<string, CabLeafState>(StringComparer.Ordinal);
        int units = 0;
        if (OperatingSystem.IsWindows()) ReadWindowsNames(names, ref units, ct);
        else ReadUnixNames(names, ref units, ct);
        return names;
    }

    internal CabLeafState ObserveUnixLeaf(string leaf)
    {
        if (UnixFiles.StatChild(handle, leaf) is not { } stat) return new(leaf, false, null, 0, null);
        return UnixState(leaf, stat);
    }

    internal static CabLeafState ObserveOpened(string name, SafeFileHandle file, bool fallback = false)
    {
        if (!OperatingSystem.IsWindows())
            return UnixFiles.Stat(file) is { } stat ? UnixState(name, stat) : new(name, false, null, 0, null);
        var id = WindowsIdentity(file, fallback);
        if (!GetBasicWindows(file, 0, out var basic, (uint)sizeof(WindowsBasicInfo)) ||
            !GetStandardWindows(file, 1, out var standard, (uint)sizeof(WindowsStandardInfo)))
            throw new IOException("The cabinet neighbour's metadata is unavailable.");
        bool regular = GetFileType(file) == WindowsDisk && (basic.Attributes & (WindowsDirectory | WindowsReparsePoint)) == 0;
        return new(name, regular, id.ToString(), standard.EndOfFile, WindowsChange(fallback ? 0 : basic.Change, basic.LastWrite));
    }

    private static CabLeafState UnixState(string leaf, UnixStat stat) =>
        new(leaf, stat.IsRegular, stat.Inode == 0 ? null : stat.Identity.ToString(), stat.Size,
            stat.HasChangeTime ? FormattableString.Invariant($"{stat.ChangeSeconds:X16}:{stat.ChangeNanoseconds:X16}") : null);

    /// <summary>
    /// The change evidence of a listed or opened neighbour: its change time, or, on a volume that keeps none (FAT32,
    /// exFAT), its last-write time, marked so that the two kinds never compare equal. It only shows that the file
    /// opened is the file listed; it is not the change token that guards writes (<c>SourceChangeToken</c>).
    /// </summary>
    private static string? WindowsChange(long change, long lastWrite) =>
        change != 0 ? change.ToString("X16", CultureInfo.InvariantCulture)
        : lastWrite != 0 ? "W" + lastWrite.ToString("X16", CultureInfo.InvariantCulture) : null;

    private static bool Unsupported(int error) => error is ErrorInvalidFunction or ErrorNotSupported or ErrorInvalidParameter;

    // open(2) flags. macOS: O_DIRECTORY 0x100000, O_CLOEXEC 0x1000000, O_NONBLOCK 0x4, O_NOFOLLOW 0x100. Linux:
    // O_NONBLOCK 0x800 and O_CLOEXEC are shared; O_DIRECTORY and O_NOFOLLOW differ between x64 and ARM64.
    internal static int UnixDirectoryFlags(bool mac, Architecture architecture) =>
        mac ? 0x1100000 : LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.ForArchitecture(architecture).Directory;

    internal static int UnixLeafFlags(bool mac, Architecture architecture, bool followFinalLink) =>
        (mac ? 0x1000004 : 0x800 | LinuxOpenFlags.CloseOnExec) |
        (followFinalLink ? 0 : mac ? 0x100 : LinuxOpenFlags.ForArchitecture(architecture).NoFollow);

    private static SafeFileHandle OpenDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            string full = System.IO.Path.GetFullPath(path);
            if (!full.StartsWith(@"\\?\", StringComparison.Ordinal))
                full = full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
            var directory = CreateFile(full, ReadFile, ShareAll, 0, 3, 0x02000000, 0); // backup semantics for a directory
            if (!directory.IsInvalid) return directory;
            directory.Dispose();
        }
        else
        {
            bool mac = OperatingSystem.IsMacOS();
            PathUtil.RefuseAmbiguousUnixName(path);
            int fd = OpenUnix(path, UnixDirectoryFlags(mac, RuntimeInformation.ProcessArchitecture));
            if (fd >= 0) return new SafeFileHandle(fd, ownsHandle: true);
        }
        throw new IOException(CabSetResolver.DirectoryUnavailable);
    }

    private SafeFileHandle WindowsOpenRelative(string leaf, bool followFinalLink)
    {
        fixed (char* filename = leaf)
        {
            ushort bytes = checked((ushort)(leaf.Length * 2));
            var name = new WindowsUnicodeString { Length = bytes, MaximumLength = bytes, Buffer = filename };
            bool kept = false;
            try
            {
                handle.DangerousAddRef(ref kept);
                var attributes = new WindowsObjectAttributes
                {
                    Length = (uint)sizeof(WindowsObjectAttributes), Root = handle.DangerousGetHandle(), Name = &name,
                };
                const uint nonDirectory = 0x40, synchronous = 0x20, openReparsePoint = 0x00200000;
                uint options = nonDirectory | synchronous | (followFinalLink ? 0 : openReparsePoint);
                int status = NtCreateFile(out var file, ReadFile, &attributes, out _, 0, 0, ShareAll, 1, options, 0, 0);
                if (status >= 0 && !file.IsInvalid) return file;
                file.Dispose();
                throw new IOException("The cabinet neighbour could not be opened.");
            }
            finally { if (kept) handle.DangerousRelease(); }
        }
    }

    private SafeFileHandle UnixOpenRelative(string leaf, bool followFinalLink)
    {
        int fd = OpenAtUnix(handle, leaf, UnixLeafFlags(mac, RuntimeInformation.ProcessArchitecture, followFinalLink));
        if (fd < 0) throw new IOException("The cabinet neighbour could not be opened.");
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private void ReadWindowsNames(Dictionary<string, CabLeafState> names, ref int units, CancellationToken ct)
    {
        byte[] buffer = new byte[64 * 1024];
        // FAT32, exFAT and UDF list no 128-bit file IDs: the listing with 64-bit file IDs, in the form of a 128-bit ID
        // whose high half is zero, as the identity of an opened file has on such a volume.
        bool extended = !fallback, first = true;
        // One buffer for every entry's file ID: a stackalloc inside the loops would grow the stack with each entry until
        // the method returns, and a folder of millions of entries would overflow it (CA2014).
        Span<byte> id = stackalloc byte[16];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(buffer);
            int kind = extended ? first ? WindowsExtendedDirectoryRestartInfo : WindowsExtendedDirectoryInfo
                : first ? WindowsBothDirectoryRestartInfo : WindowsBothDirectoryInfo;
            bool read;
            fixed (byte* bytes = buffer) read = GetDirectoryWindows(handle, kind, bytes, (uint)buffer.Length);
            if (!read)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == WindowsDirectoryEnd) return;
                if (extended && first && Unsupported(error))
                {
                    extended = false;
                    continue;
                }
                throw new IOException(CabSetResolver.DirectoryUnavailable);
            }
            first = false;
            int nameOffset = extended ? WindowsEntryNameOffset : WindowsBothNameOffset;
            int position = 0;
            while (true)
            {
                ReadOnlySpan<byte> row = buffer.AsSpan(position);
                if (row.Length < nameOffset) throw new IOException(CabSetResolver.DirectoryUnavailable);
                int next = BinaryPrimitives.ReadInt32LittleEndian(row);
                int length = BinaryPrimitives.ReadInt32LittleEndian(row[60..]);
                int available = next == 0 ? row.Length : next;
                if (available > row.Length || available < nameOffset || length <= 0 ||
                    (length & 1) != 0 || length > available - nameOffset)
                    throw new IOException(CabSetResolver.DirectoryUnavailable);
                string leaf = Encoding.Unicode.GetString(row.Slice(nameOffset, length));
                if (leaf is not ("." or ".."))
                {
                    uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(row[56..]);
                    id.Clear();
                    (extended ? row.Slice(72, 16) : row.Slice(96, 8)).CopyTo(id);
                    var identity = id.IndexOfAnyExcept((byte)0) < 0 ? null : new FileIdentity(volume, Convert.ToHexString(id)).ToString();
                    long change = fallback ? 0 : BinaryPrimitives.ReadInt64LittleEndian(row[32..]);
                    Add(names, ref units, leaf, new(leaf, (attributes & (WindowsDirectory | WindowsReparsePoint)) == 0, identity,
                        BinaryPrimitives.ReadInt64LittleEndian(row[40..]), WindowsChange(change, BinaryPrimitives.ReadInt64LittleEndian(row[24..]))));
                }
                if (next == 0) break;
                position += next;
            }
        }
    }

    private void ReadUnixNames(Dictionary<string, CabLeafState> names, ref int units, CancellationToken ct)
    {
        int fd = OpenAtUnix(handle, ".", UnixDirectoryFlags(mac, RuntimeInformation.ProcessArchitecture));
        if (fd < 0) throw new IOException(CabSetResolver.DirectoryUnavailable);
        nint native = FdOpenDir(fd);
        if (native == 0)
        {
            _ = CloseUnix(fd);
            throw new IOException(CabSetResolver.DirectoryUnavailable);
        }
        using var directory = new UnixDir(native);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Marshal.SetLastPInvokeError(0);
            nint record = mac && RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ? ReadDirMac(directory) : ReadDirUnix(directory);
            if (record == 0)
            {
                if (Marshal.GetLastPInvokeError() == 0) return;
                throw new IOException(CabSetResolver.DirectoryUnavailable);
            }
            var bytes = new ReadOnlySpan<byte>((void*)record, (ushort)Marshal.ReadInt16(record, 16));
            int at = mac ? 21 : 19;
            int end = bytes.Length > at ? bytes[at..].IndexOf((byte)0) : -1;
            if (end <= 0) throw new IOException(CabSetResolver.DirectoryUnavailable);
            string leaf;
            try { leaf = StrictUtf8.GetString(bytes.Slice(at, end)); }
            catch (DecoderFallbackException error) { throw new IOException(CabSetResolver.DirectoryUnavailable, error); }
            if (leaf is not ("." or "..")) Add(names, ref units, leaf, default);
        }
    }

    private static void Add(Dictionary<string, CabLeafState> names, ref int units, string leaf, CabLeafState state)
    {
        if (names.Count >= CabNameIndex.MaxNames || leaf.Length > CabNameIndex.MaxNameUnits - units || !names.TryAdd(leaf, state))
            throw new IOException(CabSetResolver.DirectoryUnavailable);
        units += leaf.Length;
    }

    private static uint WindowsAttributes(SafeFileHandle file) =>
        GetBasicWindows(file, 0, out var basic, (uint)sizeof(WindowsBasicInfo)) ? basic.Attributes
            : throw new IOException("File attributes are unavailable for a cabinet.");

    private static FileIdentity WindowsIdentity(SafeFileHandle file, bool fallback)
    {
        if (!fallback)
        {
            if (GetIdentityWindows(file, 18, out var id, (uint)sizeof(WindowsFileId)))
                return new(id.Volume, Convert.ToHexString(new ReadOnlySpan<byte>(id.Id, 16)));
            if (!Unsupported(Marshal.GetLastPInvokeError())) throw new IOException("File identity is unavailable for a cabinet.");
        }
        // FAT32, exFAT and UDF give no 128-bit file ID: the 64-bit file index and the 32-bit volume serial number, written
        // as a 128-bit ID whose high half is zero.
        if (!GetHandleInformation(file, out var information)) throw new IOException("File identity is unavailable for a cabinet.");
        Span<byte> index = stackalloc byte[16];
        index.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(index, information.FileIndexLow);
        BinaryPrimitives.WriteUInt32LittleEndian(index[4..], information.FileIndexHigh);
        return new(information.VolumeSerialNumber, Convert.ToHexString(index));
    }

    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsUnicodeString { internal ushort Length, MaximumLength; internal char* Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsObjectAttributes { internal uint Length; internal nint Root; internal WindowsUnicodeString* Name; internal uint Attributes; internal nint Security, QoS; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsIoStatus { internal nint Status; internal nuint Information; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBasicInfo { internal long Creation, LastAccess, LastWrite, Change; internal uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsStandardInfo { internal long Allocation, EndOfFile; internal uint Links; internal byte DeletePending, Directory; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileId { internal ulong Volume; internal fixed byte Id[16]; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsHandleInformation
    {
        internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, VolumeSerialNumber;
        internal uint SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
    }

    private sealed class UnixDir : SafeHandle
    {
        internal UnixDir(nint directory) : base(0, ownsHandle: true) => SetHandle(directory);
        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle() => CloseDir(handle) == 0;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [LibraryImport("kernel32.dll")] private static partial uint GetFileType(SafeFileHandle file);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetHandleInformation(SafeFileHandle file, out WindowsHandleInformation info);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetBasicWindows(SafeFileHandle file, int kind, out WindowsBasicInfo info, uint bytes);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetStandardWindows(SafeFileHandle file, int kind, out WindowsStandardInfo info, uint bytes);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetIdentityWindows(SafeFileHandle file, int kind, out WindowsFileId info, uint bytes);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetDirectoryWindows(SafeFileHandle file, int kind, byte* info, uint bytes);
    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateFile(out SafeFileHandle file, uint access, WindowsObjectAttributes* attributes, out WindowsIoStatus io,
        nint allocation, uint flags, uint share, uint creation, uint options, nint ea, uint eaLength);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnix(string path, int flags);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtUnix(SafeFileHandle directory, string leaf, int flags);
    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)] private static partial nint FdOpenDir(int fd);
    [LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)] private static partial nint ReadDirUnix(SafeHandle directory);
    [LibraryImport("libc", EntryPoint = "readdir$INODE64", SetLastError = true)] private static partial nint ReadDirMac(SafeHandle directory);
    [LibraryImport("libc", EntryPoint = "closedir")] private static partial int CloseDir(nint directory);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int CloseUnix(int fd);
}
