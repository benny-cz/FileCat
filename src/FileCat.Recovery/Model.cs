namespace FileCat.Recovery;

/// <summary>
/// How much of a deleted item's content can come back, judged only from evidence the file system still holds (plan
/// §17.1). It is never a percentage: the reasons travel with it.
/// </summary>
public enum RecoveryState
{
    /// <summary>Every byte lies where the file system recorded it, in space nothing uses now.</summary>
    Recoverable,

    /// <summary>
    /// Where the content starts is FileCat's best guess, because the file system kept only part of it (Windows erases half
    /// of a deleted FAT32 entry's first cluster number): what is there may not be this item.
    /// </summary>
    Uncertain,

    /// <summary>Some of the content's space is used by other data now, or cannot be read.</summary>
    Partial,

    /// <summary>The content's space is used by other data now: what is there is not this item.</summary>
    Overwritten,

    /// <summary>Only the entry survives: no usable content location (folders are listed this way too).</summary>
    NameOnly,
}

public enum ExtentState : byte
{
    /// <summary>Unallocated now: the old content is still there unless something wrote and freed it since.</summary>
    Free,

    /// <summary>Allocated to something else now: these bytes are not the item's.</summary>
    InUse,

    /// <summary>The source could not be read here.</summary>
    Unreadable,

    /// <summary>Genuinely zero (sparse runs, bytes past the valid data length).</summary>
    Zero,

    /// <summary>Allocated to this very item (existing items, NTFS records that still own their clusters).</summary>
    Owned,
}

/// <summary>A piece of content: <see cref="Length"/> bytes at a volume-relative <see cref="Offset"/>.</summary>
public readonly record struct Extent(long Offset, long Length, ExtentState State);

/// <summary>A reconstructed entry: an existing folder on the way to deleted items, or a deleted file or folder.</summary>
/// <summary>
/// How many of a file's bytes are not its own (<see cref="Lost"/> of <see cref="Total"/>), and why: other data uses their
/// space now (<see cref="InUse"/>), or they cannot be read (<see cref="Unreadable"/>). Recovery reads them as zeros.
/// <see cref="Guessed"/>: the run is FileCat's guess past the first cluster (FAT forgets a deleted file's pieces), so the
/// bytes were not found rather than lost; if the file was stored in pieces, the rest may be intact in free space.
/// </summary>
public readonly record struct RecoveryLoss(long Lost, long Total, bool InUse, bool Unreadable, bool Guessed = false);

