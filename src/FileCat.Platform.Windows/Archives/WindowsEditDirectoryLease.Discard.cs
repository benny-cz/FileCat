using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows.Archives;

internal sealed partial class WindowsEditDirectoryLease
{
    internal override bool CanDiscardReviewedSession=>true;
    internal override EditDirectoryLease OpenDiscardDirectory(string name,string? expected,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.DiscardRequiresPrivateNativeEditNamespaceText);
            var child=OpenOrThrow(directory,name,GenericRead|Delete|0x20000|Synchronize,ShareRead|ShareWrite,Open,
                DirectoryFile|OpenReparsePoint,ArchivesMsg.PinReviewedEditDirectoryDiscardText);
            var result=new WindowsEditDirectoryLease(System.IO.Path.Combine(Path,name),child,owner,true,parent:this,leaf:name,
                removal:RemovalAuthority.DiscardReviewed);
            try
            {
                if(expected is not null&&result.Identity!=expected)throw Fault.New<IOException>(ArchivesMsg.ReviewedEditDirectoryReplacedItsFilesText);
                ReviewCore(ct);return result;
            }
            catch{result.Dispose();throw;}
        }
    }
    internal override FileStream OpenDiscardFile(string name,string? expected,CancellationToken ct)
    {
        lock(Gate)
        {
            RequireOpen();Leaf(name);ReviewCore(ct);
            if(!isPrivate)throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.DiscardRequiresPrivateNativeEditNamespaceText);
            var handle=OpenOrThrow(directory,name,GenericRead|Delete|0x20000|Synchronize,ShareRead,Open,
                NonDirectoryFile|OpenReparsePoint,ArchivesMsg.PinReviewedEditFileDiscardText);
            try
            {
                WindowsArchiveNative.Regular(handle,EditSessionStore.MaxMemberBytes,true,false);
                WindowsArchiveNative.RequirePrivateEditSecurity(handle,owner,false);
                if(expected is not null&&ProtectedHexFile.Identity(handle).ToString()!=expected)
                    throw Fault.New<IOException>(ArchivesMsg.ReviewedEditFileReplacedItsFilesText);
                ReviewCore(ct);return new FileStream(handle,FileAccess.Read);
            }
            catch{handle.Dispose();throw;}
        }
    }
    internal override void ReviewRemoval(FileStream file,string name,ArchiveFileObservation expected,CancellationToken ct,bool working=false)
    {
        lock(Gate)
        {
            if(!ObserveSnapshot(file,name,ct,expected.Version.Length,working).Matches(expected))
                throw Fault.New<IOException>(ArchivesMsg.ReviewedEditFileChangedItsFilesText);
            WindowsArchiveNative.RequireSnapshotStreams(file.SafeFileHandle,expected.Version.Length,expected.Origin);
        }
    }
}
