using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Edit;

/// <summary>What retiring one adopted old edit folder may remove: the recorded objects of that folder, nothing else.</summary>
/// <param name="Root">The configured legacy edit root.</param>
/// <param name="SessionId">The old session folder's name.</param>
/// <param name="WorkingLeaf">The old working file's name, or null once the old record is gone (any file left is kept).</param>
/// <param name="Link">The identities and digests recorded when the copy was adopted.</param>
internal sealed record EditLegacyRemoval(string Root,string SessionId,string? WorkingLeaf,EditLegacyAdoption Link);

/// <summary>
/// Retires an adopted old Unix edit folder object by object (UNIX_PRIVATE_CLEANUP_DECISION.md). In order: the old working
/// file, its "files" folder, the old record and the 0700 session folder. A file is removed through
/// <see cref="UnixExactRemoval"/>: on Linux under a write lease taken before its content is reviewed, and only while its
/// name binds the identity recorded at adoption and it holds the recorded bytes (an old working copy changed since the
/// copy is kept, so no change is lost). A folder goes only once empty, the session folder only from a root no other user
/// can change. Only a child that is not there (ENOENT) counts as already removed, so an interrupted retirement resumes and
/// any other failure keeps everything. A probe checks all of that without removing anything.
/// </summary>
internal static class UnixLegacyEditRemoval
{
    /// <summary>Null when nothing of the old folder is left (or, for a probe, when everything can be removed).</summary>
    internal static LocalizedText? Remove(EditLegacyRemoval request,bool probe,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);ct.ThrowIfCancellationRequested();
        if(OperatingSystem.IsWindows())throw Fault.New<PlatformNotSupportedException>(EditMsg.UnixLegacyRetirementNeedsUnixSystemText);
        var link=request.Link;uint user=UnixArchiveNative.RequireOrdinaryIdentity();
        string folder=Path.Combine(request.Root,request.SessionId);
        using var root=UnixArchiveNative.PinDirectory(Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Root)));
        if(Identity(root)!=link.RootIdentity)return Kept(folder,EditMsg.OldEditRootReplacedText);
        using var session=UnixExactRemoval.TryOpen(root,request.SessionId,true);
        if(session is null)return null;
        if(Identity(session)!=link.SessionIdentity)return Kept(folder,EditMsg.AnotherFolderHasOldEditNameText);
        try{UnixArchiveNative.RequireEditDirectory(session,user);}
        catch(ArchiveWriteException){return Kept(folder,EditMsg.OldEditFolderNotPrivateText);}

        using(var files=UnixExactRemoval.TryOpen(session,"files",true))
        {
            if(files is not null)
            {
                if(Identity(files)!=link.FilesIdentity||UnixFiles.Stat(files) is not { IsDirectory:true,Owner:var owner }||owner!=user)
                    return Kept(folder,EditMsg.RemovalReplacedText(RemovalKind.OldWorkingFolder,""));
                var names=Names(files,ct);
                if(names.Count>1||names.Count==1&&names[0]!=request.WorkingLeaf)return Kept(folder,EditMsg.OldWorkingFolderHoldsOtherFilesText);
                if(names.Count==1&&RemoveFile(files,request.WorkingLeaf!,user,link.WorkingIdentity,link.WorkingLength,link.WorkingSha256,
                    probe,ct) is { } working)
                    return Kept(folder,working);
                if(!probe)
                {
                    ct.ThrowIfCancellationRequested();
                    if(Names(files,ct).Count!=0)return Kept(folder,EditMsg.OldWorkingFolderHoldsOtherFilesText);
                    if(UnixExactRemoval.RemoveFolder(session,"files",link.FilesIdentity,RemovalKind.OldWorkingFolder) is { } kept)return Kept(folder,kept);
                }
            }
        }
        // The old record's exact length is not part of the evidence; its digest is, within the record budget.
        if(RemoveFile(session,"session.json",user,link.RecordIdentity,null,link.RecordSha256,probe,ct) is { } record)
            return Kept(folder,record);
        var rest=Names(session,ct);
        if(probe?rest.Any(name=>name is not ("files" or "session.json")):rest.Count!=0)return Kept(folder,EditMsg.OldEditFolderHoldsOtherFilesText);
        try{UnixArchiveNative.RequireCreationDirectory(root,user);}
        catch(ArchiveWriteException){return Kept(folder,EditMsg.OldEditParentChangeableText);}
        if(probe)return null;
        ct.ThrowIfCancellationRequested();
        return UnixExactRemoval.RemoveFolder(root,request.SessionId,link.SessionIdentity,RemovalKind.OldEditFolder) is { } left?Kept(folder,left):null;
    }

    // A recorded file: absent is done; otherwise, under the Linux lease, the recorded object with its recorded bytes, then
    // (unless probing) its exact removal. Null when removed, absent or (probe) removable. Only the working copy has a length.
    private static LocalizedText? RemoveFile(SafeFileHandle directory,[Technical] string name,uint user,string identity,long? length,string sha256,
        bool probe,CancellationToken ct)
    {
        var subject=new RemovalSubject(length is null?RemovalKind.OldEditRecord:RemovalKind.OldWorkingCopy);
        using var file=UnixExactRemoval.TryOpen(directory,name,false);
        if(file is null)return null;
        if(UnixExactRemoval.TakeLease(file,subject,out _) is { } refused)return refused;
        try
        {
            if(Review(file,user,identity,length,sha256,ct) is { } changed)
                return length is null?EditMsg.OldEditRecordDiffersText(changed):EditMsg.OldWorkingCopyDiffersText(changed);
            return probe?null:UnixExactRemoval.Unlink(directory,name,file,identity,subject,out _,ct);
        }
        finally{UnixExactRemoval.ReleaseLease(file);}
    }

    // The held object is the recorded regular file of this user, with one link and the recorded bytes.
    private static OldFileChange? Review(SafeFileHandle file,uint user,string identity,long? length,string sha256,CancellationToken ct)
    {
        var facts=ArchiveUnixOuterMetadata.Capture(file,ct).Native;
        if(UnixFiles.Stat(file) is not { IsRegular:true } stat||stat.Owner!=user||stat.Identity.ToString()!=identity)return OldFileChange.Replaced;
        if(facts.LinkCount!=1)return OldFileChange.HasAnotherLink;
        long size=RandomAccess.GetLength(file);
        if(length is { } expected&&size!=expected||size>EditSessionStore.MaxMemberBytes)return OldFileChange.ChangedSinceCopy;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];long offset=0;
        try
        {
            while(offset<size)
            {
                ct.ThrowIfCancellationRequested();
                int read=RandomAccess.Read(file,buffer.AsSpan(0,(int)Math.Min(buffer.Length,size-offset)),offset);
                if(read<=0)return OldFileChange.ChangedSinceCopy;
                hash.AppendData(buffer,0,read);offset+=read;
            }
            return RandomAccess.GetLength(file)==size&&Convert.ToHexString(hash.GetHashAndReset())==sha256?null:OldFileChange.ChangedSinceCopy;
        }
        finally{CryptographicOperations.ZeroMemory(buffer);}
    }

    private static List<string> Names(SafeFileHandle directory,CancellationToken ct)
    {
        var names=new List<string>();
        UnixArchiveNative.EnumerateSelection(directory,entry=>{if(names.Count>=64)throw Fault.New<IOException>(EditMsg.OldEditFolderHoldsTooManyText);names.Add(entry.Leaf);},ct);
        return names;
    }
    private static string Identity(SafeFileHandle handle)=>(UnixFiles.Stat(handle)?.Identity ?? throw Fault.New<IOException>(EditMsg.OldEditObjectUnavailableText)).ToString();
    private static LocalizedText Kept(string folder,LocalizedText why)=>EditMsg.OldEditFolderKeptAtText(PathValue.Local(folder),why);
}
