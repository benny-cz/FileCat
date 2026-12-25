using System.Text.Json;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>Deletion facts for the explicitly reviewed edit; a partial discard never promises that every file remains.</summary>
public sealed record EditDiscardResult(bool Complete,bool MayHaveRemovedFiles,LocalizedText? Issue=null);

public sealed partial class EditSessionStore
{
    // What FileCat may have left in one edit when it ended: the stages of records it was publishing and names an
    // interrupted removal set aside, which a discard reviews and removes with the edit. A folder with more than this is
    // kept for review rather than removed object by object.
    private const int MaximumInterruptedLeftovers=64;
    /// <summary>Bind native discard to current bytes and fresh object ownership; legacy sessions retain their separate composition.</summary>
    public EditDiscardResult DiscardReviewed(EditSessionRecord record,EditWorkingReview reviewed,CancellationToken ct=default,Action? check=null)
    {
        RefuseElevatedSession();ct.ThrowIfCancellationRequested();check?.Invoke();
        if(!record.IsSupported)throw Fault.New<NotSupportedException>(EditMsg.UnsupportedEditSessionDirectoriesKeptRecoveryText);
        if(record.LegacyAdoption is not null)
            throw Fault.New<NotSupportedException>(EditMsg.AdoptedEditItsOldRecoveryFolderText);
        if(record.StorageRootIdentity.Length==0)
        {
            // Legacy deletion remains a pathname operation pending native adoption. Do not discard a
            // newer editor save or a replaced session from an earlier confirmation snapshot.
            void CheckLegacy(){ct.ThrowIfCancellationRequested();check?.Invoke();}
            CheckLegacy();
            // Only this store's own legacy records count: a record copied into the native root loads as unsupported
            // (it belongs to another storage root), and such a stray must not make this id ambiguous.
            var current=LoadAll().Where(row=>row.IsSupported&&row.Id==record.Id&&row.StorageRootIdentity.Length==0).Take(2).ToArray();
            if(current.Length!=1||current[0]!=record)
                throw Fault.New<IOException>(EditMsg.OldEditRecordChangedReloadItText);
            if(reviewed.State==EditState.Unavailable||ReviewWorking(record,new FileCat.Core.FileSystem.LocalFileSystemProvider(),CheckLegacy)!=reviewed)
                throw Fault.New<IOException>(EditMsg.WorkingCopyChangedAfterDiscardReviewText);
            CheckLegacy();
            Discard(record);return new(true,true);
        }
        if(nativeOpen is null)throw Fault.New<NotSupportedException>(EditMsg.FileCatCannotSafelyDiscardThisEditCurrentText);
        // A commit of this edit is reading its captured copy in this process: no platform's file sharing shows that on macOS.
        if(HasLiveCapture(record.Id))throw Fault.New<IOException>(EditMsg.ThisEditBeingCommittedDiscardItText);
        if(reviewed.State==EditState.Unavailable||reviewed.State!=EditState.Missing&&
            (reviewed.Sha256 is not {Length:64} digest||!digest.All(char.IsAsciiHexDigit)))
            throw Fault.New<IOException>(EditMsg.ReviewCompleteWorkingCopyBeforeDiscardingText);
        return DiscardNative(record,reviewed,null,ct,check);
    }

    /// <summary>Whether this store can remove a reviewed retained commit copy of a native edit (the restart recovery action).</summary>
    public bool SupportsRetainedCaptureRemoval=>nativeOpen is not null;

