using System.Text.Json;
using FileCat.Core.Archives;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Edit;

public sealed partial class EditSessionStore
{
    private EditCommitCopy PrepareNativeSnapshot(EditSessionRecord record,CancellationToken ct,Action? check)
    {
        void Check(){ct.ThrowIfCancellationRequested();check?.Invoke();}
        Check();using var admission=EditSnapshotAdmission.Acquire(ct);using var root=OpenNativeRoot(ct,false);
        Action? copying=null;
        // The gate admits this copy and covers the objects it makes; the bytes are copied without it, so a large member
        // or a slow read never holds up another edit (a creation has worked this way since `ef5c36d1`). While it is down
        // every process charges this capture as its record says it was admitted, not as the folder measures while it
        // grows. Publishing takes the gate again, and waits longer for it: the bytes are already made.
        var allocation=EditStorageAdmission.Acquire(root,ct);
        try
        {
            using var session=root.OpenDirectory(record.Id,record.SessionDirectoryIdentity,ct);RequireStorage(record,root,session);
            using var source=OpenNativeWorking(record,ct);
            var revision=source.GetRevision()??throw new IOException("The working copy has no native version.");
            admission.ReserveBytes(revision.Length);
            var origin=source.ReadOrigin();Check();
            var usage=MeasureNativeStorageUsage(root,storageLimits,ct);
            allocation.Require(usage,storageLimits,0,1,6,checked(revision.Length+2L*MaxRecordBytes),5*EditStorageAdmission.MetadataPerEntry,
                checked(revision.Length+EditStorageAdmission.CaptureContingency),checked(revision.Length+2L*MaxRecordBytes),ct);
            if(source.GetRevision()!=revision)throw new IOException("The working file changed during storage admission.");
            var capture=session.CreateDirectory("commit-"+Guid.NewGuid().ToString("N"),ct,removable:true);
            EditDirectoryLease? files=null;FileStream? output=null;var records=new List<EditPublishedRecord>(2);
            ISealedEditSnapshot? seal = null;
            try
            {
                files=capture.CreateDirectory("files",ct,removable:true);
                string leaf=Path.GetFileName(record.WorkingPath),path=Path.Combine(files.Path,leaf);
                records.Add(CreateRecordBytes(capture,"capture.json",JsonSerializer.SerializeToUtf8Bytes(new{Version=2,Session=record.Id,
                    SessionRecord=record.StoredRecordSha256,Directory=capture.Identity,Files=files.Identity,Leaf=leaf,
                    Admitted=revision.Length},Json),ct));
                output=files.CreateFile(leaf,ct);
                // Everything this copy needs exists and is admitted: the gate goes, and comes back to publish the receipt.
                // While it is down, this is the only process that can say what this copy still has to write; after a crash
                // nothing says it, and what is left is charged and offered for review instead.
                copying=TrackCopyingCapture(root.Identity,capture.Identity,revision.Length,output.SafeFileHandle);
                allocation.Dispose();allocation=null;
                FileStream Borrow(long length)
                {if(length!=revision.Length)throw new IOException("The snapshot exceeds its storage reservation.");return new(new SafeFileHandle(output.SafeFileHandle.DangerousGetHandle(),ownsHandle:false),FileAccess.ReadWrite);}
                var bytes=WriteWorkingCopy(source,path,ct,revision,check:Check,outputFactory:Borrow);
                output.Flush(true);files.CopyOrigin(output,leaf,origin,ct);
                File.SetLastWriteTimeUtc(output.SafeFileHandle,new DateTime(revision.ModifiedTicks,DateTimeKind.Utc));output.Flush(true);
                Check();
                seal = (fs as IEditCopyPublisher)?.SealSnapshot(files, leaf, output, ct);
                if (seal is not null) output = seal.Payload;
                var observed=files.ObserveSnapshot(output,leaf,ct, protectionRefusal: ArchiveOuterEfs.EditTemporaryOutputUnavailable);
                if(observed.Version.Sha256!=bytes.Sha256||observed.Version.Length!=bytes.Length||observed.Origin.Digest!=origin.Digest||
                    source.GetRevision()!=revision||source.ReadOrigin().Digest!=origin.Digest)
                    throw new IOException("The working file or private snapshot changed during complete capture.");
                Check();source.Dispose();
                // A copy whose bytes are made waits longer for the gate than one asking to start, rather than lose its work.
                allocation=EditStorageAdmission.Acquire(root,ct,TimeSpan.FromMinutes(5));
                records.Add(CreateRecordBytes(capture,"captured.json",JsonSerializer.SerializeToUtf8Bytes(new{Version=1,Session=record.Id,
                    SessionRecord=record.StoredRecordSha256,Directory=capture.Identity,Files=files.Identity,Leaf=leaf,
                    Identity=observed.Version.Identity,Length=bytes.Length,Sha256=bytes.Sha256,Metadata=observed.MetadataDigest,Origin=origin.Digest},Json),ct));
                Check();allocation.Review(ct);string rootIdentity=root.Identity;
                var snapshot=new NativeEditSnapshot(capture,files,output,observed,records.ToArray(),record,admission,
                    token=>OpenCaptureMutation(rootIdentity,token), seal);
                var result=new EditCommitCopy(snapshot,bytes.Crc,TrackLiveCapture(record.Id));admission.Transfer();return result;
            }
            catch
            {
                try { if (seal is null) output?.Dispose(); else seal.Dispose(); }
                finally { try { foreach(var item in records)item.Dispose(); } finally { try { files?.Dispose(); } finally { capture.Dispose(); } } }
                throw; // All uncertain artifacts remain in the recorded session namespace.
            }
        }
        finally{try{copying?.Invoke();}finally{allocation?.Dispose();}}
    }

