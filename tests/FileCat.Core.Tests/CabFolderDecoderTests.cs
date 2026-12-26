using FileCat.Archives.Writing;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using TestBlock = FileCat.Tests.CabTestBlocks.Block;

namespace FileCat.Core.Tests;

public sealed class CabFolderDecoderTests
{
    [Fact]
    public void Stored_blocks_need_cbData_equal_to_cbUncomp()
    {
        byte[] frame = new byte[32768];
        using (var decoder = new CabFolderDecoder(0, new CabTestBlocks(new TestBlock([1], 2)), 1))
            Assert.Equal(CabTexts.BlockError(1, 1), Assert.Throws<InvalidDataException>(() => decoder.ReadBlock(frame)).Message);
        using var valid = new CabFolderDecoder(0, new CabTestBlocks(new TestBlock([1, 2], 2)), 1);
        Assert.Equal(2, valid.ReadBlock(frame));
        Assert.Equal(new byte[] { 1, 2 }, frame[..2]);
        Assert.Equal(2, valid.LastConsumed);
    }

    [Fact]
    public void A_block_of_zero_or_more_than_32768_bytes_is_damage()
    {
        foreach (int size in new[] { 0, 32769 })
        {
            using var decoder = new CabFolderDecoder(0, new CabTestBlocks(new TestBlock([1], 1), new TestBlock([2], size)), 3);
            byte[] frame = new byte[32768];
            Assert.Equal(1, decoder.ReadBlock(frame));
            Assert.Equal(CabTexts.BlockError(2, 3), Assert.Throws<InvalidDataException>(() => decoder.ReadBlock(frame)).Message);
        }
    }

