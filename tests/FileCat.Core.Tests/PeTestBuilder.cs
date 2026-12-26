using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Archives.Cab;

namespace FileCat.Tests;

internal static class PeTestBuilder
{
    internal sealed record Image(byte[] Bytes, int ResourceAt, int OverlayAt, int OptionalAt);

    internal static Image Build(byte[]? resourceCabinet = null, byte[]? overlay = null, bool pe32 = false,
        int resourceCopies = 1, string resourceName = "CABINET", int resourceType = 10,
        int? resourceNameId = null, string? namedType = null)
    {
        if (resourceCopies is < 1 or > 65_535) throw new ArgumentOutOfRangeException(nameof(resourceCopies));
        int optionalAt = 0x98;
        int optionalSize = pe32 ? 224 : 240;
        int directoryAt = optionalAt + (pe32 ? 96 : 112);
        int descriptorAt = 64 + resourceCopies * 8;
        int nameAt = descriptorAt + 16;
        int typeAt = nameAt + (resourceNameId is null ? 2 + resourceName.Length * 2 : 0);
        int cabinetRelative = typeAt + (namedType is null ? 0 : 2 + namedType.Length * 2);
        int resourceCabinetAt = 0x200 + cabinetRelative;
        int resourceSize = resourceCabinet is null ? 0 : cabinetRelative + resourceCabinet.Length;
        int rawSize = Align(Math.Max(1, resourceSize), 512);
        int overlayAt = 0x200 + rawSize;
        byte[] file = new byte[overlayAt + (overlay?.Length ?? 0)];
        "MZ"u8.CopyTo(file);
        U32(file, 0x3c, 0x80);
        "PE\0\0"u8.CopyTo(file.AsSpan(0x80));
        U16(file, 0x84, 0x8664);
        U16(file, 0x86, 1);
        U16(file, 0x94, (ushort)optionalSize);
        U16(file, optionalAt, (ushort)(pe32 ? 0x10b : 0x20b));
        U32(file, optionalAt + (pe32 ? 92 : 108), 16);
        if (resourceCabinet is not null)
        {
            U32(file, directoryAt + 16, 0x1000);
            U32(file, directoryAt + 20, (uint)resourceSize);
        }
        int sectionAt = optionalAt + optionalSize;
        ".rsrc"u8.CopyTo(file.AsSpan(sectionAt));
        U32(file, sectionAt + 8, (uint)resourceSize);
        U32(file, sectionAt + 12, 0x1000);
        U32(file, sectionAt + 16, (uint)rawSize);
        U32(file, sectionAt + 20, 0x200);
        if (resourceCabinet is not null)
        {
            int at = 0x200;
            U16(file, at + (namedType is null ? 14 : 12), 1);
            U32(file, at + 16, namedType is null ? (uint)resourceType : 0x80000000u | (uint)typeAt);
            U32(file, at + 20, 0x80000018);
            U16(file, at + 24 + (resourceNameId is null ? 12 : 14), 1);
            U32(file, at + 24 + 16, resourceNameId is null ? 0x80000000u | (uint)nameAt :
                (uint)resourceNameId.Value);
            U32(file, at + 24 + 20, 0x80000030);
            U16(file, at + 48 + 14, (ushort)resourceCopies);
            for (int i = 0; i < resourceCopies; i++)
            {
                U32(file, at + 64 + i * 8, (uint)(1033 + i));
                U32(file, at + 68 + i * 8, (uint)descriptorAt);
            }
            U32(file, at + descriptorAt, (uint)(0x1000 + cabinetRelative));
            U32(file, at + descriptorAt + 4, (uint)resourceCabinet.Length);
            if (resourceNameId is null)
            {
                U16(file, at + nameAt, (ushort)resourceName.Length);
                Encoding.Unicode.GetBytes(resourceName).CopyTo(file, at + nameAt + 2);
            }
            if (namedType is not null)
            {
                U16(file, at + typeAt, (ushort)namedType.Length);
                Encoding.Unicode.GetBytes(namedType).CopyTo(file, at + typeAt + 2);
            }
            resourceCabinet.CopyTo(file, resourceCabinetAt);
        }
        overlay?.CopyTo(file, overlayAt);
        return new(file, resourceCabinetAt, overlayAt, optionalAt);
    }

