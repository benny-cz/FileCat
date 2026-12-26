using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using FileCat.Core.Archives;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Archives;

// Observations of this held volume, not permission to enable a format or promise directory-entry durability.
internal sealed record WindowsArchiveVolume(string FileSystem, uint Flags, uint DeviceType, uint DeviceCharacteristics);

internal static unsafe partial class WindowsArchiveNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public nint Status, Information; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo { public uint Type, Characteristics; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    internal static WindowsArchiveVolume Volume(SafeFileHandle directory, bool requirePrivateNtfs = true)
    {
        DeviceInfo device;
        IoStatus io;
        int status = NtQueryVolumeInformationFile(directory, &io, &device, (uint)sizeof(DeviceInfo), 4 /* FileFsDeviceInformation */);
        if (status < 0) throw NtFile.Error(status, ArchivesMsg.QueryArchiveVolumeDeviceText);
        if (io.Information != sizeof(DeviceInfo) || device.Type != 7 /* FILE_DEVICE_DISK (underlying media, not driver type 8) */ ||
            (device.Characteristics & 0x10 /* FILE_REMOTE_DEVICE */) != 0)
            throw Fault.New<NotSupportedException>(ArchivesMsg.HeldArchiveDirectoryNotSupportedLocalText(device.Type, device.Characteristics.ToString("X8", CultureInfo.InvariantCulture), io.Information));
        char* name = stackalloc char[261];
        if (!GetVolumeInformationByHandle(directory, null, 0, out _, out _, out uint flags, name, 261))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        string fileSystem = new(name);
        if (requirePrivateNtfs && (fileSystem != "NTFS" || (flags & 0x8 /* PERSISTENT_ACLS */) == 0 || (flags & 0x80000 /* READ_ONLY_VOLUME */) != 0))
            throw Fault.New<NotSupportedException>(ArchivesMsg.PrivateArchiveStorageCurrentlyImplementedOnlyText);
        if ((flags & 0x80000 /* READ_ONLY_VOLUME */) != 0) throw Fault.New<NotSupportedException>(ArchivesMsg.HeldOutputVolumeReadOnlyText);
        return new(fileSystem, flags, device.Type, device.Characteristics);
    }

