using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Tests;
using Block = FileCat.Tests.LzxTestStream.Block;
using Token = FileCat.Tests.LzxTestStream.Token;

namespace FileCat.Core.Tests;

[Collection(nameof(AllocationMeasured))]
public sealed class CabLzxDecoderTests
{
    internal static byte[] VectorOne() => [.. Convert.FromHexString("5b80808d0030d0020f0000000100000001000000"),
        .. CabMszipCodecTests.VectorBytes(), 0];
    internal static byte[] VectorTwo() => Convert.FromHexString("0030300001000000010000000100000061626300");
    private static byte[] VectorSix() => Convert.FromHexString(
        "0030100001000000010000000100000061000020600000000000000002000f02ffffc8ff00000000000008002d04dff7e07c00000000000001000301ffff78ff");

    [Fact]
    public void Vector_1_the_makecab_uncompressed_block_decodes()
    {
        var decoder = new CabLzxDecoder(15);
        Assert.Equal(CabMszipCodecTests.VectorBytes(), Decode(decoder, VectorOne(), 45));
        Assert.Equal(65, decoder.LastConsumed);
        Assert.True(decoder.PadPending);
        decoder.FinishFolder();
    }

    [Fact]
    public void Vector_2_abc_decodes_at_every_window()
    {
        for (int window = 15; window <= 21; window++)
        {
            var decoder = new CabLzxDecoder(window);
            Assert.Equal("abc"u8.ToArray(), Decode(decoder, VectorTwo(), 3));
            Assert.Equal(19, decoder.LastConsumed);
            Assert.True(decoder.PadPending);
        }
    }

    [Fact]
    public void Vector_3_the_makecab_verbatim_block_decodes()
    {
        var decoder = new CabLzxDecoder(15);
        byte[] output = Decode(decoder, Convert.FromHexString(
            "5b80808d0010811300000000520000450e44fb5b6b0f152d7161635922e2172bbf7f10ce00000000900101000d90e601463eaf51aadf00100000000001000898bb6abeef56fa6c9d5c516424e71c8bbef13db4005f6e873f6cfb"), 312);
        Assert.Equal("6189b587bab65e536181d9a2e174085af2fdc488a19a6b4a62229c0b5bcca72d", Convert.ToHexStringLower(SHA256.HashData(output)));
        Assert.Equal(90, decoder.LastConsumed);
    }

    [Fact]
    public void Vectors_4_and_5_decode_the_same_47_bytes_from_a_verbatim_and_an_aligned_block()
    {
        string[] vectors = [
            "0010f00200000000000000220601ea77f7022cdf00000000000080004308b938f739ccdf000000000000000042887ddedff737333ca614a60040",
            "0020f202004000000000000022000100770602eadff7002c0000000000000880384339b9dff700cc0000000000008800de42f77d33dfa637a63c0015"];
        foreach (string vector in vectors)
            Assert.Equal("abcabcabcabcabcabcabcabc-xyzxyzxyzxyz-abcabcabc"u8.ToArray(),
                Decode(new CabLzxDecoder(15), Convert.FromHexString(vector), 47));
    }

    [Fact]
    public void Vector_6_an_uncompressed_byte_then_a_verbatim_block_decodes_to_aaaa()
    {
        var decoder = new CabLzxDecoder(15);
        Assert.Equal("aaaa"u8.ToArray(), Decode(decoder, VectorSix(), 4));
        Assert.False(decoder.PadPending);
    }

    [Fact]
    public void Vector_7_the_refusals_have_their_keys()
    {
        Error("CAB-E-LZX-BLOCK", [0, 0, .. VectorTwo()[2..]]);
        Error("CAB-E-LZX-BLOCK", [0, 0x30, 0, 0, .. VectorTwo()[4..]]);
        Error("CAB-E-LZX-SHORT", VectorTwo()[..12]);
        foreach (byte offset in new byte[] { 0, 2 })
        {
            byte[] corrupt = VectorSix();
            corrupt[4] = offset;
            Error("CAB-E-LZX-MATCH", corrupt, 4);
        }
        Error("CAB-E-LZX-TREE", ShortPretree([1]));
    }

