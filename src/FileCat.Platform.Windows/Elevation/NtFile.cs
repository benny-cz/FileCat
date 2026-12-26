using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>
/// Handle-relative NT file primitives. Every open names one child of an already verified directory handle and never
/// follows a reparse point (FILE_OPEN_REPARSE_POINT), so a folder swapped for a link cannot redirect the operation.
/// </summary>
internal static unsafe partial class NtFile
{
    public const uint ReadData = 0x1, ListDirectory = 0x1, WriteData = 0x2, AddSubdirectory = 0x4, Traverse = 0x20,
        ReadAttributes = 0x80, WriteAttributes = 0x100, Delete = 0x10000, Synchronize = 0x100000,
        GenericRead = 0x80000000, GenericWrite = 0x40000000;
    public const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4, ShareAll = 7;
    public const uint Open = 1, Create = 2;
    public const uint DirectoryFile = 0x1, NonDirectoryFile = 0x40, OpenReparsePoint = 0x200000;
    private const uint SynchronousIo = 0x20, CaseInsensitive = 0x40;

    public const int NameNotFound = unchecked((int)0xC0000034), NameCollision = unchecked((int)0xC0000035),
        PathNotFound = unchecked((int)0xC000003A), NotADirectory = unchecked((int)0xC0000103);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length, MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status, Information;
    }

    /// <summary>FILE_BASIC_INFO: zero times mean "unchanged" when set.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BasicInfo
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public uint FileAttributes;
    }

    /// <summary>
    /// Opens <paramref name="name"/> below <paramref name="root"/> (or an absolute NT path when root is null) and returns
    /// the NTSTATUS; <paramref name="handle"/> is invalid unless the status is a success.
    /// </summary>
    public static int TryOpen(SafeHandle? root, [Technical] string name, uint access, uint share, uint disposition, uint options,
        out SafeFileHandle handle, uint fileAttributes = 0, ReadOnlySpan<byte> securityDescriptor = default, bool caseSensitive = false)
    {
        if (name.Length == 0 || name.Length > 32766) throw Fault.Attach(new ArgumentException(ElevationMsg.InvalidName, nameof(name)), ElevationMsg.InvalidNameText);
        return TryOpenCore(root, name, access, share, disposition, options, out handle, fileAttributes, securityDescriptor, caseSensitive);
    }

    // A zero-length relative name opens the held object itself. The directory flag keeps this a directory-only access request.
    internal static int TryReopenDirectoryForListing(SafeFileHandle directory, out SafeFileHandle handle) =>
        TryOpenCore(directory, string.Empty, ListDirectory | ReadAttributes | Synchronize, ShareAll, Open, DirectoryFile | OpenReparsePoint,
            out handle, 0, default, caseSensitive: true);

    /// <summary>
    /// Opens a metadata or security handle without SYNCHRONIZE, which synchronous I/O needs but neither NTFS's
    /// parent-granted FILE_READ_ATTRIBUTES nor an owner's implicit READ_CONTROL and WRITE_DAC include. The handle
    /// serves information and security calls that complete synchronously; it never reads or writes file data.
    /// </summary>
    internal static int TryOpenWithoutSynchronize(SafeHandle? root, [Technical] string name, uint access, uint options, out SafeFileHandle handle,
        bool caseSensitive)
    {
        if (name.Length == 0 || name.Length > 32766) throw Fault.Attach(new ArgumentException(ElevationMsg.InvalidName, nameof(name)), ElevationMsg.InvalidNameText);
        if ((access & (Synchronize | ReadData | WriteData | AddSubdirectory | GenericRead | GenericWrite)) != 0)
            throw Fault.Attach(new ArgumentException(ElevationMsg.HandleNeedsSynchronize, nameof(access)), ElevationMsg.HandleNeedsSynchronizeText);
        return TryOpenCore(root, name, access, ShareAll, Open, options, out handle, 0, default, caseSensitive, synchronous: false);
    }

    private static int TryOpenCore(SafeHandle? root, [Technical] string name, uint access, uint share, uint disposition, uint options,
        out SafeFileHandle handle, uint fileAttributes, ReadOnlySpan<byte> securityDescriptor, bool caseSensitive, bool synchronous = true)
    {
        bool added = false;
        try
        {
            root?.DangerousAddRef(ref added);
            fixed (char* chars = name)
            fixed (byte* security = securityDescriptor)
            {
                var text = new UnicodeString { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = chars };
                var attributes = new ObjectAttributes
                {
                    Length = sizeof(ObjectAttributes),
                    RootDirectory = root?.DangerousGetHandle() ?? 0,
                    ObjectName = &text,
                    Attributes = caseSensitive ? 0 : CaseInsensitive,
                    SecurityDescriptor = (nint)security,
                };
                IoStatusBlock io;
                int status = NtCreateFile(out nint raw, access, &attributes, &io, null, fileAttributes, share, disposition,
                    options | (synchronous ? SynchronousIo : 0), null, 0);
                handle = new SafeFileHandle(status >= 0 ? raw : 0, ownsHandle: true);
                return status;
            }
        }
        finally
        {
            if (added) root!.DangerousRelease();
        }
    }

    public static SafeFileHandle OpenOrThrow(SafeFileHandle? root, [Technical] string name, uint access, uint share, uint disposition, uint options,
        LocalizedText what, uint fileAttributes = 0, ReadOnlySpan<byte> securityDescriptor = default)
    {
        int status = TryOpen(root, name, access, share, disposition, options, out var handle, fileAttributes, securityDescriptor);
        if (status < 0) throw Error(status, what);
        return handle;
    }

    /// <summary>The system's answer to a call, after what FileCat was doing ("Open the item: Access is denied.").</summary>
    public static Exception Error(int status, LocalizedText what)
    {
        int code = RtlNtStatusToDosError(status);
        var inner = new Win32Exception(code);
        var text = Fmt.LabelValue(what, ErrorText.ForPeople(inner));
        if (code == 5) return Fault.New<UnauthorizedAccessException>(text, inner);
        if (code is 2 or 3) return Fault.New<FileNotFoundException>(text, inner);
        var error = Fault.New<IOException>(text, inner);
        error.HResult = unchecked((int)0x80070000) | code;
        return error;
    }

    public static BasicInfo GetBasic(SafeHandle handle)
    {
        BasicInfo info;
        if (!GetFileInformationByHandleEx(handle, 0, &info, (uint)sizeof(BasicInfo))) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return info;
    }

    public static void SetBasic(SafeHandle handle, BasicInfo info)
    {
        if (!SetFileInformationByHandle(handle, 0, &info, (uint)sizeof(BasicInfo))) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public static bool IsReparsePoint(uint attributes) => (attributes & (uint)FileAttributes.ReparsePoint) != 0;
    public static bool IsDirectory(uint attributes) => (attributes & (uint)FileAttributes.Directory) != 0;

    public const uint MountPointTag = Core.FileSystem.ReparseLinks.MountPointTag;

    /// <summary>Whether a reparse tag makes the item a link (see <see cref="Core.FileSystem.ReparseLinks"/>).</summary>
    public static bool IsLinkTag(uint tag) => Core.FileSystem.ReparseLinks.IsLinkTag(tag);

    /// <summary>The open item's reparse tag, or 0 when it is no reparse point.</summary>
    public static uint GetReparseTag(SafeHandle handle)
    {
        const int AttributeTagInfo = 9;
        AttributeTag info;
        if (!GetFileInformationByHandleEx(handle, AttributeTagInfo, &info, (uint)sizeof(AttributeTag))) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return IsReparsePoint(info.FileAttributes) ? info.ReparseTag : 0;
    }

    public static bool IsLink(SafeFileHandle handle) => IsLinkTag(GetReparseTag(handle));

    /// <summary>Whether a listed entry is a link (see <see cref="IsLinkTag"/>).</summary>
    public static bool IsLink(uint attributes, uint reparseTag) => IsReparsePoint(attributes) && IsLinkTag(reparseTag);

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public uint FileAttributes, ReparseTag;
    }

    /// <summary>Names in a directory (without "." and ".."), read through the handle, never by path.</summary>
    public static List<(string Name, uint Attributes, uint ReparseTag)> List(SafeFileHandle directory)
        =>List(directory,int.MaxValue,default);

    public static List<(string Name, uint Attributes, uint ReparseTag)> List(SafeFileHandle directory,int maximum,CancellationToken ct)
    {
        if(maximum<0)throw new ArgumentOutOfRangeException(nameof(maximum));
        const int FullDirectoryInfo = 14, FullDirectoryRestartInfo = 15, NoMoreFiles = 18;
        var result = new List<(string, uint, uint)>();
        var buffer = new byte[64 * 1024];
        bool first = true;
        fixed (byte* start = buffer)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!GetFileInformationByHandleEx(directory, first ? FullDirectoryRestartInfo : FullDirectoryInfo, start, (uint)buffer.Length))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == NoMoreFiles) return result;
                    throw new Win32Exception(error);
                }
                first = false;
                for (int offset = 0; ;)
                {
                    ct.ThrowIfCancellationRequested();
                    if(offset<0||offset>buffer.Length-68)throw Fault.New<IOException>(ElevationMsg.DirectoryEntryInvalidText);
                    // FILE_FULL_DIR_INFO: attributes at 56, name length (bytes) at 60, then the EA size, which holds a
                    // reparse point's tag, at 64, and the name at 68.
                    byte* entry = start + offset;
                    uint attributes = *(uint*)(entry + 56);
                    int length = (int)*(uint*)(entry + 60);
                    if(length<0||(length&1)!=0||length>buffer.Length-offset-68)throw Fault.New<IOException>(ElevationMsg.DirectoryNameLengthInvalidText);
                    uint tag = IsReparsePoint(attributes) ? *(uint*)(entry + 64) : 0;
                    var name = new string((char*)(entry + 68), 0, length / 2);
                    if (name is not ("." or ".."))
                    {
                        if(result.Count>=maximum)throw Fault.New<IOException>(ElevationMsg.DirectoryEntryBudgetExceededText);
                        result.Add((name, attributes, tag));
                    }
                    int next = (int)*(uint*)entry;
                    if (next == 0) break;
                    if(next<68+length||(next&7)!=0||next>buffer.Length-offset-68)throw Fault.New<IOException>(ElevationMsg.DirectoryEntryOffsetInvalidText);
                    offset += next;
                }
            }
        }
    }

    /// <summary>Alternate data stream names other than the default data stream (FileStreamInfo).</summary>
    public static List<string> Streams(SafeFileHandle file)
    {
        const int FileStreamInfo = 7, HandleEof = 38;
        var result = new List<string>();
        var buffer = new byte[16 * 1024];
        fixed (byte* start = buffer)
        {
            if (!GetFileInformationByHandleEx(file, FileStreamInfo, start, (uint)buffer.Length))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == HandleEof) return result; // no streams at all (for example a directory)
                return result; // FAT volumes and full buffers: no reliable list; nothing is claimed
            }
            for (int offset = 0; ;)
            {
                // FILE_STREAM_INFO: next (0), name length (4), size (8), allocation (16), name (24).
                byte* entry = start + offset;
                int length = (int)*(uint*)(entry + 4);
                var name = new string((char*)(entry + 24), 0, length / 2);
                if (!name.Equals("::$DATA", StringComparison.OrdinalIgnoreCase)) result.Add(name);
                int next = (int)*(uint*)entry;
                if (next == 0) break;
                offset += next;
            }
        }
        return result;
    }

    /// <summary>
    /// Deletes the object behind the handle (opened with DELETE): the link itself for a link. POSIX semantics remove the
    /// name at once; volumes without them fall back to classic delete-on-close.
    /// </summary>
    public static void DeleteOpen(SafeHandle handle)
    {
        const int DispositionInfoEx = 21, DispositionInfo = 4;
        const uint Delete = 0x1, Posix = 0x2, IgnoreReadOnly = 0x10;
        uint flags = Delete | Posix | IgnoreReadOnly;
        if (SetFileInformationByHandle(handle, DispositionInfoEx, &flags, 4)) return;
        int error = Marshal.GetLastPInvokeError();
        if (error is not (1 or 50 or 87)) throw new Win32Exception(error); // not supported by this file system: fall back
        var basic = GetBasic(handle);
        if ((basic.FileAttributes & (uint)FileAttributes.ReadOnly) != 0)
        {
            basic.FileAttributes &= ~(uint)FileAttributes.ReadOnly;
            if (basic.FileAttributes == 0) basic.FileAttributes = (uint)FileAttributes.Normal;
            basic.CreationTime = basic.LastAccessTime = basic.LastWriteTime = basic.ChangeTime = 0;
            SetBasic(handle, basic);
        }
        byte deleteFile = 1;
        if (!SetFileInformationByHandle(handle, DispositionInfo, &deleteFile, 1)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>
    /// Renames or moves the object behind the handle to <paramref name="name"/> inside <paramref name="directory"/>.
    /// NtSetInformationFile takes the target folder as a handle (FILE_RENAME_INFORMATION.RootDirectory), so the
    /// destination is the folder already verified, not a path that could be swapped.
    /// Pass a null directory and a simple leaf name to rename within the open object's own directory.
    /// </summary>
    public static void Rename(SafeHandle handle, SafeHandle? directory, [Technical] string name, bool replace)
    {
        const int SharingViolation = unchecked((int)0xC0000043);
        int status = TryRename(handle, directory, name, replace);
        // Windows 10 (build 19045) refuses with STATUS_SHARING_VIOLATION a rename that names its target folder while any
        // handle to that folder has DELETE access, as FileCat's handles to private folders it may remove do: it opens the
        // folder for the rename without sharing delete (Windows 11 allows it). A rename within the object's own folder
        // needs no target folder, so where the object's only name is in that folder, it is renamed there without one.
        if (status == SharingViolation && directory is not null && IsOnlyNamedIn(handle, directory))
            status = TryRename(handle, null, name, replace);
        if (status >= 0) return;
        int error = RtlNtStatusToDosError(status);
        LocalizedText? reason = error switch
        {
            80 or 183 => ElevationMsg.DestinationNameTakenText,
            17 => ElevationMsg.DestinationOnAnotherDriveText,
            _ => null,
        };
        if (reason is not null)
        {
            var refused = Fault.New<IOException>(reason);
            refused.HResult = unchecked((int)0x80070000) | error;
            throw refused;
        }
        // l10n: technical (the system's own message)
        if (error == 5) throw new UnauthorizedAccessException(new Win32Exception(error).Message);
        throw new Win32Exception(error);
    }

    private static int TryRename(SafeHandle handle, SafeHandle? directory, string name, bool replace)
    {
        const int RenameInformation = 10, RenameInformationEx = 65;
        const uint ReplaceIfExists = 0x1, Posix = 0x2, IgnoreReadOnly = 0x40;
        const int InvalidParameter = unchecked((int)0xC000000D), InvalidInfoClass = unchecked((int)0xC0000003), NotSupported = unchecked((int)0xC00000BB);
        // FILE_RENAME_INFORMATION: flags or ReplaceIfExists (0), root directory handle (8), name length in bytes (16), name (20).
        int size = 24 + name.Length * 2;
        var buffer = new byte[size];
        bool added = false;
        try
        {
            directory?.DangerousAddRef(ref added);
            fixed (byte* start = buffer)
            {
                *(nint*)(start + 8) = directory?.DangerousGetHandle() ?? 0;
                *(uint*)(start + 16) = (uint)(name.Length * 2);
                fixed (char* chars = name) Buffer.MemoryCopy(chars, start + 20, size - 20, name.Length * 2);
                IoStatusBlock io;
                *(uint*)start = replace ? ReplaceIfExists | Posix | IgnoreReadOnly : 0;
                int status = NtSetInformationFile(handle, &io, start, (uint)size, RenameInformationEx);
                if (status is InvalidParameter or InvalidInfoClass or NotSupported)
                {
                    // File systems without the extended form (FAT, exFAT): classic rename semantics.
                    *(uint*)start = replace ? 1u : 0u;
                    status = NtSetInformationFile(handle, &io, start, (uint)size, RenameInformation);
                }
                return status;
            }
        }
        finally
        {
            if (added) directory!.DangerousRelease();
        }
    }

    /// <summary>
    /// True when the object behind the handle has a single name and the folder holds that name for this same object (the
    /// same volume and 128-bit file ID), so that a rename without a target folder stays in that folder.
    /// </summary>
    internal static bool IsOnlyNamedIn(SafeHandle handle, SafeHandle directory)
    {
        const int FileStandardInfo = 1, FileNameInfo = 2;
        // FILE_STANDARD_INFO: allocation size (0), end of file (8), number of links (16), delete pending (20), directory (21).
        byte* standard = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(handle, FileStandardInfo, standard, 24) || *(uint*)(standard + 16) != 1) return false;
        // FILE_NAME_INFO: the name's length in bytes (0), then the name from the volume's root (4).
        var nameInfo = new byte[4 + 2 * 32768];
        string leaf;
        fixed (byte* info = nameInfo)
        {
            if (!GetFileInformationByHandleEx(handle, FileNameInfo, info, (uint)nameInfo.Length)) return false;
            var path = new string((char*)(info + 4), 0, (int)Math.Min(*(uint*)info / 2, 32768u));
            leaf = path[(path.LastIndexOf('\\') + 1)..];
        }
        if (leaf.Length == 0) return false;
        if (TryOpen(directory, leaf, ReadAttributes | Synchronize, ShareAll, Open, OpenReparsePoint, out var named) < 0)
        {
            named.Dispose();
            return false;
        }
        using (named)
        {
            // FILE_ID_INFO: volume serial number (0, 8 bytes), file ID (8, 16 bytes).
            const int FileIdInfo = 18;
            byte* own = stackalloc byte[24], found = stackalloc byte[24];
            return GetFileInformationByHandleEx(handle, FileIdInfo, own, 24) && GetFileInformationByHandleEx(named, FileIdInfo, found, 24) &&
                new ReadOnlySpan<byte>(own, 24).SequenceEqual(new ReadOnlySpan<byte>(found, 24));
        }
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtSetInformationFile(SafeHandle handle, IoStatusBlock* io, void* information, uint length, int informationClass);

    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateFile(out nint handle, uint access, ObjectAttributes* attributes, IoStatusBlock* io,
        long* allocationSize, uint fileAttributes, uint share, uint disposition, uint options, void* ea, uint eaLength);

    [LibraryImport("ntdll.dll")]
    private static partial int RtlNtStatusToDosError(int status);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeHandle handle, int informationClass, void* buffer, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeHandle handle, int informationClass, void* buffer, uint size);
}
