using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Return value of a copy progress callback.</summary>
public enum CopyProgressAction
{
    Continue,
    Cancel,
}

/// <summary>Called from the copying thread; may block to implement pause and rate limiting.</summary>
public delegate CopyProgressAction CopyProgressCallback(long bytesTransferred, long totalBytes);

public sealed class FileCopyOptions
{
    /// <summary>Copy a symbolic link as a link instead of its target (never follow silently, §8.1).</summary>
    public bool CopyLinkAsLink { get; init; } = true;
    /// <summary>Unbuffered I/O for very large files.</summary>
    public bool NoBuffering { get; init; }
    /// <summary>
    /// Do not pre-size the destination: an interrupted direct copy then shows a short size instead of full-size zeros,
    /// which is how recovery recognizes it (plan §9.3).
    /// </summary>
    public bool DisablePreallocation { get; init; }
    /// <summary>Allow an encrypted (EFS) source to arrive decrypted where the destination cannot encrypt (user-approved).</summary>
    public bool AllowDecryptedDestination { get; init; }
    /// <summary>
    /// Flush the copied data to the device before returning. Moves set it: their source is deleted next, and a copy
    /// still in the write cache would be lost with it on power failure.
    /// </summary>
    public bool FlushDestination { get; init; }
    internal SourcePathReview? ReviewedSource { get; init; }
    internal DestinationPathReview? ReviewedDestination { get; init; }
    internal IReviewedCopyDestinationLease? ReviewedDestinationLease { get; init; }
    /// <summary>Open a child through a held reviewed source directory; the caller checks its native identity.</summary>
    internal Func<SafeFileHandle>? OpenBoundSource { get; init; }
    internal Action<SafeFileHandle>? RecordOpenedSource { get; init; }
    internal Func<SafeFileHandle>? OpenCreatedArtifact { get; init; }
    internal Action<SafeFileHandle>? RecordCreatedArtifact { get; init; }
}

/// <summary>Holds the actual EFS source and output parent while the job asks about a single clear-copy attempt.</summary>
internal interface IDecryptedCopyReviewProvider
{
    IDecryptedCopyReview PrepareDecryptedCopy(string source, string destination, bool followLink, CancellationToken ct);
}

internal interface IDecryptedCopyReview : IDisposable
{
    void Copy(FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct);
}

/// <summary>Keep a reviewed native copy's created output and parent identity through publication.</summary>
internal interface IReviewedCopyDestinationLease : IDisposable
{
    bool Created { get; }
    string? Identity { get; }
    string ParentIdentity { get; }
    long Size { get; }
    bool IsNamedAt(string path);
    bool ParentStillNamed();
    void Confirm();
}

internal interface IReviewedCopyDestinationProvider
{
    IReviewedCopyDestinationLease PrepareReviewedCopyDestination(DestinationPathReview review, string path,
        string? expectedParentIdentity, Action<SafeFileHandle, string> recordCreation,
        Action requireRecovery, CancellationToken ct);

    string CreateReviewedCopyDirectory(DestinationPathReview review, string path,
        string expectedParentIdentity, Action<string> recordCreation,
        Action requireRecovery, CancellationToken ct);

    IDisposable HoldReviewedCopySourceDirectory(string path, SourcePathReview source, CancellationToken ct);

    IReviewedCopyDirectoryLease HoldReviewedCopyDirectory(DestinationPathReview review, string path,
        string expectedIdentity, string expectedParentIdentity, CancellationToken ct);
}

/// <summary>Retains the native directory and its named parent while final copy metadata is written.</summary>
internal interface IReviewedCopyDirectoryLease : IDisposable
{
    bool IsNamedAt(string path);
    void ApplyMetadata(DateTime? createdUtc, DateTime? modifiedUtc, FileAttributes? attributes);
}

/// <summary>
/// Native identity and metadata of one file-system item. On Linux <see cref="CreatedUtc"/> is .NET's stand-in (the
/// earlier of the modification and status change times), not a birth time: it is not shown there (LinuxBirthTime reads
/// the birth time), and it is never written back, as nothing on Linux sets a birth time.
/// </summary>
public sealed record FileSystemItemInfo(
    string Path,
    bool IsDirectory,
    bool IsLink,
    long Size,
    DateTime ModifiedUtc,
    DateTime CreatedUtc,
    FileAttributes Attributes,
    string? FileId = null,
    int LinkCount = 1,
    string? LinkTarget = null)
{
    public bool IsReadOnly => (Attributes & FileAttributes.ReadOnly) != 0;
}

/// <summary>Capability profile of the volume holding a path (ReFS/Dev Drive is its own profile, §8.1).</summary>
public sealed record VolumeInfo(
    string DeviceKey,
    string? FileSystem,
    bool SupportsNamedStreams,
    bool CaseSensitive,
    TimeSpan TimestampPrecision,
    bool SupportsHardLinks,
    bool SupportsSymbolicLinks,
    bool IsRemote,
    bool IsRemovable,
    bool SupportsRecycle,
    long FreeBytes = -1)
{
    public static VolumeInfo Unknown(string path) => new(PathUtil.GetDeviceKey(path), null, false, !OperatingSystem.IsWindows(),
        TimeSpan.FromSeconds(2), false, false, false, false, false);

    /// <summary>
    /// Whether a file keeps its identity when renamed. FAT and exFAT derive it from where the file's directory entry lies,
    /// which a longer name can move (review finding R-M2), so an identity is not compared across a rename there.
    /// </summary>
    public bool IdentitySurvivesRename => FileSystem is not { } fs ||
        !(fs.Contains("fat", StringComparison.OrdinalIgnoreCase) || fs.Contains("msdos", StringComparison.OrdinalIgnoreCase));
}

public enum RecycleClassification
{
    Recyclable,
    /// <summary>Network shares and most removable media have no Recycle Bin.</summary>
    NoRecycleBin,
    /// <summary>Larger than the bin's quota: the Shell would delete it permanently.</summary>
    TooLarge,
    /// <summary>The name is too long for the bin.</summary>
    NameTooLong,
    Unknown,
}

public enum RecycleOutcome
{
    Recycled,
    /// <summary>The platform destroyed the item instead of recycling it. Reported, never hidden.</summary>
    PermanentlyDeleted,
    Failed,
    /// <summary>FileCat stopped the item because it would have been deleted permanently.</summary>
    Aborted,
    NotAttempted,
}

