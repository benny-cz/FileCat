using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives.Unix;

internal static unsafe partial class UnixArchiveNative
{
    internal static SafeFileHandle CreateEditDirectory(SafeFileHandle parent, string leaf, uint user, CancellationToken ct, string? folder = null)
    {
        Leaf(leaf); ct.ThrowIfCancellationRequested();
        if (EditMkdirAt(Fd(parent), leaf, 0x1c0) != 0)
        {
            // EPERM, EACCES or EROFS: the folder refused the entry, so nothing exists that needs review.
            int errno = Marshal.GetLastPInvokeError();
            if (folder is not null && errno is 1 or 13 or 30) throw ArchiveWriteMessages.DestinationDenied(folder, readOnly: errno == 30);
            // EIO and the rest: whether the entry exists is not known, so it is retained for review, with the errno kept.
            throw Unavailable(errno);
        }
        // This new directory is empty: no working bytes are written until its inherited ACL is removed and reviewed.
        var child = ChildDirectory(parent, leaf);
        try
        {
            if (Mac)
            {
                nint acl = AclInit(0);
                if (acl == 0) throw Unavailable();
                try
                {
                    // https://developer.apple.com/library/archive/documentation/System/Conceptual/ManPages_iPhoneOS/man3/acl_set_fd_np.3.html
                    if (EditSetAcl(Fd(child), acl, 0x100 /* ACL_TYPE_EXTENDED */) != 0) throw Unavailable();
                }
                finally { AclFree(acl); }
            }
            if (EditChmod(Fd(child), 0x1c0) != 0) throw Unavailable(Marshal.GetLastPInvokeError());
            RequireEditDirectory(child, user);
            EnumerateSelection(child, _ => throw Unavailable(), ct);
            ct.ThrowIfCancellationRequested(); return child;
        }
        catch { child.Dispose(); throw; } // An uncertain created namespace is retained, never path-deleted.
    }
    internal static void RequireEditDirectory(SafeFileHandle directory, uint user)
    {
        if (UnixFiles.Stat(directory) is not { IsDirectory: true, Owner: var owner, Mode: 0x1c0 } || owner != user)
            throw Unavailable();
        RequireCreationDirectory(directory, user); // Includes native extended-ACL review on Darwin.
    }
    internal static SafeFileHandle CreateEditFile(SafeFileHandle parent, string leaf)
    {
        Leaf(leaf);
        // The held parent was reviewed as private with no inherited Darwin ACL entries. No path-taking open is used.
        int flags=SafeOpen|2|(Mac?0x200|0x800:0x40|0x80);
        // Darwin ARM64 places variadic arguments on the stack. Eight fixed integer slots put mode in that first stack slot.
        // https://developer.apple.com/documentation/xcode/writing-arm64-code-for-apple-platforms
        return Handle(Mac&&RuntimeInformation.ProcessArchitecture==Architecture.Arm64
            ?EditOpenAtMacArm64(Fd(parent),leaf,flags,0,0,0,0,0,0x180):OpenAt(Fd(parent),leaf,flags,0x180));
    }
    internal static void PublishEditFile(SafeFileHandle directory,string source,string target)
    {
        if(RenameExclusive(directory,source,target)==0)return;
        int error=Marshal.GetLastPInvokeError();
        throw Fault.Attach(new IOException(ArchivesMsg.NewEditRecordNameCouldNot,error), ArchivesMsg.NewEditRecordNameCouldNotText);
    }
    /// <summary>
    /// Renames within one held directory without ever replacing the target (renameat2 RENAME_NOREPLACE, renameatx_np
    /// RENAME_EXCL). 0, or -1 with the errno as the last P/Invoke error.
    /// </summary>
    internal static int RenameExclusive(SafeFileHandle directory,string source,string target)
    {
        Leaf(source);Leaf(target);
        return Mac?EditRenameMac(Fd(directory),source,Fd(directory),target,4):EditRenameLinux(Fd(directory),source,Fd(directory),target,1);
    }
    [LibraryImport("libc", EntryPoint="mkdirat", StringMarshalling=StringMarshalling.Utf8, SetLastError=true)]
    private static partial int EditMkdirAt(int parent, string leaf, uint mode);
    [LibraryImport("libc", EntryPoint="fchmod", SetLastError=true)]
    private static partial int EditChmod(int fd, uint mode);
    [LibraryImport("libc", EntryPoint="acl_set_fd_np", SetLastError=true)]
    private static partial int EditSetAcl(int fd, nint acl, int type);
    [LibraryImport("libc",EntryPoint="openat",StringMarshalling=StringMarshalling.Utf8,SetLastError=true)]
    private static partial int EditOpenAtMacArm64(int parent,string leaf,int flags,nint pad3,nint pad4,nint pad5,nint pad6,nint pad7,nuint mode);
    [LibraryImport("libc",EntryPoint="renameat2",StringMarshalling=StringMarshalling.Utf8,SetLastError=true)]
    private static partial int EditRenameLinux(int sourceParent,string source,int targetParent,string target,uint flags);
    [LibraryImport("libc",EntryPoint="renameatx_np",StringMarshalling=StringMarshalling.Utf8,SetLastError=true)]
    private static partial int EditRenameMac(int sourceParent,string source,int targetParent,string target,uint flags);
}