    /// <summary>
    /// A PE32+ image whose resource section holds one type (RCDATA), one name (<paramref name="resourceName"/>) and one
    /// language entry per element of <paramref name="entries"/> (languages 1033, 1034, …), each with its own data
    /// descriptor: the range <c>[Offset, Offset + Size)</c> of <paramref name="data"/>, which follows the directory in
    /// the section. <c>H:pe-many</c> (distinct cabinets) and <c>H:pe-read-budget</c> (ranges that share a start) are
    /// built with it. <see cref="Image.ResourceAt"/> is the file offset of <paramref name="data"/>.
    /// </summary>
    internal static Image BuildResources(byte[] data, IReadOnlyList<(int Offset, int Size)> entries,
        string resourceName = "CABINET")
    {
        if (entries.Count is < 1 or > 65_535) throw new ArgumentOutOfRangeException(nameof(entries));
        int optionalAt = 0x98, optionalSize = 240, directoryAt = optionalAt + 112;
        int descriptorsAt = 64 + entries.Count * 8;
        int nameAt = descriptorsAt + entries.Count * 16;
        int dataRelative = Align(nameAt + 2 + resourceName.Length * 2, 8);
        int resourceSize = dataRelative + data.Length;
        int rawSize = Align(resourceSize, 512);
        byte[] file = new byte[0x200 + rawSize];
        "MZ"u8.CopyTo(file);
        U32(file, 0x3c, 0x80);
        "PE\0\0"u8.CopyTo(file.AsSpan(0x80));
        U16(file, 0x84, 0x8664);
        U16(file, 0x86, 1);
        U16(file, 0x94, (ushort)optionalSize);
        U16(file, optionalAt, 0x20b);
        U32(file, optionalAt + 108, 16);
        U32(file, directoryAt + 16, 0x1000);
        U32(file, directoryAt + 20, (uint)resourceSize);
        int sectionAt = optionalAt + optionalSize;
        ".rsrc"u8.CopyTo(file.AsSpan(sectionAt));
        U32(file, sectionAt + 8, (uint)resourceSize);
        U32(file, sectionAt + 12, 0x1000);
        U32(file, sectionAt + 16, (uint)rawSize);
        U32(file, sectionAt + 20, 0x200);
        const int at = 0x200;
        U16(file, at + 14, 1);
        U32(file, at + 16, 10);
        U32(file, at + 20, 0x80000018);
        U16(file, at + 24 + 12, 1);
        U32(file, at + 24 + 16, 0x80000000u | (uint)nameAt);
        U32(file, at + 24 + 20, 0x80000030);
        U16(file, at + 48 + 14, (ushort)entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            U32(file, at + 64 + i * 8, (uint)(1033 + i));
            U32(file, at + 68 + i * 8, (uint)(descriptorsAt + i * 16));
            U32(file, at + descriptorsAt + i * 16, (uint)(0x1000 + dataRelative + entries[i].Offset));
            U32(file, at + descriptorsAt + i * 16 + 4, (uint)entries[i].Size);
        }
        U16(file, at + nameAt, (ushort)resourceName.Length);
        Encoding.Unicode.GetBytes(resourceName).CopyTo(file, at + nameAt + 2);
        data.CopyTo(file, at + dataRelative);
        return new(file, at + dataRelative, 0x200 + rawSize, optionalAt);
    }

    internal static void U16(byte[] bytes, int at, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
    internal static void U32(byte[] bytes, int at, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
    private static int Align(int value, int size) => (value + size - 1) / size * size;

    internal sealed class Source(byte[] bytes) : ICabSource
    {
        internal int LargestRead { get; private set; }
        internal long BytesRead { get; private set; }
        public long Length => bytes.Length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (offset < 0 || offset > bytes.Length || buffer.Length > bytes.Length - offset)
                throw new EndOfStreamException();
            bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
            LargestRead = Math.Max(LargestRead, buffer.Length);
            BytesRead += buffer.Length;
        }
    }
}
