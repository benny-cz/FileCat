using System.Globalization;
using FileCat.Core.Resources;

namespace FileCat.Core.Compare;

/// <summary>The kind of file system that holds a folder, as far as name equivalence needs to know it (C-02).</summary>
public enum FolderClass
{
    /// <summary>
    /// Outside the known classes: network file systems (NFS, SMB, 9p, drvfs), FUSE, SFTP, NTFS and HFS+ mounted on Linux,
    /// ZFS and the rest. Lookups run with the wide key until a probe shows that the folder keeps case variants apart.
    /// </summary>
    Unknown,
    /// <summary>Linux ext2, ext3 and ext4: exact names, or the wide key in a folder with the casefold flag.</summary>
    Ext,
    /// <summary>Linux f2fs: exact names, or the wide key in a folder with the casefold flag.</summary>
    F2fs,
    /// <summary>Linux tmpfs: exact names, or the wide key in a folder with the casefold flag (Linux 6.13 and later).</summary>
    Tmpfs,
    /// <summary>Linux btrfs: exact names.</summary>
    Btrfs,
    /// <summary>Linux xfs: exact names, or the wide key where the file system has the ascii-ci feature.</summary>
    Xfs,
    /// <summary>A local Windows volume (NTFS, ReFS): the wide key, or NFC alone in a folder with the case-sensitive flag.</summary>
    Windows,
    /// <summary>macOS APFS: the wide key, or NFC alone where the volume is case-sensitive.</summary>
    Apfs,
    /// <summary>macOS HFS+, and HFSX where the volume is case-sensitive: as APFS.</summary>
    Hfs,
    /// <summary>FAT (vfat, msdos), on any platform: the wide key.</summary>
    Fat,
    /// <summary>exFAT, on any platform: the wide key.</summary>
    ExFat,
}

/// <summary>
/// The platform facts that decide how a folder compares names (C-02). A fact that could not be read is null, and an
/// unknown fact never turns lookups off: only the facts of the static allow-list do (ext, f2fs and tmpfs without the
/// casefold flag, btrfs, xfs without ascii-ci).
/// </summary>
public sealed record FolderFacts(FolderClass Class)
{
    /// <summary>The file system's name as the platform reports it ("ext4", "NTFS", "fuse.sshfs"), for diagnostics.</summary>
    public string? TypeName { get; init; }

    /// <summary>ext, f2fs and tmpfs: the folder's casefold flag (FS_CASEFOLD_FL); xfs: the ascii-ci feature.</summary>
    public bool? CaseFold { get; init; }

    /// <summary>macOS: pathconf(_PC_CASE_SENSITIVE); Windows: the folder's case-sensitive flag (FILE_CASE_SENSITIVE_INFO).</summary>
    public bool? CaseSensitive { get; init; }

    /// <summary>The file system's device (st_dev, or the volume serial number); null where there is none (SFTP).</summary>
    public string? Device { get; init; }

    /// <summary>
    /// Whether a file ID names the stored file: on local disk file systems, NFS, and SMB with the server's own file
    /// numbers. FUSE (which may number each name on its own), cifs with noserverino, SFTP and every other type count as
    /// returning no file ID; a lookup there confirms by type, size and modification time.
    /// </summary>
    public bool FileIdsCount { get; init; }

    /// <summary>Network file systems, FUSE and SFTP: lookups run up to 16 at a time.</summary>
    public bool Network { get; init; }

    /// <summary>
    /// Whether every folder on the device has one case rule, so that a probe's answer holds for all of them. Never for
    /// network file systems, FUSE and SFTP, where a server can set case sensitivity per folder or span file systems.
    /// </summary>
    public bool OneCaseRule { get; init; }
}

/// <summary>What an exact-name lookup found.</summary>
public enum NameLookupOutcome
{
    /// <summary>Nothing by this name, or by any name the folder takes for it.</summary>
    NotFound,
    /// <summary>Something answered to the name.</summary>
    Found,
    /// <summary>The lookup failed (permission denied, an I/O error): counted as found.</summary>
    Failed,
}

