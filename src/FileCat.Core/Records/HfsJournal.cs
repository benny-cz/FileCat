using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>The parts of an HFS+ volume that lead to its journal.</summary>
internal enum HfsStructure { VolumeHeader, WrappedVolumeHeader, JournalInfoBlock, JournalHeader }

/// <summary>What an HFS+ volume says about itself in one number (hfs_format.h, kHFSVolume…Bit).</summary>
internal enum HfsVolumeAttribute : uint
{
    HardwareLock = 1u << 7,
    Unmounted = 1u << 8,
    SparedBlocks = 1u << 9,
    NoCacheRequired = 1u << 10,
    BootVolumeInconsistent = 1u << 11,
    CatalogNodeIdsReused = 1u << 12,
    Journaled = 1u << 13,
    Inconsistent = 1u << 14,
    SoftwareLock = 1u << 15,
    ContentProtection = 1u << 30,
    UnusedNodeFix = 1u << 31,
}

/// <summary>
/// An HFS+ volume's journal as the volume itself describes it (D-56), read through a delegate over the volume (offset,
/// count). The volume header (byte 1,024, big-endian) says whether the volume is journaled and which allocation block
/// holds the journal info block; that block says where the journal is (in this file system or on another device) and
/// how big it is; the journal's own header, in the byte order of the computer that wrote it, says where the
/// transactions it still holds begin and end, its sequence number, and its checksum, read as xnu's vfs_journal.c reads
/// them. Reading changes nothing; damaged or truncated structures end the read with a reason.
/// </summary>
public static class HfsJournal
{
    private const uint JournalMagic = 0x4A4E_4C78; // "JNLx"
    private const uint OldJournalMagic = 0x4A48_4452; // "JHDR": older journals, whose checksum the system does not check
    private const uint EndianMagic = 0x1234_5678;
    private const uint InFileSystem = 0x1, OnOtherDevice = 0x2, NeedsInit = 0x4;
    private const int Checksummed = 44; // the header up to its sequence number (offsetof(journal_header, sequence_num))