    internal static uint Regular(SafeFileHandle handle, long maximumLength, bool artifact, bool mayRename)
    {
        if (GetFileType(handle) != 1 /* FILE_TYPE_DISK */) throw Fault.New<IOException>(ArchivesMsg.ArchiveInputNotDiskFileText);
        StandardInfo info;
        if (!GetFileInformationByHandleEx(handle, 1 /* FileStandardInfo */, &info, (uint)sizeof(StandardInfo)))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        var basic = NtFile.GetBasic(handle);
        // Initial strict storage deliberately refuses every reparse type, including cloud placeholders. Hydration and
        // their provider-specific metadata require qualification before they can be admitted here.
        if (info.Directory != 0 || info.DeletePending != 0 || NtFile.IsDirectory(basic.FileAttributes) || NtFile.IsReparsePoint(basic.FileAttributes))
        {
            var error = Fault.New<IOException>(ArchivesMsg.RegularNonReparseArchiveFileRequiredText);
            Fault.SetReason(error, ArchiveFileProblem.NotRegular);
            throw error;
        }
        if (info.EndOfFile < 0 || info.EndOfFile > maximumLength) throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, ArchivesMsg.ArchiveFileExceedsItsPhysicalByte), ArchivesMsg.ArchiveFileExceedsItsPhysicalByteText);
        if (artifact && info.NumberOfLinks != 1) throw Fault.New<IOException>(ArchivesMsg.PrivateArchiveArtifactMustHaveExactlyText);
        if (mayRename && (basic.FileAttributes & (uint)FileAttributes.ReadOnly) != 0)
            throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.ArchiveFileReadOnlyText);
        return info.NumberOfLinks;
    }

    internal static uint SourceDirectory(SafeFileHandle handle)
    {
        var info = DirectoryObject(handle);
        if (info.Directory == 0 || !NtFile.IsDirectory(NtFile.GetBasic(handle).FileAttributes))
            throw Fault.New<IOException>(ArchivesMsg.NonReparseSourceFolderRequiredText);
        return info.NumberOfLinks;
    }

    // A fixed named $DATA stream on an already reviewed directory. This is not regular-file admission and
    // grants no archive payload IO; its base identity is separately required to match that held directory.
    internal static void DirectoryOriginStream(SafeFileHandle handle) => _ = DirectoryObject(handle);
    private static StandardInfo DirectoryObject(SafeFileHandle handle)
    {
        if (GetFileType(handle) != 1) throw Fault.New<IOException>(ArchivesMsg.DiskObjectRequiredFolderOriginCaptureText);
        StandardInfo info;
        if (!GetFileInformationByHandleEx(handle, 1, &info, (uint)sizeof(StandardInfo)))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (info.DeletePending != 0 || info.NumberOfLinks == 0 || NtFile.IsReparsePoint(NtFile.GetBasic(handle).FileAttributes))
            throw Fault.New<IOException>(ArchivesMsg.LiveNonReparseFolderObjectRequiredText);
        return info;
    }

    internal static byte[] PrivateSecurityDescriptor(string owner)
    {
        // l10n: technical (a security descriptor in its text form)
        var descriptor = new RawSecurityDescriptor($"O:{owner}D:P(A;;FA;;;{owner})(A;;FA;;;SY)");
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    internal static void RequirePrivateSecurity(SafeFileHandle handle, string owner)
        =>RequireScopedPrivateSecurity(handle,owner,false,false);
    internal static void RequirePrivateEditSecurity(SafeFileHandle handle,string owner,bool directory)
        =>RequireScopedPrivateSecurity(handle,owner,directory,!directory);
    private static void RequireScopedPrivateSecurity(SafeFileHandle handle,string owner,bool editDirectory,bool inheritedFile)
    {
        int error = GetSecurityInfo(handle, 1 /* SE_FILE_OBJECT */, 1 | 4 /* OWNER | DACL */, out _, out _, out _, out _, out nint pointer);
        try
        {
            if (error != 0) throw new Win32Exception(error);
            if (pointer == 0) throw Fault.New<IOException>(ArchivesMsg.ArchiveArtifactPermissionsUnavailableText);
            int length = GetSecurityDescriptorLength(pointer);
            if (length <= 0 || length > 64 * 1024) throw Fault.New<IOException>(ArchivesMsg.ArchiveArtifactPermissionsUnsupportedText);
            byte[] bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length);
            var security = new RawSecurityDescriptor(bytes, 0);
            if (security.Owner?.Value != owner || !inheritedFile&&(security.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0 ||
                security.DiscretionaryAcl is not { Count: 2 } acl)
                throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.ArchiveArtifactPermissionsNoLongerPrivateText);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in acl)
                if (entry is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false, AccessMask: 0x1f01ff } ace ||
                    (editDirectory?ace.AceFlags is not (AceFlags.None or (AceFlags.ObjectInherit|AceFlags.ContainerInherit)):
                        inheritedFile?ace.AceFlags is not (AceFlags.None or AceFlags.Inherited):ace.AceFlags!=AceFlags.None)||
                    ace.SecurityIdentifier.Value != owner && ace.SecurityIdentifier.Value != "S-1-5-18" || !seen.Add(ace.SecurityIdentifier.Value))
                    throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.ArchiveArtifactPermissionsNoLongerPrivateText);
        }
        finally { if (pointer != 0) LocalFree(pointer); }
    }

    internal static byte[] ReadOuterSecurity(SafeFileHandle handle)
    {
        // This explicitly includes the readable resource attributes/CAP alongside permissions and the label.
        // It does not imply that audit or other unqueried security state is absent; preservation must address those.
        return ReadSecurity(handle,WindowsArchiveOuterMetadata.QueriedSecurityInformation);
    }

    // A legacy directory is a read-only source namespace, not an output artifact. Ordinary users can review
    // its owner and DACL without the extra label/resource-attribute access needed for output preservation.
    internal static byte[] ReadOwnerDaclSecurity(SafeFileHandle handle)=>ReadSecurity(handle,1|4);

    private static byte[] ReadSecurity(SafeFileHandle handle,uint requested)
    {
        int error = GetSecurityInfo(handle, 1 /* SE_FILE_OBJECT */, requested,
            out _, out _, out _, out _, out nint pointer);
        try
        {
            if (error != 0) throw new Win32Exception(error);
            if (pointer == 0) throw Fault.New<IOException>(ArchivesMsg.ArchivePermissionDescriptorUnavailableText);
            int length = GetSecurityDescriptorLength(pointer);
            if (length <= 0 || length > WindowsArchiveOuterMetadata.MaxSecurityBytes)
                throw Fault.New<IOException>(ArchivesMsg.ArchivePermissionDescriptorExceedsSupportedBoundText);
            byte[] bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length);
            return bytes;
        }
        finally { if (pointer != 0) LocalFree(pointer); }
    }

    internal static void Flush(SafeFileHandle handle)
    {
        if (!FlushFileBuffers(handle)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static void RequireOnlyDataStream(SafeFileHandle handle, long expectedLength)
        => RequireCreationStreams(handle, expectedLength, ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier));

    internal static void RequireCreationStreams(SafeFileHandle handle, long expectedLength, ArchiveOriginSnapshot origin, bool directory = false)
    {
        ArchiveCreationOrigin.RequireSupported(origin);
        RequireSnapshotStreams(handle,expectedLength,origin,directory);
    }

    internal static void RequireSnapshotStreams(SafeFileHandle handle,long expectedLength,ArchiveOriginSnapshot origin,bool directory=false)
    {
        // Closed bounded inventory: exactly the unnamed data and, when required, Zone.Identifier. Never allocate
        // from an untrusted native list size or accept a partial/overflow query as proof that other streams are absent.
        // Edit copies retain an exact opaque origin, including its URLs. Creation keeps its separate aggregation policy.
        if (origin.Format != ArchiveOriginFormat.WindowsZoneIdentifier || origin.State == ArchiveOriginState.Unavailable) throw UnexpectedStreams();
        byte* bytes = stackalloc byte[512]; new Span<byte>(bytes, 512).Clear(); IoStatus io = default;
        int status = NtQueryInformationFile(handle, &io, bytes, 512, 22 /* FileStreamInformation */);
        // Directories need no unnamed $DATA stream. A successful empty inventory proves no named data exists.
        if (directory && status == 0 && io.Information == 0 && origin.State == ArchiveOriginState.Absent) return;
        if (status != 0 || io.Information is < 24 or > 512) throw UnexpectedStreams();
        int total = checked((int)io.Information), offset = 0, count = 0; bool data = false, zone = false;
        while (true)
        {
            if (++count > 2 || offset > total - 24) throw UnexpectedStreams();
            byte* entry = bytes + offset; uint next = *(uint*)entry, length = *(uint*)(entry + 4);
            if ((length & 1) != 0 || length > total - offset - 24 || *(long*)(entry + 16) < 0) throw UnexpectedStreams();
            var name = new ReadOnlySpan<char>((char*)(entry + 24), (int)length / 2); long size = *(long*)(entry + 8);
            if ((length == 0 || name.SequenceEqual("::$DATA")) && !data && size == expectedLength) data = true;
            else if (name.SequenceEqual(":Zone.Identifier:$DATA") && !zone && origin.State == ArchiveOriginState.Present && size == origin.Bytes.Length) zone = true;
            else throw UnexpectedStreams();
            if (next == 0) break;
            if ((next & 7) != 0 || next < 24 + length || next > total - offset - 24) throw UnexpectedStreams();
            offset += (int)next;
        }
        if (!directory && !data || zone != (origin.State == ArchiveOriginState.Present)) throw UnexpectedStreams();
    }
    private static ArchiveWriteException UnexpectedStreams() => Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable,
        ArchivesMsg.NewArchivesCompleteDataRequiredOrigin), ArchivesMsg.NewArchivesCompleteDataRequiredOriginText);

    internal static bool HasNoExtendedAttributes(SafeFileHandle handle)
    {
        uint size = 0;
        IoStatus io = default;
        return NtQueryInformationFile(handle, &io, &size, sizeof(uint), 7 /* FileEaInformation */) == 0 &&
            io.Information == sizeof(uint) && size == 0;
    }

    internal static bool HasNoDistinctShortName(SafeFileHandle handle, string leaf)
    {
        const int ObjectNameNotFound = unchecked((int)0xc0000034);
        byte* bytes = stackalloc byte[32];
        IoStatus io = default;
        int status = NtQueryInformationFile(handle, &io, bytes, 32, 21 /* FileAlternateNameInformation */);
        if (status == ObjectNameNotFound) return true;
        if (status != 0 || io.Information is < 4 or > 32) return false;
        uint length = *(uint*)bytes;
        return length == 0 || (length & 1) == 0 && length <= io.Information - 4 &&
            new ReadOnlySpan<char>((char*)(bytes + 4), (int)length / 2).SequenceEqual(leaf);
    }

    internal static void DeleteExact(SafeFileHandle handle)
    {
        uint flags = 1 | 2; // DELETE | POSIX_SEMANTICS. Never ignore read-only, reopen a path, or use a fallback.
        if (!SetFileInformationByHandle(handle, 21 /* FileDispositionInfoEx */, &flags, sizeof(uint)))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryVolumeInformationFile(SafeFileHandle handle, IoStatus* io, void* buffer, uint size, int informationClass);
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(SafeFileHandle handle, IoStatus* io, void* buffer, uint size, int informationClass);
    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandle(SafeFileHandle handle, char* label, uint labelSize, out uint serial,
        out uint maximumComponentLength, out uint flags, char* fileSystem, uint fileSystemSize);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(SafeFileHandle handle);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, void* buffer, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, void* buffer, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(SafeFileHandle handle);
    [LibraryImport("advapi32.dll")]
    private static partial int GetSecurityInfo(SafeFileHandle handle, int objectType, uint information,
        out nint owner, out nint group, out nint dacl, out nint sacl, out nint descriptor);
    [LibraryImport("advapi32.dll")]
    private static partial int GetSecurityDescriptorLength(nint descriptor);
    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
