using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class ArchiveCabFeaturesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly (ushort TypeCompress, ushort CCFData, uint Size, ushort Files)[] Folders =
        [(0, 1, 12, 1), (1, 2, 40000, 2), (0x1503, 0, 0, 0)];

    [Fact]
    public void The_layout_is_46_bytes_plus_10_per_CAB_folder()
    {
        byte[] reserve = [1, 2, 3, 4];
        byte[] value = ArchiveCabFeatures.Encode(false, 4, 0x1234, 7, 4, 2, 3, reserve, Folders);
        Assert.Equal(76, value.Length);
        Assert.Equal(1, value[0]); Assert.Equal(0, value[1]);
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(2)));
        Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(4)));
        Assert.Equal(7, BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(6)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(8)));
        Assert.Equal(2, value[10]); Assert.Equal(3, value[11]);
        Assert.Equal(SHA256.HashData(reserve), value[12..44]);
        Assert.Equal(3, ArchiveCabFeatures.FolderCount(value));
        Assert.Equal(0x1503, BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(66)));
        ArchiveCabFeatures.Validate(value, 3);
    }

    [Fact]
    public void The_signature_bit_and_the_reserve_digest_are_set_from_the_header()
    {
        foreach ((byte[] bytes, bool signed) in new[] { (CabFixtures.B0().Build(), false), (CabFixtures.Signed(), true) })
        {
            var source = new CabTestSource(bytes);
            var header = CabHeader.Read(source, 0, bytes.Length, Ct);
            Assert.Null(CabRules.ClassifyBlocks(source, header, Ct, out var blocks));
            var folders = header.Folders.Select((folder, index) => (folder.TypeCompress, folder.CCFData,
                (uint)blocks.FolderUncompressed[index], (ushort)header.Files.Count(file => file.IFolder == index))).ToArray();
            byte[] features = ArchiveCabFeatures.Encode(signed, header.Flags, header.SetId, header.ICabinet,
                header.CbCFHeader, header.CbCFFolder, header.CbCFData, header.HeaderReserve.Span, folders);
            Assert.Equal(signed, ArchiveCabFeatures.CarriesSignature(features));
            Assert.Equal(SHA256.HashData(header.HeaderReserve.Span), features[12..44]);
            ArchiveCabFeatures.Validate(features, header.Files.Count);
        }
    }

    [Fact]
    public void Validate_refuses_other_schemas_lengths_count_sums_and_values_the_catalog_refuses()
    {
        byte[] valid = ArchiveCabFeatures.Encode(false, 0, 0, 0, 0, 0, 0, [], Folders);
        void Invalid(int offset, byte value)
        {
            byte[] changed = (byte[])valid.Clone(); changed[offset] = value;
            Assert.Equal(ArchiveWriteReason.InvalidRequest,
                Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Validate(changed, 3)).Reason);
        }
        Invalid(0, 2); Invalid(1, 2); Invalid(2, 1); Invalid(46, 4); Invalid(47, 0x20);
        Invalid(50, 0); Invalid(54, 2); Invalid(44, 4);
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Validate(valid[..^1], 3));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Validate([.. valid, 0], 3));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Validate(valid, 4));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Encode(false, 0, 0, 0, 1, 0, 0, [], Folders));
        Assert.Throws<ArchiveWriteException>(() => ArchiveCabFeatures.Encode(false, 0, 0, 0, 0, 0, 0, [],
            Enumerable.Repeat(Folders[0], 1025).ToArray()));
    }
}