public sealed class RecoveryItem
{
    public required string Name { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsDeleted { get; init; }
    public long Size { get; init; }
    public DateTime? ModifiedUtc { get; init; }
    public DateTime? CreatedUtc { get; init; }
    public RecoveryState State { get; set; } = RecoveryState.NameOnly;

    /// <summary>Why the state is what it is, in plain words, most important first.</summary>
    public List<string> Evidence { get; } = [];

    /// <summary>
    /// A partly lost or uncertain file's bytes that are not its own, as numbers (its <see cref="Evidence"/> says the same in
    /// words, <see cref="LossNote"/>), so a host can word and format them itself; null when none are lost.
    /// </summary>
    public RecoveryLoss? Loss { get; private set; }

    /// <summary>The sentence of <see cref="Evidence"/> that states <see cref="Loss"/>; null when none are lost.</summary>
    public string? LossNote { get; private set; }

    /// <summary>Where the content is, in order; covers <see cref="Size"/> bytes when the location is known.</summary>
    public IReadOnlyList<Extent> Extents { get; set; } = [];

    /// <summary>Content kept inside the entry itself (NTFS resident data).</summary>
    public byte[]? Resident { get; init; }

    /// <summary>
    /// NTFS-compressed content, unit by unit; <see cref="Extents"/> then holds one entry per unit (its state), in order.
    /// </summary>
    public CompressedLayout? Compression { get; set; }

    public List<RecoveryItem> Children { get; } = [];
    public RecoveryItem? Parent { get; set; }

    private Dictionary<(string Name, int Ordinal), RecoveryItem>? _children;

    /// <summary>
    /// A child by name and ordinal (unique together). The lookup is built on first use, after the scan has numbered the
    /// children, so opening each item of a folder with many deleted files does not search the folder's list every time.
    /// </summary>
    public RecoveryItem? Child(string name, int ordinal) =>
        LazyInitializer.EnsureInitialized(ref _children, () =>
        {
            var map = new Dictionary<(string, int), RecoveryItem>(Children.Count);
            foreach (var child in Children) map.TryAdd((child.Name, child.Ordinal), child);
            return map;
        }).GetValueOrDefault((name, ordinal));

    /// <summary>Part of the name is lost (a deleted FAT short name loses its first letter).</summary>
    public bool NameUncertain { get; init; }

    /// <summary>Where the content starts is a best guess (see <see cref="RecoveryState.Uncertain"/>).</summary>
    public bool StartGuessed { get; set; }

    /// <summary>
    /// The content is read as one run from its first cluster because the file system kept no list of its pieces (FAT):
    /// beyond that cluster the run is a guess, and bytes it finds in use were not found rather than lost.
    /// </summary>
    public bool RunGuessed { get; set; }

    /// <summary>Items with the same name in one folder are told apart by this (0 for the first).</summary>
    public int Ordinal { get; set; }

    /// <summary>The file system's own identity for the entry (NTFS record number), when there is one.</summary>
    public long? RecordNumber { get; init; }

    public bool HasDeletedDescendants => IsDeleted || Children.Any(c => c.HasDeletedDescendants);

    /// <summary>Classifies content from its extents: the state and its first reason.</summary>
    public void Classify(long clusterBytes)
    {
        // A second classification (after more of the volume was read) states the loss once, as it is now.
        if (LossNote is not null) Evidence.Remove(LossNote);
        Loss = null;
        LossNote = null;
        if (IsDirectory)
        {
            State = RecoveryState.NameOnly;
            return;
        }
        if (Resident is not null)
        {
            State = RecoveryState.Recoverable;
            return;
        }
        if (Size == 0 && SizeMayBeCleared)
        {
            State = RecoveryState.NameOnly;
            Evidence.Insert(0, ClearedEntry);
            return;
        }
        if (Size == 0)
        {
            State = RecoveryState.Recoverable;
            Evidence.Insert(0, "The file was empty.");
            return;
        }
        if (Extents.Count == 0)
        {
            State = RecoveryState.NameOnly;
            return;
        }
        long lost = Extents.Where(e => e.State is ExtentState.InUse or ExtentState.Unreadable).Sum(e => e.Length);
        long total = Extents.Sum(e => e.Length);
        if (lost == 0)
        {
            State = StartGuessed ? RecoveryState.Uncertain : RecoveryState.Recoverable;
        }
        else if (lost >= total || Extents[0].State is ExtentState.InUse or ExtentState.Unreadable && Extents.Count == 1)
        {
            State = RecoveryState.Overwritten;
            // Past a FAT file's first cluster the run is a guess: only that cluster is known to be taken (the sixth review).
            if (RunGuessed) Evidence.Add("Its first cluster is in use by other data now, and so is the rest of that run.");
            else Evidence.Insert(0, "All of its space is in use by other data now.");
        }
        else
        {
            State = StartGuessed ? RecoveryState.Uncertain : RecoveryState.Partial;
            // Say which: space other data uses now, or bytes that cannot be read (a missing tail, a place past the volume).
            bool inUse = Extents.Any(e => e.State == ExtentState.InUse), unreadable = Extents.Any(e => e.State == ExtentState.Unreadable);
            Loss = new RecoveryLoss(lost, total, inUse, unreadable, RunGuessed);
            // A guessed run (FAT) that runs into other data did not find those bytes: if the file was stored in pieces, they
            // may be intact elsewhere in free space (a fixture's frag-a.bin is), so they are not called lost.
            LossNote = RunGuessed
                ? $"{Bytes(lost)} of {Bytes(total)} were not found: the one run FileCat reads " + (inUse && unreadable
                    ? "continues into space other data uses now and past the end of the volume"
                    : inUse ? "continues into space other data uses now" : "runs past the end of the volume") +
                    "; those bytes come back as zeros."
                : $"{Bytes(lost)} of {Bytes(total)} " + (inUse && unreadable ? "are in use by other data now or cannot be read"
                    : inUse ? "are in use by other data now" : "cannot be read") + "; those bytes come back as zeros.";
            Evidence.Insert(0, LossNote);
        }
        if (State == RecoveryState.Uncertain) Evidence.Insert(0, UncertainStart);
    }

    internal const string UncertainStart = "Where it starts is FileCat's best guess, so this may not be its data: check the file after recovering it.";
    internal const string NtfsDeletedValidData = "NTFS no longer records how much of this deleted file held valid data. Its former clusters may contain the file, zeros, or unrelated bytes: inspect the recovered content before using it.";

    internal const string ClearedEntry = "Its entry keeps no size and no start: the file was empty, or the system that deleted it cleared both (Linux may), and then nothing in the file system says where its content was.";

    /// <summary>
    /// A deleted entry whose size and start are both zero, which says nothing for sure: an empty file has them, and so has
    /// a file whose system cleared them as it deleted it (Linux's FAT driver may write the emptied file's entry back after
    /// marking it deleted). Such a file is not called empty, nor recoverable.
    /// </summary>
    public bool SizeMayBeCleared { get; init; }

    internal static string Bytes(long n) => Bytes(n, System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The same size in <paramref name="numbers"/>' style (a host that keeps invariant numbers passes its own).</summary>
    internal static string Bytes(long n, IFormatProvider numbers) => n < 1024 ? string.Create(numbers, $"{n} bytes")
        : n < 1024 * 1024 ? string.Create(numbers, $"{n / 1024.0:0.#} KiB")
        : n < 1024L * 1024 * 1024 ? string.Create(numbers, $"{n / (1024.0 * 1024):0.#} MiB")
        : string.Create(numbers, $"{n / (1024.0 * 1024 * 1024):0.#} GiB");
}

public enum CompressedUnitKind : byte
{
    /// <summary>All the unit's clusters are real: stored uncompressed.</summary>
    Raw,

    /// <summary>Fewer real clusters than the unit spans: LZNT1 data, the rest sparse.</summary>
    Compressed,

    /// <summary>No real clusters: all zeros.</summary>
    Sparse,
}

/// <summary>One NTFS compression unit: where its stored bytes are (volume ranges, in order), and whether they are lost.</summary>
public sealed record CompressedUnit(IReadOnlyList<(long Offset, long Length)> Pieces, CompressedUnitKind Kind, bool Lost);

/// <summary>An NTFS-compressed stream: equal units of <see cref="UnitBytes"/> bytes (the last one may be short).</summary>
public sealed record CompressedLayout(int UnitBytes, IReadOnlyList<CompressedUnit> Units);

/// <summary>How thoroughly to scan.</summary>
public sealed record RecoveryScanOptions
{
    /// <summary>Also read all free space of FAT volumes for listings nothing points to any more (minutes on large drives).</summary>
    public bool SearchFreeSpace { get; init; }

    /// <summary>Bytes of free space searched so far, of the total.</summary>
    public Action<long, long>? Progress { get; init; }

    /// <summary>Also search all space no partition holds for deleted partitions, a megabyte at a time (minutes to hours on large disks).</summary>
    public bool SearchDisk { get; init; }

    /// <summary>Bytes of that space searched so far, of the total.</summary>
    public Action<long, long>? DiskProgress { get; init; }
}

/// <summary>One file system found on a source, with its reconstructed tree of deleted items.</summary>
public sealed class RecoveryVolume
{
    public required string FileSystem { get; init; }
    public string? Label { get; set; }

    /// <summary>Where the volume starts in the source, and its length.</summary>
    public long Offset { get; init; }
    public long Length { get; init; }
    public int ClusterSize { get; init; }
    public required RecoveryItem Root { get; init; }

    /// <summary>Deleted items whose folder is unknown.</summary>
    public RecoveryItem? Orphans { get; set; }

    /// <summary>Unallocated bytes, where the file system lets FileCat count them (FAT).</summary>
    public long? FreeBytes { get; set; }

    /// <summary>Deleted folders whose list of contents may go on in space nothing points to (FAT).</summary>
    public int OpenListings { get; set; }

    /// <summary>Whether free space was searched for listings nothing points to any more (<see cref="RecoveryScanOptions"/>).</summary>
    public bool FreeSpaceSearched { get; set; }

    public List<string> Warnings { get; } = [];

    /// <summary>What says the volume is there: the partition table, only its backup copy, or nothing (found by searching).</summary>
    public VolumeOrigin Origin { get; set; }

    /// <summary>How the volume was found or read, when that is not simply the partition table ("its boot sector … is intact").</summary>
    public string? Found { get; set; }

    /// <summary>The volume's first sector is damaged: its file system was read from a backup boot sector.</summary>
    public bool DamagedStart { get; set; }

    /// <summary>No partition table in use lists the volume.</summary>
    public bool Lost => Origin != VolumeOrigin.Table;

    /// <summary>
    /// The file system is lost as a whole (a lost partition, or one read from its backup boot sector): its existing files
    /// are listed too, not only its deleted ones.
    /// </summary>
    public bool WholeFileSystem => Lost || DamagedStart;

    public string Title => $"{FileSystem}{(string.IsNullOrWhiteSpace(Label) ? "" : " " + Label.Trim())} ({RecoveryItem.Bytes(Length)})";
}
