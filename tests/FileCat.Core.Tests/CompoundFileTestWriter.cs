using System.Buffers.Binary;
using System.Text;

namespace FileCat.Tests;

internal sealed class CompoundFileTestWriter
{
    private static readonly Guid InstallerClass = new("000C1084-0000-0000-C000-000000000046");
    private readonly List<(string Name, byte[] Bytes)> streams = [];
    internal CompoundFileTestWriter AddStream(string rawName, byte[] bytes)
    {
        streams.Add((rawName, bytes));
        return this;
    }

    internal byte[] Build(int version = 3, Guid? rootClass = null)
    {
        int shift = version == 3 ? 9 : 12;
        int sectorSize = 1 << shift;
        int entriesPerSector = sectorSize / 4;
        int directorySectors = Math.Max(1, DivUp((streams.Count + 1) * 128, sectorSize));
        int miniUnits = streams.Where(stream => stream.Bytes.Length is > 0 and < 4096)
            .Sum(stream => DivUp(stream.Bytes.Length, 64));
        int miniFatSectors = DivUp(miniUnits * 4, sectorSize);
        int rootSectors = DivUp(miniUnits * 64, sectorSize);
        int regularSectors = streams.Where(stream => stream.Bytes.Length >= 4096)
            .Sum(stream => DivUp(stream.Bytes.Length, sectorSize));
        int withoutFat = directorySectors + miniFatSectors + rootSectors + regularSectors;
        int fatSectors = 0;
        while (fatSectors != DivUp(withoutFat + fatSectors, entriesPerSector))
            fatSectors = DivUp(withoutFat + fatSectors, entriesPerSector);
        if (fatSectors > 109) throw new ArgumentException("The test writer only supports header DIFAT entries.");
        int total = withoutFat + fatSectors;
        byte[] image = new byte[checked((total + 1) * sectorSize)];
        Span<byte> header = image.AsSpan(0, 512);
        ReadOnlySpan<byte> signature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
        signature.CopyTo(header);
        U16(header, 26, (ushort)version);
        U16(header, 28, 0xfffe);
        U16(header, 30, (ushort)shift);
        U16(header, 32, 6);
        U32(header, 40, version == 3 ? 0u : (uint)directorySectors);
        U32(header, 44, (uint)fatSectors);
        U32(header, 48, 0);
        U32(header, 56, 4096);
        U32(header, 60, miniFatSectors == 0 ? 0xffff_fffeu : (uint)directorySectors);
        U32(header, 64, (uint)miniFatSectors);
        U32(header, 68, 0xffff_fffe);
        U32(header, 72, 0);
        for (int i = 0; i < 109; i++) U32(header, 76 + 4 * i,
            i < fatSectors ? (uint)(withoutFat + i) : 0xffff_ffff);

        uint[] fat = Enumerable.Repeat(0xffff_ffffu, fatSectors * entriesPerSector).ToArray();
        Link(fat, 0, directorySectors);
        if (miniFatSectors > 0) Link(fat, directorySectors, miniFatSectors);
        int rootAt = directorySectors + miniFatSectors;
        if (rootSectors > 0) Link(fat, rootAt, rootSectors);
        int regularAt = rootAt + rootSectors;
        int fatAt = withoutFat;
        for (int i = 0; i < fatSectors; i++) fat[fatAt + i] = 0xffff_fffd;

        byte[] miniData = new byte[miniUnits * 64];
        uint[] miniFat = Enumerable.Repeat(0xffff_ffffu, Math.Max(1, miniFatSectors * entriesPerSector)).ToArray();
        int miniAt = 0;
        int currentRegular = regularAt;
        Span<byte> root = image.AsSpan(sectorSize, 128);
        DirectoryEntry(root, "Root Entry", 5, 0, streams.Count > 0 ? 1u : 0xffff_ffff,
            rootSectors > 0 ? (uint)rootAt : 0xffff_fffe, miniData.Length);
        (rootClass ?? InstallerClass).TryWriteBytes(root.Slice(80, 16));
        for (int i = 0; i < streams.Count; i++)
        {
            var stream = streams[i];
            bool mini = stream.Bytes.Length < 4096;
            int count = DivUp(stream.Bytes.Length, mini ? 64 : sectorSize);
            uint start = count == 0 ? 0xffff_fffeu : (uint)(mini ? miniAt : currentRegular);
            Span<byte> entry = image.AsSpan(sectorSize + (i + 1) * 128, 128);
            DirectoryEntry(entry, stream.Name, 2, i + 1 == streams.Count ? 0xffff_ffff : (uint)(i + 2),
                0xffff_ffff, start, stream.Bytes.Length);
            if (mini)
            {
                stream.Bytes.CopyTo(miniData, miniAt * 64);
                Link(miniFat, miniAt, count);
                miniAt += count;
            }
            else
            {
                stream.Bytes.CopyTo(image, (currentRegular + 1) * sectorSize);
                Link(fat, currentRegular, count);
                currentRegular += count;
            }
        }
        miniData.CopyTo(image, (rootAt + 1) * sectorSize);
        for (int i = 0; i < miniFatSectors; i++)
            WriteU32Array(image.AsSpan((directorySectors + i + 1) * sectorSize, sectorSize),
                miniFat.AsSpan(i * entriesPerSector, entriesPerSector));
        for (int i = 0; i < fatSectors; i++)
            WriteU32Array(image.AsSpan((fatAt + i + 1) * sectorSize, sectorSize),
                fat.AsSpan(i * entriesPerSector, entriesPerSector));
        return image;
    }

    private static void DirectoryEntry(Span<byte> entry, string name, byte kind, uint right, uint child,
        uint firstSector, long size)
    {
        byte[] text = Encoding.Unicode.GetBytes(name);
        if (text.Length > 62) throw new ArgumentException("A test directory name is too long.");
        text.CopyTo(entry);
        U16(entry, 64, (ushort)(text.Length + 2));
        entry[66] = kind;
        U32(entry, 68, 0xffff_ffff);
        U32(entry, 72, right);
        U32(entry, 76, child);
        U32(entry, 116, firstSector);
        U64(entry, 120, (ulong)size);
    }

    private static void Link(uint[] entries, int start, int count)
    {
        for (int i = 0; i < count; i++) entries[start + i] = i + 1 == count ? 0xffff_fffe : (uint)(start + i + 1);
    }
    private static void WriteU32Array(Span<byte> target, ReadOnlySpan<uint> values)
    {
        for (int i = 0; i < values.Length; i++) U32(target, i * 4, values[i]);
    }
    private static int DivUp(int value, int unit) => value / unit + (value % unit == 0 ? 0 : 1);
    internal static void U16(Span<byte> bytes, int at, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[at..], value);
    internal static void U32(Span<byte> bytes, int at, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[at..], value);
    internal static void U64(Span<byte> bytes, int at, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[at..], value);
}