    [Fact]
    public void Vector_8_every_makecab_window_decodes_to_its_inputs()
    {
        using var pins = CabFixtures.Pins();
        for (int window = 15; window <= 21; window++)
        {
            string name = $"FileCat.Cab.Lzx{window}.cab";
            var pin = pins.RootElement.GetProperty("cabinets").EnumerateArray()
                .Single(c => c.GetProperty("name").GetString() == name);
            var files = pin.GetProperty("files").EnumerateArray().ToArray();
            var cabinet = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed(name)));
            byte[] frame = new byte[32768];
            for (int folderIndex = 0; folderIndex < cabinet.Folders.Length; folderIndex++)
            {
                var folder = cabinet.Folders[folderIndex];
                using var decoder = new CabFolderDecoder(folder.Method, new CabTestBlocks(folder), folderIndex + 1);
                using var output = new MemoryStream();
                foreach (var block in folder.Blocks)
                {
                    output.Write(frame, 0, decoder.ReadBlock(frame));
                    Assert.Equal(block.Packed, decoder.LastPayloadLength);
                    Assert.True(decoder.LastConsumed == block.Packed ||
                        (decoder.Blocks == folder.Blocks.Length && decoder.PadPending && decoder.LastConsumed == block.Packed - 1));
                }
                Assert.Equal(0, decoder.ReadBlock(frame));
                for (int i = 0; i < cabinet.Entries.Length; i++)
                {
                    var entry = cabinet.Entries[i];
                    if (entry.Folder != folderIndex) continue;
                    Assert.Equal(files[i].GetProperty("sha256").GetString(), Convert.ToHexStringLower(
                        SHA256.HashData(output.GetBuffer().AsSpan((int)entry.Offset, (int)entry.Length))));
                }
            }
        }
    }

    [Fact]
    public void The_padding_byte_of_an_odd_block_that_ends_a_frame_is_the_first_byte_of_the_next_payload()
    {
        byte[] data = RandomBytes(65536);
        var frames = LzxTestStream.Build(15, [32768, 32768], [Block.Raw(data[..1]), Block.Raw(data[1..32768]), Block.Raw(data[32768..])]);
        Assert.Equal(32801, frames[0].Payload.Length);
        Assert.Equal(32785, frames[1].Payload.Length);
        var decoder = new CabLzxDecoder(15);
        Assert.Equal(data[..32768], Decode(decoder, frames[0]));
        Assert.Equal(32801, decoder.LastConsumed);
        Assert.Equal(data[32768..], Decode(decoder, frames[1]));
        Assert.Equal(32785, decoder.LastConsumed);
        foreach (bool misplaced in new[] { false, true })
        {
            decoder = new(15);
            byte[] first = misplaced ? [.. frames[0].Payload, 0] : frames[0].Payload;
            Assert.Equal(data[..32768], Decode(decoder, first, 32768));
            Error("CAB-E-LZX-BLOCK", frames[1].Payload[1..], 32768, decoder);
        }
    }

    [Fact]
    public void PadPending_is_true_only_while_an_odd_uncompressed_block_s_byte_is_unconsumed()
    {
        foreach (bool pad in new[] { false, true })
        {
            var decoder = new CabLzxDecoder(15);
            var frame = Assert.Single(LzxTestStream.Build(15, [3], [Block.Raw("abc"u8.ToArray())], padLastRawBlock: pad));
            Assert.Equal("abc"u8.ToArray(), Decode(decoder, frame));
            Assert.True(decoder.PadPending);
            Assert.Equal(19, decoder.LastConsumed);
        }
        var two = new CabLzxDecoder(15);
        var frames = LzxTestStream.Build(15, [1, 2, 1], [Block.Raw([1]), Block.Raw([2, 3]), Block.Compressed(1, Token.Literal(5))]);
        _ = Decode(two, frames[0]);
        Assert.True(two.PadPending);
        Assert.Equal(new byte[] { 2, 3 }, Decode(two, frames[1]));
        Assert.False(two.PadPending);
        Assert.Equal(new byte[] { 5 }, Decode(two, frames[2]));
        Assert.False(two.PadPending);
    }

    [Fact]
    public void A_size_field_of_0_is_refused_and_0xFFFFFF_is_accepted()
    {
        foreach (int type in new[] { 1, 3 })
        {
            var invalid = Header(type, 0);
            invalid.PadWord();
            Error("CAB-E-LZX-BLOCK", invalid.ToArray());
        }
        byte[] data = RandomBytes(0x1000000);
        var frames = LzxTestStream.Build(15, Enumerable.Repeat(32768, 512).ToArray(), [Block.Raw(data[..^1]), Block.Raw(data[^1..])]);
        var decoder = new CabLzxDecoder(15);
        for (int i = 0; i < frames.Length; i++)
            Assert.True(data.AsSpan(i * 32768, 32768).SequenceEqual(Decode(decoder, frames[i])));
        decoder.FinishFolder();
    }

    [Fact]
    public void A_code_set_must_be_complete_or_empty()
    {
        foreach (byte[] lengths in new byte[][] { [1], [2], [1, 1, 1], [2, 2, 2], [2, 2, 2, 3], [] })
            Error("CAB-E-LZX-TREE", ShortPretree(lengths));
        foreach (int type in new[] { 1, 2 })
        {
            var raw = Header(type, 1);
            if (type == 2)
            {
                raw.Bits(1, 3);
                raw.Bits(0, 21);
            }
            else
            {
                var main = new byte[256];
                main[65] = 1;
                LzxTestStream.SendLengths(raw, new byte[256], main);
                LzxTestStream.SendLengths(raw, new byte[240], new byte[240]);
            }
            raw.PadWord();
            Error("CAB-E-LZX-TREE", raw.ToArray(), 1);
        }
        var invalidLength = Header(1, 1);
        WriteTrees(invalidLength, [(97, 1), (98, 1)], [(0, 1)]);
        invalidLength.PadWord();
        Error("CAB-E-LZX-TREE", invalidLength.ToArray(), 1);
        var missingLength = Header(1, 9);
        WriteTrees(missingLength, [(97, 1), (263, 1)], []);
        missingLength.Bits(1, 1);
        missingLength.PadWord();
        Error("CAB-E-LZX-TREE", missingLength.ToArray(), 9);

        var valid = Header(1, 3);
        WriteTrees(valid, [(97, 1), (98, 2), (99, 2)], []);
        valid.Bits(0b01011, 5);
        valid.PadWord();
        Assert.Equal("abc"u8.ToArray(), Decode(new CabLzxDecoder(15), valid.ToArray(), 3));
        Assert.Equal(new byte[] { 95 }, Decode(new CabLzxDecoder(15),
            Assert.Single(LzxTestStream.Build(15, [1], [Block.Compressed(1, Token.Literal(95))]))));
    }

    [Fact]
    public void Tree_runs_past_the_range_and_code_19_before_a_code_above_16_are_refused()
    {
        var overrun = Header(1, 1);
        for (int i = 0; i < 20; i++) overrun.Bits(i is 17 or 18 ? 1u : 0u, 4);
        for (int i = 0; i < 6; i++)
        {
            overrun.Bits(1, 1);
            overrun.Bits(31, 5);
        }
        overrun.PadWord();
        Error("CAB-E-LZX-TREE", overrun.ToArray(), 1);

        var wrongDelta = Header(1, 1);
        for (int i = 0; i < 20; i++) wrongDelta.Bits(i is 18 or 19 ? 1u : 0u, 4);
        wrongDelta.Bits(0b100, 3);
        wrongDelta.PadWord();
        Error("CAB-E-LZX-TREE", wrongDelta.ToArray(), 1);
    }

    [Fact]
    public void Tree_lengths_are_old_minus_code_and_persist_between_blocks()
    {
        var block = Block.Compressed(1, Token.Literal(0x61), Token.Literal(0x62));
        foreach (bool raw in new[] { false, true })
        {
            Block[] blocks = raw ? [block, Block.Raw([0x63]), block] : [block, block];
            byte[] expected = raw ? "abcab"u8.ToArray() : "abab"u8.ToArray();
            var frame = Assert.Single(LzxTestStream.Build(15, [expected.Length], blocks));
            Assert.Equal(expected, Decode(new CabLzxDecoder(15), frame));
        }
    }

    [Fact]
    public void Aligned_blocks_send_the_aligned_tree_first_and_use_it_from_three_footer_bits()
    {
        byte[] data = RandomBytes(64);
        var block = Block.Compressed(2, [.. data.Select(Token.Literal), Token.Match(9, 23), Token.Match(9, 45)]);
        var frame = Assert.Single(LzxTestStream.Build(15, [82], [block]));
        byte[] expected = [.. data, .. data[41..50], .. data[28..37]];
        Assert.Equal(expected, Decode(new CabLzxDecoder(15), frame));
    }

    [Fact]
    public void A_match_offset_is_at_least_1_at_most_W_minus_3_and_within_the_bytes_produced()
    {
        foreach (int size in new[] { 1, 50 })
        {
            byte[] data = RandomBytes(size);
            var block = Block.Compressed(1, [.. data.Select(Token.Literal), Token.Match(2, size)]);
            var frame = Assert.Single(LzxTestStream.Build(15, [size + 2], [block]));
            Assert.Equal([.. data, data[0], data[1 % size]], Decode(new CabLzxDecoder(15), frame));
        }
        var bad = Block.Compressed(1, [.. RandomBytes(50).Select(Token.Literal), Token.Match(2, 51)]);
        Error("CAB-E-LZX-MATCH", Assert.Single(LzxTestStream.Build(15, [52], [bad])).Payload, 52);

        foreach (uint offset in new uint[] { 0, 32764, 32765, 32766, 32769 })
        {
            byte[] raw = RandomBytes(32768);
            var frames = LzxTestStream.Build(15, [16384, 16384, 2], [Block.Raw(raw, r0: offset),
                Block.Compressed(1, Token.Repeated(2, 0))]);
            var decoder = new CabLzxDecoder(15);
            _ = Decode(decoder, frames[0]);
            _ = Decode(decoder, frames[1]);
            if (offset is 32764 or 32765)
                Assert.Equal(raw.AsSpan(raw.Length - (int)offset, 2).ToArray(), Decode(decoder, frames[2]));
            else Error("CAB-E-LZX-MATCH", frames[2].Payload, 2, decoder);
        }
        foreach (uint offset in new uint[] { 0, 0xffffffff, 0x7fffffff })
        {
            var raw = Assert.Single(LzxTestStream.Build(15, [3], [Block.Raw([1, 2, 3], r0: offset, r1: offset, r2: offset)]));
            Assert.Equal(new byte[] { 1, 2, 3 }, Decode(new CabLzxDecoder(15), raw));
        }
    }

    [Fact]
    public void A_match_may_not_cross_the_end_of_its_frame_or_of_its_LZX_block()
    {
        foreach (int size in new[] { 9, 16, 4 })
        {
            int blockSize = size == 4 ? 3 : 1 + size;
            var bits = Header(1, blockSize);
            WriteTrees(bits, [(65, 1), (256 + Math.Min(size - 2, 7), 1)],
                size < 9 ? [] : [(0, 1), (Math.Max(1, size - 9), 1)]);
            bits.Bits(0, 1); // One literal before the match.
            bits.Bits(1, 1);
            if (size >= 9) bits.Bits(size == 9 ? 0u : 1u, 1);
            bits.PadWord();
            Error("CAB-E-LZX-MATCH", bits.ToArray(), size == 4 ? 5 : 9);
        }
    }

    [Fact]
    public void Uncompressed_blocks_pad_1_to_16_bits()
    {
        // Find a literal count with the next raw header ending on a word boundary.
        byte[] expected = [5, 6, 7];
        for (int count = 1; count < 17; count++)
        {
            var writer = Header(1, count);
            WriteTrees(writer, [(65, 1), (66, 1)], []);
            writer.Bits(0, count);
            writer.Bits(3, 3);
            writer.Bits(3, 24);
            if (!writer.IsAligned) continue;
            byte[] header = writer.ToArray();
            writer.PadWord(force: true);
            writer.U32(1); writer.U32(1); writer.U32(1);
            writer.Plain(expected);
            byte[] valid = writer.ToArray();
            Assert.Equal(expected, Decode(new CabLzxDecoder(15), valid, count + 3)[count..]);
            byte[] noPad = [.. header, .. valid[(header.Length + 2)..]];
            Error("CAB-E-LZX-SHORT", noPad, count + 3);
            return;
        }
        Assert.Fail("The fixture needs an aligned raw block header.");
    }

    [Fact]
    public void An_uncompressed_block_continues_across_frames_without_padding()
    {
        byte[] data = RandomBytes(90001);
        var frames = LzxTestStream.Build(15, [32768, 32768, 24465], [Block.Raw(data)]);
        Assert.Equal(data[32768..65536], frames[1].Payload);
        Assert.Equal(data[65536..], frames[2].Payload[..^1]);
        Assert.Equal(data, DecodeAll(frames));
    }

    [Fact]
    public void Frames_shorter_than_32768_bytes_before_the_last_are_decoded()
    {
        byte[] data = RandomBytes(10000 + 16384 + 32767 + 3);
        Assert.Equal(data, DecodeAll(LzxTestStream.Build(15, [10000, 16384, 32767, 3], [Block.Raw(data)])));
    }

    [Fact]
    public void Untranslate_follows_the_block_count_the_last_ten_bytes_and_an_unsigned_size()
    {
        foreach (uint size in new uint[] { 0x80000000, 0xffffffff, 0xfff00000 })
        {
            byte[] bytes = new byte[27];
            bytes[1] = bytes[17] = 0xe8;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), -5);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 4);
            byte[] original = bytes.ToArray();
            CabLzxDecoder.Untranslate(bytes.AsSpan(17, 10), 50, 32767, size);
            Assert.Equal(original, bytes);
            CabLzxDecoder.Untranslate(bytes, 50, 32768, size);
            Assert.Equal(original, bytes);
            CabLzxDecoder.Untranslate(bytes, 50, 32767, size);
            Assert.Equal(size - 5, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(2)));
            Assert.Equal(original[17..], bytes[17..]);
        }
    }

    [Fact]
    public void Translation_changes_the_output_and_never_the_window()
    {
        byte[] data = new byte[100];
        data[5] = 0xe8; data[6] = 0x10;
        Token[] tokens = [.. data[..30].Select(Token.Literal), Token.Match(5, 25), .. data[35..].Select(Token.Literal)];
        var frame = Assert.Single(LzxTestStream.Build(15, [100], [Block.Compressed(1, tokens)], translate: true, translationSize: 12000000));
        byte[] actual = Decode(new CabLzxDecoder(15), frame);
        Assert.Equal(new byte[] { 0xe8, 0x0b, 0, 0, 0 }, actual[5..10]);
        Assert.Equal(new byte[] { 0xe8, 0xf2, 0xff, 0xff, 0xff }, actual[30..35]);
    }

    [Fact]
    public void A_clear_header_bit_turns_translation_off()
    {
        byte[] data = new byte[20];
        data[5] = 0xe8;
        data[6] = 0x10;
        var frame = Assert.Single(LzxTestStream.Build(15, [20], [Block.Raw(data)]));
        Assert.Equal(data, Decode(new CabLzxDecoder(15), frame));
    }

    [Fact]
    public void Sixty_four_block_headers_in_one_frame_decode_and_sixty_five_do_not()
    {
        foreach (int count in new[] { 64, 65 })
        {
            var blocks = Enumerable.Range(0, count).Select(i => Block.Raw([(byte)i])).ToArray();
            var frame = Assert.Single(LzxTestStream.Build(15, [count], blocks));
            if (count == 64) Assert.Equal(Enumerable.Range(0, count).Select(i => (byte)i), Decode(new CabLzxDecoder(15), frame));
            else Error("CAB-E-LZX-BLOCK", frame.Payload, count);
        }
    }

    [Fact]
    public void Bytes_after_a_frame_are_ignored_and_counted_out_by_LastConsumed()
    {
        var block = Lzx18First();
        var original = new CabLzxDecoder(18);
        byte[] expected = Decode(original, block.Payload, block.Plain);
        foreach (byte[] tail in new byte[][] { [0], [0, 0], [0, 0, 0, 0], [0xff, 0xff] })
        {
            var decoder = new CabLzxDecoder(18);
            Assert.Equal(expected, Decode(decoder, [.. block.Payload, .. tail], block.Plain));
            Assert.Equal(original.LastConsumed, decoder.LastConsumed);
        }
    }

    [Fact]
    public void Needing_a_bit_beyond_the_payload_is_refused_and_looking_ahead_is_not()
    {
        var frame = Assert.Single(LzxTestStream.Build(15, [4], [Block.Compressed(1, Token.Literal(9), Token.Repeated(3, 0))]));
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, Decode(new CabLzxDecoder(15), frame));
        Error("CAB-E-LZX-SHORT", frame.Payload[..^2], 4);
        Error("CAB-E-LZX-SHORT", VectorTwo()[..^2], 3);
        var missing = LzxTestStream.Build(15, [1, 2], [Block.Raw([42]), Block.Raw([5, 6])]);
        var decoder = new CabLzxDecoder(15);
        _ = Decode(decoder, missing[0]);
        Error("CAB-E-LZX-SHORT", [], 2, decoder);
    }

    [Fact]
    public void Decoding_allocates_nothing_after_construction()
    {
        var folders = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab"))).Folders;
        byte[] output = new byte[32768];
        long? allocated = null;
        // A collection can retire the thread's allocation buffer during the measurement. Another test that asks for a collection
        // meanwhile gets one, and EndNoGCRegion says so: then this measurement counts for nothing and is taken again.
        // The first pass does not count either: it loads types and compiles methods, which allocates once for the process.
        for (int pass = 0; allocated is null && pass < 20; pass++)
        {
            var decoders = folders.Select(_ => new CabLzxDecoder(21)).ToArray();
            Assert.True(GC.TryStartNoGCRegion(32L << 20), "The allocation check requires a bounded no-GC interval.");
            long measured;
            bool isWhole = true;
            try
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < folders.Length; i++)
                {
                    foreach (var block in folders[i].Blocks)
                        decoders[i].DecodeBlock(block.Payload, output.AsSpan(0, block.Plain));
                    decoders[i].FinishFolder();
                }
                measured = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            finally
            {
                try { GC.EndNoGCRegion(); }
                catch (InvalidOperationException) { isWhole = false; }
            }
            if (isWhole && pass > 0) allocated = measured;
        }
        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void The_decoder_s_arrays_total_at_most_2_4_MiB_at_window_21()
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var decoder = new CabLzxDecoder(21);
        int bytes = typeof(CabLzxDecoder).GetFields(fields).Sum(field => field.GetValue(decoder) switch
        {
            Array array => Buffer.ByteLength(array),
            { } table when table.GetType().DeclaringType == typeof(CabLzxDecoder) => table.GetType().GetFields(fields)
                .Select(item => item.GetValue(table)).OfType<Array>().Sum(Buffer.ByteLength),
            _ => 0,
        });
        Assert.InRange(bytes, 1 << 21, 2516582);
        string code = File.ReadAllText(Path.Combine(CabUiText.RepositoryRoot, "src", "FileCat.Archives", "Writing", "CabLzxDecoder.cs"));
        Assert.DoesNotContain("ArrayPool", code);
    }

    [Fact]
    public void A_window_exponent_outside_15_to_21_is_an_argument_error()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CabLzxDecoder(14));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CabLzxDecoder(22));
    }

    [Fact]
    public void A_complete_frame_does_not_finish_an_unfinished_LZX_block()
    {
        var raw = Block.Raw(new byte[32769]);
        var frames = LzxTestStream.Build(15, [32768, 1], [raw]);
        using var decoder = new CabFolderDecoder(0x0f03, new CabTestBlocks(new CabTestBlocks.Block(frames[0].Payload, 32768)), 1);
        byte[] frame = new byte[32768];
        Assert.Equal(32768, decoder.ReadBlock(frame));
        Assert.Equal(CabUiText.Text("CAB-E-LZX-SHORT"), Assert.Throws<InvalidDataException>(() => decoder.ReadBlock(frame)).Message);
    }

    private static CabTestParser.Block Lzx18First() =>
        CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx18.cab"))).Folders[0].Blocks[0];

    private static byte[] RandomBytes(int count)
    {
        byte[] bytes = new byte[count];
        new Random(107).NextBytes(bytes);
        return bytes;
    }

    private static byte[] DecodeAll(LzxTestStream.Frame[] frames)
    {
        var decoder = new CabLzxDecoder(15);
        var output = frames.SelectMany(frame => Decode(decoder, frame)).ToArray();
        decoder.FinishFolder();
        return output;
    }

    [Fact]
    public void A_reset_decoder_starts_a_new_CAB_folder_whatever_its_window()
    {
        // A reader reuses one decoder for every CAB folder (CABR-Q4). After a reset it decodes as a new decoder does,
        // whatever window the earlier CAB folder had.
        byte[] text = CabFixtureInputs.Lines(70000, 3);
        var big = LzxTestStream.Build(21, [32768, 32768, 4464], [Block.Raw(text[..1000]),
            Block.Compressed(1, [.. text[1000..1200].Select(Token.Literal), Token.Match(200, 200)]), Block.Raw(text[1400..])]);
        var small = LzxTestStream.Build(15, [3, 2], [Block.Raw("abc"u8.ToArray()), Block.Compressed(1, Token.Match(2, 3))]);
        var reused = new CabLzxDecoder(21);
        int folders = 0;
        foreach (int window in new[] { 21, 15, 21 })
        {
            if (folders++ != 0) reused.Reset(window);
            var fresh = new CabLzxDecoder(window);
            foreach (var frame in window == 21 ? big : small) Assert.Equal(Decode(fresh, frame), Decode(reused, frame));
            reused.FinishFolder();
        }

        // The earlier CAB folder's bytes are out of reach: after a reset, a match back to them is damage, as before the
        // first byte of a new decoder.
        reused.Reset(15);
        var reaching = LzxTestStream.Build(15, [1, 2], [Block.Raw("a"u8.ToArray()), Block.Compressed(1, Token.Match(2, 2))]);
        Assert.Equal("a"u8.ToArray(), Decode(reused, reaching[0]));
        Assert.Equal(CabUiText.Text("CAB-E-LZX-MATCH"),
            Assert.Throws<InvalidDataException>(() => Decode(reused, reaching[1])).Message);
    }

    private static byte[] Decode(CabLzxDecoder decoder, LzxTestStream.Frame frame) => Decode(decoder, frame.Payload, frame.PlainLength);
    private static byte[] Decode(CabLzxDecoder decoder, byte[] bytes, int count)
    {
        byte[] output = new byte[count];
        decoder.DecodeBlock(bytes, output);
        return output;
    }

    private static void Error(string id, byte[] bytes, int count = 3, CabLzxDecoder? decoder = null) =>
        Assert.Equal(CabUiText.Text(id), Assert.Throws<InvalidDataException>(() => Decode(decoder ?? new(15), bytes, count)).Message);

    private static LzxTestStream.RawWriter Header(int type, int count)
    {
        var writer = new LzxTestStream.RawWriter();
        writer.Bits(0, 1);
        writer.Bits((uint)type, 3);
        writer.Bits((uint)count, 24);
        return writer;
    }

    private static byte[] ShortPretree(byte[] lengths)
    {
        var writer = Header(1, 3);
        for (int i = 0; i < 20; i++) writer.Bits(i < lengths.Length ? lengths[i] : 0u, 4);
        writer.PadWord();
        return writer.ToArray();
    }

    private static void WriteTrees(LzxTestStream.RawWriter writer, (int Symbol, byte Length)[] main, (int Symbol, byte Length)[] length)
    {
        byte[] mainLengths = new byte[496], lengths = new byte[249];
        foreach (var pair in main) mainLengths[pair.Symbol] = pair.Length;
        foreach (var pair in length) lengths[pair.Symbol] = pair.Length;
        LzxTestStream.SendLengths(writer, new byte[256], mainLengths.AsSpan(0, 256));
        LzxTestStream.SendLengths(writer, new byte[240], mainLengths.AsSpan(256));
        LzxTestStream.SendLengths(writer, new byte[249], lengths);
    }
}
