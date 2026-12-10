using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>Read-only comparison of a Windows copy receipt with an ordinary local name; never cleanup authority.</summary>
internal static unsafe partial class WindowsCopyArtifactObservation
{
    private const uint ReadAttributes = 0x80, ShareAll = 7, OpenExisting = 3, OpenReparsePoint = 0x00200000;

    internal static CopyArtifactPresence Observe(CopyArtifactReceipt receipt)
    {
        if (!OperatingSystem.IsWindows() || receipt.BirthStamp is not { Length: 16 } birth ||
            !birth.All(char.IsAsciiHexDigit) || receipt.ExpectedLength is not >= 0 ||
            !Path.IsPathFullyQualified(receipt.Artifact) || receipt.Artifact.StartsWith(@"\\", StringComparison.Ordinal))
            return CopyArtifactPresence.Unavailable;
        try
        {
            string path = Path.GetFullPath(receipt.Artifact);
            var root = Path.GetPathRoot(path);
            if (root is null || new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return CopyArtifactPresence.Unavailable;
            PathUtil.RequireOrdinaryWindowsPath(path, allowMissing: false);
            var first = Read(path);
            if (first is null) return CopyArtifactPresence.Unavailable;
            PathUtil.RequireOrdinaryWindowsPath(path, allowMissing: false);
            var second = Read(path);
            if (second is null || first != second) return CopyArtifactPresence.Unavailable;
            return string.Equals(first.Value.Identity, receipt.Identity, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(first.Value.CreationTime, birth, StringComparison.OrdinalIgnoreCase)
                ? CopyArtifactPresence.Matching : CopyArtifactPresence.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return CopyArtifactPresence.Unavailable; }
    }

    internal static CopyDirectoryPresence ObserveDirectory(CopyDirectoryReceipt receipt)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(receipt.Path) ||
            receipt.Path.StartsWith(@"\\", StringComparison.Ordinal) || receipt.Identity.Length == 0)
            return CopyDirectoryPresence.Unavailable;
        try
        {
            string path = Path.GetFullPath(receipt.Path);
            string? root = Path.GetPathRoot(path);
            if (root is null || new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return CopyDirectoryPresence.Unavailable;
            PathUtil.RequireOrdinaryWindowsPath(path, allowMissing: false);
            string? first = ReadDirectoryIdentity(path);
            if (first is null) return CopyDirectoryPresence.Unavailable;
            PathUtil.RequireOrdinaryWindowsPath(path, allowMissing: false);
            string? second = ReadDirectoryIdentity(path);
            if (!string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
                return CopyDirectoryPresence.Unavailable;
            return string.Equals(first, receipt.Identity, StringComparison.OrdinalIgnoreCase)
                ? CopyDirectoryPresence.Matching : CopyDirectoryPresence.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return CopyDirectoryPresence.Unavailable; }
    }

    private static string? ReadDirectoryIdentity(string path)
    {
        string native = path.Length >= 248 ? @"\\?\" + path : path;
        using var folder = CreateFile(native, ReadAttributes, ShareAll, 0, OpenExisting,
            OpenReparsePoint | 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, 0);
        if (folder.IsInvalid) return null;
        uint* tag = stackalloc uint[2];
        if (!GetFileInformationByHandleEx(folder, 9 /* FileAttributeTagInfo */, tag, 8) ||
            (tag[0] & (uint)FileAttributes.Directory) == 0 ||
            (tag[0] & (uint)FileAttributes.ReparsePoint) != 0)
            return null;
        byte* id = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(folder, 18 /* FileIdInfo */, id, 24)) return null;
        ulong volume = *(ulong*)id;
        string fileId = Convert.ToHexString(new ReadOnlySpan<byte>(id + 8, 16));
        return volume == 0 || fileId.All(digit => digit == '0') ? null : $"{volume:X16}:{fileId}";
    }

    /// <summary>A bounded prompt fact only. The native retirement must claim and recheck the file again.</summary>
    internal static long? ReviewIncomplete(CopyArtifactReceipt receipt)
    {
        if (receipt.ExpectedLength is not > 0 || receipt.BirthStamp is not { Length: 16 } ||
            Observe(receipt) != CopyArtifactPresence.Matching) return null;
        try
        {
            string root = Path.GetPathRoot(receipt.Artifact)!;
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") return null;
            PathUtil.RequireOrdinaryWindowsPath(receipt.Artifact, allowMissing: false);
            var current = Read(receipt.Artifact);
            return current is { Links: 1, Length: >= 0 and < 67108864 } facts &&
                facts.Length < receipt.ExpectedLength &&
                string.Equals(facts.Identity, receipt.Identity, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(facts.CreationTime, receipt.BirthStamp, StringComparison.OrdinalIgnoreCase)
                ? facts.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private static Observation? Read(string path)
    {
        string native = path.Length >= 248 ? @"\\?\" + path : path;
        using var file = CreateFile(native, ReadAttributes, ShareAll, 0, OpenExisting, OpenReparsePoint, 0);
        if (file.IsInvalid) return null;
        uint* tag = stackalloc uint[2];
        if (!GetFileInformationByHandleEx(file, 9 /* FileAttributeTagInfo */, tag, 8) ||
            (tag[0] & ((uint)FileAttributes.Directory | (uint)FileAttributes.ReparsePoint)) != 0)
            return null;
        byte* id = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(file, 18 /* FileIdInfo */, id, 24)) return null;
        ulong volume = *(ulong*)id;
        string fileId = Convert.ToHexString(new ReadOnlySpan<byte>(id + 8, 16));
        if (volume == 0 || fileId.All(digit => digit == '0')) return null;
        long* basic = stackalloc long[5];
        if (!GetFileInformationByHandleEx(file, 0 /* FileBasicInfo */, basic, 40)) return null;
        byte* standard = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(file, 1 /* FileStandardInfo */, standard, 24) ||
            standard[20] != 0 || standard[21] != 0) return null;
        return new($"{volume:X16}:{fileId}", unchecked((ulong)basic[0]).ToString("X16"),
            *(long*)(standard + 8), *(uint*)(standard + 16));
    }

    private readonly record struct Observation(string Identity, string CreationTime, long Length, uint Links);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, void* buffer, uint size);
}
