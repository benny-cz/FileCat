using System.Security.AccessControl;
using System.Security.Principal;
using FileCat.Core.Edit;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Core.Resources;
using FileCat.Core.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows.Archives;

/// <summary>Unregistered edit namespace primitives. Created children have explicit protected ACLs before working bytes exist.</summary>
internal sealed partial class WindowsEditDirectoryLease : EditDirectoryLease
{
    private readonly SafeFileHandle directory;
    private readonly LocalIconFileLease? rootPins;
    private readonly WindowsEditDirectoryLease? parent;
    private readonly IDisposable? parentOwner;
    private readonly string? leaf;
    private readonly string owner;
    private readonly byte[] security;
    private readonly bool isPrivate;
    private enum RemovalAuthority { None,Created,DiscardReviewed }
    private readonly RemovalAuthority removal;
    internal override string Path { get; }
    internal override string Identity { get; }
    internal override SafeFileHandle Handle => directory;

    private WindowsEditDirectoryLease(string path,SafeFileHandle directory,string owner,bool isPrivate,
        LocalIconFileLease? rootPins=null,WindowsEditDirectoryLease? parent=null,string? leaf=null,RemovalAuthority removal=RemovalAuthority.None)
    {
        Path=path;this.directory=directory;this.owner=owner;this.isPrivate=isPrivate;this.rootPins=rootPins;this.parent=parent;this.leaf=leaf;this.removal=removal;
        try
        {
            parentOwner=parent?.RetainForChild();Identity=ProtectedHexFile.Identity(directory).ToString();
            // l10n: technical (a security descriptor in its text form)
            var descriptor=new RawSecurityDescriptor($"O:{owner}D:P(A;OICI;FA;;;{owner})(A;OICI;FA;;;SY)");
            security=new byte[descriptor.BinaryLength];descriptor.GetBinaryForm(security,0);
            ReviewCore(default);
        }
        catch { directory.Dispose();rootPins?.Dispose();parentOwner?.Dispose();throw; }
    }
    internal static WindowsEditDirectoryLease OpenRoot(string path,bool requirePrivate,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows())throw Fault.New<PlatformNotSupportedException>(ArchivesMsg.NativeWindowsEditStorageRequiredText);
        if(WindowsTokenAuthority.IsHighIntegrity)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.EditStorageRequiresUnelevatedFileCatProcessText);
        string full=System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        var pins=LocalIconFileLease.TryOpenDirectory(full,LeaseLinks.Refuse,removable:true)
            ??throw Fault.New<IOException>(ArchivesMsg.EditRootCannotPinnedWithoutFollowingText);
        SafeFileHandle? handle=null;
        try
        {
            handle=OpenOrThrow(null,@"\??\"+full,GenericRead|0x20000|Synchronize,ShareRead|ShareWrite,Open,
                DirectoryFile|OpenReparsePoint,ArchivesMsg.OpenNativeEditRootText);
            using var identity=WindowsIdentity.GetCurrent();string owner=identity.User?.Value??throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.EditOwnerUnavailableText);
            var result=new WindowsEditDirectoryLease(full,handle,owner,requirePrivate,pins);handle=null;return result;
        }
        catch { handle?.Dispose();pins.Dispose();throw; }
    }
    protected override void ReviewCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();WindowsArchiveNative.SourceDirectory(directory);
        if(ProtectedHexFile.Identity(directory).ToString()!=Identity)throw Fault.New<IOException>(ArchivesMsg.HeldEditDirectoryChangedText);
        if(parent is not null)
        {
            parent.ReviewRetained(ct);
            using var named=OpenOrThrow(parent.Handle,leaf!,ReadAttributes|Synchronize,ShareAll,Open,DirectoryFile|OpenReparsePoint,ArchivesMsg.ReviewNativeEditDirectoryText);
            WindowsArchiveNative.SourceDirectory(named);
            if(ProtectedHexFile.Identity(named).ToString()!=Identity)throw Fault.New<IOException>(ArchivesMsg.EditDirectoryNameIdentifiesDifferentObjectText);
        }
        else if(rootPins is null||ProtectedHexFile.Identity(rootPins.LastHandle).ToString()!=Identity)
            throw Fault.New<IOException>(ArchivesMsg.PinnedEditRootChangedText);
        if(isPrivate)WindowsArchiveNative.RequirePrivateEditSecurity(directory,owner,true);
    }
    internal override EditDirectoryLease CreateDirectory(string name,CancellationToken ct,bool removable=false)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            int status=TryOpen(directory,name,GenericRead|GenericWrite|0x20000|Synchronize|(removable?Delete:0),ShareRead|ShareWrite|(removable?ShareDelete:0),Create,
                DirectoryFile|OpenReparsePoint,out var child,(uint)FileAttributes.Directory,security);
            if(status<0){child.Dispose();throw Error(status,ArchivesMsg.CreatePrivateEditDirectoryText);}
            var result=new WindowsEditDirectoryLease(System.IO.Path.Combine(Path,name),child,owner,true,parent:this,leaf:name,
                removal:removable?RemovalAuthority.Created:RemovalAuthority.None);
            try{ReviewCore(ct);return result;}catch{result.Dispose();throw;}
        }
    }
    internal override EditDirectoryLease OpenDirectory(string name,string? expected,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            var child=OpenOrThrow(directory,name,GenericRead|0x20000|Synchronize,ShareRead|ShareWrite,Open,
                DirectoryFile|OpenReparsePoint,ArchivesMsg.OpenPrivateEditDirectoryText);
            var result=new WindowsEditDirectoryLease(System.IO.Path.Combine(Path,name),child,owner,true,parent:this,leaf:name);
            try
            {
                if(expected is not null&&result.Identity!=expected)throw Fault.New<IOException>(ArchivesMsg.SavedEditDirectoryIdentityChangedText);
                ReviewCore(ct);return result;
            }
            catch{result.Dispose();throw;}
        }
    }
    internal override FileStream CreateFile(string name,CancellationToken ct)=>OpenFileCore(name,null,true,ct);
    internal override FileStream OpenSharedRecord(string name,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.EditRecordsNeedPrivateEditDirectoryText);
            var file=OpenOrThrow(directory,name,GenericRead|Synchronize,ShareAll,Open,NonDirectoryFile|OpenReparsePoint,ArchivesMsg.ReadHeldEditRecordText);
            try
            {
                WindowsArchiveNative.Regular(file,FileCat.Core.Edit.EditSessionStore.MaxMemberBytes,artifact:true,mayRename:false);
                WindowsArchiveNative.RequirePrivateSecurity(file,owner);ReviewCore(ct);return new(file,FileAccess.Read);
            }
            catch{file.Dispose();throw;}
        }
    }
    internal override FileStream OpenFile(string name,string? expected,CancellationToken ct)=>OpenFileCore(name,expected,false,ct);
    internal override FileStream OpenWorkingFile(string name,CancellationToken ct)=>OpenWorkingFileCore(name,ShareRead,ct);
    internal override FileStream OpenWorkingFileForReview(string name,CancellationToken ct)=>OpenWorkingFileCore(name,ShareAll,ct);
    private FileStream OpenWorkingFileCore(string name,uint share,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.WorkingBytesNeedPrivateEditDirectoryText);
            var handle=OpenOrThrow(directory,name,GenericRead|0x20000|Synchronize,share,Open,NonDirectoryFile|OpenReparsePoint,ArchivesMsg.OpenPrivateEditorWorkingFileText);
            var file=new FileStream(handle,FileAccess.Read);
            try{ReviewWorkingFile(file,name,ct);return file;}
            // Opened, then its name went (an editor's save that deletes, then creates): changed, not missing.
            catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException)
            {file.Dispose();throw Fault.New<IOException>(ArchivesMsg.WorkingCopyChangedWhileItOpenedText,error);}
            catch{file.Dispose();throw;}
        }
    }
    internal override ContentRevision ReviewWorkingFile(FileStream file,string name,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.WorkingBytesNeedPrivateEditDirectoryText);
            WindowsArchiveNative.Regular(file.SafeFileHandle,EditSessionStore.MaxMemberBytes,true,false);
            WindowsArchiveNative.RequirePrivateEditSecurity(file.SafeFileHandle,owner,false);
            var identity=ProtectedHexFile.Identity(file.SafeFileHandle);var facts=GetBasic(file.SafeFileHandle);
            using var named=OpenOrThrow(directory,name,ReadAttributes|Synchronize,ShareAll,Open,NonDirectoryFile|OpenReparsePoint,ArchivesMsg.ReviewEditorWorkingFileNameText);
            if(ProtectedHexFile.Identity(named)!=identity)throw Fault.New<IOException>(ArchivesMsg.EditorReplacedWorkingFileDuringItsText);
            ReviewCore(ct);
            return new(RandomAccess.GetLength(file.SafeFileHandle),DateTime.FromFileTimeUtc(facts.LastWriteTime).Ticks,
                FormattableString.Invariant($"{identity}:{facts.CreationTime}:{facts.ChangeTime}:{facts.FileAttributes}"));
        }
    }
    internal override IReadOnlyList<string> Names(CancellationToken ct)
        =>Names(ct,100000);
    internal override IReadOnlyList<string> Names(CancellationToken ct,int maximum)
    {lock(Gate){if(maximum is <0 or >100000)throw new ArgumentOutOfRangeException(nameof(maximum));RequireOpen();ReviewCore(ct);var names=List(directory,maximum,ct);ReviewCore(ct);return names.Select(entry=>entry.Name).ToArray();}}
    internal override ArchiveOriginSnapshot ReadOrigin(FileStream file,string name,CancellationToken ct)
        => ReadOriginCore(file, name, ct, null);

    internal override ArchiveOriginSnapshot ReadOutputOrigin(FileStream file, string leaf, CancellationToken ct, LocalizedText refusal)
        => ReadOriginCore(file, leaf, ct, refusal);

    private ArchiveOriginSnapshot ReadOriginCore(FileStream file, string name, CancellationToken ct, LocalizedText? protectionRefusal)
    {
        lock(Gate)
        {
            void CheckProtection(SafeFileHandle? stream = null)
            {
                if (protectionRefusal is null) return;
                ArchiveOuterEfs.RequireClear(file.SafeFileHandle, protectionRefusal);
                if (stream is not null) ArchiveOuterEfs.RequireClear(stream, protectionRefusal);
            }
            CheckProtection();
            ReviewWorkingFile(file,name,ct);var identity=ProtectedHexFile.Identity(file.SafeFileHandle);
            int status=TryOpen(directory,name+":Zone.Identifier",GenericRead|Synchronize,ShareAll,Open,
                NonDirectoryFile|OpenReparsePoint,out var origin);
            using(origin)
            {
                if(status==NameNotFound)
                {
                    CheckProtection();
                    return ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier);
                }
                if(status<0)throw Error(status,ArchivesMsg.ReadNativeEditDownloadMarkText);
                WindowsArchiveNative.Regular(origin,ArchiveOriginSnapshot.MaxBytes,false,false);
                if(ProtectedHexFile.Identity(origin)!=identity)throw Fault.New<IOException>(ArchivesMsg.EditDownloadMarkBelongsToAnotherText);
                byte[] bytes=new byte[checked((int)RandomAccess.GetLength(origin))];int offset=0;
                while(offset<bytes.Length)
                {
                    ct.ThrowIfCancellationRequested(); CheckProtection(origin);
                    int read=RandomAccess.Read(origin,bytes.AsSpan(offset),offset);
                    CheckProtection(origin);
                    if(read<=0)throw Fault.New<IOException>(ArchivesMsg.EditDownloadMarkEndedDuringReviewText);offset+=read;
                }
                if(RandomAccess.GetLength(origin)!=bytes.Length)throw Fault.New<IOException>(ArchivesMsg.EditDownloadMarkChangedDuringReviewText);
                ReviewWorkingFile(file,name,ct); CheckProtection(origin);
                return ArchiveOriginSnapshot.Present(ArchiveOriginFormat.WindowsZoneIdentifier,bytes);
            }
        }
    }
    internal override void CopyOrigin(FileStream file,string name,ArchiveOriginSnapshot origin,CancellationToken ct)
    {lock(Gate){ReviewWorkingFile(file,name,ct);WindowsArchiveEditOrigin.Copy(file,directory,name,origin,ct);ReviewWorkingFile(file,name,ct);}}
    internal override void DeleteSnapshot(FileStream file,string name,ArchiveFileObservation expected,CancellationToken ct,bool working=false)
    {
        lock(Gate)
        {
            ReviewRemoval(file,name,expected,ct,working);
            try{WindowsArchiveNative.DeleteExact(file.SafeFileHandle);file.Dispose();}
            catch(System.ComponentModel.Win32Exception error){throw Fault.New<IOException>(ArchivesMsg.PrivateEditFileNotRemovedText(PathValue.Local(Path)),error);}
        }
    }
    internal override bool CanRemoveOwnedDirectories=>true;
    internal override void RemoveEmpty(CancellationToken ct)
    {
        lock(Gate)
        {
            RequireNoChildren();ReviewCore(ct);
            if(!isPrivate||removal==RemovalAuthority.None||parent is null||leaf is null)throw Fault.New<IOException>(ArchivesMsg.ThisLiveScopeHasNoNativeText);
            if(Names(ct).Count!=0)throw Fault.New<IOException>(ArchivesMsg.PrivateEditDirectoryNotEmptyText(PathValue.Local(Path)));
            // DELETE was granted at creation or explicit fresh discard review. Keep that object through disposition.
            parent.ReviewRetained(ct);
            using(var named=OpenOrThrow(parent.Handle,leaf,ReadAttributes|Synchronize,ShareAll,Open,DirectoryFile|OpenReparsePoint,ArchivesMsg.ReviewEmptyEditDirectoryText))
                if(ProtectedHexFile.Identity(named).ToString()!=Identity)throw Fault.New<IOException>(ArchivesMsg.DirectoryNameChangedItsFilesKeptText);
            if(List(directory).Count!=0)throw Fault.New<IOException>(ArchivesMsg.NewChildInPrivateEditDirectoryText(PathValue.Local(Path)));
            ct.ThrowIfCancellationRequested();
            try{WindowsArchiveNative.DeleteExact(directory);directory.Dispose();}
            catch(System.ComponentModel.Win32Exception error){throw Fault.New<IOException>(ArchivesMsg.EmptyPrivateEditDirectoryNotRemovedText(PathValue.Local(Path)),error);}
            Dispose();
        }
    }
    internal override string Identify(SafeFileHandle file)
    {WindowsArchiveNative.Regular(file,FileCat.Core.Edit.EditSessionStore.MaxMemberBytes,true,false);WindowsArchiveNative.RequirePrivateSecurity(file,owner);return ProtectedHexFile.Identity(file).ToString();}
    // A file the user's editor wrote: an editor that saves by replacing it makes a new object that inherits the private
    // directory's permissions instead of carrying FileCat's own protected ones, which this build's working-file review
    // has always accepted (and which is what the directory's privacy, reviewed here too, is for).
    internal override string IdentifyWorking(SafeFileHandle file)
    {WindowsArchiveNative.Regular(file,FileCat.Core.Edit.EditSessionStore.MaxMemberBytes,true,false);WindowsArchiveNative.RequirePrivateEditSecurity(file,owner,false);return ProtectedHexFile.Identity(file).ToString();}
    internal override void PublishNewFile(FileStream file,string source,string target,EditFileVersion expected,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(source);Leaf(target);ReviewCore(ct);
            if(!isPrivate||source==target||Inspect(file,ct)!=expected)throw Fault.New<IOException>(ArchivesMsg.NewEditRecordDoesNotMatchText);
            using(var named=OpenOrThrow(directory,source,ReadAttributes|Synchronize,ShareAll,Open,NonDirectoryFile|OpenReparsePoint,ArchivesMsg.ReviewNewEditRecordText))
                if(ProtectedHexFile.Identity(named).ToString()!=expected.Identity)throw Fault.New<IOException>(ArchivesMsg.EditRecordsSourceNameChangedText);
            file.Flush(true);WindowsArchiveNative.Flush(file.SafeFileHandle);ct.ThrowIfCancellationRequested();
            Rename(file.SafeFileHandle,directory,target,replace:false);
            ReviewCore(CancellationToken.None);
            using(var named=OpenOrThrow(directory,target,ReadAttributes|Synchronize,ShareAll,Open,NonDirectoryFile|OpenReparsePoint,ArchivesMsg.ReviewPublishedEditRecordText))
                if(ProtectedHexFile.Identity(named).ToString()!=expected.Identity)throw Fault.New<IOException>(ArchivesMsg.PublishedEditRecordNeedsReviewText);
            if(Inspect(file,CancellationToken.None)!=expected)throw Fault.New<IOException>(ArchivesMsg.PublishedEditRecordBytesChangedText);
        }
    }
    private FileStream OpenFileCore(string name,string? expected,bool create,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.WorkingBytesNeedPrivateEditDirectoryText);
            byte[]? fileSecurity=null;
            // l10n: technical (a security descriptor in its text form)
            if(create){var descriptor=new RawSecurityDescriptor($"O:{owner}D:P(A;;FA;;;{owner})(A;;FA;;;SY)");fileSecurity=new byte[descriptor.BinaryLength];descriptor.GetBinaryForm(fileSecurity,0);}
            int status=TryOpen(directory,name,GenericRead|0x20000|Synchronize|(create?GenericWrite|Delete:0),ShareRead,create?Create:Open,
                NonDirectoryFile|OpenReparsePoint,out var file,(uint)FileAttributes.Normal,fileSecurity);
            if(status<0){file.Dispose();throw Error(status,ArchivesMsg.OpenPrivateEditFileText);}
            try
            {
                WindowsArchiveNative.Regular(file,FileCat.Core.Edit.EditSessionStore.MaxMemberBytes,artifact:true,mayRename:false);
                WindowsArchiveNative.RequirePrivateSecurity(file,owner);
                if(expected is not null&&ProtectedHexFile.Identity(file).ToString()!=expected)throw Fault.New<IOException>(ArchivesMsg.PrivateEditFileIdentityChangedText);
                ReviewCore(ct);return new(file,create?FileAccess.ReadWrite:FileAccess.Read);
            }
            catch{file.Dispose();throw;}
        }
    }
    protected override void CloseCore()
    {try{directory.Dispose();}finally{try{rootPins?.Dispose();}finally{parentOwner?.Dispose();}}}
}
