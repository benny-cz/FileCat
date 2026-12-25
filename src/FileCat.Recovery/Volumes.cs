using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Recovery.Messages;

namespace FileCat.Recovery;

/// <summary>What says a volume is there.</summary>
public enum VolumeOrigin
{
    /// <summary>The partition table lists it (or the source is a single volume).</summary>
    Table,

    /// <summary>Only the copy of the GPT at the end of the disk lists it: the table at its start is damaged or erased.</summary>
    BackupTable,

    /// <summary>No table lists it: its file system was found where no partition is (a deleted partition, an erased table).</summary>
    Search,
}

/// <summary>What proves the file system of a volume that a search found, or whose first sector is damaged.</summary>
public enum VolumeProofKind
{
    /// <summary>Its boot sector is intact.</summary>
    BootSector,

    /// <summary>Its first sector is damaged, and FAT32's copy of it, six sectors on, is intact.</summary>
    Fat32Copy,

    /// <summary>Its first sector is damaged, and exFAT's backup boot region, twelve sectors on, is intact.</summary>
    ExFatBackup,

    /// <summary>Its first sector is damaged, and NTFS's copy of it, in the volume's last sector, is intact.</summary>
    NtfsCopy,
}

/// <summary>What proves a volume's file system, and where on the source that sector lies.</summary>
public readonly record struct VolumeProof(VolumeProofKind Kind, long Offset);

/// <summary>What a text counts the place of a sector in: megabytes where it lies at one, else sectors.</summary>
internal enum DiskPlaceUnit { Megabytes, Sectors }

/// <summary>A place on a source where a file system may start: a partition, or the whole source.</summary>
public sealed record VolumeSlot(int Number, long Offset, long Length, string? PartitionName)
{
    public VolumeOrigin Origin { get; init; }

    /// <summary>What proves the file system when its volume was found by searching or read from a backup; null otherwise.</summary>
    public VolumeProof? Found { get; init; }

    /// <summary>The boot sector to read the file system by, when the volume's first sector is damaged (a backup copy).</summary>
    public byte[]? Boot { get; init; }

    /// <summary>No partition table in use lists it.</summary>
    public bool Lost => Origin != VolumeOrigin.Table;

    /// <summary>The file system is lost as a whole, so its existing files are listed too, not only deleted ones.</summary>
    public bool WholeFileSystem => Lost || Boot is not null;
}

/// <summary>Finds volumes on a source: a file system at the very start, or MBR (with extended partitions) and GPT tables.</summary>
public static class PartitionTable
{
    private const int MaxLogicalPartitions = 128;
    private const int MaxGptEntries = 1024;

    public static IReadOnlyList<VolumeSlot> Find(IBlockSource source, List<LocalizedText> warnings)
    {
        if (source.Length < 512) return [];
        var first = source.ReadExactly(0, 512);
        if (FileSystems.Detect(first) is not null) return [new VolumeSlot(1, 0, source.Length, null)];
        bool signature = first[510] == 0x55 && first[511] == 0xAA;
        bool protective = signature && Enumerable.Range(0, 4).Any(i => first[446 + i * 16 + 4] == 0xEE);
        if (protective || !signature)
        {
            // GPT: the table after the protective MBR, or its copy at the end of the disk when that one is damaged or was
            // erased (a disk whose first sectors were wiped may keep both). Checksums decide; a table whose checksums
            // both fail is still read, with a warning, rather than not at all.
            if (Gpt(source, primary: true, strict: true, warnings) is { } gpt) return gpt;
            if (Gpt(source, primary: false, strict: true, warnings) is { } backup) return backup;
            if (Gpt(source, primary: true, strict: false, warnings) is { } unchecked_)
            {
                warnings.Add(RecoveryMsg.GptChecksumsDoNotMatchText);
                return unchecked_;
            }
            if (protective) warnings.Add(RecoveryMsg.GptAndCopyDamagedText);
            return [];
        }
        return Mbr(source, first, warnings);
    }

