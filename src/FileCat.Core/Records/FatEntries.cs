using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>
/// An item's own directory entry on a FAT12/16/32 or exFAT volume (D-56), found by walking its path from the root
/// through the raw volume: the bytes FAT keeps and Windows shows only in part. FAT: the 8.3 name and the undocumented
/// case bits Windows sets in the reserved byte (a lower-case name without a long-name entry), creation time to 10 ms,
/// access as a date, the first cluster, and the long-name entries with their checksum. exFAT: the entry set with its
/// checksum, all three times to 10 ms with their UTC offsets, the stream's "no FAT chain" flag and valid data length.
/// Reading changes nothing; damaged or unexpected structures end the walk with a reason.
/// </summary>
public static class FatEntries
{
    /// <summary>
    /// The entry of <paramref name="relativePath"/> ("docs\report.txt", separators of either kind) on the volume that
    /// <paramref name="read"/> reads (offset, count), or null with <paramref name="problem"/> saying why.
    /// </summary>
    public static InspectionSection? Describe(Func<long, int, byte[]> read, string relativePath, out LocalizedText? problem) =>
        Describe(read, relativePath, out problem, out _);

    /// <summary>
    /// The same; <paramref name="notFound"/> is true when the problem is that the volume's entries, which could be read,
    /// do not hold the item.
    /// </summary>
    internal static InspectionSection? Describe(Func<long, int, byte[]> read, string relativePath, out LocalizedText? problem, out bool notFound)
    {
        problem = null;
        notFound = false;
        byte[] boot;
        try { boot = read(0, 512); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = RecordsMsg.VolumeCouldNotBeReadText(ErrorText.ForPeople(ex)); return null; }
        if (boot.Length < 512) { problem = RecordsMsg.BootSectorCouldNotBeReadText; return null; }
        var parts = relativePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        try
        {
            return boot.AsSpan(3, 8).SequenceEqual("EXFAT   "u8) ? ExFat.Describe(read, boot, parts, out problem, out notFound)
                : Fat.Describe(read, boot, parts, out problem, out notFound);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentOutOfRangeException)
        {
            problem = RecordsMsg.DirectoryEntryCouldNotBeReadText(ErrorText.ForPeople(ex));
            return null;
        }
    }

