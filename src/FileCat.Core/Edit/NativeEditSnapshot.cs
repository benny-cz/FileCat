using FileCat.Core.Archives;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>Parent-owned immutable bytes. Jobs receive bounded read views over this object, never a path reopen.</summary>
internal sealed class NativeEditSnapshot(EditDirectoryLease capture,EditDirectoryLease directory,FileStream file,ArchiveFileObservation expected,
    EditPublishedRecord[] records,EditSessionRecord session,EditSnapshotAdmission admission,
    Func<CancellationToken,EditStorageMutation> acquireMutation,ISealedEditSnapshot? seal):IArchiveOwnedEditInput,IRetainedEditUpload,IDisposable
{
    private readonly object gate=new();
    private readonly List<EditPublishedRecord> ownedRecords=records.ToList();
    private bool disposed;
    private bool savedCopyHold;
    internal ArchiveFileObservation Expected { get; }=expected;
    internal string DirectoryPath=>directory.Path;
    public string SourcePath { get; }=Path.Combine(directory.Path,expected.LeafName);
    public string ObjectIdentity=>Expected.Version.Identity;
    ArchiveFileObservation IArchiveRetainedFile.Observe(CancellationToken ct)=>Review(ct);
    void IArchiveRetainedFile.Review(ArchiveFileObservation reviewed,CancellationToken ct)
    {if(!Expected.Matches(reviewed))throw Changed();Review(ct);}
    Stream IArchiveRetainedFile.OpenReadView(ArchiveFileObservation reviewed,CancellationToken ct)=>OpenRead(reviewed,ct);
    internal void RequireSession(EditSessionRecord record)
    {lock(gate){Live();if(record.Id!=session.Id||record.StoredRecordSha256!=session.StoredRecordSha256)throw Changed();}}
    internal string CaptureIdentity=>capture.Identity;
    internal void AttachSavedCopy(EditSaveCopyIntent intent,CancellationToken ct)
    {
        lock(gate)Live();
        // A root writer always precedes the snapshot lock, including during disposal.
        using var mutation=acquireMutation(ct);
        lock(gate)
        {
            mutation.Review(ct);Review(ct);intent.RequireSource(session,capture.Identity,Expected);
            if(savedCopyHold)throw Fault.New<IOException>(EditMsg.ThisCapturedEditAlreadyHasSavedText);
            string storage=Path.GetDirectoryName(Path.GetDirectoryName(capture.Path)!)!;
            string destination=Path.TrimEndingDirectorySeparator(intent.DestinationDirectory);
            if(string.Equals(destination,storage,StringComparison.OrdinalIgnoreCase)||
                destination.StartsWith(Path.TrimEndingDirectorySeparator(storage)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw Fault.New<IOException>(EditMsg.ChooseSavedCopyDestinationOutsidePrivateText);
            byte[] bytes=intent.Encode();savedCopyHold=true;
            ownedRecords.Add(EditSessionStore.CreateRecordBytes(capture,EditSaveCopyIntent.FileName,bytes,ct));
            Review(ct);mutation.Review(ct);
        }
    }
    void IRetainedEditUpload.RequireRequest(Jobs.JobRequest request)
    {
        lock(gate)
        {
            Live();
            int slash=session.RemotePath.LastIndexOf('/');
            string folder=slash==0?"/":slash>0?session.RemotePath[..slash]:"";
            if(!session.IsRemote||slash<0||request.Kind!=Jobs.JobKind.Copy||request.Sources.Count!=1||
                request.Sources[0].IsContainer||request.Sources[0].FileSystemPath!=SourcePath||
                (request.Sources[0].Flags&Resources.EntryFlags.Link)!=0||
                request.Destination is not {Scheme:Resources.Schemes.Sftp,Container:null} destination||
                destination.Session!=session.ProfileId||destination.Path!=folder||request.NewName!=session.DisplayName||
                !(request.EditRecreateApproved
                    ? request.ExpectedTarget is null && request.ExpectedTargetSha256 is null &&
                      request.Options.Conflicts == Jobs.ConflictPolicy.Skip
                    : request.ExpectedTarget is not null && request.ExpectedTargetSha256 is {Length:64} digest &&
                      digest.All(char.IsAsciiHexDigit)))
                throw Fault.New<IOException>(EditMsg.RetainedEditCopyAuthorizesOnlyReviewedText);
        }
    }
    public void RequireRequest(ArchivePlan request)
    {
        lock(gate)
        {
            Live();
            if(request.Baseline is null||request.MoveSources||request.Changes.Count!=1||
                request.Changes[0] is not {Kind:ArchiveChangeKind.Replace,NewMemberPath:null} change||change.SourcePath!=SourcePath)
                throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.InvalidRequest,EditMsg.RetainedEditSnapshotAuthorizesOneExact), EditMsg.RetainedEditSnapshotAuthorizesOneExactText);
            if(request.Profile is null)
            {
                if(!session.IsLegacyZip||request.ArchivePath!=session.ArchivePath||change.MemberPath!=session.MemberPath||
                    change.Ordinal is not null||request.NativeBaseline is not null||request.ReviewedManifestDigest is not null||request.AddConflictPolicy is not null)
                    throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.InvalidRequest,EditMsg.RetainedCopyBelongsToDifferentZip), EditMsg.RetainedCopyBelongsToDifferentZipText);
            }
            else
            {
                if(!session.IsNativeArchive||request.ArchivePath!=session.ArchivePath||request.Profile!=session.ArchiveProfile||
                    change.MemberPath!=session.MemberPath||change.Ordinal!=session.MemberOccurrence||
                    request.ReplaceExisting||request.AddConflictPolicy is not null)
                    throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.InvalidRequest,EditMsg.RetainedCopyBelongsToDifferentNative), EditMsg.RetainedCopyBelongsToDifferentNativeText);
                if(request.NativeBaseline is null||request.ReviewedManifestDigest is null)
                    throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.InvalidRequest,EditMsg.NativeArchiveReviewMissing), EditMsg.NativeArchiveReviewMissingText);
            }
        }
    }
    public IArchiveSelectionTree OpenTree(string parent,CancellationToken ct)
    {lock(gate){Review(ct);if(parent!=directory.Path)throw Changed();return new Tree(this);}}
    internal ArchiveFileObservation Review(CancellationToken ct)
    {
        lock(gate)
        {
            Live();
            RequireClearSnapshot();
            var observed = directory.ObserveSnapshot(file, Expected.LeafName, ct, protectionRefusal: ArchiveOuterEfs.EditSnapshotUnavailable);
            RequireClearSnapshot();
            if (!observed.Matches(Expected)) throw Changed();
            return Expected;
        }
    }
    internal Stream OpenRead(ArchiveFileObservation reviewed,CancellationToken ct)
    {
        lock(gate)
        {
            if(!Expected.Matches(reviewed))throw Changed();
            Review(ct);
            return new ArchiveRetainedReadStream(Expected.Version.Length,ReadAt,IsReadable);
            int ReadAt(long offset,Span<byte> buffer)
            {
                lock(gate)
                {
                    Live();
                    ct.ThrowIfCancellationRequested();
                    RequireClearSnapshot();
                    int read = RandomAccess.Read(file.SafeFileHandle, buffer, offset);
                    RequireClearSnapshot();
                    return read;
                }
            }
        }
    }
    private void RequireClearSnapshot() => ArchiveOuterEfs.RequireClear(file.SafeFileHandle,
        ArchiveOuterEfs.EditSnapshotUnavailable);
    private bool IsReadable(){lock(gate)return !disposed;}
    private void Live(){if(disposed)throw Changed();}
    private static ArchiveWriteException Changed()=>Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.SourceChanged,EditMsg.RetainedEditSnapshotNoLongerReviewed), EditMsg.RetainedEditSnapshotNoLongerReviewedText);
    public void Dispose()
    {
        bool needsMutation;
        lock(gate)
        {if(disposed)return;needsMutation=!savedCopyHold&&directory.CanRemoveOwnedDirectories;}
        EditStorageMutation? mutation=null;Exception? issue=null;
        // Never wait for admission while holding the snapshot lock: saved-copy creation uses the same order.
        if(needsMutation)try{mutation=acquireMutation(CancellationToken.None);}catch(Exception error){issue=error;}
        lock(gate)
        {
            if(disposed)issue=null;
            else
            {
                disposed=true;
                if(issue is null)try
                {
                    if(savedCopyHold||!directory.CanRemoveOwnedDirectories)throw Fault.New<IOException>(EditMsg.TemporaryCopyKeptForReviewText(PathValue.Local(capture.Path)));
                    mutation!.Review(default);
                    RequireNames(capture,[EditFileNames.Capture,EditFileNames.Captured,EditFileNames.Files]);
                    RequireNames(directory,[Expected.LeafName]);
                    foreach(var record in ownedRecords)record.Review(default);
                    RequireClearSnapshot();
                    if (seal is null) directory.DeleteSnapshot(file,Expected.LeafName,Expected,default);
                    else seal.Retire(Expected, default);
                    directory.RemoveEmpty(default);
                    RequireNames(capture,[EditFileNames.Capture,EditFileNames.Captured]);
                    foreach(var record in ownedRecords)record.Review(default);
                    foreach(var record in ownedRecords)record.Delete(default);
                    capture.RemoveEmpty(default);mutation.Review(default);
                }
                catch(Exception error){issue=error;}
                if (seal is null) Close(file.Dispose);
                else Close(seal.Dispose);
                foreach(var record in ownedRecords)Close(record.Dispose);
                Close(directory.Dispose);Close(capture.Dispose);Close(admission.Release);
            }
        }
        if(mutation is not null)Close(mutation.Dispose);
        if(issue is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(issue).Throw();
        void Close(Action action){try{action();}catch(Exception error){issue??=error;}}
    }
    private static void RequireNames(EditDirectoryLease directory,[Technical] string[] expected)
    {
        if(!directory.Names(default).Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
            throw Fault.New<IOException>(EditMsg.TemporaryFolderUnexpectedEntriesText(PathValue.Local(directory.Path)));
    }
    private sealed class Tree(NativeEditSnapshot owner):IArchiveSelectionTree
    {
        private bool disposed;
        public ArchiveSelectionEntry InspectRoot(string leaf,CancellationToken ct)
        {
            Live();var observation=owner.Review(ct);if(leaf!=observation.LeafName)throw Changed();
            return new(leaf,ArchiveSelectionKind.File,observation.Version.Identity);
        }
        public void CaptureFile(ArchiveCapturedInputs inputs,int id,ArchiveSelectionNode node,CancellationToken ct)
        {
            Live();if(node.Parent is not null||node.Entry.Leaf!=owner.Expected.LeafName||node.Entry.Identity!=owner.Expected.Version.Identity)throw Changed();
            inputs.Capture(id,()=>new ReadFile(owner,ct),ct);
        }
        public void Enumerate(ArchiveSelectionNode node,Action<ArchiveSelectionEntry> visit,CancellationToken ct)=>throw Changed();
        public void CaptureDirectory(ArchiveCapturedInputs inputs,int id,ArchiveSelectionNode node,CancellationToken ct)=>throw Changed();
        public void ReviewDestination(string path,string identity,IReadOnlySet<string> directories,CancellationToken ct)
        {
            Live();owner.Review(ct);
            if(identity==owner.Expected.Version.Identity||Path.GetFullPath(path).StartsWith(owner.DirectoryPath+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw Changed();
        }
        private void Live(){if(disposed)throw Changed();}
        public void Dispose()=>disposed=true;
    }
    private sealed class ReadFile:Stream,IArchiveRetainedFile
    {
        private readonly NativeEditSnapshot owner;
        private readonly Stream view;
        internal ReadFile(NativeEditSnapshot owner,CancellationToken ct){this.owner=owner;view=owner.OpenRead(owner.Expected,ct);}
        public string ObjectIdentity=>owner.Expected.Version.Identity;
        public ArchiveFileObservation Observe(CancellationToken ct)=>owner.Review(ct);
        public void Review(ArchiveFileObservation expected,CancellationToken ct)
        {if(!owner.Expected.Matches(expected))throw Changed();owner.Review(ct);}
        public Stream OpenReadView(ArchiveFileObservation expected,CancellationToken ct)=>owner.OpenRead(expected,ct);
        public override bool CanRead=>view.CanRead;
        public override bool CanSeek=>view.CanSeek;
        public override bool CanWrite=>false;
        public override long Length=>view.Length;
        public override long Position{get=>view.Position;set=>view.Position=value;}
        public override int Read(byte[] buffer,int offset,int count)=>view.Read(buffer,offset,count);
        public override int Read(Span<byte> buffer)=>view.Read(buffer);
        public override long Seek(long offset,SeekOrigin origin)=>view.Seek(offset,origin);
        public override void Flush()=>view.Flush();
        public override void SetLength(long length)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing)view.Dispose();base.Dispose(disposing);}
    }
}
