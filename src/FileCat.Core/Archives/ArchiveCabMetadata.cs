using System.Buffers.Binary;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Archives;

/// <summary>Canonical semantic metadata for one CAB file entry, independent of its folder and offset.</summary>
public static class ArchiveCabMetadata
{
    public static byte[] Encode(ushort attribs, ushort date, ushort time, ReadOnlySpan<byte> nameBytes)
    {
        if (nameBytes.Length is < 1 or > CabFormat.MaxNameBytes || nameBytes.Contains((byte)0))
            throw ArchiveManifestMember.Invalid();
        byte[] result = new byte[9 + nameBytes.Length];
        result[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), attribs);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(3), date);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(5), time);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7), (ushort)nameBytes.Length);
        nameBytes.CopyTo(result.AsSpan(9));
        return result;
    }

    public static (ushort Attribs, ushort Date, ushort Time, byte[] NameBytes) Decode(
        ReadOnlySpan<byte> metadata, string memberName)
    {
        if (metadata.Length < 10 || metadata[0] != 1 || metadata.Length != 9 + BinaryPrimitives.ReadUInt16LittleEndian(metadata[7..]) ||
            metadata.Length > 9 + CabFormat.MaxNameBytes || memberName is null)
            throw ArchiveManifestMember.Invalid();
        ushort attribs = BinaryPrimitives.ReadUInt16LittleEndian(metadata[1..]);
        ushort date = BinaryPrimitives.ReadUInt16LittleEndian(metadata[3..]);
        ushort time = BinaryPrimitives.ReadUInt16LittleEndian(metadata[5..]);
        ReadOnlySpan<byte> name = metadata[9..];
        if (name.Contains((byte)0) || !string.Equals(CabNames.Decode(name, attribs, out bool invalidUtf8, out _),
                memberName, StringComparison.Ordinal) || invalidUtf8)
            throw ArchiveManifestMember.Invalid();
        return (attribs, date, time, name.ToArray());
    }
}