    // Commit copies this process is making right now, by their storage root and the identity of the capture folder
    // itself (never its name, which is not authority). The storage accounting charges such a capture as its own record
    // says it was admitted, in every process; the free space its copy has yet to write is counted only here, where a
    // live output handle says what is left of it.
    private static readonly Dictionary<(string Root,string Directory),CaptureReservation> Copying=[];
    private sealed class CaptureReservation(long working,SafeFileHandle output)
    {
        // What its copy still has to write: the admitted length less what the held output already holds. The handle is
        // closed when the copy has ended, and any other failure to measure it counts all of the copy as still to come.
        internal long Pending
        {
            get
            {
                try{return Math.Max(0,working-RandomAccess.GetLength(output));}
                catch(ObjectDisposedException){return 0;}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException or
                    NotSupportedException or InvalidOperationException){return working;}
            }
        }
    }
    private static Action TrackCopyingCapture(string root,string directory,long working,SafeFileHandle output)
    {
        var key=(root,directory);
        lock(Copying)
        {
            if(Copying.Count>=256)throw new IOException("Too many commit copies are being made at once. Retry when one finishes; your working files are kept.");
            if(!Copying.TryAdd(key,new(working,output)))throw new IOException("This commit copy is already being made. Your working files are kept.");
        }
        return ()=>{lock(Copying)Copying.Remove(key);};
    }
    private static CaptureReservation? CopyingIn(string root,string directory)
    {lock(Copying)return Copying.TryGetValue((root,directory),out var value)?value:null;}

    // Sessions whose native commit capture is live in this process, counted until each copy is disposed.
    private readonly Dictionary<string,int> liveCaptures=new(StringComparer.Ordinal);
    private Action TrackLiveCapture(string session)
    {
        lock(liveCaptures)liveCaptures[session]=liveCaptures.GetValueOrDefault(session)+1;
        return ()=>{lock(liveCaptures){if(liveCaptures.TryGetValue(session,out int count)){if(count<=1)liveCaptures.Remove(session);else liveCaptures[session]=count-1;}}};
    }
    internal bool HasLiveCapture(string session){lock(liveCaptures)return liveCaptures.ContainsKey(session);}

    private EditStorageMutation OpenCaptureMutation(string expectedRoot,CancellationToken ct)
    {
        RefuseElevatedSession();ct.ThrowIfCancellationRequested();var root=OpenNativeRoot(ct,false);
        try
        {
            if(root.Identity!=expectedRoot)throw new IOException("The captured edit belongs to another native store. Its files are kept.");
            return new(root,EditStorageAdmission.Acquire(root,ct));
        }
        catch{root.Dispose();throw;}
    }
}
