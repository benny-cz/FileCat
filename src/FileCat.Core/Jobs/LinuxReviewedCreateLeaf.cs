using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>
/// One reviewed folder or empty-file leaf on local Linux ext4 or macOS APFS, created relative to the held parent: the
/// parent is opened without following a link, must still be the reviewed folder, and the new name never replaces one.
/// </summary>
internal static partial class LinuxReviewedCreateLeaf
{
    private const int WriteOnly = 1;
    private static bool Mac => OperatingSystem.IsMacOS();
    // O_CREAT | O_EXCL, O_NOFOLLOW, O_CLOEXEC and O_DIRECTORY differ between Linux and Darwin.
    private static int CreateNew => Mac ? 0x200 | 0x800 : 0x40 | 0x80;
    private static int NoFollow => Mac ? 0x100 : LinuxOpenFlags.Current.NoFollow;
    private static int CloseOnExec => Mac ? 0x1000000 : LinuxOpenFlags.CloseOnExec;
    private static int DirectoryOnly => Mac ? 0x100000 : LinuxOpenFlags.Current.Directory;

    internal static void CreateDirectory(DestinationPathReview review, string parentPath, string name,
        Action checkpoint, JobJournal journal) => Create(review, parentPath, name, directory: true, checkpoint, journal);

    internal static void CreateEmptyFile(DestinationPathReview review, string parentPath, string name,
        Action checkpoint, JobJournal journal) => Create(review, parentPath, name, directory: false, checkpoint, journal);

    private static void Create(DestinationPathReview review, string parentPath, string name, bool directory,
        Action checkpoint, JobJournal journal)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() || review.CreatesDirectory ||
            !string.Equals(review.Directory, parentPath, StringComparison.Ordinal) ||
            PathUtil.ValidateNewName(name) is not null || System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            throw Fault.New<IOException>(JobsMsg.ReviewedItemNameParentUnavailableNativeText);
        using var parent = Mac ? UnixArchiveNative.PinDirectory(parentPath) : LinuxCopyArtifact.OpenAbsoluteDirectory(parentPath);
        if (Mac ? !UnixIdentifiedRemoval.NativeRenameFileSystem(parent) : !JournalRecovery.IsLocalExt4(parentPath, parent))
            throw Fault.New<IOException>(Mac ? JobsMsg.ReviewedItemCreationRequiresLocalApfsText :
                JobsMsg.ReviewedItemCreationRequiresLocalLinuxText);
        void VerifyParent()
        {
            checkpoint();
            var held = UnixFiles.Stat(parent);
            var named = UnixFiles.Stat(parentPath);
            if (held is not { IsDirectory: true, IsLink: false } ||
                held.Value.Identity.ToString() != review.Identity ||
                named?.Identity != held.Value.Identity ||
                UnixFiles.LinuxMountId(parent) != review.MountId ||
                UnixFiles.LinuxMountId(parentPath) != review.MountId ||
                UnixFiles.RealPath(parentPath) != review.FinalPath)
                throw Fault.New<IOException>(JobsMsg.ReviewedItemParentChangedBeforeCreationText);
        }

        VerifyParent();
        if (UnixFiles.StatChild(parent, name) is not null)
            throw Fault.New<IOException>(JobsMsg.ItemAlreadyOccupiesReviewedNameText);
        int parentFd = checked((int)parent.DangerousGetHandle());
        bool created = false;
        SafeFileHandle? file = null;
        try
        {
            VerifyParent();
            if (directory)
            {
                if (MkdirAt(parentFd, name, 0x1ff) != 0)
                    throw Fault.Attach(new IOException(JobsMsg.ReviewedFolderCouldNotCreatedWithout, Marshal.GetLastPInvokeError()), JobsMsg.ReviewedFolderCouldNotCreatedWithoutText);
                created = true;
            }
            else
            {
                // 0666 less the umask, as any program's new file (F7's folders are 0777 less the umask).
                int fd = OpenAt(parentFd, name, WriteOnly | CreateNew | NoFollow | CloseOnExec, 0x1B6);
                if (fd < 0)
                    throw Fault.Attach(new IOException(JobsMsg.ReviewedEmptyFileCouldNotCreated, Marshal.GetLastPInvokeError()), JobsMsg.ReviewedEmptyFileCouldNotCreatedText);
                file = new SafeFileHandle(fd, ownsHandle: true);
                created = true;
                if (UnixFiles.Stat(file) is not { IsRegular: true, IsLink: false, LinkCount: 1 } opened ||
                    opened.Size != 0 || UnixFiles.LinuxMountId(file) != review.MountId)
                    throw Fault.New<IOException>(JobsMsg.NewEmptyFileCouldNotIdentifiedText);
                UnixArchiveNative.SyncFile(file);
            }
            var child = UnixFiles.StatChild(parent, name);
            if (child is not { IsLink: false } || child.Value.IsDirectory != directory ||
                !directory && !child.Value.IsRegular ||
                file is not null && UnixFiles.Stat(file)?.Identity != child.Value.Identity ||
                UnixFiles.LinuxMountIdChild(parent, name) != review.MountId)
                throw Fault.New<IOException>(JobsMsg.NewItemCouldNotIdentifiedAfterText);
            using var sync = OpenForSync(parentFd);
            UnixArchiveNative.SyncDirectory(sync);
            VerifyParent();
            if (UnixFiles.StatChild(parent, name)?.Identity != child.Value.Identity)
                throw Fault.New<IOException>(JobsMsg.NewItemNameChangedBeforeCompletionText);
        }
        catch
        {
            if (created) journal.RequireRecovery();
            throw;
        }
        finally { file?.Dispose(); }
    }

    private static SafeFileHandle OpenForSync(int parentFd)
    {
        int fd = OpenAt(parentFd, ".", DirectoryOnly | NoFollow | CloseOnExec, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.ReviewedItemParentCouldNotSynced, Marshal.GetLastPInvokeError()), JobsMsg.ReviewedItemParentCouldNotSyncedText);
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAt(int directory, string leaf, uint mode);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
}
