using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

public enum ArchiveChangeKind
{
    /// <summary>A file from disk becomes the member <see cref="ArchiveChange.MemberPath"/>.</summary>
    AddFile = 0,
    /// <summary>A folder from disk is added below <see cref="ArchiveChange.MemberPath"/>; links in it are skipped.</summary>
    AddFolder = 1,
    /// <summary>An empty folder entry ("name/").</summary>
    CreateFolderEntry = 2,
    /// <summary>The member, or every member below a folder path, is left out of the rebuilt archive.</summary>
    Delete = 3,
    /// <summary>The member, or a folder path with everything below it, gets <see cref="ArchiveChange.NewMemberPath"/>.</summary>
    Rename = 4,
    /// <summary>An existing member's data is replaced by a file (edit-session commit); its place and metadata stay.</summary>
    Replace = 5,
}

public enum ArchiveAddConflictPolicy { Ask = 0, Skip = 1, Replace = 2 }

/// <summary>One change to an archive. Member paths use '/' and no leading slash; a folder path has no trailing slash.</summary>
/// <param name="Ordinal">For a delete of a file member whose name is duplicated: which copy (0 = first); null means every copy.</param>
public sealed record ArchiveChange(ArchiveChangeKind Kind, string MemberPath, string? SourcePath = null, string? NewMemberPath = null, int? Ordinal = null);

/// <summary>The archive as the plan saw it; any later change makes the update refuse instead of losing that change.</summary>
public sealed record ArchiveBaseline(long Length, long LastWriteUtcTicks, string Sha256Hex)
{
    public static ArchiveBaseline Of(string path, Action? checkpoint = null) => ReadRevision(path, checkpoint, null);

    internal static ArchiveBaseline OfForMutation(string path, Action? checkpoint = null,
        LocalizedText? efsRefusal = null) => ReadRevision(path, checkpoint, efsRefusal ?? ArchiveOuterEfs.UpdateUnavailable);

    internal static ArchiveBaseline OfHeld(ArchiveMutationReadStream stream, Action checkpoint)
    {
        long length = stream.Length;
        long modified = File.GetLastWriteTimeUtc(stream.Handle).Ticks;
        string hash = HashRevision(stream, checkpoint);
        if (stream.Length != length || File.GetLastWriteTimeUtc(stream.Handle).Ticks != modified)
            throw Fault.New<IOException>(ArchivesMsg.ArchiveChangedWhileItsRevisionBeingText);
        stream.Position = 0;
        return new ArchiveBaseline(length, modified, hash);
    }

    private static ArchiveBaseline ReadRevision(string path, Action? checkpoint, LocalizedText? efsRefusal)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw Fault.Attach(new FileNotFoundException(ArchivesMsg.ArchiveNoLongerExists, path), ArchivesMsg.ArchiveNoLongerExistsText);
        long length = info.Length;
        long modified = info.LastWriteTimeUtc.Ticks;
        using Stream stream = efsRefusal is null
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan)
            : new ArchiveMutationReadStream(path, efsRefusal);
        string hash = HashRevision(stream, checkpoint);
        info.Refresh();
        if (!info.Exists || info.Length != length || info.LastWriteTimeUtc.Ticks != modified)
            throw Fault.New<IOException>(ArchivesMsg.ArchiveChangedWhileItsRevisionBeingText);
        return new ArchiveBaseline(length, modified, hash);
    }

    private static string HashRevision(Stream stream, Action? checkpoint)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        while (true)
        {
            checkpoint?.Invoke();
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public bool Matches(string path, Action? checkpoint = null) => Matches(path, checkpoint, null);

    internal bool MatchesForMutation(string path, Action? checkpoint = null,
        LocalizedText? efsRefusal = null) => Matches(path, checkpoint, efsRefusal ?? ArchiveOuterEfs.UpdateUnavailable);

    private bool Matches(string path, Action? checkpoint, LocalizedText? efsRefusal)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != Length || info.LastWriteTimeUtc.Ticks != LastWriteUtcTicks)
            return false;
        try { return this == ReadRevision(path, checkpoint, efsRefusal); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}

/// <summary>
/// A create (no <see cref="Baseline"/>) or update of one archive (plan §15): the archive is rebuilt beside itself and
/// replaces the original only when complete, verified, and the original is still the version the plan saw.
/// </summary>
public sealed record ArchivePlan(string ArchivePath, ArchiveBaseline? Baseline, IReadOnlyList<ArchiveChange> Changes,
    CompressionLevel Level = CompressionLevel.Optimal, bool ReplaceExisting = false, ArchiveWriteProfile? Profile = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal IArchiveOwnedEditInput? EditInput { get; init; }
    /// <summary>Parent-only reviewed CAB F4 copy; a captured replacement with this identity keeps the old member's DOS bits.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal ArchiveCabEditDescriptor? CabEdit { get; init; }
    /// <summary>Typed native jobs require the complete command-time observation; serialized paths confer no authority.</summary>
    internal ArchiveFileObservation? NativeBaseline { get; init; }
    /// <summary>The complete command-time catalog, rechecked before any input capture or artifact creation.</summary>
    internal string? ReviewedManifestDigest { get; init; }
    /// <summary>Optional command-time identity/metadata for each local addition root; rechecked before native input capture.</summary>
    internal IReadOnlyDictionary<string, SourcePathReview>? ExpectedSourceRoots { get; init; }
    /// <summary>An explicit local move: remove only successfully archived, unchanged sources after verified publication.</summary>
    public bool MoveSources { get; init; }
    /// <summary>
    /// The commit of a ZIP edit session made without a worker profile (before a ZIP route was composed): it keeps the old
    /// ZIP route. Every other profile-less ZIP change is refused where a ZIP route is composed.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegacyEditCommit { get; init; }
    /// <summary>Reviewed addition conflicts. Null retains the original explicit all-or-cancel planner contract.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ArchiveAddConflictPolicy? AddConflictPolicy { get; init; }
}

internal sealed record ArchiveCabEditDescriptor(ArchiveMemberKey Key, long Length, string Sha256);
