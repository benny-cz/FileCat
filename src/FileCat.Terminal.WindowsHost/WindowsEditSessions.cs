using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Archives;

namespace FileCat.Terminal.WindowsHost;

/// <summary>Desktop's qualified private edit store, with the same native NTFS directory leases.</summary>
internal static class WindowsEditSessions
{
    internal static EditSessionStore Create(string legacyRoot, string nativeRoot, IFileSystemOperations files)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return NativeEditStorage.Compose(NativeEditStorage.Qualified, ArchiveHostRouteFacts.RuntimeIdentifier(),
            legacyRoot, nativeRoot, files, ArchiveHostRouteFacts.FileSystemOf,
            (path, requirePrivate, ct) => WindowsEditDirectoryLease.OpenRoot(path, requirePrivate, ct),
            WindowsEditSaveCopyDestination.Open);
    }
}
