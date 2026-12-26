using System.Runtime.InteropServices;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Creates private Linux state folders through held, no-follow parents.</summary>
internal static partial class LinuxGuardedPrivateDirectories
{
    internal static void Ensure(string path, Action<string>? beforeCreate = null)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(path) || path != Path.GetFullPath(path))
            throw Fault.New<IOException>(FileSystemMsg.NormalizedAbsoluteLinuxStateFolderRequiredText);
        PathUtil.RefuseAmbiguousUnixName(path);
        using var root = UnixArchiveNative.PinDirectory("/");
        SafeFileHandle current = root;
        string visible = "/";
        try
        {
            foreach (string leaf in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                UnixArchiveNative.Leaf(leaf);
                string nextVisible = Path.Join(visible, leaf);
                var existing = UnixFiles.StatChild(current, leaf);
                if (existing is { IsLink: true } || existing is { IsDirectory: false })
                    throw Fault.New<IOException>(FileSystemMsg.LinuxStateFolderPathContainsLinkText);
                if (existing is null) beforeCreate?.Invoke(nextVisible);
                SafeFileHandle next;
                if (existing is null)
                {
                    try
                    {
                        next = UnixArchiveNative.CreateEditDirectory(current, leaf,
                            UnixPermissions.CurrentUserId, CancellationToken.None);
                    }
                    catch (ArchiveWriteException error) when (error.InnerException is IOException { HResult: 17 })
                    {
                        // Another cooperating launcher may have created exactly this leaf after our lookup.
                        next = UnixArchiveNative.ChildDirectory(current, leaf);
                        if (UnixFiles.Stat(next) is not { IsDirectory: true, Mode: 0x1c0 } raced ||
                            raced.Owner != UnixPermissions.CurrentUserId)
                        {
                            next.Dispose();
                            throw Fault.New<IOException>(FileSystemMsg.CompetingLinuxStateFolderNotPrivateText);
                        }
                    }
                }
                else next = UnixArchiveNative.ChildDirectory(current, leaf);
                if (!ReferenceEquals(current, root)) current.Dispose();
                current = next;
                visible = nextVisible;
            }
            if (UnixFiles.Stat(current) is not { IsDirectory: true, IsLink: false } held ||
                held.Owner != UnixPermissions.CurrentUserId)
                throw Fault.New<IOException>(FileSystemMsg.LinuxStateFolderNotOwnedByText);
            if (FChmod(checked((int)current.DangerousGetHandle()), 0x1c0) != 0)
                throw Fault.Attach(new IOException(FileSystemMsg.LinuxStateFolderCouldNotMade, Marshal.GetLastPInvokeError()), FileSystemMsg.LinuxStateFolderCouldNotMadeText);
            if (UnixFiles.Stat(current) is not { Mode: 0x1c0 })
                throw Fault.New<IOException>(FileSystemMsg.LinuxStateFolderDidNotRetainText);
            if (!LinuxGuardedStateVolume.Matches(path, current))
                throw Fault.New<IOException>(FileSystemMsg.GuardedLinuxStateFolderRequiresLocalText);
            // A moved parent can still be used safely by its descriptor, but no later path writer may use its old name.
            using var named = UnixArchiveNative.PinDirectory(path);
            if (UnixFiles.Stat(named)?.Identity != held.Identity ||
                !LinuxGuardedStateVolume.Matches(path, current) ||
                !LinuxGuardedStateVolume.Matches(path, named))
                throw Fault.New<IOException>(FileSystemMsg.LinuxStateFolderMovedDuringStartupText);
        }
        finally { if (!ReferenceEquals(current, root)) current.Dispose(); }
    }

    [LibraryImport("libc", EntryPoint = "fchmod", SetLastError = true)]
    private static partial int FChmod(int descriptor, uint mode);
}