/// <summary>
/// The result of an exact-name lookup in a target folder: an open that follows no link and rewrites no name, never a
/// pattern (<c>lstat</c> with <c>AT_SYMLINK_NOFOLLOW</c>, SFTP <c>LSTAT</c>, <c>CreateFileW</c> with a <c>\\?\</c> path
/// and <c>FILE_FLAG_OPEN_REPARSE_POINT</c>). Any result other than "not found" counts as found.
/// </summary>
public readonly record struct NameLookup(NameLookupOutcome Outcome)
{
    /// <summary>The file ID (device and file number); null where there is none, it is zero, or IDs do not count.</summary>
    public string? FileId { get; init; }
    public bool IsDirectory { get; init; }
    /// <summary>A link or other reparse point, itself, never what it leads to.</summary>
    public bool IsLink { get; init; }
    /// <summary>Size in bytes; -1 when unknown.</summary>
    public long Size { get; init; } = -1;
    /// <summary>Last modification in UTC ticks; 0 when unknown.</summary>
    public long ModifiedTicks { get; init; }
    /// <summary>Why the lookup failed (<see cref="NameLookupOutcome.Failed"/>).</summary>
    public string? Error { get; init; }

    /// <summary>Whether the name resolves to something, or may (a failed lookup).</summary>
    public bool Resolves => Outcome != NameLookupOutcome.NotFound;

    public static NameLookup NotFound => new(NameLookupOutcome.NotFound);

    public static NameLookup Failure(string error) => new(NameLookupOutcome.Failed) { Error = error };
}

/// <summary>Exact-name lookups in one folder; <see cref="Lookup"/> may be called from several threads at once.</summary>
public interface INameLookupSession : IDisposable
{
    NameLookup Lookup(string name, CancellationToken ct);
}

/// <summary>
/// The platform facts of name equivalence for one provider's folders (C-02): what kind of file system holds a folder,
/// and the exact-name lookup. Tests fake it to stand for xfs, 9p, FUSE, NFS, SMB, ZFS or SFTP.
/// </summary>
public interface IFolderNameFacts
{
    /// <summary>The folder's facts; a fact that cannot be read is left unknown rather than thrown.</summary>
    FolderFacts Describe(Location folder, CancellationToken ct);

    /// <summary>Opens exact-name lookups in the folder.</summary>
    INameLookupSession OpenLookups(Location folder, CancellationToken ct);

    /// <summary>
    /// Why the target cannot hold <paramref name="name"/> (on Windows every name that <c>PathUtil.ValidateNewName</c>
    /// refuses), or null. Such a name is refused before any lookup: it is never looked up, and never paired by pattern.
    /// </summary>
    string? RefuseName(string name);
}

/// <summary>How far the lookups of a comparison have come.</summary>
public readonly record struct NameCheckProgress(long Done, long Total)
{
    /// <summary>"Checking names in the target: n of N".</summary>
    public string Text => string.Create(CultureInfo.InvariantCulture, $"Checking names in the target: {Done:N0} of {Total:N0}");
}

/// <summary>Why name equivalence keeps an entry out of one direction of a synchronization.</summary>
public enum NameVerdictKind
{
    /// <summary>One direction's target confirmed the pair; this one keeps the two names apart, so neither is synchronized.</summary>
    OneWay,
    /// <summary>A folder above it is not synchronized in this direction.</summary>
    Inherited,
    /// <summary>Two names, one only in the source and one only in the target, that the target did not confirm as one file.</summary>
    Unconfirmed,
    /// <summary>The target already resolves a name only in the source, or such a name resolves to this target entry.</summary>
    HeldBack,
    /// <summary>A group with two names on one side, or more than two entries: every entry may collide in the target.</summary>
    Collides,
}

/// <summary>Why name equivalence keeps an entry out of one direction of a synchronization, as the plan says it.</summary>
public sealed record NameVerdict(NameVerdictKind Kind, string Reason)
{
    /// <summary>Whether a comparison flags it: two names that may be one file, or a name that may collide.</summary>
    public bool Flags => Kind is NameVerdictKind.Unconfirmed or NameVerdictKind.HeldBack or NameVerdictKind.Collides;
}

/// <summary>How a target folder pairs names: which key groups them, and whether lookups run (all but exact).</summary>
public sealed record FolderNameRule(NameKey Key, FolderFacts? Facts, string Why)
{
    public bool Lookups => Key != NameKey.Exact;
}

/// <summary>One row of two paired listings, with what name equivalence says in each direction.</summary>
/// <param name="IntoRight">When the left is the source and the right the target; null: nothing.</param>
/// <param name="IntoLeft">When the right is the source and the left the target; null: nothing.</param>
public readonly record struct NamePair(EntryData? Left, EntryData? Right, NameVerdict? IntoRight, NameVerdict? IntoLeft);