    /// <summary>What the volume <paramref name="read"/> reads says about its journal. What the volume holds never throws.</summary>
    public static HfsJournalSummary Read(Func<long, int, byte[]> read)
    {
        var summary = new HfsJournalSummary();
        try { Walk(read, summary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { summary.Problems.Add(RecordsMsg.VolumeCouldNotBeReadText(ErrorText.ForPeople(ex))); }
        return summary;
    }

    /// <summary>The "Journal (HFS+)" section of the volume <paramref name="read"/> reads.</summary>
    public static InspectionSection Describe(Func<long, int, byte[]> read) => Section(Read(read));

    /// <summary>xnu's calc_checksum: every byte folded into a shifting sum, which is then inverted.</summary>
    internal static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        uint sum = 0;
        foreach (byte b in bytes) sum = (sum << 8) ^ (sum + b);
        return ~sum;
    }

    private static void Walk(Func<long, int, byte[]> read, HfsJournalSummary s)
    {
        byte[] header = read(1024, 512);
        if (header.Length < 512) { s.Problems.Add(Truncated(HfsStructure.VolumeHeader, header.Length, 512)); return; }
        if (BinaryPrimitives.ReadUInt16BigEndian(header) == 0x4244) // "BD": an HFS volume, which may wrap an HFS+ one
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(124)) != 0x482B)
            {
                s.Problems.Add(RecordsMsg.HfsVolumeKeepsNoJournalText);
                return;
            }
            // The wrapped volume starts at the wrapper's first allocation block (drAlBlSt, in 512-byte sectors) plus its
            // embedded extent's start (drEmbedExtent, in the wrapper's allocation blocks).
            uint wrapperBlock = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20));
            if (wrapperBlock == 0 || wrapperBlock % 512 != 0)
            {
                s.Problems.Add(RecordsMsg.HfsWrapperDamagedText(wrapperBlock));
                return;
            }
            s.VolumeOffset = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(28)) * 512L + BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(126)) * (long)wrapperBlock;
            header = read(s.VolumeOffset + 1024, 512);
            if (header.Length < 512) { s.Problems.Add(Truncated(HfsStructure.WrappedVolumeHeader, header.Length, 512)); return; }
        }
        ushort signature = BinaryPrimitives.ReadUInt16BigEndian(header);
        if (signature is not (0x482B or 0x4858))
        {
            s.Problems.Add(RecordsMsg.SignatureNotOfHfsPlusText($"0x{signature:X4}"));
            return;
        }
        s.Kind = signature == 0x482B ? "HFS+" : "HFSX";
        s.Version = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        s.Attributes = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        s.LastMountedVersion = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        s.InfoBlock = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
        s.BlockSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(40));
        s.TotalBlocks = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(44));
        if (s.BlockSize is < 512 or > 1u << 30 || (s.BlockSize & (s.BlockSize - 1)) != 0)
        {
            s.Problems.Add(RecordsMsg.HfsBlockSizeDamagedText(s.BlockSize));
            return;
        }
        if (!s.Journaled) return;
        if (s.InfoBlock == 0 || s.InfoBlock >= s.TotalBlocks)
        {
            s.Problems.Add(s.InfoBlock == 0 ? RecordsMsg.HeaderNamesNoJournalInfoBlockText
                : RecordsMsg.JournalInfoBlockPastVolumeText(s.InfoBlock, s.TotalBlocks));
            return;
        }

        // The journal info block: flags, the device's signature (32 bytes), the journal's offset and size, and for a
        // journal on another device, the UUID that names it.
        byte[] info = read(s.VolumeOffset + (long)s.InfoBlock * s.BlockSize, 512);
        if (info.Length < 89) { s.Problems.Add(Truncated(HfsStructure.JournalInfoBlock, info.Length, 89)); return; }
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(info);
        s.InfoFlags = flags;
        ulong offset = BinaryPrimitives.ReadUInt64BigEndian(info.AsSpan(36)), size = BinaryPrimitives.ReadUInt64BigEndian(info.AsSpan(44));
        if ((flags & OnOtherDevice) != 0)
        {
            s.ExternalUuid = Ascii(info.AsSpan(52, 37));
            if (size is > 0 and <= long.MaxValue) s.JournalSize = (long)size;
            return; // its header is on that device
        }
        if ((flags & InFileSystem) == 0)
        {
            s.Problems.Add(RecordsMsg.JournalNeitherHereNorElsewhereText($"0x{flags:X8}"));
            return;
        }
        ulong volumeBytes = (ulong)s.TotalBlocks * s.BlockSize;
        if (offset >= volumeBytes || size == 0 || size > volumeBytes - offset)
        {
            s.Problems.Add(RecordsMsg.JournalDoesNotFitInVolumeText(ReportValues.Within(size), ReportValues.Within(offset), ReportValues.Within(volumeBytes)));
            return;
        }
        s.JournalOffset = (long)offset;
        s.JournalSize = (long)size;
        if ((flags & NeedsInit) != 0) return; // made anew at the next mount: what its header holds now is not used

        // The journal header, in the byte order of the computer that last wrote it: its magic number says which.
        byte[] raw = read(s.VolumeOffset + (long)offset, 512);
        if (raw.Length < 48) { s.Problems.Add(Truncated(HfsStructure.JournalHeader, raw.Length, 48)); return; }
        uint little = BinaryPrimitives.ReadUInt32LittleEndian(raw);
        bool big;
        if (little is JournalMagic or OldJournalMagic) big = false;
        else if (BinaryPrimitives.ReadUInt32BigEndian(raw) is JournalMagic or OldJournalMagic) big = true;
        else
        {
            s.Problems.Add(RecordsMsg.JournalMagicNumberWrongText(Convert.ToHexString(raw, 0, 4)));
            return;
        }
        uint U32(int at) => big ? BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at));
        long I64(int at) => big ? BinaryPrimitives.ReadInt64BigEndian(raw.AsSpan(at)) : BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(at));
        // The checksum covers the header up to its sequence number as it lies on the disk, with the checksum itself as zero.
        var summed = raw.AsSpan(0, Checksummed).ToArray();
        summed.AsSpan(36, 4).Clear();
        var h = new HfsJournalHeader(big, U32(0), U32(4), I64(8), I64(16), I64(24), (int)U32(32), U32(36), Checksum(summed), (int)U32(40), U32(44));
        s.Header = h;
        if (h.Endian != EndianMagic)
            s.Problems.Add(RecordsMsg.JournalEndianFieldWrongText($"0x{h.Endian:X8}"));
        if (h.HeaderSize is < 512 or > 65536 || (h.HeaderSize & (h.HeaderSize - 1)) != 0)
            s.Problems.Add(RecordsMsg.JournalBlockSizeDamagedText(h.HeaderSize));
        if (h.BlockListHeaderSize <= 0 || h.BlockListHeaderSize > h.Size)
            s.Problems.Add(RecordsMsg.JournalBlockListSizeDamagedText(h.BlockListHeaderSize));
        if (h.Size != s.JournalSize)
            s.Problems.Add(RecordsMsg.JournalSizesDifferText(h.Size, s.JournalSize.GetValueOrDefault()));
        if (!h.InRange)
            s.Problems.Add(RecordsMsg.JournalRangeDamagedText(h.Start, h.End));
    }

    /// <summary>The summary as the "Journal (HFS+)" section of a volume's record.</summary>
    public static InspectionSection Section(HfsJournalSummary s)
    {
        var fields = new List<InspectionField>();
        if (s.Kind is not null)
        {
            fields.Add((RecordsMsg.VolumeText, Fmt.Parts(RecordsMsg.HfsVersionText(s.Kind, s.Version),
                RecordsMsg.AllocationBlocksOfText(RecordText.Bytes(s.BlockSize)), RecordsMsg.LastMountedByText(MountedBy(s.LastMountedVersion)))));
            if (s.VolumeOffset > 0) fields.Add((RecordsMsg.HfsWrapperText, RecordsMsg.HfsWrapperValueText(s.VolumeOffset)));
            fields.Add((RecordsMsg.AttributesText, AttributeText(s.Attributes)));
            fields.Add((RecordsMsg.JournaledText, s.Journaled ? RecordsMsg.JournaledYesText : RecordsMsg.JournaledNoText));
        }
        if (s.InfoFlags is { } flags)
            fields.Add((RecordsMsg.JournalInfoBlockText, Fmt.Parts(RecordsMsg.AllocationBlockAtText(s.InfoBlock, s.VolumeOffset + (long)s.InfoBlock * s.BlockSize),
                RecordsMsg.FlagsAndMeaningText($"0x{flags:X8}", FlagText(flags)))));
        if (s.InfoFlags is { } where && (where & OnOtherDevice) != 0)
        {
            string? uuid = s.ExternalUuid is { Length: > 0 } id ? id : null;
            var external = s.JournalSize is { } bytes ? RecordText.Bytes(bytes) : null;
            fields.Add((RecordsMsg.JournalText, (uuid, external) switch
            {
                (null, null) => RecordsMsg.JournalElsewhereText,
                (null, not null) => RecordsMsg.JournalElsewhereWithSizeText(external),
                (not null, null) => RecordsMsg.JournalElsewhereWithIdText(uuid),
                _ => RecordsMsg.JournalElsewhereWithIdAndSizeText(uuid, external),
            }));
        }
        else if (s.JournalOffset is { } offset && s.JournalSize is { } size)
            fields.Add((RecordsMsg.JournalText, Fmt.Parts(RecordsMsg.JournalAtText(s.VolumeOffset + offset, RecordText.Bytes(size)),
                (s.InfoFlags.GetValueOrDefault() & NeedsInit) != 0 ? RecordsMsg.JournalMadeAnewText : null)));
        if (s.Header is { } h)
        {
            fields.Add((RecordsMsg.JournalHeaderText, Fmt.Parts(h.BigEndian ? RecordsMsg.WrittenByPowerPcText : RecordsMsg.WrittenByIntelOrAppleSiliconText,
                RecordsMsg.MagicNumberText(h.OldStyle ? "JHDR" : "JNLx"), RecordsMsg.HeaderBlockOfText(h.HeaderSize), RecordsMsg.BlockListHeadersOfText(h.BlockListHeaderSize))));
            if (h.InRange)
                fields.Add((RecordsMsg.ToReplayText, !h.HasTransactions ? RecordsMsg.JournalEmptyText(h.Start)
                    : h.End < h.Start ? RecordsMsg.TransactionsToReplayAroundEndText(RecordText.Bytes(h.Waiting), h.Start, h.End)
                    : RecordsMsg.TransactionsToReplayText(RecordText.Bytes(h.Waiting), h.Start, h.End)));
            fields.Add((RecordsMsg.SequenceNumberText, ReportValues.Count(h.Sequence)));
            fields.Add((RecordsMsg.HeaderChecksumText, h.OldStyle ? RecordsMsg.ChecksumNotCheckedText($"0x{h.Checksum:X8}")
                : h.ChecksumMatches ? RecordsMsg.ChecksumCorrectText($"0x{h.Checksum:X8}")
                : RecordsMsg.ChecksumWrongText($"0x{h.Checksum:X8}", $"0x{h.ComputedChecksum:X8}")));
        }
        var lines = new List<LocalizedText>();
        foreach (var problem in s.Problems) lines.AddRange(RecordText.Wrap(problem, 110, "⚠ "));
        if (s.Header is not null) lines.AddRange(RecordText.Wrap(RecordsMsg.JournalKeepsEachChangeText));
        return new InspectionSection(RecordsMsg.JournalOfVolumeText, fields) { Lines = lines };
    }

    private static LocalizedText Truncated(HfsStructure structure, int got, int needed) =>
        got == 0 ? RecordsMsg.HfsStructureMissingText(structure) : RecordsMsg.HfsStructureCutShortText(structure, got, needed);

    /// <summary>The four characters of lastMountedVersion, and who writes them.</summary>
    private static LocalizedText MountedBy(uint version)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, version);
        if (Ascii(bytes) is not { Length: 4 } signature) return ReportValues.Code($"0x{version:X8}");
        var who = version switch
        {
            0x3130_2E30 => RecordsMsg.MountedByMacNotJournaledText, // "10.0"
            0x4846_534A => RecordsMsg.MountedByMacJournaledText, // "HFSJ"
            0x4653_4B21 => RecordsMsg.MountedByFailedReplayText, // "FSK!"
            0x6673_636B => ReportValues.Code("fsck_hfs"), // "fsck"
            0x382E_3130 => RecordsMsg.MountedByClassicMacOsText, // "8.10"
            _ => null,
        };
        return who is null ? RecordsMsg.MountSignatureText(signature) : RecordsMsg.MountSignatureMeaningText(signature, who);
    }

    private static LocalizedText AttributeText(uint attributes)
    {
        var known = Enum.GetValues<HfsVolumeAttribute>();
        var words = known.Where(a => (attributes & (uint)a) != 0).Select(RecordsMsg.HfsVolumeAttributeNameText).ToList();
        uint others = attributes & ~known.Aggregate(0u, (all, a) => all | (uint)a);
        if (others != 0) words.Add(RecordsMsg.OtherBitsText($"0x{others:X}"));
        return Fmt.LabelValue(ReportValues.Code($"0x{attributes:X8}"), words.Count > 0 ? Fmt.List(words, ListKind.Plain) : InspectMsg.NoneText);
    }

    private static LocalizedText FlagText(uint flags)
    {
        var words = new List<LocalizedText>();
        if ((flags & InFileSystem) != 0) words.Add(RecordsMsg.JournalInThisFileSystemText);
        if ((flags & OnOtherDevice) != 0) words.Add(RecordsMsg.JournalOnAnotherDeviceText);
        if ((flags & NeedsInit) != 0) words.Add(RecordsMsg.JournalToBeMadeAnewText);
        if ((flags & ~7u) != 0) words.Add(RecordsMsg.OtherBitsText($"0x{flags & ~7u:X}"));
        return words.Count > 0 ? Fmt.List(words, ListKind.Plain) : InspectMsg.NoneText;
    }

    /// <summary>Printable ASCII up to the first zero, or null when anything else comes before it.</summary>
    private static string? Ascii(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        var text = end < 0 ? bytes : bytes[..end];
        foreach (byte b in text)
            if (b is < 0x20 or >= 0x7F) return null;
        return Encoding.ASCII.GetString(text);
    }
}

