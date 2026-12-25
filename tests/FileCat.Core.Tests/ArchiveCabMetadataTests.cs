using System.Buffers.Binary;
using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

public sealed class ArchiveCabMetadataTests
{
    [Fact]
    public void The_record_is_schema_attributes_date_time_and_the_name_bytes()
    {
        byte[] expected = [0x01, 0x20, 0, 0x2f, 0x5c, 0x5d, 0x6c, 5, 0, .. "b.txt"u8];
        Assert.Equal(expected, ArchiveCabMetadata.Encode(0x20, 0x5c2f, 0x6c5d, "b.txt"u8));
        var decoded = ArchiveCabMetadata.Decode(expected, "b.txt");
        Assert.Equal((0x20, 0x5c2f, 0x6c5d), ((int)decoded.Attribs, (int)decoded.Date, (int)decoded.Time));
        Assert.Equal("b.txt"u8.ToArray(), decoded.NameBytes);
        Assert.Equal(0xffff, ArchiveCabMetadata.Decode(ArchiveCabMetadata.Encode(0xffff, 1, 2, "b.txt"u8), "b.txt").Attribs);
    }

    [Fact]
    public void Decode_refuses_another_schema_length_or_a_name_that_maps_elsewhere()
    {
        byte[] valid = ArchiveCabMetadata.Encode(0x20, 0, 0, "a.txt"u8);
        byte[] schema = (byte[])valid.Clone(); schema[0] = 2;
        byte[] longLength = (byte[])valid.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(longLength.AsSpan(7), 6);
        byte[] noName = (byte[])valid.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(noName.AsSpan(7), 0);
        byte[] nul = (byte[])valid.Clone(); nul[9] = 0;
        foreach (byte[] broken in new[] { schema, longLength, noName, nul, valid[..^1], [.. valid, 0] })
            Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() => ArchiveCabMetadata.Decode(broken, "a.txt")).Reason);
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabMetadata.Decode(valid, "b.txt"));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabMetadata.Encode(0, 0, 0, []));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabMetadata.Encode(0, 0, 0, new byte[256]));
    }

    [Fact]
    public void The_record_holds_no_CAB_folder_index_and_no_offset()
    {
        byte[] name = "same.bin"u8.ToArray();
        byte[] first = ArchiveCabMetadata.Encode(0x20, 0x5c2f, 0x6c5d, name);
        byte[] moved = ArchiveCabMetadata.Encode(0x20, 0x5c2f, 0x6c5d, name);
        Assert.Equal(first, moved);
        Assert.Equal(9 + name.Length, first.Length);
    }
}
