using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FileCat.Tests;

// Test-only CAB layout writer, independent of the application. FORMAT.md A.1–A.9.
internal sealed class CabTestBuilder
{
    internal enum GapPlace { BeforeFiles, BeforeBlocks, BetweenFolders, AfterBlocks }
    internal sealed record Block(byte[] Payload, ushort PlainLength, uint? ChecksumOverride = null,
        byte[]? ReserveBytes = null, ushort? PackedOverride = null, ushort? PlainOverride = null)
    {
        internal Block Checksum(uint checksum) => this with { ChecksumOverride = checksum };
        internal Block Reserve(byte[] bytes) => this with { ReserveBytes = bytes };
        internal Block CbData(ushort size) => this with { PackedOverride = size };
        internal Block CbUncomp(ushort size) => this with { PlainOverride = size };
        internal static Block Stored(byte[] bytes) => Raw(bytes, bytes.Length);
        internal static Block Raw(byte[] payload, int plainLength) => new(payload, checked((ushort)plainLength));
        internal static Block[] Lzx(IEnumerable<LzxTestStream.Frame> frames) =>
            frames.Select(frame => Raw(frame.Payload, frame.PlainLength)).ToArray();

        internal static Block LzxRaw(byte[] bytes, bool firstFrame = true)
        {
            var writer = new LzxTestStream.RawWriter();
            if (firstFrame) writer.Bits(0, 1);
            writer.Bits(3, 3);
            writer.Bits(checked((uint)bytes.Length), 24);
            writer.PadWord(force: true);
            writer.U32(1); writer.U32(1); writer.U32(1);
            writer.Plain(bytes);
            if ((bytes.Length & 1) != 0) writer.Plain([0]);
            return Raw(writer.ToArray(), bytes.Length);
        }

        internal static Block Mszip(byte[] bytes)
        {
            using var payload = new MemoryStream();
            payload.Write("CK"u8);
            using (var deflate = new DeflateStream(payload, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(bytes);
            return Raw(payload.ToArray(), bytes.Length);
        }

        internal static Block[] Split(Block logical, params int[] fragmentLengths)
        {
            if (fragmentLengths.Length == 0 || fragmentLengths.Any(length => length <= 0) || fragmentLengths.Sum() >= logical.Payload.Length)
                throw new ArgumentException("Specify the lengths of the nonterminal fragments.", nameof(fragmentLengths));
            var pieces = new Block[fragmentLengths.Length + 1];
            int offset = 0;
            for (int i = 0; i < fragmentLengths.Length; i++)
            {
                pieces[i] = Raw(logical.Payload.AsSpan(offset, fragmentLengths[i]).ToArray(), 0);
                offset += fragmentLengths[i];
            }
            pieces[^1] = Raw(logical.Payload.AsSpan(offset).ToArray(), logical.PlainLength);
            return pieces;
        }
    }

    internal sealed record Entry(byte[] NameBytes, ushort Folder, uint Offset, uint Length, ushort Attributes = 0x20,
        ushort Date = 0x5C2F, ushort Time = 0x6C5D);
    internal sealed record SetPart(string Name, CabTestBuilder Cabinet, string? PreviousOverride = null);
    private sealed record Folder(ushort Method, Block[] Blocks);
    private sealed record SetLink(ushort Id, ushort Index, string? Previous, string PreviousDisk, string? Next, string NextDisk);

    private readonly List<Folder> folders = [];
    private readonly List<Entry> files = [];
    private readonly Dictionary<string, uint> overrides = new(StringComparer.Ordinal);
    private readonly Dictionary<(GapPlace, int), byte[]> gaps = [];
    private byte[]? headerReserve;
    private byte folderReserveSize, blockReserveSize;
    private byte[] trailing = [];
    private SetLink? setLink;
    private Func<byte[], byte[]>? signing;

    internal CabTestBuilder AddFolder(ushort typeCompress, params Block[] blocks)
    {
        folders.Add(new(typeCompress, blocks));
        return this;
    }

    internal CabTestBuilder AddFile(Entry entry)
    {
        files.Add(entry);
        return this;
    }

    internal CabTestBuilder AddFile(string name, ushort folder, uint offset, uint size, ushort attrs = 0x20,
        ushort date = 0x5C2F, ushort time = 0x6C5D) =>
        AddFile(new Entry(Encoding.UTF8.GetBytes(name), folder, offset, size, attrs, date, time));

    internal CabTestBuilder Reserve(ushort header, byte folder, byte block, byte[]? headerBytes = null)
    {
        if (headerBytes is not null && headerBytes.Length != header) throw new ArgumentException("Wrong header reserve length.");
        headerReserve = headerBytes ?? new byte[header];
        folderReserveSize = folder;
        blockReserveSize = block;
        return this;
    }

    internal CabTestBuilder Set(ushort id, ushort index, string? previous, string previousDisk, string? next, string nextDisk)
    {
        setLink = new(id, index, previous, previousDisk, next, nextDisk);
        return this;
    }

    internal CabTestBuilder Field(string name, uint value)
    {
        overrides.Add(name, value);
        return this;
    }

    internal CabTestBuilder Gap(GapPlace place, byte[] bytes, int afterFolder = -1)
    {
        gaps.Add((place, afterFolder), bytes);
        return this;
    }

    internal CabTestBuilder Trailing(byte[] bytes)
    {
        trailing = bytes;
        return this;
    }

    internal CabTestBuilder Sign(Func<byte[], byte[]> fixture)
    {
        if (headerReserve is not null) throw new InvalidOperationException("Signing fixtures require an unreserved cabinet.");
        Reserve(20, 0, 0, [0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        signing = fixture;
        return this;
    }

    internal byte[] Build()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        var fields = new Dictionary<string, (int Offset, int Width)>(StringComparer.Ordinal);
        writer.Write("MSCF"u8);
        WriteField("reserved1", 4, 0);
        WriteField("cbCabinet", 4, 0);
        WriteField("reserved2", 4, 0);
        WriteField("coffFiles", 4, 0);
        WriteField("reserved3", 4, 0);
        WriteField("versionMinor", 1, 3);
        WriteField("versionMajor", 1, 1);
        WriteField("cFolders", 2, checked((uint)folders.Count));
        WriteField("cFiles", 2, checked((uint)files.Count));
        uint flags = (headerReserve is null ? 0u : 4u) | (setLink?.Previous is null ? 0u : 1u) | (setLink?.Next is null ? 0u : 2u);
        WriteField("flags", 2, flags);
        WriteField("setID", 2, setLink?.Id ?? 0);
        WriteField("iCabinet", 2, setLink?.Index ?? 0);
        if (headerReserve is not null)
        {
            writer.Write(checked((ushort)headerReserve.Length));
            writer.Write(folderReserveSize);
            writer.Write(blockReserveSize);
            writer.Write(headerReserve);
        }
        if (setLink?.Previous is { } previous) { WriteString(Encoding.ASCII.GetBytes(previous)); WriteString(Encoding.ASCII.GetBytes(setLink.PreviousDisk)); }
        if (setLink?.Next is { } next) { WriteString(Encoding.ASCII.GetBytes(next)); WriteString(Encoding.ASCII.GetBytes(setLink.NextDisk)); }

        for (int i = 0; i < folders.Count; i++)
        {
            WriteField($"coffCabStart[{i}]", 4, 0);
            WriteField($"cCFData[{i}]", 2, checked((uint)folders[i].Blocks.Length));
            WriteField($"typeCompress[{i}]", 2, folders[i].Method);
            writer.Write(new byte[folderReserveSize]);
        }
        WriteGap(GapPlace.BeforeFiles);
        PatchField("coffFiles", checked((uint)output.Position));
        foreach (var entry in files)
        {
            writer.Write(entry.Length);
            writer.Write(entry.Offset);
            writer.Write(entry.Folder);
            writer.Write(entry.Date);
            writer.Write(entry.Time);
            writer.Write(entry.Attributes);
            WriteString(entry.NameBytes);
        }
        WriteGap(GapPlace.BeforeBlocks);
        for (int i = 0; i < folders.Count; i++)
        {
            PatchField($"coffCabStart[{i}]", checked((uint)output.Position));
            foreach (var block in folders[i].Blocks)
                WriteBlock(block);
            WriteGap(GapPlace.BetweenFolders, i);
        }
        WriteGap(GapPlace.AfterBlocks);
        uint cabinetLength = checked((uint)output.Length);
        PatchField("cbCabinet", cabinetLength);
        foreach ((string name, uint value) in overrides)
            PatchField(name, value);
        if (signing is not null)
        {
            output.Position = 44;
            writer.Write(cabinetLength);
            byte[] signature = signing(output.ToArray());
            int size = (signature.Length + 7) & ~7;
            writer.Write(size);
            output.Position = output.Length;
            writer.Write(signature);
            writer.Write(new byte[size - signature.Length]);
        }
        writer.Write(trailing);
        return output.ToArray();

        void WriteString(byte[] value)
        {
            writer.Write(value);
            writer.Write((byte)0);
        }

        void WriteField(string name, int width, uint value)
        {
            fields.Add(name, (checked((int)output.Position), width));
            WriteInteger(width, value);
        }

        void PatchField(string name, uint value)
        {
            var (offset, width) = fields[name];
            long position = output.Position;
            output.Position = offset;
            WriteInteger(width, value);
            output.Position = position;
        }

        void WriteInteger(int width, uint value)
        {
            switch (width)
            {
                case 1: writer.Write(checked((byte)value)); break;
                case 2: writer.Write(checked((ushort)value)); break;
                case 4: writer.Write(value); break;
                default: throw new ArgumentOutOfRangeException(nameof(width));
            }
        }

        void WriteGap(GapPlace place, int afterFolder = -1)
        {
            if (gaps.TryGetValue((place, afterFolder), out var bytes)) writer.Write(bytes);
        }

        void WriteBlock(Block block)
        {
            byte[] record = new byte[4 + blockReserveSize];
            BinaryPrimitives.WriteUInt16LittleEndian(record, block.PackedOverride ?? checked((ushort)block.Payload.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), block.PlainOverride ?? block.PlainLength);
            if (block.ReserveBytes is not null)
            {
                if (block.ReserveBytes.Length != blockReserveSize) throw new InvalidOperationException("Wrong data block reserve length.");
                block.ReserveBytes.CopyTo(record, 4);
            }
            writer.Write(block.ChecksumOverride ?? Checksum(block.Payload, record));
            writer.Write(record);
            writer.Write(block.Payload);
        }
    }

    internal static byte[][] BuildSet(ushort id, params SetPart[] parts)
    {
        if (parts.Length is < 2 or > 65536) throw new ArgumentOutOfRangeException(nameof(parts));
        var files = new byte[parts.Length][];
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            files[i] = part.Cabinet.Set(id, checked((ushort)i), part.PreviousOverride ?? (i > 0 ? parts[i - 1].Name : null), $"Disk{i}",
                i + 1 < parts.Length ? parts[i + 1].Name : null, $"Disk{i + 2}").Build();
        }
        return files;
    }

    internal static uint Checksum(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> record) => Fold(record, Fold(payload, 0));

    private static uint Fold(ReadOnlySpan<byte> bytes, uint value)
    {
        int aligned = bytes.Length & ~3;
        for (int offset = 0; offset < aligned; offset += 4)
            value ^= BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        uint tail = 0;
        foreach (byte item in bytes[aligned..]) tail = (tail << 8) | item;
        return value ^ tail;
    }
}