/// <summary>
/// What an HFS+ volume says about its journal (<see cref="HfsJournal.Read"/>). A value is unset where reading did not
/// get that far, and <see cref="Problems"/> says why.
/// </summary>
public sealed class HfsJournalSummary
{
    /// <summary>"HFS+", or "HFSX" (its case-sensitive variant); null when no HFS+ volume header was read.</summary>
    [Technical]
    public string? Kind { get; internal set; }

    public int Version { get; internal set; }

    public uint Attributes { get; internal set; }

    /// <summary>Four characters naming what last mounted the volume ("HFSJ", "10.0", "fsck").</summary>
    public uint LastMountedVersion { get; internal set; }

    public uint BlockSize { get; internal set; }

    public uint TotalBlocks { get; internal set; }

    /// <summary>Where the HFS+ volume starts on its device: 0, or past an HFS wrapper.</summary>
    public long VolumeOffset { get; internal set; }

    /// <summary>Volume attribute bit 13 (kHFSVolumeJournaledBit).</summary>
    public bool Journaled => (Attributes & 0x2000) != 0;

    /// <summary>The allocation block that holds the journal info block.</summary>
    public uint InfoBlock { get; internal set; }

    /// <summary>The journal info block's flags: 1 in this file system, 2 on another device, 4 to be made anew at the next mount.</summary>
    public uint? InfoFlags { get; internal set; }