/// <param name="RecycledId">Platform identifier of the item in the bin, used for guarded restore.</param>
public sealed record RecycleResult(string Path, RecycleOutcome Outcome, string? RecycledId = null, string? Error = null);

/// <summary>Result of a handle-bound tree delete, where supported by the platform adapter.</summary>
public sealed record BoundTreeDeletion(int Done, int Failed, IReadOnlyList<string> Problems)
{
    /// <summary>Read-only files kept because the caller said so, with the folders above them.</summary>
    public int ReadOnlyKept { get; init; }

    /// <summary>The first item another program holds open without sharing its deletion (antivirus, the indexer, a
    /// console in the folder), as a sharing violation: a retry may succeed.</summary>
    public IOException? InUse { get; init; }
}

/// <summary>Outcome of an object-bound replacement; a retained old target needs explicit user review.</summary>
/// <param name="InUse">Another program holds the destination open without letting it be deleted (an editor): nothing
/// changed, and the same replacement can be tried again once it lets go (I22).</param>
public sealed record BoundReplacement(bool Published, bool Changed, string? RetainedPath = null, string? Reason = null,
    IOException? InUse = null)
{
    /// <summary>
    /// The replacement is complete and the previous target was kept at <see cref="RetainedPath"/> on purpose (the Linux
    /// guarded replacement never deletes it), rather than left behind because its removal failed.
    /// </summary>
    public bool KeptByDesign { get; init; }

    /// <summary>The reviewed identity of the object kept at <see cref="RetainedPath"/>, when the adapter verified it.</summary>
    public string? RetainedIdentity { get; init; }
}

/// <summary>The source entry and both parent folders approved for a same-volume, object-bound move.</summary>
public sealed record ReviewedMoveBinding(string SourceIdentity, string SourceParentIdentity,
    string DestinationParentIdentity);

/// <summary>Content or identity-and-metadata evidence checked through the held handle before a reviewed rename.</summary>
public sealed record ReviewedMoveContent(string? Sha256, long Length, DateTime ModifiedUtc);

/// <summary>Result of deleting exactly the reviewed file object through an open handle.</summary>
public sealed record BoundDeletion(bool Deleted, bool Changed, string? Reason = null);

/// <summary>Result of renaming exactly the reviewed object to a free destination name.</summary>
public sealed record BoundMove(bool Moved, bool Changed, string? Reason = null)
{
    /// <summary>The native rename may have changed a name and could not prove that it restored it.</summary>
    public bool Uncertain { get; init; }
}

/// <summary>One exact member of a completely reviewed tree, for handle-bound deletion.</summary>
public sealed record BoundDeletionEntry(string Path, string? Identity, bool IsDirectory, bool IsLink,
    string? Sha256, long Length);

/// <summary>
/// Platform file-system mutations used by the operation engine (AI-02: controls never call these).
/// Every method is synchronous and called from job threads; failures throw IOException subclasses.
/// </summary>
public interface IFileSystemOperations
{
    FileSystemItemInfo? TryGetInfo(string path);
    VolumeInfo GetVolumeInfo(string path);

    /// <summary>
    /// Keep a regular source and its path components stable while a path-taking reader copies its bytes. The file is never
    /// a link, nor is a folder below <paramref name="root"/>, the folder the user chose to add; that folder and those above
    /// it are followed as by any program, except by an elevated FileCat (<see cref="PortableFileOperations.FollowableComponents"/>).
    /// </summary>
    IDisposable HoldRegularFile(string path, string? root = null);

    /// <summary>
    /// Keep a destination folder and its path components stable while a path-taking writer uses it. A folder below
    /// <paramref name="root"/>, the destination the user chose (by default the folder itself), is never a link; the root
    /// and the folders above it are followed as by any program, except by an elevated FileCat.
    /// </summary>
    IDisposable HoldDirectory(string path, string? root = null);

    /// <summary>Copies one file to a destination that must not exist (staged names only).</summary>
    void CopyFile(string source, string destination, FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct);

    /// <summary>
    /// Renames/moves within a volume. Replacing requires <paramref name="replaceExisting"/>. Replacing always writes
    /// through; <paramref name="writeThrough"/> makes a rename to a new name durable before returning as well.
    /// </summary>
    void Move(string source, string destination, bool replaceExisting, bool writeThrough = false);

    /// <summary>Whether a rename may retain the conflicting item under a free sibling name.</summary>
    bool CanRetainRenameTarget(string destination) => CanReplaceReviewed(destination);

    /// <summary>Claims a free name without falling back to a rename that may overwrite it.</summary>
    void MoveToFreeName(string source, string destination) => Move(source, destination, replaceExisting: false, writeThrough: true);

    /// <summary>
    /// Atomically avoid overwriting a different destination object after its review: its complete content
    /// (<paramref name="expectedSha256"/>), or, for a file beyond the content-review budget or one a cloud provider keeps
    /// (an empty hash), its native identity, length and last write time (<paramref name="expectedModifiedUtc"/>). Null
    /// means this adapter has no bound protocol; callers must not infer safety from a pathname-only recheck.
    /// </summary>
    BoundReplacement? ReplaceReviewed(string source, string destination, string? expectedIdentity, string expectedSha256,
        long expectedLength, CancellationToken ct, string? recoveryPath = null, DateTime? expectedModifiedUtc = null);

    /// <summary>Replace the reviewed target only by moving the exact reviewed source between its reviewed parents.</summary>
    BoundReplacement? ReplaceReviewedMoveIdentified(string source, string destination, string? expectedIdentity,
        string expectedSha256, long expectedLength, ReviewedMoveBinding move, CancellationToken ct,
        string? recoveryPath = null, DateTime? expectedModifiedUtc = null) => null;

    /// <summary>Whether <see cref="ReplaceReviewed"/> can replace an item at this destination. Where it cannot, an item
    /// there is not offered for replacement, rather than refused after the whole copy.</summary>
    bool CanReplaceReviewed(string destination);

    /// <summary>
    /// Whether a folder held by <see cref="HoldDirectory"/> has itself become a link since: an empty folder can be made a
    /// mount point in place, which keeps its name. Asked once a file was created in it, when it can no longer become one.
    /// </summary>
    bool HeldDirectoryRedirected(IDisposable lease);

    /// <summary>Reserve a candidate retained-target name before a bound replacement is durably journaled.</summary>
    string? PrepareReviewedReplacement(string source, string destination);

    BoundDeletion? DeleteReviewedFile(string path, string? expectedIdentity, string expectedSha256,
        long expectedLength, CancellationToken ct);