    /// <summary>
    /// Whether a boot sector is exFAT's or a FAT BIOS parameter block (NTFS has no FATs, so it is not): for mounts whose
    /// type does not say, such as FUSE's "fuseblk".
    /// </summary>
    public static bool IsFatBootSector(ReadOnlySpan<byte> boot)
    {
        if (boot.Length < 512 || boot[510] != 0x55 || boot[511] != 0xAA) return false;
        if (boot.Slice(3, 8).SequenceEqual("EXFAT   "u8)) return true;
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot[11..]);
        int sectorsPerCluster = boot[13];
        return bytesPerSector is 512 or 1024 or 2048 or 4096 && sectorsPerCluster > 0 && (sectorsPerCluster & (sectorsPerCluster - 1)) == 0
            && boot[16] > 0 && BinaryPrimitives.ReadUInt16LittleEndian(boot[14..]) > 0;
    }

    /// <summary>An 8.3 entry's name as Windows shows it (tests).</summary>
    internal static string ShortNameOf(ReadOnlySpan<byte> entry) => Fat.ShortName(entry);

    // ---- FAT12/16/32 ------------------------------------------------------------------------------------------

    private static class Fat
    {
        public static InspectionSection? Describe(Func<long, int, byte[]> read, byte[] boot, string[] parts, out LocalizedText? problem, out bool notFound)
        {
            problem = null;
            notFound = false;
            int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(11));
            int sectorsPerCluster = boot[13];
            int reserved = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(14));
            int fats = boot[16];
            int rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(17));
            long totalSectors = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(19)) is var small and > 0 ? small : BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(32));
            long fatSectors = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(22)) is var fat16 and > 0 ? fat16 : BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(36));
            if (bytesPerSector is not (512 or 1024 or 2048 or 4096) || sectorsPerCluster == 0 || fats == 0 || fatSectors == 0)
                throw Fault.New<InvalidDataException>(RecordsMsg.BootSectorNotOfFatVolumeText);
            long rootSectors = (rootEntries * 32L + bytesPerSector - 1) / bytesPerSector;
            long dataStart = reserved + fats * fatSectors + rootSectors;
            long clusters = (totalSectors - dataStart) / sectorsPerCluster;
            int bits = clusters < 4085 ? 12 : clusters < 65525 ? 16 : 32;
            long clusterBytes = (long)sectorsPerCluster * bytesPerSector;
            long fatOffset = (long)reserved * bytesPerSector;
            uint rootCluster = bits == 32 ? BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(44)) : 0;
            var volume = new Volume(read, fatOffset, fatSectors * bytesPerSector, dataStart * bytesPerSector, clusterBytes, bits, clusters);

            // The root: a fixed region on FAT12/16, a cluster chain on FAT32.
            List<(long Offset, int Length)> directory = bits == 32
                ? volume.Chain(rootCluster).Select(c => (volume.ClusterOffset(c), (int)clusterBytes)).ToList()
                : [((reserved + fats * fatSectors) * (long)bytesPerSector, (int)(rootSectors * bytesPerSector))];
            for (int depth = 0; depth < parts.Length; depth++)
            {
                var entry = Find(volume, directory, parts[depth]);
                if (entry is null)
                {
                    problem = NotFound(parts, depth);
                    notFound = true;
                    return null;
                }
                if (depth == parts.Length - 1) return Section(volume, entry, bits);
                if ((entry.Short[11] & 0x10) == 0)
                {
                    problem = RecordsMsg.NotFolderText(parts[depth]);
                    return null;
                }
                directory = volume.Chain(entry.FirstCluster).Select(c => (volume.ClusterOffset(c), (int)clusterBytes)).ToList();
            }
            problem = RecordsMsg.RootFolderHasNoEntryOnFatText;
            return null;
        }

        private sealed record Entry(byte[] Short, List<byte[]> LongEntries, string? LongName, bool ChecksumOk, long Offset)
        {
            public uint FirstCluster => (uint)(BinaryPrimitives.ReadUInt16LittleEndian(Short.AsSpan(20)) << 16 | BinaryPrimitives.ReadUInt16LittleEndian(Short.AsSpan(26)));
        }

        /// <summary>
        /// The entry named <paramref name="name"/> (its long name, or its 8.3 name with the case bits applied); failing an
        /// exact match, the first whose name is the same in another Unicode normalization form.
        /// </summary>
        private static Entry? Find(Volume volume, List<(long Offset, int Length)> directory, string name)
        {
            var pending = new List<byte[]>();
            Entry? equivalent = null;
            int scanned = 0;
            foreach (var (offset, length) in directory)
            {
                var data = volume.Read(offset, length);
                for (int at = 0; at + 32 <= data.Length; at += 32)
                {
                    if (++scanned > 65536) return equivalent;
                    byte first = data[at];
                    if (first == 0x00) return equivalent; // no entries after this one
                    var raw = data.AsSpan(at, 32).ToArray();
                    if (first == 0xE5)
                    {
                        pending.Clear();
                        continue;
                    }
                    if (raw[11] == 0x0F)
                    {
                        pending.Add(raw);
                        continue;
                    }
                    if ((raw[11] & 0x08) != 0) // the volume label
                    {
                        pending.Clear();
                        continue;
                    }
                    string shortName = ShortName(raw);
                    var (longName, ok) = LongName(pending, raw);
                    if (string.Equals(longName ?? shortName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(shortName, name, StringComparison.OrdinalIgnoreCase))
                        return new Entry(raw, [.. pending], longName, ok, offset + at);
                    if (equivalent is null && SameName(longName ?? shortName, name)) equivalent = new Entry(raw, [.. pending], longName, ok, offset + at);
                    pending.Clear();
                }
            }
            return equivalent;
        }

        /// <summary>The 8.3 name as Windows shows it: the case bits of the reserved byte make the base or extension lower case.</summary>
        internal static string ShortName(ReadOnlySpan<byte> e)
        {
            var raw = e[..11].ToArray();
            if (raw[0] == 0x05) raw[0] = 0xE5; // a first byte of 0xE5 is stored as 0x05
            string @base = Encoding.Latin1.GetString(raw, 0, 8).TrimEnd(), ext = Encoding.Latin1.GetString(raw, 8, 3).TrimEnd();
            if ((e[12] & 0x08) != 0) @base = @base.ToLowerInvariant();
            if ((e[12] & 0x10) != 0) ext = ext.ToLowerInvariant();
            return ext.Length > 0 ? $"{@base}.{ext}" : @base;
        }

        /// <summary>The long name from the long-name entries before the short one (last written first), and whether their checksum is the short name's.</summary>
        private static (string? Name, bool ChecksumOk) LongName(List<byte[]> entries, byte[] shortEntry)
        {
            if (entries.Count == 0) return (null, true);
            byte sum = 0;
            for (int i = 0; i < 11; i++) sum = (byte)(((sum & 1) << 7) + (sum >> 1) + shortEntry[i]);
            var sb = new StringBuilder();
            bool ok = true;
            foreach (var e in Enumerable.Reverse(entries))
            {
                ok &= e[13] == sum;
                foreach (var (at, count) in new[] { (1, 5), (14, 6), (28, 2) })
                    for (int c = 0; c < count; c++)
                    {
                        char ch = (char)BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(at + c * 2));
                        if (ch is '\0' or '￿') goto next;
                        sb.Append(ch);
                    }
                next:;
            }
            return (sb.ToString(), ok);
        }

        private static InspectionSection Section(Volume volume, Entry entry, int bits)
        {
            var e = entry.Short;
            var fields = new List<InspectionField>
            {
                (RecordsMsg.ShortNameText, RecordsMsg.NameStoredAsText(ShortName(e), Encoding.Latin1.GetString(e, 0, 11))),
            };
            if (entry.LongName is { } longName)
                fields.Add((RecordsMsg.LongNameText, entry.ChecksumOk ? RecordsMsg.LongNameChecksumMatchesText(longName, entry.LongEntries.Count)
                    : RecordsMsg.LongNameChecksumDiffersText(longName, entry.LongEntries.Count)));
            fields.Add((RecordsMsg.AttributesText, RecordText.Attributes(e[11])));
            byte nt = e[12];
            var cases = new List<LocalizedText>();
            if ((nt & 0x08) != 0) cases.Add(RecordsMsg.BaseInLowerCaseText);
            if ((nt & 0x10) != 0) cases.Add(RecordsMsg.ExtensionInLowerCaseText);
            fields.Add((RecordsMsg.ReservedByteText, Fmt.Parts(ReportValues.Code($"0x{nt:X2}"),
                cases.Count > 0 ? RecordsMsg.CaseBitsText(Fmt.List(cases, ListKind.Plain)) : null)));
            fields.Add((RecordsMsg.CreatedTimeText, RecordsMsg.TimeTo10MsText(DosTime(BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(16)), BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(14)), e[13]))));
            fields.Add((RecordsMsg.ModifiedTimeText, RecordsMsg.TimeTo2SecondsText(DosTime(BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(24)), BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(22)), 0))));
            fields.Add((RecordsMsg.AccessedTimeText, RecordsMsg.DateOnlyText(DosDate(BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(18))))));
            uint first = entry.FirstCluster;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(28));
            fields.Add((RecordsMsg.SizeText, RecordText.Bytes(size)));
            fields.Add((RecordsMsg.FirstClusterText, FirstCluster(first)));
            if (first >= 2) fields.Add((RecordsMsg.ClustersText, Clusters(volume.Chain(first), $"FAT{bits}")));
            fields.Add((RecordsMsg.EntryAtText, RecordsMsg.ByteOfVolumeText(entry.Offset)));
            var lines = RecordText.Wrap(RecordsMsg.FatKeepsLocalTimesText);
            foreach (var raw in entry.LongEntries.Append(e)) lines.AddRange(RecordText.HexLines(raw, 32));
            return new InspectionSection(RecordsMsg.DirectoryEntryOfText($"FAT{bits}"), fields) { Lines = lines };
        }
    }

    // ---- exFAT ------------------------------------------------------------------------------------------------

    private static class ExFat
    {
        public static InspectionSection? Describe(Func<long, int, byte[]> read, byte[] boot, string[] parts, out LocalizedText? problem, out bool notFound)
        {
            problem = null;
            notFound = false;
            int sectorShift = boot[108], clusterShift = boot[109];
            if (sectorShift is < 9 or > 12 || clusterShift > 25 - sectorShift) throw Fault.New<InvalidDataException>(RecordsMsg.BootSectorNotOfExfatVolumeText);
            long sector = 1L << sectorShift, clusterBytes = sector << clusterShift;
            long fatOffset = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(80)) * sector;
            long fatLength = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(84)) * sector;
            long heap = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(88)) * sector;
            long clusters = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(92));
            uint root = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(96));
            var volume = new Volume(read, fatOffset, fatLength, heap, clusterBytes, 32, clusters);
            var directory = volume.Chain(root);
            for (int depth = 0; depth < parts.Length; depth++)
            {
                var set = Find(volume, directory, parts[depth]);
                if (set is null)
                {
                    problem = NotFound(parts, depth);
                    notFound = true;
                    return null;
                }
                if (depth == parts.Length - 1) return Section(volume, set);
                bool folder = (BinaryPrimitives.ReadUInt16LittleEndian(set.Entries[0].AsSpan(4)) & 0x10) != 0;
                if (!folder)
                {
                    problem = RecordsMsg.NotFolderText(parts[depth]);
                    return null;
                }
                directory = set.NoFatChain ? Enumerable.Range(0, (int)Math.Min((set.Length + clusterBytes - 1) / clusterBytes, 1 << 20)).Select(i => set.FirstCluster + (uint)i).ToList() : volume.Chain(set.FirstCluster);
            }
            problem = RecordsMsg.RootFolderHasNoEntryOnExfatText;
            return null;
        }

        private sealed record EntrySet(List<byte[]> Entries, string Name, long Offset)
        {
            public byte[] Stream => Entries[1];
            public bool NoFatChain => (Stream[1] & 0x02) != 0;
            public uint FirstCluster => BinaryPrimitives.ReadUInt32LittleEndian(Stream.AsSpan(20));
            public long Length => (long)BinaryPrimitives.ReadUInt64LittleEndian(Stream.AsSpan(24));
        }

        private static EntrySet? Find(Volume volume, List<uint> directory, string name)
        {
            // A folder's entries as one run of bytes (at most 4 MiB): entry sets may cross cluster ends.
            var bytes = new List<byte>();
            var offsets = new List<long>();
            foreach (uint cluster in directory)
            {
                if (bytes.Count >= 4 << 20) break;
                long offset = volume.ClusterOffset(cluster);
                bytes.AddRange(volume.Read(offset, (int)volume.ClusterBytes));
                offsets.Add(offset);
            }
            var data = bytes.ToArray();
            EntrySet? equivalent = null;
            for (int at = 0; at + 32 <= data.Length; at += 32)
            {
                byte type = data[at];
                if (type == 0x00) return equivalent;
                if (type != 0x85) continue;
                int secondaries = data[at + 1];
                if (secondaries < 2 || at + 32 * (1 + secondaries) > data.Length) continue;
                var entries = Enumerable.Range(0, 1 + secondaries).Select(i => data.AsSpan(at + i * 32, 32).ToArray()).ToList();
                if (entries[1][0] != 0xC0) continue;
                int length = entries[1][3];
                var sb = new StringBuilder();
                foreach (var e in entries.Skip(2).Where(e => e[0] == 0xC1))
                    for (int c = 0; c < 15 && sb.Length < length; c++) sb.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(2 + c * 2)));
                string entryName = sb.ToString();
                bool exact = string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase);
                if (exact || (equivalent is null && SameName(entryName, name)))
                {
                    int cluster = at / (int)volume.ClusterBytes;
                    long offset = cluster < offsets.Count ? offsets[cluster] + at % volume.ClusterBytes : -1;
                    if (exact) return new EntrySet(entries, entryName, offset);
                    equivalent = new EntrySet(entries, entryName, offset);
                }
                at += 32 * secondaries;
            }
            return equivalent;
        }

        private static InspectionSection Section(Volume volume, EntrySet set)
        {
            var file = set.Entries[0];
            var stream = set.Stream;
            ushort stored = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(2));
            ushort computed = SetChecksum(set.Entries);
            var fields = new List<InspectionField>
            {
                (RecordsMsg.NameText, ReportValues.Outside(set.Name)),
                (RecordsMsg.EntrySetText, stored == computed ? RecordsMsg.EntrySetChecksumMatchesText(set.Entries.Count, $"0x{stored:X4}")
                    : RecordsMsg.EntrySetChecksumDiffersText(set.Entries.Count, $"0x{stored:X4}", $"0x{computed:X4}")),
                (RecordsMsg.AttributesText, RecordText.Attributes(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4)))),
                (RecordsMsg.CreatedTimeText, Stamp(file, 8, file[20], file[22])),
                (RecordsMsg.ModifiedTimeText, Stamp(file, 12, file[21], file[23])),
                (RecordsMsg.AccessedTimeText, Stamp(file, 16, 0, file[24])),
            };
            byte flags = stream[1];
            var flagWords = new List<LocalizedText>();
            if ((flags & 0x01) != 0) flagWords.Add(RecordsMsg.AllocationPossibleText);
            if ((flags & 0x02) != 0) flagWords.Add(RecordsMsg.NoFatChainText);
            fields.Add((RecordsMsg.StreamFlagsText, Fmt.Parts(ReportValues.Code($"0x{flags:X2}"), Fmt.List(flagWords, ListKind.Plain))));
            long valid = (long)BinaryPrimitives.ReadUInt64LittleEndian(stream.AsSpan(8));
            fields.Add((RecordsMsg.SizeText, RecordText.Bytes(set.Length)));
            fields.Add((RecordsMsg.ValidDataText, valid == set.Length ? RecordsMsg.ValidDataAllText : RecordsMsg.ValidDataPartText(valid)));
            fields.Add((RecordsMsg.FirstClusterText, FirstCluster(set.FirstCluster)));
            if (set.FirstCluster >= 2)
                fields.Add((RecordsMsg.ClustersText, set.NoFatChain ? RecordsMsg.ContiguousClustersText((set.Length + volume.ClusterBytes - 1) / volume.ClusterBytes)
                    : Clusters(volume.Chain(set.FirstCluster), "FAT")));
            fields.Add((RecordsMsg.NameHashText, ReportValues.Code($"0x{BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(4)):X4}")));
            if (set.Offset >= 0) fields.Add((RecordsMsg.EntrySetAtText, RecordsMsg.ByteOfVolumeText(set.Offset)));
            var lines = RecordText.Wrap(RecordsMsg.ExfatKeepsTimesWithOffsetText);
            foreach (var raw in set.Entries) lines.AddRange(RecordText.HexLines(raw, 32));
            return new InspectionSection(RecordsMsg.DirectoryEntryOfText("exFAT"), fields) { Lines = lines };
        }

        /// <summary>A packed DOS time and date with exFAT's 10 ms increment and UTC offset (15-minute steps, bit 7 marks it valid).</summary>
        private static LocalizedText Stamp(byte[] e, int at, byte tenMs, byte offset)
        {
            uint stamp = BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(at));
            var when = DosTime((ushort)(stamp >> 16), (ushort)stamp, tenMs);
            if ((offset & 0x80) == 0) return RecordsMsg.TimeWithoutZoneText(when);
            int quarter = (sbyte)(byte)(offset << 1) >> 1;
            var zone = TimeSpan.FromMinutes(quarter * 15);
            return RecordsMsg.TimeInZoneText(when, $"UTC{(zone < TimeSpan.Zero ? "−" : "+")}{zone:hh\\:mm}");
        }

        /// <summary>The entry set checksum: every byte of every entry, but the checksum field itself.</summary>
        private static ushort SetChecksum(List<byte[]> entries)
        {
            ushort sum = 0;
            for (int i = 0; i < entries.Count; i++)
                for (int b = 0; b < 32; b++)
                {
                    if (i == 0 && b is 2 or 3) continue;
                    sum = (ushort)(((sum & 1) != 0 ? 0x8000 : 0) + (sum >> 1) + entries[i][b]);
                }
            return sum;
        }
    }

    // ---- Shared -----------------------------------------------------------------------------------------------

    /// <summary>The item at <paramref name="depth"/> of the path is not in the folder before it.</summary>
    private static LocalizedText NotFound(string[] parts, int depth) =>
        depth == 0 ? RecordsMsg.NotFoundInRootFolderText(parts[depth]) : RecordsMsg.NotFoundInFolderText(parts[depth], parts[depth - 1]);

    private static LocalizedText FirstCluster(uint cluster) => cluster == 0 ? RecordsMsg.NoClustersText : ReportValues.Count(cluster);

    /// <summary>How many clusters a chain has and in how many pieces they lie.</summary>
    /// <param name="table">The table that links them: "FAT16".</param>
    private static LocalizedText Clusters(List<uint> chain, [Technical] string table) => RecordsMsg.ClustersInFragmentsText(chain.Count, Fragments(chain), table);

    /// <summary>
    /// Whether two names are the same in Unicode's composed form, case ignored: macOS gives paths with accents
    /// decomposed ("e" and a combining accent), while FAT and exFAT volumes keep them composed as Windows writes them.
    /// </summary>
    internal static bool SameName(string a, string b)
    {
        try { return string.Equals(a.Normalize(NormalizationForm.FormC), b.Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase); }
        // A lone surrogate (FAT keeps any UTF-16) has no normal form; a runtime without Unicode data has none either.
        catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>A volume's FAT and data area: clusters numbered from 2.</summary>
    private sealed class Volume(Func<long, int, byte[]> read, long fatOffset, long fatLength, long dataOffset, long clusterBytes, int bits, long clusters)
    {
        private byte[]? _fat;

        public long ClusterBytes => clusterBytes;

        public long ClusterOffset(uint cluster) => dataOffset + (cluster - 2L) * clusterBytes;

        public byte[] Read(long offset, int length) => read(offset, length);

        /// <summary>The chain from <paramref name="first"/> (at most 1,000,000 clusters; a loop or a bad link ends it).</summary>
        public List<uint> Chain(uint first)
        {
            _fat ??= read(fatOffset, (int)Math.Min(fatLength, 64L << 20));
            var chain = new List<uint>();
            var seen = new HashSet<uint>();
            uint cluster = first;
            while (cluster >= 2 && cluster < clusters + 2 && chain.Count < 1_000_000 && seen.Add(cluster))
            {
                chain.Add(cluster);
                cluster = Next(cluster);
            }
            return chain;
        }

        private uint Next(uint cluster)
        {
            var fat = _fat!;
            switch (bits)
            {
                case 12:
                    int at = (int)(cluster + cluster / 2);
                    if (at + 1 >= fat.Length) return 0;
                    int pair = BinaryPrimitives.ReadUInt16LittleEndian(fat.AsSpan(at));
                    uint value = (uint)((cluster & 1) != 0 ? pair >> 4 : pair & 0xFFF);
                    return value >= 0xFF8 ? 0 : value;
                case 16:
                    if ((long)cluster * 2 + 2 > fat.Length) return 0;
                    ushort v16 = BinaryPrimitives.ReadUInt16LittleEndian(fat.AsSpan((int)cluster * 2));
                    return v16 >= 0xFFF8 ? 0u : v16;
                default:
                    if ((long)cluster * 4 + 4 > fat.Length) return 0;
                    uint v32 = BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan((int)cluster * 4)) & 0x0FFF_FFFF;
                    return v32 >= 0x0FFF_FFF8 ? 0 : v32;
            }
        }
    }

    private static int Fragments(List<uint> chain)
    {
        int fragments = chain.Count > 0 ? 1 : 0;
        for (int i = 1; i < chain.Count; i++)
            if (chain[i] != chain[i - 1] + 1) fragments++;
        return fragments;
    }

    /// <summary>A DOS date and time with a 10 ms addition (0–199): "2026-09-30 10:00:01.23".</summary>
    private static LocalizedText DosTime(ushort date, ushort time, byte tenMs)
    {
        if (date == 0) return RecordsMsg.TimeNotSetText;
        int year = 1980 + (date >> 9), month = (date >> 5) & 15, day = date & 31;
        int hour = time >> 11, minute = (time >> 5) & 63, second = (time & 31) * 2 + tenMs / 100;
        int hundredths = tenMs % 100;
        return month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59 || second > 59
            ? RecordsMsg.InvalidDosTimeText($"0x{date:X4}", $"0x{time:X4}")
            : ReportValues.Code(string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}-{day:00} {hour:00}:{minute:00}:{second:00}.{hundredths:00}"));
    }

    private static LocalizedText DosDate(ushort date)
    {
        if (date == 0) return RecordsMsg.TimeNotSetText;
        int year = 1980 + (date >> 9), month = (date >> 5) & 15, day = date & 31;
        return month is < 1 or > 12 || day is < 1 or > 31 ? RecordsMsg.InvalidTimeText($"0x{date:X4}")
            : ReportValues.Code(string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}-{day:00}"));
    }
}