    [Fact]
    public void A_checksum_mismatch_stops_at_its_block_and_blocks_without_a_checksum_are_counted()
    {
        byte[] frame = new byte[32768];
        using (var decoder = OpenStored(CabFixtures.BadChecksum2()))
        {
            Assert.Equal(32768, decoder.ReadBlock(frame));
            for (int i = 0; i < 2; i++)
                Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => decoder.ReadBlock(frame)).Message);
            Assert.Equal((1, 0), (decoder.Blocks, decoder.BlocksWithoutChecksum));
        }
        using (var decoder = OpenStored(CabFixtures.ZeroChecksums()))
        {
            while (decoder.ReadBlock(frame) != 0) { }
            Assert.Equal((2, 2), (decoder.Blocks, decoder.BlocksWithoutChecksum));
        }
        byte[] computedZero = new CabTestBuilder().AddFolder(0, Block.Stored([4, 0, 4, 0])).AddFile("z.bin", 0, 0, 4).Build();
        Assert.Equal(0u, CabTestParser.Parse(computedZero).Folders[0].Blocks[0].Checksum);
        using (var decoder = OpenStored(computedZero))
        {
            Assert.Equal(4, decoder.ReadBlock(frame));
            Assert.Equal((1, 1), (decoder.Blocks, decoder.BlocksWithoutChecksum));
        }
    }

    [Fact]
    public void A_method_it_cannot_decode_is_refused_at_construction_without_a_window()
    {
        ushort[] methods = [4, 15, 0x0e03, 0x1603, 0x0a72, 0x0972, 0x1672];
        var empty = new CabTestBlocks();
        foreach (ushort method in methods)
        {
            string expected = method == 0x0a72 ? CabUiText.Text("CAB-E-QTM-NONE") : CabTexts.UnsupportedMethod(CabTexts.Method(method));
            long before = GC.GetAllocatedBytesForCurrentThread();
            string actual;
            try
            {
                using var _ = new CabFolderDecoder(method, empty, 1);
                actual = "";
            }
            catch (InvalidDataException error) { actual = error.Message; }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(expected, actual);
            Assert.InRange(allocated, 0, 65535);
        }
    }

    [Fact]
    public void Reserved_typeCompress_bits_are_ignored_when_reading()
    {
        Check([0x8000, 0x0100], [1, 2], [1, 2]);
        Check([0x8001, 0x0101, 0x0011, 0x1f01], CabMszipCodecTests.VectorPayload(), CabMszipCodecTests.VectorBytes());
        Check([0x1213, 0x12f3, 0x3203, 0xf203], CabLzxDecoderTests.VectorTwo(), "abc"u8.ToArray());

        static void Check(ushort[] methods, byte[] payload, byte[] expected)
        {
            foreach (ushort method in methods)
            {
                using var decoder = new CabFolderDecoder(method, new CabTestBlocks(new TestBlock(payload, expected.Length)), 1);
                byte[] output = new byte[expected.Length];
                Assert.Equal(output.Length, decoder.ReadBlock(output));
                Assert.Equal(expected, output);
                Assert.Equal(0, decoder.ReadBlock(output));
            }
        }
    }

    [Fact]
    public void A_payload_of_65535_bytes_is_accepted()
    {
        byte[] payload = new byte[65535], frame = new byte[3];
        CabLzxDecoderTests.VectorTwo().CopyTo(payload, 0);
        using var decoder = new CabFolderDecoder(0x0f03, new CabTestBlocks(new TestBlock(payload, 3)), 1);
        Assert.Equal(3, decoder.ReadBlock(frame));
        Assert.Equal("abc"u8.ToArray(), frame);
        Assert.Equal((19, 65535), (decoder.LastConsumed, decoder.LastPayloadLength));
    }

    [Fact]
    public void The_expansion_rule_stops_a_CAB_folder_after_64_MiB_above_1000_to_1()
    {
        var frames = CabFixtures.HighExpansionLzx(2100);
        byte[] frame = new byte[32768];
        using (var decoder = OpenLzx(frames))
        {
            for (int i = 0; i < 2048; i++) Assert.Equal(frame.Length, decoder.ReadBlock(frame));
            Assert.Equal(MemberLimits.ExpansionRatioExceeded().Message, Assert.Throws<InvalidDataException>(() => decoder.ReadBlock(frame)).Message);
            Assert.Equal(2048, decoder.Blocks);
        }
        using (var decoder = OpenLzx(CabFixtures.HighExpansionLzx(2048)))
        {
            for (int i = 0; i < 2048; i++) Assert.Equal(frame.Length, decoder.ReadBlock(frame));
            Assert.Equal(0, decoder.ReadBlock(frame));
        }
        var padded = frames.Select(entry => entry.Payload.Length >= 37 ? entry :
            entry with { Payload = [.. entry.Payload, .. new byte[37 - entry.Payload.Length]] }).ToArray();
        using (var decoder = OpenLzx(padded))
        {
            for (int i = 0; i < padded.Length; i++) Assert.Equal(frame.Length, decoder.ReadBlock(frame));
            Assert.Equal(0, decoder.ReadBlock(frame));
        }
    }

    [Fact]
    public void The_expansion_text_is_the_existing_sentence() =>
        Assert.Equal("The member exceeds the expansion-ratio limit (possible decompression bomb); extraction was stopped.",
            MemberLimits.ExpansionRatioExceeded().Message);

    [Fact]
    public void Produced_Consumed_LastConsumed_LastPayloadLength_and_Blocks_count_what_the_blocks_say()
    {
        var cabinet = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Mszip.cab")));
        byte[] frame = new byte[32768];
        foreach (var folder in cabinet.Folders)
        {
            using var decoder = new CabFolderDecoder(folder.Method, new CabTestBlocks(folder), 1);
            long packed = 0, plain = 0;
            int blocks = 0;
            foreach (var block in folder.Blocks)
            {
                Assert.Equal(block.Plain, decoder.ReadBlock(frame));
                packed += block.Packed;
                plain += block.Plain;
                Assert.Equal((plain, packed, (int)block.Packed, (int)block.Packed, ++blocks),
                    (decoder.Produced, decoder.Consumed, decoder.LastConsumed, decoder.LastPayloadLength, decoder.Blocks));
            }
            Assert.Equal(0, decoder.ReadBlock(frame));
        }
    }

    [Fact]
    public void PadPending_passes_the_LZX_decoder_s_property_through()
    {
        byte[] frame = new byte[32768];
        (ushort Method, byte[] Payload, int Plain, bool Pending)[] cases = [
            (0, [1], 1, false), (1, CabMszipCodecTests.VectorPayload(), 45, false), (0x0f03, CabLzxDecoderTests.VectorOne(), 45, true)];
        foreach (var entry in cases)
        {
            using var decoder = new CabFolderDecoder(entry.Method, new CabTestBlocks(new TestBlock(entry.Payload, entry.Plain)), 1);
            Assert.Equal(entry.Plain, decoder.ReadBlock(frame));
            Assert.Equal(entry.Pending, decoder.PadPending);
        }
    }

    private static CabFolderDecoder OpenStored(byte[] bytes) =>
        new(0, new CabTestBlocks(CabTestParser.Parse(bytes).Folders[0]), 1);

    private static CabFolderDecoder OpenLzx(LzxTestStream.Frame[] frames) =>
        new(0x0f03, new CabTestBlocks(frames.Select(frame => new TestBlock(frame.Payload, frame.PlainLength)).ToArray()), 1);
}