    /// <summary>
    /// A GPT: the header in the second sector, or (<paramref name="primary"/> false) its copy in the last one. When
    /// <paramref name="strict"/>, the header's and the entries' checksums must match.
    /// </summary>
    private static List<VolumeSlot>? Gpt(IBlockSource source, bool primary, bool strict, List<LocalizedText> warnings)
    {
        foreach (int sector in new[] { 512, 4096 })
        {
            long headerAt = primary ? sector : (source.Length / sector - 1) * sector;
            if (source.Length < sector * 2 || headerAt < sector) continue;
            var header = source.ReadExactly(headerAt, 92);
            if (!header.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) continue;
            uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            if (strict)
            {
                if (headerSize is < 92 or > 512) continue;
                var whole = source.ReadExactly(headerAt, (int)headerSize);
                uint stored = BinaryPrimitives.ReadUInt32LittleEndian(whole.AsSpan(16));
                whole.AsSpan(16, 4).Clear();
                if (Crc32.HashToUInt32(whole) != stored) continue;
            }
            long entriesLba = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(72));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(80));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84));
            // Compare in sectors before multiplying an untrusted LBA. A wrapped offset could otherwise
            // become negative and reach the source reader during damaged-table salvage.
            long tableBytes = count <= MaxGptEntries && size <= 4096 ? (long)count * size : -1;
            if (count > MaxGptEntries || size is < 128 or > 4096 || entriesLba <= 0 ||
                tableBytes < 0 || tableBytes > source.Length || entriesLba > (source.Length - tableBytes) / sector)
            {
                if (!strict) warnings.Add(RecoveryMsg.GptDamagedText);
                if (strict) continue;
                return null;
            }
            var slots = new List<VolumeSlot>();
            var table = source.ReadExactly(entriesLba * sector, (int)tableBytes);
            if (strict && Crc32.HashToUInt32(table) != BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(88))) continue;
            for (int i = 0; i < count; i++)
            {
                var entry = table.AsSpan(i * (int)size, (int)size);
                var type = new Guid(entry[..16]);
                if (type == Guid.Empty || type == MicrosoftReserved) continue;
                long firstLba = BinaryPrimitives.ReadInt64LittleEndian(entry[32..]);
                long lastLba = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]);
                long lastSourceLba = (source.Length - 1) / sector;
                if (firstLba <= 0 || lastLba < firstLba || firstLba > lastSourceLba)
                {
                    warnings.Add(RecoveryMsg.GptPartitionOutsideSourceText(i + 1));
                    continue;
                }
                if (lastLba > lastSourceLba)
                    warnings.Add(RecoveryMsg.GptPartitionClippedText(i + 1));
                long offset = firstLba * sector;
                long boundedLastLba = Math.Min(lastLba, lastSourceLba);
                long length = Math.Min((boundedLastLba - firstLba + 1) * sector, source.Length - offset);
                string name = Encoding.Unicode.GetString(entry.Slice(56, Math.Min(72, entry.Length - 56))).TrimEnd('\0');
                slots.Add(new VolumeSlot(slots.Count + 1, offset, length, name.Length > 0 ? name : null)
                {
                    Origin = primary ? VolumeOrigin.Table : VolumeOrigin.BackupTable,
                });
            }
            return slots;
        }
        return null;
    }

    private static readonly Guid MicrosoftReserved = new("E3C9E316-0B5C-4DB8-817D-F92DF00215AE");

    private static List<VolumeSlot> Mbr(IBlockSource source, byte[] mbr, List<LocalizedText> warnings)
    {
        const int Sector = 512;
        var slots = new List<VolumeSlot>();
        for (int i = 0; i < 4; i++)
        {
            var entry = mbr.AsSpan(446 + i * 16, 16);
            byte type = entry[4];
            long start = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            long count = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (type == 0 || count == 0) continue;
            if (type is 0x05 or 0x0F or 0x85)
            {
                Logical(source, start * Sector, slots, warnings);
                continue;
            }
            Add(source, slots, start * Sector, count * Sector, warnings);
        }
        return slots;
    }

    private static void Logical(IBlockSource source, long extendedStart, List<VolumeSlot> slots, List<LocalizedText> warnings)
    {
        const int Sector = 512;
        long ebr = extendedStart;
        for (int n = 0; n < MaxLogicalPartitions && ebr > 0 && ebr + Sector <= source.Length; n++)
        {
            var sector = source.ReadExactly(ebr, Sector);
            if (sector[510] != 0x55 || sector[511] != 0xAA)
            {
                warnings.Add(RecoveryMsg.ExtendedTableDamagedText);
                return;
            }
            long start = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(446 + 8));
            long count = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(446 + 12));
            if (sector[446 + 4] != 0 && count > 0) Add(source, slots, ebr + start * Sector, count * Sector, warnings);
            long next = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(462 + 8));
            if (sector[462 + 4] == 0 || next == 0) return;
            long following = extendedStart + next * Sector;
            if (following <= ebr) return; // tables only point forward; anything else is a loop
            ebr = following;
        }
    }

    private static void Add(IBlockSource source, List<VolumeSlot> slots, long offset, long length, List<LocalizedText> warnings)
    {
        if (offset <= 0 || offset >= source.Length)
        {
            warnings.Add(RecoveryMsg.PartitionOutsideSourceText);
            return;
        }
        slots.Add(new VolumeSlot(slots.Count + 1, offset, Math.Min(length, source.Length - offset), null));
    }
}

