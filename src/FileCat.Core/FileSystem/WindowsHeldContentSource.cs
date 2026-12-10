using System.Runtime.InteropServices;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>
/// The Windows pin: the file is opened for reading without following a reparse point (a symbolic link or junction is
/// refused, never read through), sharing read, write and delete so other programs are not blocked. It must be an
/// ordinary file, and its identity (volume serial number and 128-bit file ID) tells whether its path still names it.
/// </summary>
public sealed partial class WindowsHeldContentSource : IHeldContentSource
{
    private const uint GenericRead = 0x80000000, ReadAttributes = 0x80;
    private const uint ShareAll = 0x1 | 0x2 | 0x4, OpenExisting = 3, OpenReparsePoint = 0x00200000;
    private const uint AttributeDirectory = 0x10, AttributeReparsePoint = 0x400;
    private readonly SafeFileHandle _file;
    private readonly string _identity;

    private WindowsHeldContentSource(string path, SafeFileHandle file, string identity)
    {
        DisplayName = path;
        _file = file;
        _identity = identity;
    }

    public static WindowsHeldContentSource Open(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This content pin is Windows-only.");
        var file = CreateFile(path, GenericRead, ShareAll, 0, OpenExisting, OpenReparsePoint, 0);
        if (file.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            file.Dispose();
            throw new IOException($"The selected file cannot be opened (Windows error {error}: " +
                Marshal.GetPInvokeErrorMessage(error) + ").", error);
        }
        try
        {
            uint attributes = Attributes(file);
            if ((attributes & AttributeDirectory) != 0) throw new IOException("The selected item is a folder, not a file.");
            if ((attributes & AttributeReparsePoint) != 0)
                throw new IOException("The selected file is a link or another reparse point; it is not read through.");
            return new WindowsHeldContentSource(path, file, Identity(file));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public string DisplayName { get; }
    public string? LocalPath => null; // No path-based edit authority follows from this read-only pin.
    public bool CanSeek => true;
    public long Length => RandomAccess.GetLength(_file);

    public int Read(long offset, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        return RandomAccess.Read(_file, buffer, offset);
    }

    public ContentRevision? GetRevision() =>
        new(RandomAccess.GetLength(_file), File.GetLastWriteTimeUtc(_file).Ticks, _identity);

    public bool IsStillNamed()
    {
        try
        {
            using var named = CreateFile(DisplayName, ReadAttributes, ShareAll, 0, OpenExisting, OpenReparsePoint, 0);
            return !named.IsInvalid && Identity(named) == _identity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    public void Dispose() => _file.Dispose();

    private static unsafe uint Attributes(SafeFileHandle file)
    {
        // FILE_ATTRIBUTE_TAG_INFO: DWORD FileAttributes, DWORD ReparseTag.
        uint* info = stackalloc uint[2];
        if (!GetFileInformationByHandleEx(file, 9 /* FileAttributeTagInfo */, info, 8))
            throw new IOException("The file's attributes are unavailable.", Marshal.GetLastPInvokeError());
        return info[0];
    }

    private static unsafe string Identity(SafeFileHandle file)
    {
        // FILE_ID_INFO: ULONGLONG VolumeSerialNumber, FILE_ID_128 FileId.
        byte* info = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(file, 18 /* FileIdInfo */, info, 24))
            throw new IOException("The file's identity is unavailable.", Marshal.GetLastPInvokeError());
        return Convert.ToHexString(new ReadOnlySpan<byte>(info, 24));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, void* buffer, uint size);
}