    /// <summary>
    /// Deletes a file FileCat itself created, whose identity it recorded, through a handle bound to that identity (its
    /// bytes may be partial). Null means this adapter has no handle-bound deletion; callers must not fall back to a bare
    /// pathname outside a folder only FileCat can change (risk R21).
    /// </summary>
    BoundDeletion? DeleteOwnedFile(string path, string expectedIdentity) => null;

    /// <summary>Delete an owned stage only after checking that its held object remains clear of EFS.</summary>
    BoundDeletion? DeleteClearOwnedFile(string path, string expectedIdentity) => null;

    BoundTreeDeletion? DeleteReviewedTree(string path, IReadOnlyList<BoundDeletionEntry> reviewed,
        Action checkpoint, CancellationToken ct);

    /// <summary>
    /// Permanently deletes one file, link or special file while its name still binds the reviewed identity, without
    /// a content check (the reviewed root binding of an explicitly approved deletion). Null means this adapter cannot bind
    /// the removal; callers must refuse rather than fall back to a pathname deletion.
    /// </summary>
    BoundDeletion? DeleteIdentifiedFile(string path, string expectedIdentity, CancellationToken ct) => null;

    /// <summary>
    /// Permanently deletes the folder that still has the reviewed identity and what is inside it when it is removed,
    /// through held folders: links are removed as links, never followed, and another mounted file system is never
    /// entered. Null means this adapter cannot bind the removal; callers must refuse rather than fall back.
    /// </summary>
    BoundTreeDeletion? DeleteIdentifiedTree(string path, string expectedIdentity, Action checkpoint,
        Func<string, bool>? deleteReadOnly, CancellationToken ct) => null;

    /// <summary>
    /// Moves exactly the reviewed objects to the trash on their own file system; a name that no longer binds its
    /// reviewed identity is put back and reported. Null means this adapter cannot bind the trash move.
    /// </summary>
    IReadOnlyList<RecycleResult>? RecycleIdentified(IReadOnlyList<(string Path, string Identity)> items,
        Action<string>? itemStarted, CancellationToken ct) => null;

    /// <summary>
    /// Moves exactly the reviewed object to the trash recorded as <paramref name="recordAs"/>: a replaced file's previous
    /// version, set aside under a temporary name, goes in as the file it was (its name, and where it would be restored).
    /// Where the trash keeps no such record, the object's own name is used. Null as for <see cref="RecycleIdentified"/>.
    /// </summary>
    RecycleResult? RecycleIdentifiedAs(string path, string identity, string recordAs, CancellationToken ct) =>
        RecycleIdentified([(path, identity)], null, ct) is [var result] ? result : null;

    /// <summary>
    /// Renames exactly the reviewed object to a free name on the same file system, never replacing; a substitute that
    /// took the source name is put back. Null means this adapter cannot bind the rename; callers must refuse.
    /// </summary>
    BoundMove? MoveIdentified(string source, string destination, string expectedIdentity, CancellationToken ct) => null;

    /// <summary>Whether this adapter can rename between two reviewed, held parent directories.</summary>
    bool SupportsReviewedMoveWithParents => false;
    /// <summary>Whether this adapter can copy a reviewed directory tree through bound native source and destination handles.</summary>
    bool SupportsReviewedDirectoryCopy => false;
    /// <summary>Moves the reviewed item only while both parent names still bind their reviewed directories.</summary>
    BoundMove? MoveIdentifiedReviewed(string source, string destination, string expectedIdentity,
        string expectedSourceParent, string expectedDestinationParent, CancellationToken ct,
        ReviewedMoveContent? content = null) => null;

    void CreateDirectory(string path);
    void CreateDirectoryForCopy(string path, UnixFileMode mode) => CreateDirectory(path);

    /// <summary>Permanently deletes one file or link (never follows it).</summary>
    void DeleteFile(string path);

    /// <summary>Permanently deletes an empty directory or a directory link (never its target's content).</summary>
    void DeleteDirectory(string path);

    /// <summary>Deletes a tree through verified directory handles, or returns null when this adapter lacks that operation.</summary>
    /// <param name="deleteReadOnly">Asked before a read-only file is deleted, with its path: false keeps it. Without
    /// it, read-only files are deleted as any other.</param>
    BoundTreeDeletion? DeleteTreeBound(string path, Action checkpoint, Func<string, bool>? deleteReadOnly = null);

    void SetAttributes(string path, FileAttributes attributes);

    void SetTimes(string path, DateTime? createdUtc, DateTime? modifiedUtc);

    /// <summary>Copies a directory link/junction as a link. Returns false when the platform cannot.</summary>
    bool TryCopyLink(string source, string destination, bool isDirectory, out string? error);

    RecycleClassification ClassifyRecycle(string path, long size);

    /// <summary>Recycles items, reporting a verified per-item outcome (plan §9.2).</summary>
    IReadOnlyList<RecycleResult> Recycle(IReadOnlyList<string> paths, Action<string>? itemStarted, CancellationToken ct);

    /// <summary>Restores a recycled item to its original location when it is still in the bin.</summary>
    bool TryRestoreRecycled(string recycledId, string originalPath, out string? error);

    /// <summary>Mark-of-the-Web / quarantine origin data, or null.</summary>
    string? ReadOriginMark(string path);

    /// <summary>Reads the download mark of a captured archive input under the platform's output admission policy.</summary>
    string? ReadArchiveSourceOriginMark(string path, string? identity, CancellationToken ct) => ReadOriginMark(path);

    /// <summary>Holds the already opened archive payload against a change in native encryption state while it is read.</summary>
    IDisposable? HoldArchivePackingInput(SafeFileHandle source) => null;

    /// <summary>Writes origin data; returns false when the destination cannot store it (reported as a security loss).</summary>
    bool WriteOriginMark(string path, string mark);

    /// <summary>Names of alternate data streams (without the default stream); empty where the platform has none.
    /// Throws when the platform's stream inventory cannot be completed, including a missing source.</summary>
    IReadOnlyList<string> GetAlternateStreams(string path);

    /// <summary>True when <see cref="CopyFile"/> itself keeps attributes, times, and streams (native copy engines).</summary>
    bool CopyPreservesMetadata { get; }

    /// <summary>
    /// Root of the volume holding <paramref name="path"/> (a mount point for mounted folders), used to tell whether a
    /// rename can stay on one volume.
    /// </summary>
    string GetVolumeRoot(string path);

