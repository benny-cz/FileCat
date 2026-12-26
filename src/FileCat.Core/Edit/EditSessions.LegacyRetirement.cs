using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>The outcome of retiring an adopted edit's old folder; Current is the adopted edit's record afterwards.</summary>
public sealed record EditRetirementResult(bool Complete,EditSessionRecord Current,LocalizedText? Issue=null);

public sealed partial class EditSessionStore
{
    /// <summary>
    /// Plan §12.1: retires the old folder of a ready adopted copy, so the copy becomes the edit. First, without changing
    /// anything: the same review as the adoption catalog (exactly one old record, its objects, bytes and origin as copied,
    /// the copy intact) and a probe that every old object can be removed exactly (on Linux, that no other program has the
    /// old working file open). Then a durable retiring revision makes the copy the edit; then the old folder's recorded
    /// objects are removed one by one; then a last revision drops the relationship. A stop at any point resumes from the
    /// retiring revision: removed objects are skipped and anything unexpected is kept and reported, never removed.
    /// </summary>
    internal EditRetirementResult RetireLegacyFolder(EditSessionRecord native,
        Func<string,EditSessionRecord,CancellationToken,ILegacyEditSource> openLegacy,
        Func<EditLegacyRemoval,bool,CancellationToken,LocalizedText?> removeOld,CancellationToken ct=default,Action? check=null)
    {
        ArgumentNullException.ThrowIfNull(openLegacy);ArgumentNullException.ThrowIfNull(removeOld);
        RefuseElevatedSession();ct.ThrowIfCancellationRequested();check?.Invoke();
        if(nativeOpen is null||nativeRoot==Root)throw Fault.New<NotSupportedException>(EditMsg.RetiringOldEditFolderNeedsSeparateText);
        if(!native.IsSupported||native.Version!=EditSessionRecord.NativeStorageVersion||native.LegacyAdoption is not { IsValid:true } link||
            !native.LegacyAdoptionReady)
            throw Fault.New<IOException>(EditMsg.OnlyReadyAdoptedCopyCanRetireText);
        if(HasLiveCapture(native.Id))throw Fault.New<IOException>(EditMsg.ThisEditBeingCommittedRetireItsText);
        var current=LoadAll().SingleOrDefault(row=>row.Id==native.Id&&row.Version==EditSessionRecord.NativeStorageVersion);
        if(current is null||current.StoredRecordSha256!=native.StoredRecordSha256||current!=native)
            throw Fault.New<IOException>(EditMsg.AdoptedEditChangedReloadItBeforeText);
        var old=LoadAll().Where(row=>row.Id==link.SourceId&&row.StorageRootIdentity.Length==0).Take(2).ToArray();
        string? leaf=old is [{ IsSupported:true } single]?Path.GetFileName(single.WorkingPath):null;
        if(!native.LegacyRetiring)
        {
            var entry=ReviewLegacyAdoptions(openLegacy,ct).SingleOrDefault(row=>row.Native.Id==native.Id);
            if(entry is not { State:EditLegacyAdoptionCatalogState.LinkedRetainedCopy,ActiveLegacy:{ } active }||leaf is null||
                Path.GetFileName(active.WorkingPath)!=leaf)
                throw Fault.New<IOException>(entry?.Reason??EditMsg.OldEditCannotMatchedToItsNativeText);
            check?.Invoke();
            LocalizedText? refused;
            try{refused=removeOld(new(Root,link.SourceId,leaf,link),true,ct);}
            catch(Exception error)when(error is UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {throw Fault.New<IOException>(Fmt.Sentences(EditMsg.OldEditFolderNotCheckedText(ErrorText.ForPeople(error)),EditMsg.BothAreKeptText),error);}
            if(refused is not null)throw Fault.New<IOException>(refused);
            check?.Invoke();
            // From this revision the copy is the edit; the old folder only waits for its exact removal.
            current=SaveNativeRevision(native with{LegacyRetiring=true});
        }
        LocalizedText? kept;
        try{kept=removeOld(new(Root,link.SourceId,leaf,link),false,ct);}
        catch(OperationCanceledException){return new(false,current,EditMsg.RetiringOldEditFolderStoppedCopyText);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {return new(false,current,EditMsg.OldEditFolderKeptText(ErrorText.ForPeople(error)));}
        if(kept is not null)return new(false,current,kept);
        try{current=SaveNativeRevision(current with{LegacyAdoption=null,LegacyAdoptionReady=false,LegacyRetiring=false});}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException)
        {
            // The removal is complete; only its record is missing. Finishing again finds nothing left and records it.
            return new(false,current,Fmt.Sentences(EditMsg.OldEditFolderRemovedNotRecordedText(ErrorText.ForPeople(error)),EditMsg.ChooseFinishRetiringAgainText));
        }
        return new(true,current);
    }

    /// <summary>
    /// Stops a retirement whose old folder could not be removed (an old working copy saved again, a replaced record) while
    /// the old record and its working file are both still there: the old edit is the edit again and the copy is retained,
    /// as before the retirement began. Nothing is removed. A retirement that already removed the old working file can only
    /// be finished.
    /// </summary>
    internal EditSessionRecord CancelLegacyRetirement(EditSessionRecord native,CancellationToken ct=default)
    {
        RefuseElevatedSession();ct.ThrowIfCancellationRequested();
        if(nativeOpen is null||nativeRoot==Root)throw Fault.New<NotSupportedException>(EditMsg.RetiringOldEditFolderNeedsSeparateText);
        if(!native.IsSupported||!native.LegacyRetiring||native.LegacyAdoption is not { IsValid:true } link)
            throw Fault.New<IOException>(EditMsg.OnlyRetiringAdoptedCopyCanReturnText);
        var current=LoadAll().SingleOrDefault(row=>row.Id==native.Id&&row.Version==EditSessionRecord.NativeStorageVersion);
        if(current is null||current!=native)throw Fault.New<IOException>(EditMsg.AdoptedEditChangedReloadItFirstText);
        var old=LoadAll().Where(row=>row.Id==link.SourceId&&row.StorageRootIdentity.Length==0).Take(2).ToArray();
        if(old is not [{ IsSupported:true } single]||!File.Exists(single.WorkingPath))
            throw Fault.New<IOException>(EditMsg.OldEditItsWorkingCopyAlreadyText);
        ct.ThrowIfCancellationRequested();
        return SaveNativeRevision(native with{LegacyRetiring=false});
    }
}
