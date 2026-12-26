using System.Buffers.Binary;
using FileCat.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed partial class CabReaderTests
{
    [Fact]
    public void Blocks_up_to_65535_payload_bytes_are_decoded()
    {
        byte[] compressed = new byte[65535];
        CabLzxDecoderTests.VectorTwo().CopyTo(compressed, 0);
        using (var reader = ReadCab(new CabTestBuilder().AddFolder(0x0f03, Block.Raw(compressed, 3)).AddFile("abc", 0, 0, 3).Build()))
        {
            Assert.Equal("abc"u8.ToArray(), Read(reader, 0));
            Assert.Equal(65535, Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct)).CompressedSize);
        }
        byte[] data = CabFixtureInputs.Lines(32768);
        var deflate = new DeflateTestBits();
        deflate.Stored(data.AsSpan(0, 1024), final: false);
        deflate.Stored(data.AsSpan(1024, 1024), final: false);
        deflate.Stored(data.AsSpan(2048), final: true);
        byte[] payload = [0x43, 0x4b, .. deflate.ToArray()];
        Assert.Equal(32785, payload.Length);
        using var mszip = ReadCab(new CabTestBuilder().AddFolder(1, Block.Raw(payload, 32768)).AddFile("all", 0, 0, 32768).Build());
        Assert.Equal(data, Read(mszip, 0));
    }

    [Fact]
    public void A_block_that_claims_an_impossible_size_is_damage_from_there_on()
    {
        foreach (ushort size in new ushort[] { 0, 40000 })
        {
            byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored([1]), Block.Stored([2]).CbUncomp(size))
                .AddFile("one", 0, 0, 1).AddFile("two", 0, 1, 1).Build();
            using var reader = ReadCab(bytes);
            Assert.Equal((byte)1, Assert.Single(Read(reader, 0)));
            Assert.Equal(CabTexts.BlockError(2, 1), Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        }
    }

    [Fact]
    public void Bytes_a_block_s_decoder_does_not_need_are_ignored()
    {
        (ushort Method, byte[] Payload, byte[] Expected)[] cases = [
            (1, CabMszipCodecTests.VectorPayload(), CabMszipCodecTests.VectorBytes()),
            (0x0f03, CabLzxDecoderTests.VectorTwo(), "abc"u8.ToArray())];
        foreach (var (method, payload, expected) in cases)
        {
            byte[] bytes = new CabTestBuilder().AddFolder(method, Block.Raw([.. payload, 0, 0xff], expected.Length))
                .AddFile("one", 0, 0, (uint)expected.Length).Build();
            using var reader = ReadCab(bytes);
            Assert.Equal(expected, Read(reader, 0));
        }
    }

    [Fact]
    public void An_odd_uncompressed_block_that_ends_a_frame_reads_with_its_byte_in_the_next_payload()
    {
        byte[] data = new byte[65536];
        new Random(23).NextBytes(data);
        var frames = LzxTestStream.Build(15, [32768, 32768], [LzxTestStream.Block.Raw(data[..1]),
            LzxTestStream.Block.Raw(data[1..32768]), LzxTestStream.Block.Raw(data[32768..])]);
        foreach (int placement in new[] { 0, 1, 2 })
        {
            byte[] first = placement == 1 ? [.. frames[0].Payload, 0] : frames[0].Payload;
            byte[] second = placement == 0 ? frames[1].Payload : frames[1].Payload[1..];
            byte[] bytes = new CabTestBuilder().AddFolder(0x0f03, Block.Raw(first, 32768), Block.Raw(second, 32768))
                .AddFile("a.bin", 0, 0, 32768).AddFile("b.bin", 0, 32768, 32768).Build();
            using var reader = ReadCab(bytes);
            Assert.Equal(data[..32768], Read(reader, 0));
            if (placement == 0) Assert.Equal(data[32768..], Read(reader, 1));
            else Assert.Equal(CabTexts.LzxBlock, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        }
    }

    [Fact]
    public void Undecodable_data_in_a_cabinet_with_reserves_adds_the_encryption_hint()
    {
        foreach (uint checksum in new uint[] { 0, 123 })
        {
            var bad = Block.Raw([0x43, 0x4b, 7], 1).Checksum(checksum);
            using var reader = ReadCab(new CabTestBuilder().Reserve(2, 2, 2).AddFolder(1, bad).AddFile("f", 0, 0, 1).Build());
            string expected = checksum == 0 ? CabTexts.MszipData : CabTexts.DataError(1, 1);
            Assert.Equal(expected + " " + CabTexts.ReserveHint, Assert.Throws<InvalidDataException>(() => Read(reader, 0)).Message);
        }
        byte[] signed = CabFixtures.Signed();
        var first = CabTestParser.Parse(signed).Folders[0].Blocks[0];
        signed[first.Start + 8] ^= 1;
        using var signedReader = ReadCab(signed);
        Assert.Equal(CabTexts.DataError(1, 1), Assert.Throws<InvalidDataException>(() => Read(signedReader, 0)).Message);
        using var outside = ReadCab(new CabTestBuilder().Reserve(2, 0, 0).AddFolder(0, Block.Stored([5])).AddFile("f", 0, 0, 2).Build());
        Assert.Equal(CabTexts.RangeError, Assert.Throws<InvalidDataException>(() => Read(outside, 0)).Message);
        using var shape = ReadCab(new CabTestBuilder().Reserve(2, 0, 0).AddFolder(0, Block.Stored([5]).CbUncomp(40000))
            .AddFile("f", 0, 0, 1).Build());
        Assert.Equal(CabTexts.BlockError(1, 1), Assert.Throws<InvalidDataException>(() => Read(shape, 0)).Message);
    }

    [Fact]
    public void Unflagged_high_bytes_show_the_1252_reading_with_note_CAB_N_03()
    {
        using var reader = ReadCab(Fixture("FileCat.Cab.Names1252.cab"));
        Assert.Equal(["café.txt", "žena.txt"], reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(m => m.Path));
        Assert.Equal(CabTexts.LegacyNames, Assert.Single(reader.Notes));
    }

    [Fact]
    public void A_flagged_name_that_is_not_UTF_8_shows_the_1252_reading_with_note_CAB_N_05()
    {
        byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored([5]))
            .AddFile(new CabTestBuilder.Entry([(byte)'x', 0xe9], 0, 0, 1, 0x80)).Build();
        using var reader = ReadCab(bytes);
        Assert.Equal("xé", Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct)).Path);
        Assert.Equal(CabTexts.InvalidUtf8, Assert.Single(reader.Notes));
        Assert.Equal((byte)5, Assert.Single(Read(reader, 0)));
    }

    [Fact]
    public void A_control_character_that_the_index_lets_pass_is_listed_and_readable()
    {
        byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored([5, 6]))
            .AddFile(new CabTestBuilder.Entry([0x7f], 0, 0, 1))
            .AddFile(new CabTestBuilder.Entry([0x81], 0, 1, 1)).Build();
        using var holder = new CabProviderFixture(bytes);
        var rows = holder.List(holder.Root);
        Assert.Equal(["\u007f", "\u0081"], rows.Entries.Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(CabTexts.LegacyNames, Assert.Single(rows.Notes));
        Assert.All(rows.Entries, entry => Assert.False(entry.Has(EntryFlags.Unavailable)));
        Assert.Equal((byte)5, Assert.Single(holder.Read(holder.Root, "\u007f")));
        Assert.Equal((byte)6, Assert.Single(holder.Read(holder.Root, "\u0081")));
    }

    [Fact]
    public void Unsafe_names_are_listed_unavailable_by_the_existing_rules()
    {
        string[] names = [@"\abs.txt", @"..\escape.txt", @"C:\abs.txt", "a.txt:stream", "\u0001.txt", "CON", "dot.", "space ", "safe.txt"];
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored([7]));
        foreach (string name in names) builder.AddFile(name, 0, 0, 1);
        using var holder = new CabProviderFixture(builder.Build());
        var folders = new[] { holder.Root, holder.Root.WithPath("C:") };
        var unavailable = folders.SelectMany(at => holder.List(at).Entries.Where(row => row.Has(EntryFlags.Unavailable))
            .Select(row => (Folder: at, Entry: row))).ToArray();
        Assert.Equal(OperatingSystem.IsWindows() ? 8 : 4, unavailable.Length);
        Assert.Equal((byte)7, Assert.Single(holder.Read(holder.Root, "safe.txt")));
        foreach (var (folder, row) in unavailable)
            Assert.Contains("unsafe name", Assert.Throws<InvalidDataException>(() => holder.Read(folder, row.Name)).Message);
    }

    [Fact]
    public void Duplicate_names_are_both_listed_and_read_by_occurrence()
    {
        using var holder = new CabProviderFixture(Fixture("FileCat.Cab.Names.cab"));
        var rows = holder.List(holder.Root);
        var duplicates = rows.Entries.Where(entry => entry.Name == "dup.txt").ToArray();
        Assert.Equal(2, duplicates.Length);
        Assert.Contains(rows.Issues, warning => warning.Contains("duplicate names", StringComparison.Ordinal));
        var entries = duplicates.Select(row => Assert.IsType<ArchiveMemberTag>(row.Tag)).ToArray();
        Assert.NotEqual(entries[0].Index, entries[1].Index);
        Assert.Equal(CabMszipCodecTests.VectorBytes(), holder.Read(holder.Root, "dup.txt", entries[0].DuplicateOrdinal));
        var expected = CabFixtureInputs.All()[5].Bytes;
        Assert.Equal(expected, holder.Read(holder.Root, "dup.txt", entries[1].DuplicateOrdinal));
    }

    [Fact]
    public void A_signed_cabinet_lists_completely_with_note_CAB_N_06()
    {
        using var reader = ReadCab(CabFixtures.Signed());
        Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        Assert.Equal(CabTexts.SignedNote, Assert.Single(reader.Notes));
        Assert.Equal(CabFixtureInputs.Lines(40000), Read(reader, 0));
        Assert.Equal("bravo"u8.ToArray(), Read(reader, 1));
    }

    [Fact]
    public void Notes_keep_their_order_and_only_two_conditions_warn()
    {
        byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored([5]))
            .AddFile(new CabTestBuilder.Entry([0xe9], 0, 0, 1, 0))
            .AddFile(new CabTestBuilder.Entry([0xe9, 0xff], 0, 0, 1, 0x80)).Sign(CabSignedFixture.Build).Build();
        using var reader = ReadCab(bytes);
        Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        Assert.Equal([CabTexts.LegacyNames, CabTexts.InvalidUtf8, CabTexts.SignedNote], reader.Notes);
    }

    [Fact]
    public void Overlaps_gaps_unknown_bits_and_trailing_bytes_read_each_file_from_its_own_range()
    {
        var builder = new CabTestBuilder().Field("flags", 0x8000).AddFolder(0x4440, Block.Stored("abcdefghijkl"u8.ToArray()))
            .AddFile("dir/a.txt", 0, 0, 3, 0x2000)
            .AddFile("overlap", 0, 2, 2).AddFile("gap", 0, 6, 2);
        foreach (uint size in new uint[] { 0, 36, uint.MaxValue })
        {
            byte[] bytes = builder.Trailing(new byte[16]).Build();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), size);
            using var reader = ReadCab(bytes);
            var names = reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(m => m.Path);
            Assert.Equal(["dir/a.txt", "overlap", "gap"], names);
            Assert.Equal("abc"u8.ToArray(), Read(reader, 0));
            Assert.Equal("cd"u8.ToArray(), Read(reader, 1));
            Assert.Equal("gh"u8.ToArray(), Read(reader, 2));
        }
    }

    [Fact]
    public void A_cabinet_with_reserves_reads_like_any_other()
    {
        byte[] bytes = Fixture("FileCat.Cab.Reserve.cab");
        using var reader = ReadCab(bytes);
        foreach (var m in reader.List(_ => Assert.Fail("Unexpected warning."), Ct))
            Assert.Equal(m.Size, Read(reader, m.Index).Length);
    }

    [Fact]
    public void Frames_shorter_than_32768_before_the_last_are_read()
    {
        byte[] expected = CabFixtureInputs.Lines(26388);
        byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored(expected[..10000]), Block.Stored(expected[10000..26384]),
            Block.Stored(expected[26384..])).AddFile("data", 0, 0, (uint)expected.Length).Build();
        using var reader = ReadCab(bytes);
        Assert.Equal(expected, Read(reader, 0));
    }

    [Fact]
    public void Reading_a_whole_cabinet_allocates_tables_buffers_one_decoder_at_a_time_and_the_cache()
    {
        byte[] bytes = Fixture("FileCat.Cab.Lzx21.cab");
        long before = GC.GetAllocatedBytesForCurrentThread();
        using (var reader = ReadCab(bytes))
        {
            foreach (var member in reader.List(_ => { }, Ct))
            {
                using var content = reader.Open(member.Index, Ct);
                content.CopyTo(Stream.Null);
            }
        }
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 32L << 20);
    }

    [Fact]
    public void The_provider_opens_a_cabinet_by_name_with_CabDiskFiles()
    {
        using var holder = new CabProviderFixture(CabFixtures.B0().Build());
        Assert.Equal(["a.txt", "b.txt"], holder.List(holder.Root).Entries.Select(row => row.Name).Order());
        Assert.Equal("bravo"u8.ToArray(), holder.Read(holder.Root, "b.txt"));
        byte[] changed = new CabTestBuilder().AddFolder(0, Block.Stored([8])).AddFile("different", 0, 0, 1).Build();
        File.WriteAllBytes(holder.Path, changed);
        Assert.Equal("different", Assert.Single(holder.List(holder.Root).Entries).Name);
        Assert.Equal((byte)8, Assert.Single(holder.Read(holder.Root, "different")));
    }
}