/// <summary>Recognizes the file systems FileCat reads from their first sector.</summary>
public static class FileSystems
{
    [Technical] public const string Ntfs = "NTFS", ExFat = "exFAT", Fat = "FAT";

    /// <summary>Why a volume FileCat does not read shows nothing: what it is, when its first sectors tell.</summary>
    public static LocalizedText Unrecognized(IBlockSource volume)
    {
        byte[] head;
        try
        {
            head = volume.ReadExactly(0, (int)Math.Min(2048, volume.Length));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return RecoveryMsg.NoFileSystemFoundHereText;
        }
        bool Has(int at, ReadOnlySpan<byte> text) => head.Length >= at + text.Length && head.AsSpan(at, text.Length).SequenceEqual(text);
        if (Has(3, "-FVE-FS-"u8)) return RecoveryMsg.EncryptedWithBitLockerText;
        if (Has(3, "ReFS"u8)) return RecoveryMsg.VolumeIsReFsText;
        if (Has(1080, [0x53, 0xEF])) return RecoveryMsg.VolumeIsExtText;
        if (Has(32, "NXSB"u8)) return RecoveryMsg.VolumeIsApfsText;
        if (Has(1024, "H+"u8) || Has(1024, "HX"u8)) return RecoveryMsg.VolumeIsHfsPlusText;
        return RecoveryMsg.NoFileSystemFoundHereText;
    }

    public static string? Detect(ReadOnlySpan<byte> boot)
    {
        if (boot.Length < 512) return null;
        if (boot[3..11].SequenceEqual("NTFS    "u8)) return Ntfs;
        if (boot[3..11].SequenceEqual("EXFAT   "u8)) return ExFat;
        bool jump = boot[0] == 0xEB && boot[2] == 0x90 || boot[0] == 0xE9;
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot[11..]);
        int sectorsPerCluster = boot[13];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(boot[14..]);
        int fats = boot[16];
        uint fatSize = BinaryPrimitives.ReadUInt16LittleEndian(boot[22..]) is var small and > 0 ? small : BinaryPrimitives.ReadUInt32LittleEndian(boot[36..]);
        uint total = BinaryPrimitives.ReadUInt16LittleEndian(boot[19..]) is var t16 and > 0 ? t16 : BinaryPrimitives.ReadUInt32LittleEndian(boot[32..]);
        bool valid = jump && bytesPerSector is 512 or 1024 or 2048 or 4096 && sectorsPerCluster is > 0 and <= 128 &&
                     (sectorsPerCluster & (sectorsPerCluster - 1)) == 0 && reserved >= 1 && fats is >= 1 and <= 4 && fatSize > 0 && total > 0;
        return valid ? Fat : null;
    }
}

