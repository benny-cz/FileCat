using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Search;

/// <summary>
/// Opens a search candidate for its content without ever waiting on it. On Unix an open of a FIFO blocks until a writer
/// comes: a text Find over a folder with one never finished, could not be stopped, and left FileCat as the pipe's reader;
/// opening a device can also drive it. The candidate must be a regular file before it is opened, it is opened with
/// O_NONBLOCK, and the opened descriptor must still be that regular file. Links are followed, as before, to a regular file
/// only. Windows lists no such special files in a folder; there it opens as before.
/// </summary>
internal static partial class SearchContentFile
{
    /// <summary>The stream, or null when the item is not (or no longer) a regular file; nothing was read then.</summary>
    internal static FileStream? Open(string path, int bufferSize)
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize,
                FileOptions.SequentialScan);
        var before = UnixFiles.Stat(path, followLinks: true) ?? throw Fault.New<IOException>(SearchMsg.ItsFileTypeCannotReadText);
        if (!before.IsRegular) return null;
        int flags = OperatingSystem.IsMacOS() ? 0x4 /* O_NONBLOCK */ | 0x1000000 /* O_CLOEXEC */ : 0x800 /* O_NONBLOCK */ | LinuxOpenFlags.CloseOnExec;
        int fd = OpenNative(path, flags);
        // l10n: technical (the system's own message)
        if (fd < 0) throw new IOException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        try
        {
            if (UnixFiles.Stat(handle) is not { IsRegular: true } opened || opened.Identity != before.Identity)
            {
                handle.Dispose();
                return null;
            }
            return new FileStream(handle, FileAccess.Read, bufferSize);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenNative(string path, int flags);
}