    /// <summary>
    /// Creates a link at <paramref name="linkPath"/>, which must not exist. A symbolic link's target may be relative to
    /// the link's folder; junction and hard link targets are absolute. Junctions exist only on Windows.
    /// </summary>
    void CreateLink(string linkPath, string target, LinkKind kind, bool isDirectory);

    /// <summary>
    /// Whether this process may create symbolic links (on Windows: Developer Mode or the privilege), found by a probe
    /// in the temporary folder; null when the probe could not tell.
    /// </summary>
    bool? CanCreateSymbolicLinks { get; }

    /// <summary>A stable identity of the file (volume and file ID), without following links; null where unavailable.</summary>
    string? GetFileIdentity(string path);

    /// <summary>Identity of the actual file open for reading, when the platform can establish it.</summary>
    string? GetOpenedFileIdentity(SafeFileHandle file) => null;

    /// <summary>
    /// Create one new folder or empty file named <paramref name="name"/> inside the reviewed existing parent, never replacing
    /// an existing name and never through a link. Linux and macOS pin the parent without following links and create relative to it;
    /// the Windows operations create relative to a held parent handle that must still be the reviewed folder. Elsewhere the
    /// create refuses before any change.
    /// </summary>
    void CreateReviewedLeaf(DestinationPathReview review, string parentPath, string name, bool directory, Action checkpoint,
        Jobs.JobJournal journal)
    {
        if (directory) Jobs.LinuxReviewedCreateLeaf.CreateDirectory(review, parentPath, name, checkpoint, journal);
        else Jobs.LinuxReviewedCreateLeaf.CreateEmptyFile(review, parentPath, name, checkpoint, journal);
    }

    /// <summary>Attributes of the actual opened file, including its current EFS state on Windows.</summary>
    FileAttributes GetOpenedFileAttributes(SafeFileHandle file) => File.GetAttributes(file);

    /// <summary>
    /// Where <paramref name="path"/> really is: its full path with every link on the way and at its end resolved
    /// (junctions, symbolic links, and on Windows mapped drives, as a UNC path). Null where the platform cannot tell or the
    /// path does not exist.
    /// </summary>
    string? GetFinalPath(string path);

    /// <summary>
    /// Observe the file reached by a path, following links. Implementations may obtain its identity without
    /// materializing the final path; a missing identity is never evidence that an existing file is safe to replace.
    /// </summary>
    ResolvedFileObservation ObserveResolvedFile(string path)
    {
        var final = GetFinalPath(path);
        return new(final, GetFileIdentity(final ?? path));
    }

    /// <summary>
    /// Whether another file system is mounted at this folder (a drive, a share, a bind mount). On Linux and macOS such a
    /// folder is an ordinary directory, so a permanent delete of a folder above it stops there rather than reach into
    /// another volume; on Windows a folder a volume is mounted at is a reparse point, never followed anyway.
    /// </summary>
    bool IsMountPoint(string path) => !OperatingSystem.IsWindows() && PortableFileOperations.IsUnixMountPoint(path);
}

public enum LinkKind
{
    Symbolic,
    /// <summary>A Windows mount-point reparse point to a local folder; needs no privilege.</summary>
    Junction,
    /// <summary>Another name of the same file on the same volume.</summary>
    Hard,
}

public readonly record struct ResolvedFileObservation(string? FinalPath, string? Identity);

/// <summary>
/// Portable implementation over System.IO: streamed copy with progress, links via .NET link APIs, and the
/// freedesktop.org trash (Linux) or ~/.Trash (macOS).
/// </summary>
public class PortableFileOperations : IFileSystemOperations
{
    private const int BufferSize = 1024 * 1024;

    public virtual BoundTreeDeletion? DeleteTreeBound(string path, Action checkpoint, Func<string, bool>? deleteReadOnly = null) => null;

    public virtual BoundReplacement? ReplaceReviewed(string source, string destination, string? expectedIdentity,
        string expectedSha256, long expectedLength, CancellationToken ct, string? recoveryPath = null,
        DateTime? expectedModifiedUtc = null) => null;

    public virtual BoundReplacement? ReplaceReviewedMoveIdentified(string source, string destination, string? expectedIdentity,
        string expectedSha256, long expectedLength, ReviewedMoveBinding move, CancellationToken ct,
        string? recoveryPath = null, DateTime? expectedModifiedUtc = null) => null;

    public virtual bool CanReplaceReviewed(string destination) => false;

    public virtual bool CanRetainRenameTarget(string destination) => CanReplaceReviewed(destination);

    public virtual void MoveToFreeName(string source, string destination) =>
        Move(source, destination, replaceExisting: false, writeThrough: true);

    public virtual bool HeldDirectoryRedirected(IDisposable lease) => false;

    public virtual string? PrepareReviewedReplacement(string source, string destination) => null;

    public virtual BoundDeletion? DeleteReviewedFile(string path, string? expectedIdentity, string expectedSha256,
        long expectedLength, CancellationToken ct) => null;

    public virtual BoundDeletion? DeleteOwnedFile(string path, string expectedIdentity) => null;
    public virtual BoundDeletion? DeleteClearOwnedFile(string path, string expectedIdentity) => null;

    public virtual BoundTreeDeletion? DeleteReviewedTree(string path, IReadOnlyList<BoundDeletionEntry> reviewed,
        Action checkpoint, CancellationToken ct) => null;

    public virtual BoundDeletion? DeleteIdentifiedFile(string path, string expectedIdentity, CancellationToken ct) => null;

    public virtual BoundTreeDeletion? DeleteIdentifiedTree(string path, string expectedIdentity, Action checkpoint,
        Func<string, bool>? deleteReadOnly, CancellationToken ct) => null;

    public virtual IReadOnlyList<RecycleResult>? RecycleIdentified(IReadOnlyList<(string Path, string Identity)> items,
        Action<string>? itemStarted, CancellationToken ct) => null;

    public virtual RecycleResult? RecycleIdentifiedAs(string path, string identity, string recordAs, CancellationToken ct) =>
        RecycleIdentified([(path, identity)], null, ct) is [var result] ? result : null;

    public virtual BoundMove? MoveIdentified(string source, string destination, string expectedIdentity, CancellationToken ct) => null;

    public virtual bool SupportsReviewedMoveWithParents => false;
    public virtual bool SupportsReviewedDirectoryCopy => false;
    public virtual BoundMove? MoveIdentifiedReviewed(string source, string destination, string expectedIdentity,
        string expectedSourceParent, string expectedDestinationParent, CancellationToken ct,
        ReviewedMoveContent? content = null) => null;