/// <summary>
/// Scans a source: its volumes and, in each, the deleted items the file system still describes. Volumes are the ones the
/// partition table lists (a damaged first sector read from its backup), then the ones found where no partition is
/// listed (<see cref="PartitionSearch"/>): a lost partition's whole file system is listed, existing files too.
/// </summary>
public static class RecoveryScanner
{
    public static IReadOnlyList<RecoveryVolume> Scan(IBlockSource source, CancellationToken ct, RecoveryScanOptions? options = null)
    {
        var warnings = new List<LocalizedText>();
        var listed = PartitionTable.Find(source, warnings);
        // Partitions the table lists; a damaged first sector is read from its backup.
        var slots = listed.Select(s => s.Lost || FirstSectorKnown(source, s) ? s : PartitionSearch.Repair(source, s)).ToList();
        // Space no partition holds: partitions deleted from the table, or a table that was erased.
        var inUse = listed.Where(s => !s.Lost).ToList();
        var lost = PartitionSearch.Quick(source, listed, ct);
        if (options?.SearchDisk == true) lost.AddRange(PartitionSearch.Deep(source, listed, lost, options.DiskProgress, ct));
        // One found at the very start is the source's own file system (a volume, a superfloppy), read from its backup.
        foreach (var found in lost.OrderBy(s => s.Offset))
            slots.Add(found with { Number = slots.Count + 1, Origin = found.Offset == 0 ? VolumeOrigin.Table : found.Origin });
        var volumes = new List<RecoveryVolume>();
        foreach (var slot in slots)
        {
            ct.ThrowIfCancellationRequested();
            var window = new CachedSource(new WindowSource(source, slot.Offset, slot.Length, RecoveryMsg.VolumeNumberOfSource(source.Description, slot.Number)));
            RecoveryVolume volume;
            try
            {
                var boot = slot.Boot ?? window.ReadExactly(0, 512);
                volume = FileSystems.Detect(boot) switch
                {
                    FileSystems.Fat => FatScanner.Scan(window, boot, slot, ct, options),
                    FileSystems.ExFat => ExFatScanner.Scan(window, boot, slot, ct),
                    FileSystems.Ntfs => NtfsScanner.Scan(window, boot, slot, ct),
                    _ => Unsupported(slot, FileSystems.Unrecognized(window)),
                };
            }
            catch (InvalidDataException ex)
            {
                volume = Unsupported(slot, RecoveryMsg.FileSystemDamagedText(ErrorText.ForPeople(ex)));
            }
            catch (IOException ex)
            {
                volume = Unsupported(slot, RecoveryMsg.VolumeNotReadText(ErrorText.ForPeople(ex)));
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidCastException or OutOfMemoryException)
            {
                // A structure FileCat's readers did not expect: a damage report, never a crash (and a finding for tests).
                volume = Unsupported(slot, RecoveryMsg.FileSystemDamagedInternalText(ex.GetType().Name));
            }
            volume.Warnings.InsertRange(0, warnings);
            warnings.Clear();
            volume.Found = slot.Found;
            volume.Origin = slot.Origin;
            volume.DamagedStart = slot.Boot is not null;
            try
            {
                Number(volume.Root, prune: !slot.WholeFileSystem);
                if (volume.Orphans is { } orphans) Number(orphans, prune: !slot.WholeFileSystem);
                if (slot.WholeFileSystem) DeletedBefore(volume.Root);
                if (slot.Lost) MarkOverlaps(volume, inUse);
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidCastException or NullReferenceException)
            {
                // Preparing one volume's listing must not end the scan of the others (a finding for tests, like above).
                volume.Warnings.Add(RecoveryMsg.ListingNotPreparedText(ex.GetType().Name));
            }
            volumes.Add(volume);
        }
        if (volumes.Count == 0)
        {
            var none = Unsupported(new VolumeSlot(1, 0, source.Length, null), RecoveryMsg.NoPartitionTableOrFileSystemText);
            none.Warnings.InsertRange(0, warnings);
            volumes.Add(none);
        }
        return volumes;
    }