    /// <summary>
    /// The restart recovery action for one retained commit copy (a "commit-" folder that a stopped commit or cleanup left):
    /// after a fresh exact review of the edit's record history and of that copy (its records, its payload, or an
    /// interrupted copy's partial payload), removes only that copy, object by object, as a discard does. The edit, its
    /// working copy and every other retained copy stay. A copy that a saved copy still refers to, or that does not match
    /// its records, is kept for review.
    /// </summary>
    public EditDiscardResult RemoveRetainedCapture(EditSessionRecord record,string captureDirectory,CancellationToken ct=default,Action? check=null)
    {
        RefuseElevatedSession();ct.ThrowIfCancellationRequested();check?.Invoke();
        if(nativeOpen is null||!record.IsSupported||record.StorageRootIdentity.Length==0)
            throw Fault.New<NotSupportedException>(EditMsg.ThisEditHasNoNativeRetainedText);
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(captureDirectory)),name=Path.GetFileName(full);
        if(name.Length!=39||!name.StartsWith("commit-",StringComparison.Ordinal)||!Guid.TryParseExact(name.AsSpan(7),"N",out _)||
            Path.GetFileName(Path.GetDirectoryName(full))!=record.Id)
            throw Fault.New<IOException>(EditMsg.ThisFolderNotRetainedCopyThisText);
        if(HasLiveCapture(record.Id))
            throw Fault.New<IOException>(EditMsg.ThisEditBeingCommittedRemoveItsText);
        return DiscardNative(record,null,name,ct,check);
    }

    // A whole reviewed native edit (capture null), or only one of its retained commit copies.
    private EditDiscardResult DiscardNative(EditSessionRecord record,EditWorkingReview? reviewed,string? capture,CancellationToken ct,Action? check)
    {
        using var root=OpenNativeRoot(ct,false);
        if(root.Identity!=record.StorageRootIdentity)throw Fault.New<IOException>(EditMsg.EditStoreReplacedItsFilesKeptText);
        if(!root.CanDiscardReviewedSession)throw Fault.New<NotSupportedException>(EditMsg.FileCatCannotSafelyDiscardThisEditText);
        using var admission=EditStorageAdmission.Acquire(root,ct);
        // Removing one retained copy needs removal authority only for that copy, which the session grants per child.
        using var session=capture is null?root.OpenDiscardDirectory(record.Id,record.SessionDirectoryIdentity,ct):
            root.OpenDirectory(record.Id,record.SessionDirectoryIdentity,ct);
        RequireStorage(record,root,session);
        bool attempted=false;int entries=0;long payloadBytes=0,recordBytes=0;
        void Check(){ct.ThrowIfCancellationRequested();check?.Invoke();admission.Review(ct);}
        try
        {
            Check();
            if(capture is null){var tree=ReviewSession();Check();Remove(session,tree);}
            else
            {
                var node=ReviewOneCapture(capture);Check();
                using var held=session.OpenDiscardDirectory(capture,node.Identity,ct);Remove(held,node);
            }
            return new(true,true);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or NotSupportedException or
            OperationCanceledException or JsonException or ArgumentException or InvalidOperationException)
        {
            if(error is OperationCanceledException&&!attempted)throw;
            var at=PathValue.Local(capture is null?session.Path:Path.Combine(session.Path,capture));
            var message=capture is null
                ?attempted?EditMsg.DiscardStoppedText(at):EditMsg.EditNotDiscardedText(at)
                :attempted?EditMsg.RetainedCopyRemovalStoppedText(at):EditMsg.RetainedCopyNotRemovedText(at);
            return new(false,attempted,Fmt.Sentences(message,ErrorText.ForPeople(error)));
        }

        DiscardNode ReviewSession()
        {
            var node=Node(session,record.Id);var names=node.Names;
            var expectedNames=new HashSet<string>(StringComparer.Ordinal){RecordFile,CreationMarker,EditFileNames.Files};
            var history=ReviewHistory(node,expectedNames);
            string[] captures=names.Where(name=>name.StartsWith("commit-",StringComparison.Ordinal)).ToArray();
            if(captures.Length>MaximumRecoveryCaptures)throw Fault.New<IOException>(EditMsg.RetainedCopiesExceedDiscardReviewBudgetText);
            foreach(string name in captures)
            {
                if(name.Length!=39||!Guid.TryParseExact(name.AsSpan(7),"N",out _))throw Fault.New<IOException>(EditMsg.UnknownCapturedFolderKeptReviewText);
                expectedNames.Add(name);using var capture=session.OpenStorageDirectory(name,ct);
                node.Children.Add(ReviewCaptureForDiscard(capture,name,history));
            }
            // FileCat's own interrupted work, reviewed and removed with the edit: the stage of a record it was
            // publishing when it ended (a failed revision keeps its stage on purpose), and a name an interrupted exact
            // removal set aside. Leaving them refused the discard for good and asked the user to delete a file inside
            // private storage; they are FileCat's objects, each removed through a handle bound to what is reviewed here.
            string[] leftovers=names.Where(name=>IsRecordStage(name)||IsSetAside(name)).Order(StringComparer.Ordinal).ToArray();
            if(leftovers.Length>MaximumInterruptedLeftovers)
                throw TooMany(new(EditFolderKind.EditFolder),leftovers.Length);
            foreach(string name in leftovers){expectedNames.Add(name);node.Files.Add(Read(session,name,IsRecordStage(name)));}
            if(!names.Order(StringComparer.Ordinal).SequenceEqual(expectedNames.Order(StringComparer.Ordinal)))
                throw Unexpected(new(EditFolderKind.EditFolder),names,expectedNames);
            // Captures go first; the user's reviewed working bytes remain until their preflight and removal finish.
            using(var files=session.OpenStorageDirectory(EditFileNames.Files,ct))
            {
                if(files.Identity!=record.WorkingDirectoryIdentity)throw Fault.New<IOException>(EditMsg.WorkingDirectoryReplacedText);
                var working=Node(files,EditFileNames.Files);string leaf=Path.GetFileName(record.WorkingPath);
                // A name an interrupted removal set aside is FileCat's own and goes with the copy; anything else the
                // folder holds is named by the shared message, which tells a file FileCat never made from its own.
                string[] aside=working.Names.Where(IsSetAside).Order(StringComparer.Ordinal).ToArray();
                if(aside.Length>MaximumInterruptedLeftovers)
                    throw TooMany(new(EditFolderKind.WorkingFolder),aside.Length);
                var workingFolder=new EditFolder(EditFolderKind.WorkingFolder);
                if(reviewed!.State==EditState.Missing)
                {
                    // Reviewed as missing, and there again now: the editor finished creating it while this discard was
                    // reviewed. That is the user's own working copy coming back, not a file FileCat cannot account for,
                    // so the review is simply out of date and is asked for again.
                    if(working.Names.Contains(leaf,StringComparer.Ordinal))
                        throw Fault.New<IOException>(EditMsg.WorkingCopyCreatedAgainWhileThisText);
                    RequireLayout(working,aside,workingFolder);
                }
                else
                {
                    RequireLayout(working,[leaf,..aside],workingFolder);var file=Read(files,leaf,false);
                    if(file.Expected.Version.Sha256!=reviewed.Sha256)throw Fault.New<IOException>(EditMsg.WorkingCopyChangedWhileDiscardReviewedText);
                    working.Files.Add(file);
                }
                foreach(string name in aside)working.Files.Add(Read(files,name,false));
                node.Children.Add(working);
            }
            RequireNames(session,node.Names);return node;
        }
        // The anchor, every revision and the creation marker, chained to the record the user reviewed. With a node (a
        // whole-edit discard) they are also removed; for one retained copy they only bind it to a state of this edit.
        Dictionary<string,EditSessionRecord> ReviewHistory(DiscardNode? node,HashSet<string> expectedNames)
        {
            // An adopted edit starts from a pending anchor; its later states follow the forward-only adoption transitions.
            var anchorFile=Read(session,RecordFile,true,removing:node is not null);var anchor=ParseRecord(anchorFile.Bytes!,session.Path,allowPendingAdoption:true);
            if(!(anchor.IsSupported||anchor.IsPendingAdoption)||anchor.Version!=EditSessionRecord.NativeStorageVersion||anchor.StorageRevision!=0||
                anchor.PreviousRecordSha256.Length!=0)throw Fault.New<IOException>(EditMsg.InitialEditRecordCannotReviewedText);
            RequireRecord(anchor);
            var history=new Dictionary<string,EditSessionRecord>(StringComparer.Ordinal);
            string previous=Digest(anchorFile.Bytes!);history.Add(previous,anchor with{StoredRecordSha256=previous});
            node?.Files.Add(anchorFile);
            if(record.StorageRevision>4096)throw Fault.New<IOException>(EditMsg.EditHistoryExceedsDiscardReviewBudgetText);
            var prior=anchor;
            for(long revision=1;revision<=record.StorageRevision;revision++)
            {
                Check();string name=RevisionName(revision);expectedNames.Add(name);var file=Read(session,name,true,removing:node is not null);
                var state=ParseRecord(file.Bytes!,session.Path,allowPendingAdoption:true);RequireRecord(state);
                if(state.StorageRevision!=revision||state.PreviousRecordSha256!=previous||!AdoptionTransition(prior,state))
                    throw Fault.New<IOException>(EditMsg.EditHistoryChangedBeforeDiscardText);
                prior=state;previous=Digest(file.Bytes!);history.Add(previous,state with{StoredRecordSha256=previous});node?.Files.Add(file);
            }
            if(previous!=record.StoredRecordSha256)throw Fault.New<IOException>(EditMsg.EditStateChangedReloadItBeforeText);
            var marker=Read(session,CreationMarker,true,removing:node is not null);RequireMarker(marker.Bytes!);node?.Files.Add(marker);
            return history;
        }
        DiscardNode ReviewOneCapture(string name)
        {
            var listed=Node(session,record.Id).Names;
            if(!listed.Contains(name,StringComparer.Ordinal))throw Fault.New<IOException>(EditMsg.RetainedCopyNoLongerThisEditsText);
            // As for the read-only review: only the edit's current record speaks for it.
            if(listed.Contains(RevisionName(record.StorageRevision+1),StringComparer.Ordinal))
                throw Fault.New<IOException>(EditMsg.EditRecordChangedReloadItBeforeRemovingText);
            var history=ReviewHistory(null,new HashSet<string>(StringComparer.Ordinal));
            using var held=session.OpenStorageDirectory(name,ct);
            var node=ReviewCaptureForDiscard(held,name,history);
            // A saved copy's intent is that copy's recovery evidence (an interrupted Save copy is resumed or reviewed from it).
            if(node.Names.Contains(EditSaveCopyIntent.FileName,StringComparer.Ordinal))
                throw Fault.New<IOException>(EditMsg.SavedCopyRefersToThisRetainedText);
            return node;
        }
        DiscardNode ReviewCaptureForDiscard(EditDirectoryLease capture,string name,Dictionary<string,EditSessionRecord> history)
        {
            var node=Node(capture,name);bool complete=node.Names.Contains(EditFileNames.Captured,StringComparer.Ordinal);
            bool linked=node.Names.Contains(EditSaveCopyIntent.FileName,StringComparer.Ordinal);
            // What FileCat may have left inside one retained copy, reviewed and removed with it: the stage of a record it
            // was publishing when it ended (a capture's records are published with the same staging as an edit's), and a
            // name an interrupted exact removal set aside. Its payload folder may be gone altogether: this removal takes
            // the payload and that folder before these records, so a removal stopped in the middle leaves them alone.
            // Leaving any of that refused the whole edit's discard for good and asked the user to delete FileCat's own
            // files inside private storage.
            string[] left=node.Names.Where(item=>IsRecordStage(item)||IsSetAside(item)).Order(StringComparer.Ordinal).ToArray();
            if(left.Length>MaximumInterruptedLeftovers)
                throw TooMany(new(EditFolderKind.RetainedCopy),left.Length);
            bool stored=node.Names.Contains(EditFileNames.Files,StringComparer.Ordinal);
            // A copy whose own record is gone: its folder was made and the record not yet published (a crash or a
            // failure in that window), or its removal was stopped after taking that record, which it takes first.
            // Nothing in a "commit-" folder is the user's - the payload is FileCat's own copy of the member, their
            // working copy is in the edit's own "files" - and without that record nothing here can be bound to a state
            // of this edit, so there is nothing to recover from it. It is reviewed as FileCat's own and removed with
            // the edit; leaving it refused every later discard of the whole edit for good.
            bool recorded=node.Names.Contains(EditFileNames.Capture,StringComparer.Ordinal);
            var expected=new List<string>();
            if(recorded)expected.Add(EditFileNames.Capture);
            if(complete)expected.Add(EditFileNames.Captured);
            if(linked)expected.Add(EditSaveCopyIntent.FileName);
            if(stored)expected.Add(EditFileNames.Files);
            expected.AddRange(left);
            RequireLayout(node,expected.ToArray());
            CaptureFacts? start=null,end=null;EditSessionRecord? originating=null;
            if(recorded)
            {
                var header=Read(capture,EditFileNames.Capture,true,MaximumCaptureRecordBytes);start=ParseCaptureRecord(header.Bytes!,false);node.Files.Add(header);
                if(!history.TryGetValue(start.SessionRecord,out originating))throw Fault.New<IOException>(EditMsg.CapturedCopyBelongsToUnknownEditText);
                RequireCaptureBinding(start,capture,originating);
            }
            // The receipt is read before the payload it names, so that a copy whose own record is gone is still
            // reviewed against what its receipt says rather than against what its folder happens to hold.
            if(complete)
            {
                var receipt=Read(capture,EditFileNames.Captured,true,MaximumCaptureRecordBytes);node.Files.Add(receipt);end=ParseCaptureRecord(receipt.Bytes!,true);
                if(originating is not null)RequireCaptureBinding(end,capture,originating);
            }
            DiscardFile? payload=null;DiscardNode? data=null;
            if(stored)
            {
                using var files=capture.OpenStorageDirectory(EditFileNames.Files,ct);
                if((start??end) is { } named&&files.Identity!=named.Files)throw Fault.New<IOException>(EditMsg.CapturedFileDirectoryReplacedText);
                data=Node(files,EditFileNames.Files);
                string[] aside=data.Names.Where(IsSetAside).Order(StringComparer.Ordinal).ToArray();
                if(aside.Length>MaximumInterruptedLeftovers)
                    throw TooMany(new(EditFolderKind.NamedCopyFiles,name),aside.Length);
                // Only one of this copy's own records names its payload. With neither of them there this folder can
                // hold nothing but what an interrupted removal set aside, because that removal takes the payload before
                // either record: anything else in it is kept and named as it is anywhere else, never taken for the copy.
                string? leaf=start?.Leaf??end?.Leaf;
                bool kept=leaf is not null&&data.Names.Contains(leaf,StringComparer.Ordinal);
                RequireLayout(data,kept?[leaf!,..aside]:aside,new EditFolder(EditFolderKind.NamedCopyFiles,name));
                if(kept){payload=Read(files,leaf!,false);data.Files.Add(payload);}
                foreach(string item in aside)data.Files.Add(Read(files,item,false));
            }
            // What the receipt says its payload is, checked against the payload itself wherever both are there - with
            // this copy's own record too when that is there as well.
            if(end is not null&&payload is { } held)
            {
                var observed=held.Expected;
                if(start is not null&&start.Files!=end.Files||observed.Version.Identity!=end.Identity||observed.Version.Length!=end.Length||
                    observed.Version.Sha256!=end.Sha256||observed.MetadataDigest!=end.Metadata||observed.Origin.Digest!=end.Origin)
                    throw Fault.New<IOException>(EditMsg.RetainedCopyDiffersFromItsCompleteText);
            }
            // A saved copy's own record goes with the copy it refers to, as it already did when that copy's payload was
            // there: it is read as FileCat's own file, and bound to the payload whenever there is one to bind it to.
            // With the payload gone nothing can resume from it, so keeping it kept the whole edit undiscardable; the
            // destination it names is in the user's own folder and is not touched either way. Removing one retained
            // copy on its own still refuses while such a record is beside it, and its review says so.
            if(linked)
            {
                var saved=Read(capture,EditSaveCopyIntent.FileName,true,EditSaveCopyIntent.MaximumBytes);node.Files.Add(saved);
                if(originating is not null&&payload is { } source)
                    EditSaveCopyIntent.Decode(saved.Bytes!).RequireSource(originating,capture.Identity,source.Expected);
            }
            foreach(string item in left)node.Files.Add(Read(capture,item,IsRecordStage(item)));
            if(data is not null)node.Children.Add(data);
            RequireNames(capture,node.Names);return node;
        }
        void RequireRecord(EditSessionRecord value)
        {
            if(!(value.IsSupported||value.IsPendingAdoption)||value.Version!=EditSessionRecord.NativeStorageVersion||value.Id!=record.Id||value.Kind!=record.Kind||
                value.StorageRootIdentity!=root.Identity||value.SessionDirectoryIdentity!=session.Identity||
                value.WorkingDirectoryIdentity!=record.WorkingDirectoryIdentity||value.WorkingPath!=record.WorkingPath)
                throw Fault.New<IOException>(EditMsg.EditRecordDoesNotIdentifyThisText);
        }
        void RequireMarker(byte[] bytes)
        {
            // The marker as this build writes it (the folders it was made in and its admitted length), or as an earlier
            // native build wrote it (its id, version and working path only).
            _=ArchiveWritePolicy.Utf8.GetCharCount(bytes);using var json=JsonDocument.Parse(bytes,new(){MaxDepth=4});var value=json.RootElement;
            if(value.ValueKind!=JsonValueKind.Object)throw Fault.New<IOException>(EditMsg.InitialNativeCreationMarkerCannotReviewedText);
            var fields=value.EnumerateObject().Select(p=>p.Name).Order(StringComparer.Ordinal).ToArray();
            bool current=fields.SequenceEqual(CreationMarkerFields.Order(StringComparer.Ordinal));
            if(!current&&!fields.SequenceEqual(EarlierCreationMarkerFields.Order(StringComparer.Ordinal))||
                value.GetProperty("Id").GetString()!=record.Id||value.GetProperty("WorkingPath").GetString()!=record.WorkingPath||
                !value.GetProperty("Version").TryGetInt32(out int version)||version!=int.MaxValue||
                current&&(value.GetProperty("SessionDirectoryIdentity").GetString()!=record.SessionDirectoryIdentity||
                    value.GetProperty("WorkingDirectoryIdentity").GetString()!=record.WorkingDirectoryIdentity||
                    value.GetProperty("Length") is not { ValueKind:JsonValueKind.Number } admitted||!admitted.TryGetInt64(out long length)||
                    length is <0 or >MaxMemberBytes))
                throw Fault.New<IOException>(EditMsg.InitialNativeCreationMarkerCannotReviewedText);
        }
        DiscardNode Node(EditDirectoryLease directory,[Technical] string name)
        {
            Check();if(++entries>8192)throw Fault.New<IOException>(EditMsg.EditNamespaceExceedsDiscardEntryBudgetText);
            return new(name,directory.Identity,directory.Names(ct,8192-entries).ToArray());
        }
        DiscardFile Read(EditDirectoryLease directory,[Technical] string name,bool metadata,int maximum=MaxRecordBytes,bool removing=true)
        {
            Check();if(++entries>8192)throw Fault.New<IOException>(EditMsg.EditNamespaceExceedsDiscardEntryBudgetText);
            // A record of FileCat's own is opened and identified as FileCat wrote it; bytes (the user's working copy, a
            // name an interrupted removal set aside, a retained commit copy) are opened and identified as the user's
            // editor may have left them, which is how every other review of them reads them.
            using var file=metadata?directory.OpenFile(name,null,ct):directory.OpenWorkingFile(name,ct);
            long length=file.Length;
            if(length<0||metadata&&(length>maximum||length>32L*1024*1024-recordBytes)||
                !metadata&&length>8L*1024*1024*1024-payloadBytes)
                throw Fault.New<IOException>(EditMsg.StoredEditExceedsDiscardByteBudgetText);
            if(metadata)recordBytes+=length;else payloadBytes+=length;
            var expected=directory.ObserveSnapshot(file,name,ct,metadata?maximum:MaxMemberBytes,working:!metadata);
            if(metadata&&expected.Origin.State!=ArchiveOriginState.Absent)
                throw Fault.New<IOException>(EditMsg.EditMetadataRecordHasUnexpectedOriginText);
            byte[]? bytes=null;
            if(metadata)
            {
                bytes=new byte[checked((int)expected.Version.Length)];file.ReadExactly(bytes);
                if(file.ReadByte()!=-1||Digest(bytes)!=expected.Version.Sha256)throw Fault.New<IOException>(EditMsg.EditRecordChangedDuringReviewText);
            }
            // Only a file this action removes is probed for removal (another reader of a kept record is no obstacle).
            if(removing)directory.ReviewRemoval(file,name,expected,ct,working:!metadata);Check();return new(name,expected,bytes,!metadata);
        }
        void Remove(EditDirectoryLease directory,DiscardNode node)
        {
            Check();if(directory.Identity!=node.Identity)throw Fault.New<IOException>(EditMsg.ReviewedEditFolderReplacedText);
            RequireNames(directory,node.Names);
            foreach(var child in node.Children)
            {
                using var held=directory.OpenDiscardDirectory(child.Name,child.Identity,ct);Remove(held,child);
            }
            foreach(var item in node.Files)
            {
                Check();using var file=directory.OpenDiscardFile(item.Name,item.Expected.Version.Identity,ct);
                directory.ReviewRemoval(file,item.Name,item.Expected,ct,item.Working);Check();attempted=true;
                directory.DeleteSnapshot(file,item.Name,item.Expected,ct,item.Working);
            }
            Check();attempted=true;directory.RemoveEmpty(ct);
        }
        // A folder says which it is where its own name does not: one whole-edit discard reviews the edit's own
        // working folder and every retained copy's payload folder, and both are called "files", while the path the
        // failure reports is the edit's. A message that asks for a file to be deleted has to name the folder holding
        // it, which is what the retained copy's own review says of the same name.
        static void RequireLayout(DiscardNode node,string[] names,EditFolder? folder=null)
        {
            if(node.Names.Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)))return;
            throw Unexpected(folder??new(EditFolderKind.NamedFolder,node.Name),node.Names,names);
        }
        static IOException TooMany(EditFolder folder,int count)=>
            Fault.New<IOException>(EditMsg.TooManyLeftoversText(folder.Kind,count,MaximumInterruptedLeftovers,folder.Name));

        // What a folder holds that its discard did not expect, said as it is: a file FileCat left behind unfinished (a
        // record it was publishing, a name an interrupted removal set aside), a file FileCat never made, or one of its own
        // that is gone. Nothing is removed in any of those cases.
        static IOException Unexpected(EditFolder folder,IReadOnlyList<string> present,IReadOnlyCollection<string> expected)
        {
            var extra=present.Except(expected,StringComparer.Ordinal).ToArray();
            if(extra.Length==0)
                return Fault.New<IOException>(EditMsg.FolderLacksFilesText(folder.Kind,folder.Name,
                    Listing(expected.Except(present,StringComparer.Ordinal).ToArray())));
            var left=extra.Where(name=>IsRecordStage(name)||IsSetAside(name)).ToArray();
            var foreign=extra.Except(left,StringComparer.Ordinal).ToArray();
            // A name of that shape is described by its shape, not credited to FileCat: FileCat does not write such a
            // name in every folder, so one that appears where it does not may be anyone's.
            // The desktop's own file, where that is all there is: named as the desktop's, with the keystroke that
            // shows it, as an unfinished copy's removal and a retained copy's review both say it.
            if(left.Length==0&&foreign.All(IsDesktopArtifact))
                return Fault.New<IOException>(DesktopFiles(folder,foreign));
            var what=left.Length==0?EditMsg.FolderHoldsForeignFilesText(folder.Kind,folder.Name,Listing(foreign))
                :foreign.Length==0?EditMsg.FolderHoldsLeftoversText(folder.Kind,folder.Name,Listing(left))
                :EditMsg.FolderHoldsForeignAndLeftoversText(folder.Kind,folder.Name,Listing(foreign),Listing(left));
            return Fault.New<IOException>(Fmt.Sentences(what,EditMsg.RemoveYourselfText(Count.OneOrMany(extra.Length))));
        }
        void RequireNames(EditDirectoryLease directory,string[] names)
        {if(!directory.Names(ct,8192).Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)))throw Fault.New<IOException>(EditMsg.ReviewedEditFolderChangedUnreviewedEntriesText);}
    }
    // Working true: bytes whose permissions are the user's editor's to set (their working copy, a set-aside name, a
    // retained commit copy), as against a record FileCat wrote and must find exactly as it left it.
    private sealed record DiscardFile(string Name,ArchiveFileObservation Expected,byte[]? Bytes,bool Working=false);
    private sealed record DiscardNode(string Name,string Identity,string[] Names)
    {
        internal List<DiscardFile> Files{get;}=[];
        internal List<DiscardNode> Children{get;}=[];
    }
}
