using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

internal sealed class CabMemoryFiles(byte[] bytes) : ICabFileAccess
{
    internal List<(long Offset, int Bytes)> Reads { get; } = [];
    internal Action<long>? BeforeRead { get; set; }
    public Stream OpenRead(string path, bool followFinalLink)
    {
        Assert.True(followFinalLink);
        return new CountedStream(this, bytes);
    }
    public IReadOnlyList<string> ListNames(string directory) => throw new NotSupportedException();
    public CabLeafState ObserveLeaf(string leaf) => throw new NotSupportedException();

    private sealed class CountedStream(CabMemoryFiles owner, byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(Span<byte> buffer)
        {
            long at = Position;
            owner.BeforeRead?.Invoke(at);
            int read = base.Read(buffer);
            owner.Reads.Add((at, read));
            return read;
        }
    }
}

public sealed partial class CabReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_makecab_fixture_lists_its_members_and_reads_their_bytes()
    {
        using var pins = CabFixtures.Pins();
        foreach (var pin in pins.RootElement.GetProperty("cabinets").EnumerateArray())
        {
            string name = pin.GetProperty("name").GetString()!;
            if (!name.StartsWith("FileCat.Cab.", StringComparison.Ordinal)) continue;
            using var reader = ReadCab(Fixture(name));
            var warnings = new List<string>();
            MemberInfo[] members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Empty(warnings);
            Assert.Equal(name == "FileCat.Cab.Names1252.cab" ? [CabTexts.LegacyNames] : Array.Empty<LocalizedText>(), reader.Notes);
            var source = CabTestParser.Parse(Fixture(name));
            var files = pin.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(source.Entries.Length, members.Length);
            for (int i = 0; i < members.Length; i++)
            {
                Assert.Equal(source.Entries[i].TextName.Replace('\\', '/'), members[i].Path);
                Assert.Equal(source.Entries[i].Length, members[i].Size);
                using var content = reader.Open(i, Ct);
                Assert.Equal(files[i].GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(content)));
            }
        }
    }

    [Fact]
    public void Members_carry_path_size_packed_size_time_and_details()
    {
        foreach (uint declared in new uint[] { 0, uint.MaxValue, 88 })
        {
            byte[] bytes = new CabTestBuilder().Reserve(0, 0, 5).AddFolder(0, Block.Stored([1, 2, 3]))
                .AddFile(@"d\f.bin", 0, 0, 3, attrs: 0x21, date: 0x5c2f, time: 0x6c5d)
                .Field("cbCabinet", declared).Build();
            using var reader = ReadCab(bytes);
            var m = Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal("d/f.bin", m.Path);
            Assert.Equal(MemberKind.File, m.Kind);
            Assert.Equal(3, m.Size);
            Assert.Equal(3, m.CompressedSize);
            Assert.Equal(new DateTime(2026, 1, 15, 13, 34, 58, DateTimeKind.Local).ToUniversalTime(), m.ModifiedUtc);
            Assert.False(m.Encrypted);
            Assert.Null(m.LinkTarget);
            Assert.Equal("stored · CAB folder 1 of 1 · read-only, archive", m.Details);
        }
        using var shared = ReadCab(CabFixtures.B0().Build());
        Assert.All(shared.List(_ => { }, Ct), m => Assert.Equal(-1, m.CompressedSize));
        using var empty = ReadCab(Fixture("FileCat.Cab.OnlyEmpty.cab"));
        Assert.All(empty.List(_ => { }, Ct), m => Assert.Equal(-1, m.CompressedSize));
    }

    [Fact]
    public void The_listing_reads_no_block_header()
    {
        byte[] bytes = Fixture("FileCat.Cab.Lzx21.cab");
        var parsed = CabTestParser.Parse(bytes);
        using var reader = ReadCab(bytes, out var source);
        Assert.NotEmpty(reader.List(_ => { }, Ct).ToArray());
        Assert.All(source.Reads, read => Assert.True(read.Offset + read.Bytes <= parsed.Folders[0].Start));
    }

    [Fact]
    public void Format_is_CAB_D_20_and_the_reader_shares_one_cursor()
    {
        using var reader = ReadCab(Fixture("FileCat.Cab.Mszip.cab"));
        Assert.Equal(CabUiText.Text("CAB-D-20"), reader.Format);
        Assert.True(reader.SharesCursor);
    }

    [Fact]
    public void Times_are_local_clock_times_and_invalid_fields_give_none()
    {
        var builder = new CabTestBuilder().AddFolder(0);
        (ushort Date, ushort Time)[] stamps = [(0x5c2f, 0x6c5d), (0x5da1, 0), (0x5c5f, 0), (0x5c2f, 24 << 11),
            (0x5c2f, 60 << 5), (0x5c2f, 30), (0, 0)];
        for (int i = 0; i < stamps.Length; i++)
            builder.AddFile($"f{i}", 0, 0, 0, date: stamps[i].Date, time: stamps[i].Time);
        using var reader = ReadCab(builder.Build());
        var times = reader.List(_ => { }, Ct).Select(m => m.ModifiedUtc).ToArray();
        Assert.Equal(new DateTime(2026, 1, 15, 13, 34, 58, DateTimeKind.Local).ToUniversalTime(), times[0]);
        Assert.All(times.Skip(1), time => Assert.Null(time));
    }

    [Fact]
    public void Local_times_that_do_not_exist_or_occur_twice_use_the_standard_offset()
    {
        var builder = new CabTestBuilder().AddFolder(0);
        var hours = Enumerable.Range(0, 365 * 24).Select(hour => new DateTime(2026, 1, 1).AddHours(hour)).ToArray();
        for (int i = 0; i < hours.Length; i++)
        {
            var t = hours[i];
            builder.AddFile($"h{i}", 0, 0, 0, date: (ushort)(((t.Year - 1980) << 9) | (t.Month << 5) | t.Day),
                time: (ushort)(t.Hour << 11));
        }
        using var reader = ReadCab(builder.Build());
        var members = reader.List(_ => { }, Ct).ToArray();
        var zone = TimeZoneInfo.Local;
        for (int i = 0; i < hours.Length; i++)
        {
            var local = hours[i];
            TimeSpan offset = zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local) ? zone.BaseUtcOffset : zone.GetUtcOffset(local);
            Assert.Equal(new DateTimeOffset(local, offset).UtcDateTime, members[i].ModifiedUtc);
        }
    }

    [Fact]
    public void Reading_in_archive_order_decodes_each_CAB_folder_once()
    {
        byte[] bytes = Fixture("FileCat.Cab.Lzx21.cab");
        var parsed = CabTestParser.Parse(bytes);
        using var reader = ReadCab(bytes, out var source);
        foreach (var member in reader.List(_ => { }, Ct))
        {
            using var content = reader.Open(member.Index, Ct);
            content.CopyTo(Stream.Null);
        }
        CheckOneRead(parsed.Folders.SelectMany(folder => folder.Blocks), source);
    }

    [Fact]
    public void A_small_CAB_folder_is_decoded_once_whatever_the_order_of_its_files()
    {
        byte[] bytes = Fixture("FileCat.Cab.Mszip.cab");
        var parsed = CabTestParser.Parse(bytes);
        using (var reader = ReadCab(bytes, out var source))
        {
            foreach (int i in Enumerable.Range(0, parsed.Entries.Length).Where(i => parsed.Entries[i].Folder == 0).Reverse())
                Assert.NotEmpty(Read(reader, i));
            CheckOneRead(parsed.Folders[0].Blocks, source);
        }
        byte[] data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(data));
        for (int i = data.Length - 1; i >= 0; i--) builder.AddFile($"f{i}", 0, (uint)i, 1);
        bytes = builder.Build();
        using var reverse = ReadCab(bytes, out var reverseSource);
        for (int i = 0; i < data.Length; i++) Assert.Equal(data[999 - i], Assert.Single(Read(reverse, i)));
        CheckOneRead(CabTestParser.Parse(bytes).Folders[0].Blocks, reverseSource);
    }

    [Fact]
    public void A_CAB_folder_whose_files_need_more_than_16_MiB_uses_the_cursor()
    {
        foreach (bool over in new[] { false, true })
        {
            byte[] bytes = LargeFolder(over);
            long firstRecord = CabTestParser.Parse(bytes).Folders[0].Start;
            using var reader = ReadCab(bytes, out var source);
            Assert.Single(Read(reader, 1));
            Assert.Single(Read(reader, 0));
            Assert.Equal(over ? 2 : 1, HeaderReads(source, firstRecord));
        }
    }

    [Fact]
    public void The_cache_holds_what_the_files_need_and_grows_with_the_bytes_decoded()
    {
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(new byte[32768]), Block.Stored(new byte[7237]), Block.Stored([7]))
            .AddFile("first", 0, 0, 40000);
        byte[] bytes = builder.Build();
        var last = CabTestParser.Parse(bytes).Folders[0].Blocks[2];
        using (var reader = ReadCab(bytes, out var source))
        {
            Assert.Equal(40000, Read(reader, 0).Length);
            Assert.Equal(0, HeaderReads(source, last.Start));
        }
        builder.AddFile("a-claim", 0, 16000000, 4);
        using var claimed = ReadCab(builder.Build());
        long before = GC.GetAllocatedBytesForCurrentThread();
        int first = Read(claimed, 0).Length;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(40000, first);
        Assert.InRange(allocated, 0, 1 << 20);
        Assert.Equal(CabTexts.RangeError, Assert.Throws<InvalidDataException>(() => Read(claimed, 1)).Message);
    }

    [Fact]
    public void Opening_a_file_of_another_CAB_folder_drops_the_cache()
    {
        byte[] bytes = Fixture("FileCat.Cab.Mszip.cab");
        var parsed = CabTestParser.Parse(bytes);
        using var reader = ReadCab(bytes, out var source);
        int first = Array.FindIndex(parsed.Entries, entry => entry.Folder == 0);
        int other = Array.FindIndex(parsed.Entries, entry => entry.Folder == 1);
        Assert.True(first >= 0 && other >= 0);
        _ = Read(reader, first);
        _ = Read(reader, other);
        _ = Read(reader, first);
        Assert.Equal(2, HeaderReads(source, parsed.Folders[0].Start));
    }

    [Fact]
    public void Damage_in_a_cached_CAB_folder_keeps_the_earlier_files_readable()
    {
        foreach (ushort method in new ushort[] { 1, 0x0f03 })
        {
            byte[] bytes = DamagedBlocks(method);
            var parsed = CabTestParser.Parse(bytes);
            using var reader = ReadCab(bytes, out var source);
            Assert.Equal(32768, Read(reader, 0).Length);
            int reads = source.Reads.Count;
            for (int repeat = 0; repeat < 2; repeat++)
            {
                Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => Read(reader, 2)).Message);
                Assert.Equal(32768, Read(reader, 0).Length);
            }
            Assert.Equal(reads, source.Reads.Count);
            Assert.Equal(0, HeaderReads(source, parsed.Folders[0].Blocks[2].Start));
        }
    }

    [Fact]
    public void Damage_under_the_cursor_discards_it_and_an_earlier_file_decodes_again_from_the_start()
    {
        byte[] bytes = LargeFolder(over: true, corrupt: true);
        using var reader = ReadCab(bytes, out var source);
        long first = CabTestParser.Parse(bytes).Folders[0].Start;
        Assert.Single(Read(reader, 0));
        Assert.Equal(CabTexts.DataError(300, 1), Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        Assert.Single(Read(reader, 0));
        Assert.Equal(2, HeaderReads(source, first));
        Assert.Equal(CabTexts.DataError(300, 1), Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
    }

    [Fact]
    public void Open_returns_at_once_and_the_first_Read_positions_the_reader()
    {
        using var reader = ReadCab(Fixture("FileCat.Cab.Lzx21.cab"), out var source);
        var first = reader.List(_ => { }, Ct).First(m => m.Size > 0);
        source.Reads.Clear();
        using var content = reader.Open(first.Index, Ct);
        Assert.Empty(source.Reads);
        Assert.False(content.CanSeek);
        Assert.Equal(first.Size, content.Length);
        Assert.True(content.ReadByte() >= 0);
        Assert.NotEmpty(source.Reads);
    }

    [Fact]
    public void A_second_Open_ends_the_stream_handed_out_before()
    {
        using var reader = ReadCab(Fixture("FileCat.Cab.Mszip.cab"));
        using var first = reader.Open(0, Ct);
        using var second = reader.Open(1, Ct);
        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());
        Assert.True(second.ReadByte() >= 0);
    }

    [Fact]
    public void Cancellation_and_disposal_are_seen_before_every_block()
    {
        foreach (bool large in new[] { false, true })
        {
            byte[] bytes = large ? LargeFolder(over: true) : Fixture("FileCat.Cab.Lzx21.cab");
            long data = CabTestParser.Parse(bytes).Folders[0].Start;
            foreach (bool dispose in new[] { false, true })
            {
                using var reader = ReadCab(bytes, out var source);
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                using var content = reader.Open(large ? 1 : 0, cancel.Token);
                source.BeforeRead = at =>
                {
                    if (at != data) return;
                    if (dispose) content.Dispose();
                    cancel.Cancel();
                };
                if (dispose) Assert.Throws<ObjectDisposedException>(() => content.ReadByte());
                else Assert.Throws<OperationCanceledException>(() => content.ReadByte());
                Assert.Equal(1, HeaderReads(source, data));
                Assert.Equal(2, source.Reads.Count(read => read.Offset >= data));
                source.BeforeRead = null;
                Assert.NotEmpty(Read(reader, 0));
            }
        }
    }

    [Fact]
    public void Empty_files_and_a_cabinet_without_files_read_as_empty()
    {
        using var empty = ReadCab(new CabTestBuilder().Build());
        Assert.Empty(empty.List(_ => Assert.Fail("Unexpected warning."), Ct));
        foreach (var name in new[] { "FileCat.Cab.OnlyEmpty.cab", "FileCat.Cab.EmptyFolder.cab" })
        {
            using var reader = ReadCab(Fixture(name));
            foreach (var m in reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Where(m => m.Size == 0))
                Assert.Empty(Read(reader, m.Index));
        }
    }

    [Fact]
    public void Blocks_without_a_checksum_read_normally_and_say_nothing()
    {
        using var reader = ReadCab(CabFixtures.ZeroChecksums());
        Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        Assert.Empty(reader.Notes);
        Assert.Equal(CabFixtureInputs.Lines(40000), Read(reader, 0));
        Assert.Equal("bravo"u8.ToArray(), Read(reader, 1));
    }

    [Fact]
    public void Damage_in_a_block_fails_the_files_it_reaches_and_no_others()
    {
        foreach (ushort method in new ushort[] { 0, 1, 0x0f03 })
        {
            using var reader = ReadCab(DamagedBlocks(method, count: 4));
            Assert.Equal(4, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(32768, Read(reader, 0).Length);
            for (int i = 1; i < 4; i++)
                Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => Read(reader, i)).Message);
        }
        using var two = ReadCab(CabFixtures.BadChecksum2());
        for (int i = 0; i < 2; i++)
            Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => Read(two, i)).Message);
        using var four = ReadCab(CabFixtures.StoredFourBad2());
        Assert.Equal(CabFixtureInputs.Lines(90000)[..20000], Read(four, 0));
        for (int i = 1; i < 4; i++)
            Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => Read(four, i)).Message);
        using var cut = ReadCab(new CabTestBuilder().AddFolder(1, Block.Raw(CabMszipCodecTests.VectorPayload()[..^1], 45).Checksum(0))
            .AddFile("truncated.txt", 0, 0, 45).Build());
        Assert.Equal(CabTexts.MszipData, Assert.Throws<InvalidDataException>(() => Read(cut, 0)).Message);
    }

    [Fact]
    public void A_CAB_folder_whose_run_cannot_fit_fails_its_files_with_CAB_E_RUN()
    {
        const int folders = 4096;
        var builder = new CabTestBuilder();
        var data = Block.Stored([1]);
        for (ushort i = 0; i < folders; i++)
            builder.AddFolder(0, data).AddFile($"f{i}", i, 0, 1);
        byte[] bytes = builder.AddFolder(0, Block.Stored([2])).AddFile("ok.txt", folders, 0, 1).Build();
        var parsed = CabTestParser.Parse(bytes);
        for (int i = 1; i < folders; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(parsed.Header.HeaderEnd + i * 8), parsed.Folders[0].Start);
        using var reader = ReadCab(bytes, out var source);
        Assert.Equal(folders + 1, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        for (int i = 0; i < folders; i++)
            Assert.Equal(CabTexts.RunError, Assert.Throws<InvalidDataException>(() => reader.Open(i, Ct)).Message);
        Assert.Equal((byte)2, Assert.Single(Read(reader, folders)));
        Assert.All(source.Reads, read => Assert.True(read.Offset + read.Bytes <= parsed.Folders[0].Start ||
            read.Offset >= parsed.Folders[^1].Start));
    }

    [Fact]
    public void A_later_record_that_crosses_the_next_physical_run_keeps_other_files_readable()
    {
        var first = Block.Stored(new byte[32768]);
        byte[] bytes = new CabTestBuilder().AddFolder(0, first, Block.Stored([4]).CbData(100))
            .AddFolder(0, Block.Stored([7])).AddFile("one", 0, 0, 32768).AddFile("two", 0, 32768, 1).AddFile("three", 1, 0, 1).Build();
        using var reader = ReadCab(bytes, out var source);
        var header = CabTestSource.Header(bytes, Ct);
        long second = header.Folders[1].CoffCabStart;
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(CabTexts.RunError, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        Assert.DoesNotContain(source.Reads, read => read.Offset < second && read.Offset + read.Bytes > second);
        Assert.Equal((byte)7, Assert.Single(Read(reader, 2)));
    }

    [Fact]
    public void A_cut_file_table_lists_the_earlier_entries_with_warning_CAB_N_07()
    {
        var cases = new[] {
            (CabFixtures.TableCut(), "an entry lies outside the file"),
            (CabFixtures.Name256(), "a file name is longer than 255 bytes"),
            (CabFixtures.NameEmpty(), "a file name is empty"),
        };
        foreach (var (bytes, detail) in cases)
        {
            using var reader = ReadCab(bytes);
            var warnings = new List<string>();
            Assert.Equal(["a.txt", "b.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(m => m.Path));
            Assert.Equal(CabTexts.FileTableWarning(LocalizedText.Rendered(detail)), Assert.Single(warnings));
            Assert.Equal(40000, Read(reader, 0).Length);
            Assert.Equal("bravo"u8.ToArray(), Read(reader, 1));
        }
    }

    [Fact]
    public void A_file_that_does_not_open_as_a_cabinet_fails_the_listing_with_its_reason()
    {
        byte[] installShield = [.. "ISc("u8, .. new byte[60]];
        var cases = new[] {
            (new byte[64], CabTexts.NotCabinet(LocalizedText.Rendered("it does not start with the cabinet signature"))),
            (CabFixtures.B0().Build()[..35], CabTexts.NotCabinet(LocalizedText.Rendered("its header is cut short"))),
            (CabFixtures.B0().Field("coffFiles", uint.MaxValue).Build(), CabTexts.NotCabinet(LocalizedText.Rendered("its header points outside the file"))),
            (CabFixtures.B0().Field("versionMinor", 2).Build(), CabTexts.BadVersion(1, 2)),
            (installShield, CabTexts.InstallShield),
        };
        foreach (var (bytes, text) in cases)
            Assert.Equal(text, Assert.Throws<InvalidDataException>(() => ReadCab(bytes)).Message);
    }

    [Fact]
    public void A_bad_range_index_or_marker_fails_that_file_only()
    {
        foreach (ushort folder in new ushort[] { 0, 1, 0xfffe })
        {
            byte[] bytes = CabFixtures.BadRange(folder);
            using var reader = ReadCab(bytes);
            Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(new byte[] { 1, 2 }, Read(reader, 0));
            Assert.Equal(CabTexts.RangeError, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        }
    }

    [Fact]
    public void Unsupported_methods_list_and_refuse_content()
    {
        foreach (ushort method in new ushort[] { 4, 15, 0x0e03, 0x1603, 0x0972, 0x1672 })
        {
            byte[] bytes = CabFixtures.UnsupportedMethod(method);
            using var reader = ReadCab(bytes);
            Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            Assert.Equal(CabTexts.UnsupportedMethod(CabTexts.Method(method)),
                Assert.Throws<InvalidDataException>(() => reader.Open(0, Ct)).Message);
            Assert.Empty(Read(reader, 1));
        }
    }

    [Fact]
    public void A_Quantum_CAB_folder_follows_the_decoder_s_presence()
    {
        using var reader = ReadCab(CabFixtures.QuantumUnavailable());
        Assert.Equal(["q.bin", "s.txt"], reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(m => m.Path));
        Assert.Equal(CabTexts.NoQuantum, Assert.Throws<InvalidDataException>(() => reader.Open(0, Ct)).Message);
        Assert.Equal((byte)6, Assert.Single(Read(reader, 1)));
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(CabFixtures.Committed(name));
    private static CabReader ReadCab(byte[] bytes) => ReadCab(bytes, out _);
    private static CabReader ReadCab(byte[] bytes, out CabMemoryFiles files)
    {
        files = new(bytes);
        return CabReader.Open("cabinet.cab", files, Ct);
    }

    private static byte[] Read(CabReader reader, int index)
    {
        using var member = reader.Open(index, Ct);
        using var output = new MemoryStream();
        member.CopyTo(output);
        return output.ToArray();
    }

    private static void CheckOneRead(IEnumerable<CabTestParser.Block> blocks, CabMemoryFiles source)
    {
        foreach (var block in blocks) Assert.Equal(1, HeaderReads(source, block.Start));
    }

    private static int HeaderReads(CabMemoryFiles source, long record) =>
        source.Reads.Count(read => read.Offset == record && read.Bytes == 8);

    internal static byte[] LargeFolder(bool over, bool corrupt = false)
    {
        const uint cache = 16u * 1024 * 1024;
        var blocks = Enumerable.Repeat(Block.Stored(new byte[32768]), 512).ToList();
        if (over) blocks.Add(Block.Stored([8]));
        if (corrupt) blocks[299] = blocks[299].Checksum(123);
        return new CabTestBuilder().AddFolder(0, blocks.ToArray()).AddFile("first.bin", 0, 0, 1)
            .AddFile("last.bin", 0, over ? cache : cache - 1, 1).Build();
    }

    private static byte[] DamagedBlocks(ushort method, int count = 3)
    {
        byte[] content = CabFixtureInputs.Lines(32768);
        Block[] blocks = Enumerable.Range(0, count).Select(i => method switch
        {
            0 => Block.Stored(content),
            1 => Block.Mszip(content),
            _ => Block.LzxRaw(content, firstFrame: i == 0),
        }).ToArray();
        var builder = new CabTestBuilder().AddFolder(method, blocks);
        for (int i = 0; i < count; i++) builder.AddFile($"f{i}", 0, (uint)(i * 32768), 32768);
        byte[] bytes = builder.Build();
        bytes[CabTestParser.Parse(bytes).Folders[0].Blocks[1].Start + 8] ^= 1;
        return bytes;
    }
}