    /// <summary>A lost file system lists existing and deleted items alike: the deleted ones say so.</summary>
    private static void DeletedBefore(RecoveryItem folder)
    {
        foreach (var item in folder.Children)
        {
            if (item.IsDeleted) item.Evidence.Insert(0, RecoveryNotes.DeletedBeforeFileSystemLost);
            if (item.IsDirectory) DeletedBefore(item);
        }
    }

    /// <summary>Whether a listed partition's first sector is one of the file systems FileCat reads (else its backup is looked for).</summary>
    private static bool FirstSectorKnown(IBlockSource source, VolumeSlot slot)
    {
        try
        {
            return slot.Length < 512 || FileSystems.Detect(source.ReadExactly(slot.Offset, 512)) is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return true; // unreadable: the scan says so
        }
    }

    /// <summary>
    /// A lost partition may lie partly where a partition is now (created after it was deleted): files with bytes there may
    /// have been overwritten by it, so they are uncertain rather than recoverable, and say where.
    /// </summary>
    private static void MarkOverlaps(RecoveryVolume volume, IReadOnlyList<VolumeSlot> inUse)
    {
        var overlapping = inUse.Where(s => s.Offset < volume.Offset + volume.Length && volume.Offset < s.Offset + s.Length).ToList();
        if (overlapping.Count == 0) return;
        volume.Warnings.Add(RecoveryMsg.LostPartitionOverlapsText(Core.Localization.Count.OneOrMany(overlapping.Count),
            Fmt.List(overlapping.Select(s => LocalizedText.Of(MessageArg.Ordinal(s.Number))), ListKind.And)));
        void Visit(RecoveryItem folder)
        {
            foreach (var item in folder.Children)
            {
                if (item.IsDirectory)
                {
                    Visit(item);
                    continue;
                }
                if (item.State is not (RecoveryState.Recoverable or RecoveryState.Partial)) continue;
                var hit = overlapping.FirstOrDefault(s => item.Extents.Any(e => e.State is ExtentState.Free or ExtentState.Owned &&
                    volume.Offset + e.Offset < s.Offset + s.Length && s.Offset < volume.Offset + e.Offset + e.Length));
                if (hit is null) continue;
                item.State = RecoveryState.Uncertain;
                item.Evidence.Insert(0, RecoveryMsg.ContentWhereAnotherPartitionIsText(hit.Number));
            }
        }
        Visit(volume.Root);
    }

    private static RecoveryVolume Unsupported(VolumeSlot slot, LocalizedText reason)
    {
        var volume = new RecoveryVolume { FileSystem = null, Offset = slot.Offset, Length = slot.Length, Root = new RecoveryItem { Name = "", IsDirectory = true } };
        volume.Warnings.Add(reason);
        return volume;
    }

    /// <summary>
    /// Tells apart items that share a name in one folder and, with <paramref name="prune"/>, drops folders with nothing
    /// deleted below them (a lost file system keeps everything: all of it is lost).
    /// </summary>
    internal static void Number(RecoveryItem folder, bool prune = true)
    {
        if (prune) folder.Children.RemoveAll(c => !c.IsDeleted && !c.HasDeletedDescendants);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in folder.Children)
        {
            child.Parent = folder;
            seen.TryGetValue(child.Name, out int count);
            child.Ordinal = count;
            seen[child.Name] = count + 1;
            if (child.IsDirectory) Number(child, prune);
        }
    }
}
