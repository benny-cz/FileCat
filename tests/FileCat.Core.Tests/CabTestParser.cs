using System.Buffers.Binary;
using System.Text;

namespace FileCat.Tests;

// Validates fixture framing without the application parser or a decoder.
internal static class CabTestParser
{
    internal sealed record Header(uint Reserved1, int CabinetLength, uint Reserved2, int FilesAt, uint Reserved3,
        byte VersionMinor, byte VersionMajor, ushort FolderCount, ushort FileCount, ushort Flags, ushort SetId,
        ushort Index, byte[] HeaderReserve, byte FolderReserve, byte DataReserve, string? Previous, string? PreviousDisk,
        string? Next, string? NextDisk, int HeaderEnd);
    internal sealed record Block(int Start, uint Checksum, ushort Packed, ushort Plain, byte[] Reserve, byte[] Payload)
    {
        internal int TotalBytes => 8 + Reserve.Length + Payload.Length;
    }
    internal sealed record Folder(int Start, ushort Method, byte[] Reserve, Block[] Blocks);
    internal sealed record Entry(int Start, uint Length, uint Offset, ushort Folder, ushort Date, ushort Time, ushort Attributes, byte[] Name)
    {
        internal string TextName => (Attributes & 0x80) != 0 ? Encoding.UTF8.GetString(Name) : Cp1252.GetString(Name);
        internal bool FromPrevious => Folder is 0xfffd or 0xffff;
        internal bool ToNext => Folder is 0xfffe or 0xffff;
    }
    internal sealed record Cabinet(Header Header, Folder[] Folders, Entry[] Entries, int TablesBytes);

    internal static Encoding Cp1252 { get; } = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    internal static Cabinet Parse(byte[] bytes)
    {
        var headerSource = new Cursor(bytes);
        if (!headerSource.Bytes(4).SequenceEqual("MSCF"u8)) throw new InvalidDataException("This fixture has no CAB signature.");
        uint reserved1 = headerSource.U32();
        int length = headerSource.Offset();
        if (length is < 36 || length > bytes.Length) throw new InvalidDataException("CBHEADER length is outside the fixture.");
        headerSource = new Cursor(bytes.AsSpan(12, length - 12), 12);
        uint reserved2 = headerSource.U32();
        int filesAt = headerSource.Offset();
        uint reserved3 = headerSource.U32();
        byte minor = headerSource.U8(), major = headerSource.U8();
        if ((major, minor) != (1, 3)) throw new InvalidDataException("Unknown cabinet fixture version.");
        ushort folderCount = headerSource.U16(), fileCount = headerSource.U16(), flags = headerSource.U16(),
            setId = headerSource.U16(), index = headerSource.U16();
        byte folderReserve = 0, dataReserve = 0;
        byte[] reserve = [];
        if ((flags & 4) != 0)
        {
            int reserveLength = headerSource.U16();
            folderReserve = headerSource.U8();
            dataReserve = headerSource.U8();
            reserve = headerSource.Bytes(reserveLength).ToArray();
        }
        string? previous = null, previousDisk = null, next = null, nextDisk = null;
        if ((flags & 1) != 0) { previous = Cp1252.GetString(headerSource.Name()); previousDisk = Cp1252.GetString(headerSource.Name()); }
        if ((flags & 2) != 0) { next = Cp1252.GetString(headerSource.Name()); nextDisk = Cp1252.GetString(headerSource.Name()); }
        var header = new Header(reserved1, length, reserved2, filesAt, reserved3, minor, major, folderCount,
            fileCount, flags, setId, index, reserve, folderReserve, dataReserve, previous, previousDisk, next, nextDisk, headerSource.Position);
        if (filesAt < headerSource.Position + (8 + folderReserve) * folderCount || filesAt > length)
            throw new InvalidDataException("The cabinet fixture's folder table does not fit.");

        var entries = new Entry[fileCount];
        var fileSource = new Cursor(bytes.AsSpan(filesAt, length - filesAt), filesAt);
        for (int i = 0; i < entries.Length; i++)
        {
            int start = fileSource.Position;
            uint size = fileSource.U32(), offset = fileSource.U32();
            ushort folder = fileSource.U16(), date = fileSource.U16(), time = fileSource.U16(), attributes = fileSource.U16();
            entries[i] = new(start, size, offset, folder, date, time, attributes, fileSource.Name().ToArray());
        }

        var folders = new Folder[folderCount];
        int priorEnd = fileSource.Position;
        for (int i = 0; i < folders.Length; i++)
        {
            int start = headerSource.Offset();
            ushort count = headerSource.U16(), method = headerSource.U16();
            var reserved = headerSource.Bytes(folderReserve).ToArray();
            if (start < priorEnd || start > length) throw new InvalidDataException("The cabinet fixture has an overlapping data run.");
            var blocks = new Block[count];
            var dataSource = new Cursor(bytes.AsSpan(start, length - start), start);
            for (int j = 0; j < blocks.Length; j++)
            {
                int blockAt = dataSource.Position;
                uint checksum = dataSource.U32();
                ushort packed = dataSource.U16(), plain = dataSource.U16();
                byte[] dataReserved = dataSource.Bytes(dataReserve).ToArray();
                byte[] payload = dataSource.Bytes(packed).ToArray();
                blocks[j] = new(blockAt, checksum, packed, plain, dataReserved, payload);
            }
            priorEnd = dataSource.Position;
            folders[i] = new(start, method, reserved, blocks);
        }
        return new(header, folders, entries, fileSource.Position - header.HeaderEnd);
    }

    private ref struct Cursor
    {
        private readonly ReadOnlySpan<byte> bytes;
        private readonly int origin;
        private int position;
        internal Cursor(ReadOnlySpan<byte> bytes, int origin = 0)
        { this.bytes = bytes; this.origin = origin; }
        internal readonly int Position => origin + position;
        internal byte U8() => Bytes(1)[0];
        internal ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        internal uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
        internal int Offset()
        {
            uint offset = U32();
            if (offset > int.MaxValue) throw new InvalidDataException("A cabinet fixture offset exceeds the test reader's range.");
            return (int)offset;
        }
        internal ReadOnlySpan<byte> Name()
        {
            int count = Math.Min(256, bytes.Length - position);
            int end = bytes.Slice(position, count).IndexOf((byte)0);
            if (end < 0) throw new InvalidDataException("A cabinet fixture name has no terminator.");
            var name = Bytes(end);
            _ = U8();
            return name;
        }
        internal ReadOnlySpan<byte> Bytes(int count)
        {
            if (count > bytes.Length - position) throw new InvalidDataException("A cabinet fixture field is cut short.");
            var result = bytes.Slice(position, count);
            position += count;
            return result;
        }
    }
}