    public virtual IDisposable HoldRegularFile(string path, string? root = null)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        string full = Path.GetFullPath(path);
        RefuseLinks(full, FollowableComponents(full, root, file: true), "The source path contains a link; it was not added to the archive.");
        if ((File.GetAttributes(full) & FileAttributes.Directory) != 0) throw new IOException("The source is a folder, not a regular file.");
        return EmptyLease.Instance;
    }

    public virtual IDisposable HoldDirectory(string path, string? root = null)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        string full = Path.GetFullPath(path);
        RefuseLinks(full, FollowableComponents(full, root, file: false), "The destination folder path contains a link; nothing was written there.");
        if ((File.GetAttributes(full) & FileAttributes.Directory) == 0) throw new IOException("The destination is not a folder.");
        return EmptyLease.Instance;
    }

    /// <summary>
    /// How many leading components of a full path may be links that are followed: those up to <paramref name="root"/>, the
    /// folder the user chose (by default a folder itself, or a file's folder), and that folder. A link below it is never
    /// followed (AC-20: links are neither followed nor stored there), nor is a file that is itself one. A folder above the
    /// chosen one (created on the way to it) is followed like it; any other path follows none.
    /// </summary>
    public static int FollowableComponents(string full, string? root, bool file)
    {
        int count = Components(full), followable = file ? count - 1 : count;
        if (root is null) return followable;
        string chosen = Path.GetFullPath(root);
        if (PathUtil.IsSameOrUnder(full, chosen)) return Math.Min(followable, Components(chosen));
        return !file && PathUtil.IsSameOrUnder(chosen, full) ? followable : 0;
    }

    private static int Components(string full) =>
        full[(Path.GetPathRoot(full)?.Length ?? 0)..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>
    /// Refuses a link where it is not followed (<see cref="FollowableComponents"/>). Where it would be, an elevated FileCat
    /// (administrator, or root) still refuses it, so that a link another, standard user placed cannot redirect what it
    /// reads or writes (AC-20), unless only the system could have placed it: one owned by root, in a folder root owns and
    /// nobody else may write to (macOS's /var and /tmp, where every temporary folder is). Without elevation it is followed,
    /// as by any program: whoever could place one could do as much with the user's own rights.
    /// </summary>
    private static void RefuseLinks(string full, int followable, string refusal)
    {
        bool elevated = State.ProcessAuthority.IsElevatedOrRoot;
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) throw new IOException("The path has no root.");
        string current = root;
        int index = 0;
        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            bool followed = index++ < followable;
            if (followed && !elevated) continue;
            if (ReparseLinks.IsLink(current) && !(followed && IsSystemLink(current))) throw new IOException(refusal);
        }
    }

    private static bool IsSystemLink(string path) =>
        !OperatingSystem.IsWindows() && UnixFiles.Stat(path) is { IsLink: true, Owner: 0 }
        && Path.GetDirectoryName(path) is { } folder && UnixFiles.Stat(folder) is { IsDirectory: true, Owner: 0 } holder
        && (holder.Mode & 0x12) == 0; // no group or other write (0o022)

    private sealed class EmptyLease : IDisposable
    {
        public static EmptyLease Instance { get; } = new();
        public void Dispose() { }
    }

    public virtual FileSystemItemInfo? TryGetInfo(string path)
    {
        try
        {
            PathUtil.RefuseAmbiguousUnixName(path);
            FileSystemInfo fi = new FileInfo(path);
            if (!fi.Exists)
            {
                fi = new DirectoryInfo(path);
                if (!fi.Exists)
                {
                    // A dangling link still exists as an item.
                    var link = new FileInfo(path);
                    if (link.LinkTarget is null) return null;
                    fi = link;
                }
            }
            return FromInfo(fi, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Item information from data an enumeration or stat already returned. Only reparse points are asked for their
    /// link target: reading it opens a handle, which would double the cost of every ordinary file.
    /// </summary>
    public static FileSystemItemInfo FromInfo(FileSystemInfo fi, string? path = null)
    {
        PathUtil.RefuseAmbiguousUnixName(path ?? fi.FullName);
        bool isDir = fi is DirectoryInfo;
        string? linkTarget = (fi.Attributes & FileAttributes.ReparsePoint) != 0 ? fi.LinkTarget : null;
        return new FileSystemItemInfo(path ?? fi.FullName, isDir, linkTarget is not null, isDir ? -1 : ((FileInfo)fi).Length,
            fi.LastWriteTimeUtc, fi.CreationTimeUtc, fi.Attributes, null, 1, linkTarget);
    }

    public virtual bool CopyPreservesMetadata => false;

    public virtual string GetVolumeRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full) ?? path;
        return UnixVolumeRoot(full);
    }

    /// <summary>
    /// Unix: one root holds every path, so the volume is the deepest mount point above the path. A rename across mount
    /// points would otherwise become the runtime's unguarded copy-and-delete.
    /// </summary>
    public static string UnixVolumeRoot(string fullPath)
    {
        var full = fullPath;
        string best = "/";
        foreach (var mount in MountPoints())
        {
            if (mount.Length > best.Length && (full == mount || full.StartsWith(mount.EndsWith('/') ? mount : mount + "/", StringComparison.Ordinal)))
                best = mount;
        }
        return best;
    }

    /// <summary>Unix: whether a folder is itself one of the mount points (the system's mount table; bind mounts included).</summary>
    public static bool IsUnixMountPoint(string fullPath)
    {
        string path = fullPath.Length > 1 ? fullPath.TrimEnd('/') : fullPath;
        foreach (var mount in MountPoints())
            if ((mount.Length > 1 ? mount.TrimEnd('/') : mount) == path) return true;
        return false;
    }

    private static string[] _mounts = [];
    private static long _mountsRead;

    private static string[] MountPoints()
    {
        if (Environment.TickCount64 - Volatile.Read(ref _mountsRead) < 5000 && _mounts.Length > 0) return _mounts;
        try
        {
            _mounts = DriveInfo.GetDrives().Select(d => d.Name).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _mounts = ["/"];
        }
        Volatile.Write(ref _mountsRead, Environment.TickCount64);
        return _mounts;
    }

    public virtual VolumeInfo GetVolumeInfo(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? "/";
            // Linux and macOS: the mount that holds the path, by whole names from the mount table, which is also its device
            // key, so a hard link's same-drive check and the I/O lanes name a mount alike ("/mnt/data" never holds
            // "/mnt/datastore").
            string? mount = OperatingSystem.IsWindows() ? null : PathUtil.GetDeviceKey(full);
            DriveInfo? best = null;
            foreach (var d in DriveInfo.GetDrives())
            {
                bool holds = mount is null ? path.StartsWith(d.Name, StringComparison.Ordinal) : HoldsUnix(d.Name, mount);
                if (holds && (best is null || d.Name.Length > best.Name.Length)) best = d;
            }
            var fs = best?.IsReady == true ? best.DriveFormat : null;
            bool fat = fs is not null && (fs.Contains("fat", StringComparison.OrdinalIgnoreCase) || fs.Contains("msdos", StringComparison.OrdinalIgnoreCase));
            return new VolumeInfo(mount ?? best?.Name ?? root, fs, false, !OperatingSystem.IsMacOS() && !fat,
                fat ? TimeSpan.FromSeconds(2) : TimeSpan.FromTicks(1), !fat, !fat,
                best?.DriveType == DriveType.Network, best?.DriveType == DriveType.Removable,
                TrashDirectoryFor(path) is not null, best?.IsReady == true ? best.AvailableFreeSpace : -1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VolumeInfo.Unknown(path);
        }
    }

    /// <summary>Whether a Linux or macOS mount point holds <paramref name="path"/> (or a mount's key), by whole names.</summary>
    private static bool HoldsUnix(string mountPoint, string path) =>
        mountPoint == "/" || path == mountPoint || path.StartsWith(mountPoint.TrimEnd('/') + "/", StringComparison.Ordinal);

    public virtual void CopyFile(string source, string destination, FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct)
    {
        PathUtil.RefuseAmbiguousUnixName(source);
        PathUtil.RefuseAmbiguousUnixName(destination);
        var info = options.OpenBoundSource is null ? new FileInfo(source) : null;
        if (options.CopyLinkAsLink && info?.LinkTarget is { } linkTarget)
        {
            File.CreateSymbolicLink(destination, linkTarget);
            return;
        }
        long total = info?.Length ?? 0;
        bool created = false;
        // An ACL may deny someone whom the mode bits allow. Keep a new Unix file owner-only until its
        // final mode and any POSIX ACL have both been applied through the held destination handle.
        var create = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1, Options = FileOptions.SequentialScan };
        UnixFileMode mode = 0;
        if (!OperatingSystem.IsWindows() && info is not null)
        {
            mode = File.GetUnixFileMode(source);
            create.UnixCreateMode = UnixPermissions.WhileCopying(isDirectory: false);
        }
        bool linuxModeSet = false;
        try
        {
            using var src = OpenCopySourceWithRecord();
            if (options.OpenBoundSource is not null)
            {
                if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Bound copy sources require Linux.");
                total = src.Length;
                mode = File.GetUnixFileMode(src.SafeFileHandle);
                create.UnixCreateMode = UnixPermissions.WhileCopying(isDirectory: false);
            }
            using (var dst = options.OpenCreatedArtifact is { } open
                ? new FileStream(open(), FileAccess.Write, bufferSize: 1)
                : new FileStream(destination, create))
            {
                created = true;
                options.RecordCreatedArtifact?.Invoke(dst.SafeFileHandle);
                var buffer = new byte[BufferSize];
                void Advanced(long done)
                {
                    ct.ThrowIfCancellationRequested();
                    if (progress?.Invoke(done, total) == CopyProgressAction.Cancel) throw new OperationCanceledException(ct);
                }
                bool sparseCopied = (OperatingSystem.IsWindows() && info is not null && (info.Attributes & FileAttributes.SparseFile) != 0 &&
                    WindowsSparseCopy.TryCopy(src, dst, total, buffer, options.DisablePreallocation, Advanced, ct)) ||
                    UnixSparseCopy.TryCopy(src, dst, total, buffer, Advanced, ct);
                if (!sparseCopied)
                {
                    src.Position = 0; // extent probing may have moved the shared native descriptor
                    if (total > 0 && !options.DisablePreallocation) dst.SetLength(total);
                    long done = 0;
                    int n;
                    while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        dst.Write(buffer, 0, n);
                        done += n;
                        Advanced(done);
                    }
                    if (dst.Length != done) dst.SetLength(done);
                }
                // On macOS the resource fork is an extended attribute, not part of FileStream's data fork.
                // Copy it (and the other xattrs) between the already-open files before the new name is published.
                // A failure must discard this destination rather than report a complete copy with missing bytes.
                if (OperatingSystem.IsMacOS()) MacExtendedAttributes.Copy(src, dst, ct);
                if (OperatingSystem.IsLinux()) linuxModeSet = LinuxPosixAcl.CopyFile(src, dst, ct);
                if (OperatingSystem.IsLinux() && options.RecordCreatedArtifact is not null)
                {
                    if (Xattr.Get(src.SafeFileHandle, UnixFileOperations.OriginAttribute) is { } origin &&
                        !Xattr.WriteReadable(dst.SafeFileHandle, UnixFileOperations.OriginAttribute, origin))
                        throw new IOException("The download origin could not be copied through the held file handles.");
                    File.SetLastWriteTimeUtc(dst.SafeFileHandle, info?.LastWriteTimeUtc ?? File.GetLastWriteTimeUtc(src.SafeFileHandle));
                    if (!linuxModeSet)
                        try { File.SetUnixFileMode(dst.SafeFileHandle, UnixPermissions.ForCopy(mode, isDirectory: false)); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                dst.Flush(flushToDisk: options.FlushDestination);
            }
            if (OperatingSystem.IsLinux() && options.RecordCreatedArtifact is not null) return;
            File.SetLastWriteTimeUtc(destination, info!.LastWriteTimeUtc);
            // Linux keeps no settable creation time: .NET's SetCreationTime there sets the modification time, to the
            // earlier of the source's modification and status change times (a source modified "in the future" lost its time).
            if (!OperatingSystem.IsLinux()) File.SetCreationTimeUtc(destination, info.CreationTimeUtc);
            if (!OperatingSystem.IsWindows() && !linuxModeSet)
            {
                // Drives without permissions (FAT, some network shares) refuse or ignore this; the copy itself is complete.
                try { File.SetUnixFileMode(destination, UnixPermissions.ForCopy(mode, isDirectory: false)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch
        {
            // Only a destination this call created is removed: an item that already existed is never touched.
            // A reviewed copy retains uncertain artifacts until a qualified owned-cleanup route can retire them.
            if (created && options.RecordCreatedArtifact is null) TryDelete(destination);
            throw;
        }

        FileStream OpenCopySource()
        {
            if (options.OpenBoundSource is { } bound)
            {
                var held = bound();
                try { return new FileStream(held, FileAccess.Read, bufferSize: 1); }
                catch { held.Dispose(); throw; }
            }
            if (options.ReviewedSource is not { } reviewed || !OperatingSystem.IsLinux())
                return new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            var handle = UnixFiles.OpenRegularFileForRead(source, noFollow: true);
            try
            {
                if (reviewed.Identity is null || GetOpenedFileIdentity(handle) != reviewed.Identity ||
                    RandomAccess.GetLength(handle) != reviewed.Info.Size ||
                    File.GetLastWriteTimeUtc(handle) != reviewed.Info.ModifiedUtc)
                    throw new IOException("The opened source no longer matches the copy review.");
                return new FileStream(handle, FileAccess.Read, bufferSize: 1);
            }
            catch { handle.Dispose(); throw; }
        }

        FileStream OpenCopySourceWithRecord()
        {
            var opened = OpenCopySource();
            try
            {
                options.RecordOpenedSource?.Invoke(opened.SafeFileHandle);
                return opened;
            }
            catch
            {
                opened.Dispose();
                throw;
            }
        }
    }

    protected static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public virtual void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
    {
        PathUtil.RefuseAmbiguousUnixName(source);
        PathUtil.RefuseAmbiguousUnixName(destination);
        if (Directory.Exists(source) && new DirectoryInfo(source).LinkTarget is null)
        {
            if (replaceExisting) throw new IOException("Directories are merged item by item, never replaced wholesale.");
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination, replaceExisting);
        }
    }

    public virtual void CreateDirectory(string path)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException($"An item named \"{Path.GetFileName(path)}\" already exists.");
        Directory.CreateDirectory(path);
    }

    public virtual void CreateDirectoryForCopy(string path, UnixFileMode mode)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        if (OperatingSystem.IsWindows()) { CreateDirectory(path); return; }
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException($"An item named \"{Path.GetFileName(path)}\" already exists.");
        Directory.CreateDirectory(path, mode);
    }

    public virtual void DeleteFile(string path)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        File.Delete(path);
    }

    public virtual void DeleteDirectory(string path)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        var di = new DirectoryInfo(path);
        if (di.LinkTarget is not null)
        {
            // Removing a link removes only the link.
            di.Delete(recursive: false);
            return;
        }
        Directory.Delete(path, recursive: false);
    }

    public virtual void SetAttributes(string path, FileAttributes attributes)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        File.SetAttributes(path, attributes);
    }

    public virtual void SetTimes(string path, DateTime? createdUtc, DateTime? modifiedUtc)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        bool dir = Directory.Exists(path);
        // Nothing on Linux sets a birth time: .NET's SetCreationTime there sets the modification time instead.
        if (createdUtc is { } c && !OperatingSystem.IsLinux())
        {
            if (dir) Directory.SetCreationTimeUtc(path, c);
            else File.SetCreationTimeUtc(path, c);
        }
        if (modifiedUtc is { } m)
        {
            if (dir) Directory.SetLastWriteTimeUtc(path, m);
            else File.SetLastWriteTimeUtc(path, m);
        }
    }

    public virtual bool TryCopyLink(string source, string destination, bool isDirectory, out string? error)
    {
        error = null;
        try
        {
            PathUtil.RefuseAmbiguousUnixName(source);
            PathUtil.RefuseAmbiguousUnixName(destination);
            var target = isDirectory ? new DirectoryInfo(source).LinkTarget : new FileInfo(source).LinkTarget;
            if (target is null)
            {
                error = "The item is not a link.";
                return false;
            }
            if (isDirectory) Directory.CreateSymbolicLink(destination, target);
            else File.CreateSymbolicLink(destination, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    public virtual RecycleClassification ClassifyRecycle(string path, long size) =>
        TrashDirectoryFor(path) is null ? RecycleClassification.NoRecycleBin : RecycleClassification.Recyclable;

    /// <summary>The trash on the path's own volume (see <see cref="UnixTrash"/>), or null where there is none.</summary>
    public static string? TrashDirectoryFor(string path) => UnixTrash.For(path)?.Root;

    public virtual IReadOnlyList<RecycleResult> Recycle(IReadOnlyList<string> paths, Action<string>? itemStarted, CancellationToken ct)
    {
        var results = new List<RecycleResult>();
        foreach (var p in paths)
        {
            if (ct.IsCancellationRequested)
            {
                results.Add(new RecycleResult(p, RecycleOutcome.NotAttempted));
                continue;
            }
            itemStarted?.Invoke(p);
            var trash = OperatingSystem.IsWindows() ? null : UnixTrash.For(p);
            if (trash is null || OperatingSystem.IsWindows())
            {
                results.Add(new RecycleResult(p, RecycleOutcome.Aborted, null, "No trash is available for this location."));
                continue;
            }
            try
            {
                PathUtil.RefuseAmbiguousUnixName(p);
                results.Add(new RecycleResult(p, RecycleOutcome.Recycled, UnixTrash.Put(p, trash)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new RecycleResult(p, RecycleOutcome.Failed, null, ex.Message));
            }
        }
        return results;
    }

    public virtual bool TryRestoreRecycled(string recycledId, string originalPath, out string? error)
    {
        error = null;
        try
        {
            PathUtil.RefuseAmbiguousUnixName(recycledId);
            PathUtil.RefuseAmbiguousUnixName(originalPath);
            if (File.Exists(originalPath) || Directory.Exists(originalPath))
            {
                error = "An item already exists at the original location.";
                return false;
            }
            if (Directory.Exists(recycledId)) Directory.Move(recycledId, originalPath);
            else if (File.Exists(recycledId)) File.Move(recycledId, originalPath);
            else
            {
                error = "The item is no longer in the trash.";
                return false;
            }
            if (UnixTrash.InfoFileFor(recycledId) is { } info) TryDelete(info);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    public virtual string? ReadOriginMark(string path) => null;

    public virtual string? ReadArchiveSourceOriginMark(string path, string? identity, CancellationToken ct) => ReadOriginMark(path);

    public virtual IDisposable? HoldArchivePackingInput(SafeFileHandle source) => null;

    public virtual bool WriteOriginMark(string path, string mark) => false;

    public virtual IReadOnlyList<string> GetAlternateStreams(string path) => [];

    public virtual void CreateLink(string linkPath, string target, LinkKind kind, bool isDirectory)
    {
        PathUtil.RefuseAmbiguousUnixName(linkPath);
        PathUtil.RefuseAmbiguousUnixName(target);
        if (File.Exists(linkPath) || Directory.Exists(linkPath) || new FileInfo(linkPath).LinkTarget is not null)
            throw new IOException($"An item named \"{Path.GetFileName(linkPath)}\" already exists.");
        switch (kind)
        {
            case LinkKind.Symbolic when isDirectory:
                Directory.CreateSymbolicLink(linkPath, target);
                break;
            case LinkKind.Symbolic:
                File.CreateSymbolicLink(linkPath, target);
                break;
            case LinkKind.Hard:
                if (!(OperatingSystem.IsWindows() ? NativeLinks.CreateHardLinkW(linkPath, target, 0) : NativeLinks.Link(target, linkPath) == 0))
                    throw new IOException(OperatingSystem.IsWindows()
                        ? new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError()).Message
                        : $"The hard link could not be created (error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
                break;
            default:
                throw new PlatformNotSupportedException("Junctions exist only on Windows; create a symbolic link instead.");
        }
    }

    private bool? _canCreateSymbolicLinks;
    private bool _probed;

    public virtual bool? CanCreateSymbolicLinks
    {
        get
        {
            if (_probed) return _canCreateSymbolicLinks;
            string probe = Path.Combine(Path.GetTempPath(), $"filecat-link-probe-{Guid.NewGuid():N}");
            try
            {
                File.CreateSymbolicLink(probe, "target-that-does-not-exist");
                _canCreateSymbolicLinks = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ERROR_PRIVILEGE_NOT_HELD: no Developer Mode and no privilege. Anything else says nothing about links.
                _canCreateSymbolicLinks = (ex.HResult & 0xFFFF) == 1314 ? false : null;
            }
            finally
            {
                try { File.Delete(probe); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _probed = true;
            return _canCreateSymbolicLinks;
        }
    }

    /// <summary>Linux and macOS: the device and inode of the path's own entry (Windows overrides with volume and file ID).</summary>
    public virtual string? GetFileIdentity(string path) =>
        PathUtil.HasAmbiguousUnixName(path) ? null : UnixFiles.Stat(path) is { } s ? s.Identity.ToString() : null;

    public virtual string? GetOpenedFileIdentity(SafeFileHandle file) => UnixFiles.Stat(file)?.Identity.ToString();

    /// <summary>Linux and macOS: the pinned-parent create (the Windows operations override this with a handle-relative create).</summary>
    public virtual void CreateReviewedLeaf(DestinationPathReview review, string parentPath, string name, bool directory,
        Action checkpoint, Jobs.JobJournal journal)
    {
        if (directory) Jobs.LinuxReviewedCreateLeaf.CreateDirectory(review, parentPath, name, checkpoint, journal);
        else Jobs.LinuxReviewedCreateLeaf.CreateEmptyFile(review, parentPath, name, checkpoint, journal);
    }

    public virtual FileAttributes GetOpenedFileAttributes(SafeFileHandle file) => File.GetAttributes(file);

    /// <summary>Linux and macOS: realpath (Windows overrides with the handle's final path).</summary>
    public virtual string? GetFinalPath(string path) =>
        PathUtil.HasAmbiguousUnixName(path) ? null : UnixFiles.RealPath(path);

    public virtual ResolvedFileObservation ObserveResolvedFile(string path)
    {
        // Exact built-in Unix implementations can obtain the resolved object's device/inode in one stat call.
        // Keep virtual GetFinalPath/GetFileIdentity observations for subclasses that model changes or failures.
        if (!OperatingSystem.IsWindows() &&
            (GetType() == typeof(PortableFileOperations) || GetType() == typeof(UnixFileOperations)))
            return new(null, UnixFiles.Stat(path, followLinks: true) is { } s ? s.Identity.ToString() : null);
        var final = GetFinalPath(path);
        return new(final, GetFileIdentity(final ?? path));
    }

    /// <summary>Hashes the finite file length observed at opening; growth or truncation refuses the result.</summary>
    public static byte[] HashFile(string path, HashAlgorithmName algorithm, CancellationToken ct, Action<long>? progress = null, long? expectedLength = null)
    {
        ct.ThrowIfCancellationRequested();
        PathUtil.RefuseAmbiguousUnixName(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        long length = fs.Length;
        if (expectedLength is { } expected && expected != length) throw new IOException("The file length changed before verification.");
        var hash = HashStream(fs, algorithm, ct, progress, length);
        if (fs.Length != length) throw new IOException("The file length changed during verification.");
        return hash;
    }

    /// <summary>
    /// The hash of a stream read to its end; <paramref name="progress"/> gets the bytes read so far. A stated
    /// <paramref name="expectedLength"/> bounds the read to that many bytes and one end-of-content probe.
    /// </summary>
    public static byte[] HashStream(Stream stream, HashAlgorithmName algorithm, CancellationToken ct, Action<long>? progress = null, long? expectedLength = null)
    {
        if (expectedLength < 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        using var hash = IncrementalHash.CreateHash(algorithm);
        var buffer = new byte[BufferSize];
        long done = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Avoid overflow for a stated long.MaxValue length. The extra byte distinguishes exact EOF from growth.
            int want = expectedLength is { } limit && limit - done < buffer.Length ? (int)(limit - done) + 1 : buffer.Length;
            int n = stream.Read(buffer, 0, want);
            if (n < 0 || n > want || expectedLength is { } maximum && n > maximum - done)
                throw new IOException("The content exceeded its verification length or returned an invalid read count.");
            if (n == 0)
            {
                if (expectedLength is { } length && done != length) throw new IOException("The content ended before its verification length.");
                break;
            }
            hash.AppendData(buffer, 0, n);
            done += n;
            progress?.Invoke(done);
        }
        return hash.GetHashAndReset();
    }
}

internal static partial class NativeLinks
{
    [System.Runtime.InteropServices.LibraryImport("kernel32.dll", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static partial bool CreateHardLinkW(string linkPath, string existing, nint security);

    [System.Runtime.InteropServices.LibraryImport("libc", EntryPoint = "link", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf8, SetLastError = true)]
    internal static partial int Link(string existing, string linkPath);
}
