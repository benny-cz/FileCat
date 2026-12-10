using System.Buffers.Binary;

namespace FileCat.Core.Archives.Cab;

internal readonly record struct CabFolderEntry(uint CoffCabStart, ushort CCFData, ushort TypeCompress, ReadOnlyMemory<byte> Reserve);
internal readonly record struct CabFileEntry(uint CbFile, uint UoffFolderStart, ushort IFolder, ushort Date, ushort Time,
    ushort Attribs, ReadOnlyMemory<byte> NameBytes);

internal sealed record CabHeader(
    uint Reserved1, uint CbCabinet, uint Reserved2, uint CoffFiles, uint Reserved3, byte VersionMinor, byte VersionMajor,
    ushort Flags, ushort SetId, ushort ICabinet, ushort DeclaredFileCount, ushort CbCFHeader, byte CbCFFolder, byte CbCFData,
    ReadOnlyMemory<byte> HeaderReserve, ReadOnlyMemory<byte>? CabinetPrev, ReadOnlyMemory<byte>? DiskPrev,
    ReadOnlyMemory<byte>? CabinetNext, ReadOnlyMemory<byte>? DiskNext, long HeaderEnd,
    IReadOnlyList<CabFolderEntry> Folders, IReadOnlyList<CabFileEntry> Files, string? FileTableDamage, long TableBytes)
{
    internal const int CancelEveryEntries = 1024; // C-CAB-CANCEL-ENTRIES
    internal long FolderTableEnd => HeaderEnd + Folders.Count * (CabFormat.FolderEntryBytes + CbCFFolder);
    internal long FileTableEnd => CoffFiles + TableBytes - (FolderTableEnd - HeaderEnd);

    internal static bool LooksLikeCabinet(ReadOnlySpan<byte> head) =>
        head.Length >= 26 && head[..4].SequenceEqual("MSCF"u8) && head[24] == 3 && head[25] == 1;

    internal static CabHeader Read(ICabSource source, long start, long limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (start < 0 || limit < start || limit > source.Length) throw Outside();
        ct.ThrowIfCancellationRequested();

        Span<byte> header = stackalloc byte[CabFormat.HeaderBytes];
        int available = (int)Math.Min(header.Length, limit - start);
        if (available != 0) source.ReadExactly(start, header[..available]);
        if (available >= 4)
        {
            if (header[..4].SequenceEqual("ISc("u8)) throw new InvalidDataException(CabTexts.InstallShield);
            if (!header[..4].SequenceEqual("MSCF"u8)) throw new InvalidDataException(CabTexts.NotCabinet("it does not start with the cabinet signature"));
        }
        if (available != header.Length) throw ShortHeader();
        if (header[24] != 3 || header[25] != 1) throw new InvalidDataException(CabTexts.BadVersion(header[25], header[24]));

        uint coffFiles = U32(header[16..]);
        ushort cFolders = U16(header[26..]), cFiles = U16(header[28..]), flags = U16(header[30..]);
        long position = start + header.Length;
        ushort headerReserve = 0;
        byte folderReserve = 0, dataReserve = 0;
        byte[] reserve = [];
        if ((flags & CabFormat.HasReserve) != 0)
        {
            Span<byte> sizes = stackalloc byte[4];
            if (limit - position < sizes.Length) throw ShortHeader();
            source.ReadExactly(position, sizes);
            position += sizes.Length;
            headerReserve = U16(sizes);
            folderReserve = sizes[2];
            dataReserve = sizes[3];
            if (headerReserve > limit - position) throw Outside();
            reserve = ReadBytes(source, position, headerReserve, ct);
            position += headerReserve;
        }
        ReadOnlyMemory<byte>? previous = null, previousDisk = null, next = null, nextDisk = null;
        if ((flags & CabFormat.HasPrevious) != 0)
        {
            previous = ReadLink(source, ref position, limit);
            previousDisk = ReadLink(source, ref position, limit);
        }
        if ((flags & CabFormat.HasNext) != 0)
        {
            next = ReadLink(source, ref position, limit);
            nextDisk = ReadLink(source, ref position, limit);
        }
        long headerEnd = position - start;
        int folderWidth = CabFormat.FolderEntryBytes + folderReserve, folderBytes = folderWidth * cFolders;
        if (folderBytes > limit - position || coffFiles < headerEnd + folderBytes || coffFiles > limit - start) throw Outside();
        byte[] folderTable = ReadBytes(source, position, folderBytes, ct);
        var folders = new CabFolderEntry[cFolders];
        long bound = limit;
        for (int i = 0; i < folders.Length; i++)
        {
            if (i % CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var entry = folderTable.AsMemory(i * folderWidth, folderWidth);
            uint dataAt = U32(entry.Span);
            ushort records = U16(entry.Span[4..]);
            folders[i] = new(dataAt, records, U16(entry.Span[6..]), entry[CabFormat.FolderEntryBytes..]);
            if (records != 0 && dataAt >= coffFiles && dataAt < bound - start) bound = start + dataAt;
        }

        long firstFile = start + coffFiles, fileAt = firstFile;
        var files = new List<CabFileEntry>((int)Math.Min(cFiles, (bound - fileAt) / (CabFormat.FileEntryBytes + 2)));
        string? damage = null;
        if (cFiles != 0)
        {
            var buffer = new CabReadBuffer(source);
            for (int i = 0; i < cFiles; i++)
            {
                if (i % CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
                if (bound - fileAt <= CabFormat.FileEntryBytes) { damage = "an entry lies outside the file"; break; }
                ReadOnlySpan<byte> entry = buffer.At(fileAt, CabFormat.FileEntryBytes, bound);
                uint bytes = U32(entry), offset = U32(entry[4..]);
                ushort folder = U16(entry[8..]), date = U16(entry[10..]), time = U16(entry[12..]), attribs = U16(entry[14..]);
                long nameAt = fileAt + CabFormat.FileEntryBytes;
                int count = (int)Math.Min(CabFormat.MaxNameBytes + 1, bound - nameAt);
                ReadOnlySpan<byte> name = buffer.At(nameAt, count, bound);
                int end = name.IndexOf((byte)0);
                if (end < 0)
                {
                    damage = count == CabFormat.MaxNameBytes + 1 ? "a file name is longer than 255 bytes" : "an entry lies outside the file";
                    break;
                }
                if (end == 0) { damage = "a file name is empty"; break; }
                files.Add(new(bytes, offset, folder, date, time, attribs, name[..end].ToArray()));
                fileAt = nameAt + end + 1;
            }
        }

        return new(U32(header[4..]), U32(header[8..]), U32(header[12..]), coffFiles, U32(header[20..]), header[24], header[25],
            flags, U16(header[32..]), U16(header[34..]), cFiles, headerReserve, folderReserve, dataReserve, reserve,
            previous, previousDisk, next, nextDisk, headerEnd, folders, files, damage, folderBytes + (fileAt - firstFile));
    }

    private static byte[] ReadLink(ICabSource source, ref long position, long limit)
    {
        Span<byte> bytes = stackalloc byte[CabFormat.MaxNameBytes + 1];
        int count = (int)Math.Min(bytes.Length, limit - position);
        if (count != 0) source.ReadExactly(position, bytes[..count]);
        int end = bytes[..count].IndexOf((byte)0);
        if (end < 0) throw new InvalidDataException(CabTexts.NotCabinet("a neighbouring cabinet's name in its header has no end"));
        position += end + 1;
        return bytes[..end].ToArray();
    }

    private static byte[] ReadBytes(ICabSource source, long position, int count, CancellationToken ct)
    {
        if (count == 0) return [];
        byte[] bytes = new byte[count];
        for (int written = 0; written < count;)
        {
            ct.ThrowIfCancellationRequested();
            int piece = Math.Min(CabFormat.ReadBufferBytes, count - written);
            source.ReadExactly(position + written, bytes.AsSpan(written, piece));
            written += piece;
        }
        return bytes;
    }

    private static InvalidDataException ShortHeader() => new(CabTexts.NotCabinet("its header is cut short"));
    private static InvalidDataException Outside() => new(CabTexts.NotCabinet("its header points outside the file"));
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}

internal sealed class CabReadBuffer(ICabSource source)
{
    private readonly byte[] buffer = new byte[CabFormat.ReadBufferBytes];
    private long start, end, bound;

    internal ReadOnlySpan<byte> At(long offset, int count, long limit)
    {
        if (offset < 0 || offset > limit || count < 0 || count > limit - offset || count > buffer.Length)
            throw new EndOfStreamException();
        if (count == 0) return [];
        if (offset < start || count > end - offset || bound != limit)
        {
            int length = (int)Math.Min(buffer.Length, limit - offset);
            source.ReadExactly(offset, buffer.AsSpan(0, length));
            start = offset;
            end = offset + length;
            bound = limit;
        }
        return buffer.AsSpan((int)(offset - start), count);
    }
}