    /// <summary>Where the journal starts, in bytes from the start of the HFS+ volume (the journal info block's offset).</summary>
    public long? JournalOffset { get; internal set; }

    public long? JournalSize { get; internal set; }

    /// <summary>The UUID the journal info block names for a journal on another device (or null when it is not printable).</summary>
    public string? ExternalUuid { get; internal set; }

    public HfsJournalHeader? Header { get; internal set; }

    /// <summary>What stopped the reading, or what is wrong in what was read.</summary>
    public List<LocalizedText> Problems { get; } = [];
}

/// <summary>An HFS+ journal's header (vfs_journal.c's journal_header) in the byte order it was written in.</summary>
public sealed record HfsJournalHeader(bool BigEndian, uint Magic, uint Endian, long Start, long End, long Size,
    int BlockListHeaderSize, uint Checksum, uint ComputedChecksum, int HeaderSize, uint Sequence)
{
    /// <summary>The older "JHDR" magic, whose checksum the system does not check.</summary>
    public bool OldStyle => Magic == 0x4A48_4452;

    public bool ChecksumMatches => Checksum == ComputedChecksum;

    /// <summary>Whether transactions wait in the journal to be replayed: its start and end differ.</summary>
    public bool HasTransactions => Start != End;

    /// <summary>Whether its start and end lie in the journal past the header block.</summary>
    public bool InRange => HeaderSize > 0 && Start >= HeaderSize && Start <= Size && End >= HeaderSize && End <= Size;

    /// <summary>The bytes from its start to its end; when they wrap, around the journal's end and back past the header block.</summary>
    public long Waiting => End >= Start ? End - Start : Size - Start + (End - HeaderSize);
}
