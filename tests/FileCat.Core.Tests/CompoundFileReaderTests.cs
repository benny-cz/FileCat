using System.Buffers.Binary;
using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CompoundFileReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid InstallerClass = new("000C1084-0000-0000-C000-000000000046");

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Version_3_and_version_4_files_list_their_root_streams(int version)
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("one", new byte[5000])
            .AddStream("two", new byte[1000]).Build(version);
        using var file = Open(bytes);
        Assert.Equal(InstallerClass, file.RootClassId);
        Assert.Equal(new[] { "one", "two" }, file.RootStreams.Select(item => item.RawName));
        Assert.Equal(new long[] { 5000, 1000 }, file.RootStreams.Select(item => item.Size));
    }

    [Theory]
    [InlineData(3, 5000)]
    [InlineData(4, 5000)]
    [InlineData(3, 1000)]
    [InlineData(4, 1000)]
    public void Streams_in_ordinary_sectors_and_in_the_mini_stream_read_to_their_bytes(int version, int length)
    {
        byte[] content = Enumerable.Range(0, length).Select(i => (byte)(i * 101)).ToArray();
        byte[] bytes = new CompoundFileTestWriter().AddStream("sample", content).Build(version);
        using var file = Open(bytes);
        using Stream first = file.OpenStream(Assert.Single(file.RootStreams), Ct);
        using Stream second = file.OpenStream(Assert.Single(file.RootStreams), Ct);
        Assert.True(first.CanSeek);
        Assert.False(first.CanWrite);
        Assert.Equal(content, ReadAll(first));
        first.Position = 61;
        byte[] slice = new byte[200];
        first.ReadExactly(slice);
        Assert.Equal(content.AsSpan(61, 200).ToArray(), slice);
        Assert.Equal(content, ReadAll(second));
    }

    [Fact]
    public void Mini_and_ordinary_streams_with_the_same_numerical_start_use_separate_allocation_tables()
    {
        byte[] mini = new CabTestBuilder().AddFolder(0).AddFile("empty.txt", 0, 0, 0).Build();
        byte[] plain = Enumerable.Range(0, 5000).Select(i => (byte)(i * 23)).ToArray();
        byte[] ordinary = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(plain))
            .AddFile("data.bin", 0, 0, (uint)plain.Length).Build();
        byte[] image = new CompoundFileTestWriter().AddStream("padding", new byte[192])
            .AddStream("mini.cab", mini).AddStream("ordinary.cab", ordinary).Build();
        using var file = Open(image);
        CompoundStreamEntry miniEntry = Assert.Single(file.RootStreams, item => item.RawName == "mini.cab");
        CompoundStreamEntry ordinaryEntry = Assert.Single(file.RootStreams, item => item.RawName == "ordinary.cab");
        Assert.Equal(miniEntry.StartSector, ordinaryEntry.StartSector);
        using var miniStream = file.OpenStream(miniEntry, Ct);
        using var ordinaryStream = file.OpenStream(ordinaryEntry, Ct);
        miniStream.Position = 11;
        ordinaryStream.Position = 37;
        Assert.Equal(mini.AsSpan(11, 20).ToArray(), ReadBytes(miniStream, 20));
        Assert.Equal(ordinary.AsSpan(37, 20).ToArray(), ReadBytes(ordinaryStream, 20));
        miniStream.Position = 0;
        ordinaryStream.Position = 0;
        Assert.Equal(mini, ReadAll(miniStream));
        Assert.Equal(ordinary, ReadAll(ordinaryStream));
    }

    [Fact]
    public void Two_stream_maps_that_fit_separately_cannot_exceed_the_retained_index_budget_together()
    {
        byte[] firstBytes = Enumerable.Repeat((byte)1, 5000).ToArray();
        byte[] secondBytes = Enumerable.Repeat((byte)2, 5000).ToArray();
        byte[] image = new CompoundFileTestWriter().AddStream("first", firstBytes)
            .AddStream("second", secondBytes).Build();
        var source = new PeTestBuilder.Source(image);
        var budget = new HostBudget(source.Length);
        using var file = CompoundFileReader.Open(source, budget, Ct);
        Assert.Equal(16 << 20, HostBudget.MaxRetainedIndices * sizeof(uint));
        int reserved = HostBudget.MaxRetainedIndices - 15;
        Assert.True(budget.TryRetainIndices(reserved));
        CompoundStreamEntry firstEntry = Assert.Single(file.RootStreams, item => item.RawName == "first");
        CompoundStreamEntry secondEntry = Assert.Single(file.RootStreams, item => item.RawName == "second");
        using (var first = file.OpenStream(firstEntry, Ct))
        {
            Assert.Throws<IOException>(() => file.OpenStream(secondEntry, Ct));
            Assert.True(budget.Exhausted);
            Assert.Equal(firstBytes, ReadAll(first));
        }
        using (var second = file.OpenStream(secondEntry, Ct))
            Assert.Equal(secondBytes, ReadAll(second));
        budget.ReleaseIndices(reserved);
    }

    [Fact]
    public void A_fragmented_4095_byte_mini_stream_reads_through_all_64_mini_sectors()
    {
        byte[] content = Enumerable.Range(0, 4095).Select(i => (byte)(i * 29)).ToArray();
        byte[] image = new CompoundFileTestWriter().AddStream("mini", content).Build();
        int miniFat = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(60)));
        int rootStart = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(512 + 116)));
        int dataAt = (rootStart + 1) * 512;
        byte[] moved = image.AsSpan(dataAt + 64, 64).ToArray();
        image.AsSpan(dataAt + 128, 64).CopyTo(image.AsSpan(dataAt + 64, 64));
        moved.CopyTo(image, dataAt + 128);
        int miniFatAt = (miniFat + 1) * 512;
        CompoundFileTestWriter.U32(image, miniFatAt, 2);
        CompoundFileTestWriter.U32(image, miniFatAt + 2 * 4, 1);
        CompoundFileTestWriter.U32(image, miniFatAt + 4, 3);

        using var file = Open(image);
        using var stream = file.OpenStream(Assert.Single(file.RootStreams), Ct);
        Assert.Equal(content, ReadAll(stream));
        stream.Position = 60;
        byte[] crossing = new byte[135];
        stream.ReadExactly(crossing);
        Assert.Equal(content.AsSpan(60, 135).ToArray(), crossing);
    }

    [Fact]
    public void A_mini_index_outside_the_root_mini_stream_is_refused()
    {
        byte[] image = new CompoundFileTestWriter().AddStream("mini", new byte[1000]).Build();
        int rootSize = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(
            image.AsSpan(512 + 120)));
        CompoundFileTestWriter.U32(image, 512 + 128 + 116, (uint)(rootSize / 64));
        using var file = Open(image);
        Assert.Throws<InvalidDataException>(() => file.OpenStream(Assert.Single(file.RootStreams), Ct));
    }

    [Fact]
    public void Header_values_outside_the_rules_are_refused()
    {
        byte[] sound = new CompoundFileTestWriter().AddStream("sample", new byte[5000]).Build();
        foreach (Action<byte[]> mutate in new Action<byte[]>[]
        {
            bytes => CompoundFileTestWriter.U16(bytes, 26, 5),
            bytes => CompoundFileTestWriter.U16(bytes, 30, 10),
            bytes => CompoundFileTestWriter.U16(bytes, 32, 7),
            bytes => CompoundFileTestWriter.U32(bytes, 56, 8192),
            bytes => CompoundFileTestWriter.U32(bytes, 44, 2),
            bytes => CompoundFileTestWriter.U32(bytes, 44, 65_537),
            bytes => CompoundFileTestWriter.U32(bytes, 72, 1_000),
        })
        {
            byte[] bytes = (byte[])sound.Clone();
            mutate(bytes);
            Assert.Throws<InvalidDataException>(() => Open(bytes));
        }
    }

    [Fact]
    public void A_compound_file_that_is_no_installer_package_throws_NotAnInstallerPackageException()
    {
        byte[] bytes = new CompoundFileTestWriter().Build(rootClass: Guid.Empty);
        var error = Assert.Throws<NotAnInstallerPackageException>(() => Open(bytes));
        Assert.Equal("Not a Windows Installer package.", error.Message);
        bytes = new CompoundFileTestWriter().Build();
        bytes[512 + 66] = 1;
        Assert.Throws<NotAnInstallerPackageException>(() => Open(bytes));
    }

    [Fact]
    public void A_looped_directory_tree_cannot_hang_the_reader()
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("one", new byte[5000]).Build();
        CompoundFileTestWriter.U32(bytes, 512 + 128 + 72, 1);
        using var file = Open(bytes);
        Assert.Single(file.RootStreams);
    }

    [Fact]
    public void Streams_inside_storages_are_not_listed()
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("storage", []).AddStream("hidden", [1, 2, 3]).Build();
        bytes[512 + 128 + 66] = 1;
        CompoundFileTestWriter.U32(bytes, 512 + 128 + 72, 0xffff_ffff);
        CompoundFileTestWriter.U32(bytes, 512 + 128 + 76, 2);
        using var file = Open(bytes);
        Assert.Empty(file.RootStreams);
    }

    [Fact]
    public void Sector_numbers_outside_the_file_and_looping_chains_end_with_an_error()
    {
        byte[] sound = new CompoundFileTestWriter().AddStream("sample", new byte[5000]).Build();
        int fatAt = sound.Length - 512;
        byte[] directoryLoop = (byte[])sound.Clone();
        CompoundFileTestWriter.U32(directoryLoop, fatAt, 0);
        Assert.Throws<InvalidDataException>(() => Open(directoryLoop));

        byte[] difatLoop = (byte[])sound.Clone();
        CompoundFileTestWriter.U32(difatLoop, 68, 1);
        CompoundFileTestWriter.U32(difatLoop, 72, 2);
        difatLoop.AsSpan(2 * 512, 512).Fill(0xff);
        CompoundFileTestWriter.U32(difatLoop, 2 * 512 + 508, 1);
        Assert.Throws<InvalidDataException>(() => Open(difatLoop));

        byte[] mini = new CompoundFileTestWriter().AddStream("sample", new byte[1000]).Build();
        int miniFatAt = mini.Length - 512;
        CompoundFileTestWriter.U32(mini, miniFatAt + 4, 1);
        using var miniFile = Open(mini);
        Assert.Throws<InvalidDataException>(() => miniFile.OpenStream(Assert.Single(miniFile.RootStreams), Ct));
    }

    [Fact]
    public void Chain_steps_are_charged_to_the_budget()
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("sample", new byte[5000]).Build();
        var source = new PeTestBuilder.Source(bytes);
        var budget = new HostBudget(source.Length);
        using var file = CompoundFileReader.Open(source, budget, Ct);
        Assert.True(budget.TryChainSteps(HostBudget.MaxChainSteps - 20));
        Assert.Throws<IOException>(() => file.OpenStream(Assert.Single(file.RootStreams), Ct));
        Assert.True(budget.Exhausted);
    }

    [Fact]
    public void A_short_or_looping_stream_chain_is_refused()
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("sample", new byte[5000]).Build();
        using var valid = Open(bytes);
        uint start = Assert.Single(valid.RootStreams).StartSector;
        int fatAt = bytes.Length - 512;
        CompoundFileTestWriter.U32(bytes, fatAt + (int)start * 4, 0xffff_fffe);
        using var shortFile = Open(bytes);
        using (Stream shortStream = shortFile.OpenStream(Assert.Single(shortFile.RootStreams), Ct))
        {
            shortStream.Position = 512;
            Assert.Throws<InvalidDataException>(() => shortStream.ReadByte());
        }
        CompoundFileTestWriter.U32(bytes, fatAt + (int)start * 4, start);
        using var loop = Open(bytes);
        Assert.Throws<InvalidDataException>(() => loop.OpenStream(Assert.Single(loop.RootStreams), Ct));
    }

    [Fact]
    public void A_short_root_mini_stream_chain_is_refused_when_its_child_is_read()
    {
        byte[] bytes = new CompoundFileTestWriter().AddStream("child", new byte[1500]).Build();
        int fatSector = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(76)));
        int rootStart = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(512 + 116)));
        CompoundFileTestWriter.U32(bytes, (fatSector + 1) * 512 + rootStart * 4, 0xffff_fffe);
        using var file = Open(bytes);
        using var child = file.OpenStream(Assert.Single(file.RootStreams), Ct);
        child.Position = 512;
        Assert.Contains("root mini stream ends before its declared size",
            Assert.Throws<InvalidDataException>(() => child.ReadByte()).Message);
    }

    [Fact]
    public void More_than_16384_entries_and_chains_above_the_limit_are_refused()
    {
        var writer = new CompoundFileTestWriter();
        for (int i = 0; i <= CompoundFileReader.MaxEntries; i++) writer.AddStream($"s{i}", []);
        byte[] tooMany = writer.Build();
        Assert.Throws<InvalidDataException>(() => Open(tooMany));

        byte[] bytes = new CompoundFileTestWriter().AddStream("huge", new byte[4096]).Build();
        long tooLong = ((long)CompoundFileReader.MaxChainSectors + 1) * 512;
        CompoundFileTestWriter.U64(bytes, 512 + 128 + 120, (ulong)tooLong);
        var source = new LongSource(bytes, tooLong + 4096);
        using var file = CompoundFileReader.Open(source, new HostBudget(source.Length), Ct);
        Assert.Throws<InvalidDataException>(() => file.OpenStream(Assert.Single(file.RootStreams), Ct));
    }

    [Fact]
    public void A_chain_that_needs_more_than_64_FAT_sectors_reads_to_its_bytes()
    {
        const int sectors = 99 * 128;
        byte[] content = Enumerable.Range(0, sectors * 512).Select(i => (byte)(i * 43)).ToArray();
        byte[] bytes = new CompoundFileTestWriter().AddStream("large", content).Build();
        int fatAt = bytes.Length / 512 - 1 - 100;
        var order = new List<int>(sectors);
        for (int slot = 0; slot < 128; slot++)
            for (int group = 0; group <= 99; group++)
            {
                int sector = group * 128 + slot;
                if (sector is >= 1 and <= sectors) order.Add(sector);
            }
        Assert.Equal(sectors, order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            int sector = order[i];
            content.AsSpan(i * 512, 512).CopyTo(bytes.AsSpan((sector + 1) * 512, 512));
            int fatSector = sector / 128;
            int fatEntry = sector % 128;
            CompoundFileTestWriter.U32(bytes, (fatAt + fatSector + 1) * 512 + fatEntry * 4,
                i + 1 == order.Count ? 0xffff_fffe : (uint)order[i + 1]);
        }
        CompoundFileTestWriter.U32(bytes, 512 + 128 + 116, (uint)order[0]);
        var source = new CountingSource(bytes, (fatAt + 1L) * 512);
        using var file = CompoundFileReader.Open(source, new HostBudget(source.Length), Ct);
        using Stream stream = file.OpenStream(Assert.Single(file.RootStreams), Ct);
        Assert.Equal(content, ReadAll(stream));
        Assert.True(source.FirstFatReads > 1);
    }

    [Fact]
    public void Streams_in_ordinary_sectors_in_fragments_and_in_the_mini_stream_read_to_their_bytes()
    {
        byte[] b1 = CabFixtures.B1().Build();
        Assert.True(b1.Length > 4096);
        byte[] mini = MiniCabinet();
        Assert.Equal(1000, mini.Length);
        // H:cfb-v4 (B1 in 4,096-byte sectors), H:cfb-v3, H:cfb-mini and H:cfb-fragmented (B1's sectors alternate with
        // another stream's).
        foreach (var (image, name, expected) in new (byte[], string, byte[])[]
                 {
                     (new CompoundFileTestWriter().AddStream("sample.cab", b1).Build(4), "sample.cab", b1),
                     (new CompoundFileTestWriter().AddStream("sample.cab", b1).Build(3), "sample.cab", b1),
                     (new CompoundFileTestWriter().AddStream("mini.cab", mini).Build(4), "mini.cab", mini),
                     (Fragmented(b1, out _), "sample.cab", b1),
                 })
        {
            using var file = Open(image);
            CompoundStreamEntry entry = Assert.Single(file.RootStreams, item => item.RawName == name);
            using Stream stream = file.OpenStream(entry, Ct);
            Assert.True(stream.CanRead);
            Assert.True(stream.CanSeek);
            Assert.False(stream.CanWrite);
            Assert.Equal(expected.Length, stream.Length);
            Assert.Equal(expected, ReadAll(stream));
            // Seekable: every position reads the bytes there, across sector and mini-sector boundaries.
            foreach (int at in new[] { expected.Length - 1, 0, 63, 511, 4095, expected.Length / 2, 1 })
            {
                if (at >= expected.Length) continue;
                stream.Seek(at, SeekOrigin.Begin);
                int count = Math.Min(700, expected.Length - at);
                Assert.Equal(expected.AsSpan(at, count).ToArray(), ReadBytes(stream, count));
                Assert.Equal(at + count, stream.Position);
            }
            Assert.Equal(expected.Length - 10, stream.Seek(-10, SeekOrigin.End));
            Assert.Equal(expected[^10..], ReadBytes(stream, 10));
            Assert.Equal(0, stream.Read(new byte[1]));
            // Read-only: it cannot be written or resized.
            Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
            Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
        }
        // The fragmented stream really alternates with the other stream's sectors, which read to their own bytes.
        using (var file = Open(Fragmented(b1, out uint[] chain)))
        {
            Assert.All(chain.Zip(chain.Skip(1)), pair => Assert.Equal(pair.First + 2, pair.Second));
            Assert.Equal(chain[0], Assert.Single(file.RootStreams, item => item.RawName == "sample.cab").StartSector);
            var other = Assert.Single(file.RootStreams, item => item.RawName == "other");
            Assert.Equal(chain[0] + 1, other.StartSector);
            using Stream stream = file.OpenStream(other, Ct);
            Assert.Equal(Enumerable.Range(0, b1.Length).Select(i => (byte)(255 - i % 251)).ToArray(), ReadAll(stream));
        }
    }

    [Fact]
    public void A_stream_shorter_than_its_size_fails_where_its_chain_ends()
    {
        // An ordinary stream of 5,000 bytes whose chain ends after its third sector, and a mini stream of 1,000 bytes
        // whose mini chain ends after its fifth mini sector: the bytes before that point read, the next byte fails.
        byte[] content = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        byte[] ordinary = new CompoundFileTestWriter().AddStream("sample", content).Build();
        uint start;
        using (var probe = Open(ordinary)) start = probe.RootStreams.Single().StartSector;
        int fatAt = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ordinary.AsSpan(76)) + 1) * 512;
        CompoundFileTestWriter.U32(ordinary, fatAt + (int)(start + 2) * 4, 0xffff_fffe);
        Check(ordinary, content, 3 * 512);

        byte[] small = content[..1000];
        byte[] mini = new CompoundFileTestWriter().AddStream("sample", small).Build();
        int miniFatAt = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(mini.AsSpan(60)) + 1) * 512;
        uint miniStart;
        using (var probe = Open(mini)) miniStart = probe.RootStreams.Single().StartSector;
        CompoundFileTestWriter.U32(mini, miniFatAt + (int)(miniStart + 4) * 4, 0xffff_fffe);
        Check(mini, small, 5 * 64);

        static void Check(byte[] image, byte[] content, int end)
        {
            using var file = Open(image);
            var entry = Assert.Single(file.RootStreams);
            Assert.Equal(content.Length, entry.Size);
            using Stream stream = file.OpenStream(entry, Ct);
            Assert.Equal(content.Length, stream.Length);
            Assert.Equal(content[..end], ReadBytes(stream, end));
            Assert.Throws<InvalidDataException>(() => stream.ReadByte());
            stream.Position = end - 1;
            Assert.Equal(content[end - 1], stream.ReadByte());
            Assert.Throws<InvalidDataException>(() => stream.ReadByte());
            stream.Position = end;
            Assert.Throws<InvalidDataException>(() => stream.ReadByte());
            // A read that starts before the end and runs past it fails as well and leaves the position where it was.
            stream.Position = end - 10;
            Assert.Throws<InvalidDataException>(() => stream.ReadExactly(new byte[20]));
            Assert.Equal(end - 10, stream.Position);
            stream.Position = content.Length - 1;
            Assert.Throws<InvalidDataException>(() => stream.ReadByte());
        }
    }

    [Fact]
    public void Declared_sizes_are_checked_against_the_file_before_any_chain_index_is_allocated()
    {
        // Review E-03. One stream that declares 0x80000000 bytes (4,194,304 sectors of 512 bytes, the chain limit)
        // with a start sector outside the file, and one mini stream whose root entry declares a mini stream of about
        // 2 GiB with a start sector outside the file: each refusal allocates no chain. A chain sized from the declared
        // size would be 16 MiB at once.
        byte[] one = new CompoundFileTestWriter().AddStream("huge", []).Build(3);
        CompoundFileTestWriter.U32(one, 512 + 128 + 116, (uint)(one.Length / 512 + 1000));
        CompoundFileTestWriter.U32(one, 512 + 128 + 120, 0x8000_0000);
        byte[] oneMini = new CompoundFileTestWriter().AddStream("small", []).Build(3);
        CompoundFileTestWriter.U32(oneMini, 512 + 116, (uint)(oneMini.Length / 512 + 7));
        CompoundFileTestWriter.U32(oneMini, 512 + 120, 0x7fff_ffc0);
        CompoundFileTestWriter.U32(oneMini, 512 + 128 + 116, 0);
        CompoundFileTestWriter.U32(oneMini, 512 + 128 + 120, 100);
        foreach (var (label, single) in new[] { ("ordinary", one), ("mini", oneMini) })
        {
            using var file = Open(single);
            var entry = Assert.Single(file.RootStreams);
            long allocated = AllocatedWhile(() =>
                Assert.Throws<InvalidDataException>(() => file.OpenStream(entry, Ct)));
            // Measured 952 and 976 bytes (the exception); bound 1 MiB, 16 times below one chain sized from the size.
            Bounded(allocated, 1L << 20, $"one {label} refusal");
        }

        // 16,383 root streams that each declare 0x80000000 bytes with distinct start sectors outside the file: chains
        // sized from the declared sizes would allocate 16 MiB per stream, 256 GiB in all.
        var writer = new CompoundFileTestWriter();
        for (int i = 0; i < CompoundFileReader.MaxEntries - 1; i++) writer.AddStream($"s{i}", []);
        byte[] image = writer.Build(3);
        long fileSectors = image.Length / 512 - 1;
        for (int i = 0; i < CompoundFileReader.MaxEntries - 1; i++)
        {
            int entryAt = 512 + (i + 1) * 128;
            CompoundFileTestWriter.U32(image, entryAt + 116, checked((uint)(fileSectors + 1000 + i)));
            CompoundFileTestWriter.U32(image, entryAt + 120, 0x8000_0000);
        }
        var source = new PeTestBuilder.Source(image);
        var budget = new HostBudget(source.Length);
        using (var file = CompoundFileReader.Open(source, budget, Ct))
        {
            Assert.Equal(CompoundFileReader.MaxEntries - 1, file.RootStreams.Count);
            Assert.All(file.RootStreams, entry => Assert.Equal(0x8000_0000L, entry.Size));
            long allocated = AllocatedWhile(() =>
            {
                foreach (var entry in file.RootStreams)
                {
                    Assert.Throws<InvalidDataException>(() => file.OpenStream(entry, Ct));
                    Assert.Throws<InvalidDataException>(() => file.RetainStream(entry, Ct));
                }
            });
            // Measured 31.7 MB for the 32,766 refusals (about 970 bytes each: the exception and the assertion); bound
            // 64 MiB. Chains sized from the declared sizes would allocate 16 MiB per refusal, 512 GiB in all.
            Bounded(allocated, 64L << 20, "the 32,766 refusals");
            // The budget was never asked to hold an index or charged a step for them.
            Assert.False(budget.Exhausted);
            Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices));
            budget.ReleaseIndices(HostBudget.MaxRetainedIndices);
        }
        // A declared size that fits the file, with a start sector outside it: refused before an index is held.
        byte[] fits = new CompoundFileTestWriter().AddStream("sample", new byte[5000]).Build(3);
        CompoundFileTestWriter.U32(fits, 512 + 128 + 116, (uint)(fits.Length / 512 + 5));
        using (var file = Open(fits))
            Assert.Throws<InvalidDataException>(() => file.OpenStream(Assert.Single(file.RootStreams), Ct));

        // Opening the package as a host: bounded, and the listing finds nothing (CAB-H-01).
        var files = new HostOnly("streams.msi", image);
        long opening = AllocatedWhile(() =>
        {
            using var reader = EmbeddedCabinetHostReader.Open(files.Path, files, Ct);
            Assert.Equal(0, reader.CabinetCount);
            Assert.False(reader.Cut);
        });
        // Measured 16.7 MB (the 2 MiB directory read, its 16,383 entries listed and sorted); bound 64 MiB. Before the
        // fix each stream got a chain sized from its declared size: 16 MiB per stream.
        Bounded(opening, 64L << 20, "opening the package");

        // The mini variant: the root entry declares a mini stream of about 2 GiB with a start sector outside the file,
        // and 16,383 streams of 100 bytes start at distinct mini sectors. The root chain fails once and is not rebuilt
        // for each stream.
        byte[] miniImage = (byte[])image.Clone();
        CompoundFileTestWriter.U32(miniImage, 512 + 116, checked((uint)(fileSectors + 7)));
        CompoundFileTestWriter.U32(miniImage, 512 + 120, 0x7fff_ffc0);
        for (int i = 0; i < CompoundFileReader.MaxEntries - 1; i++)
        {
            int entryAt = 512 + (i + 1) * 128;
            CompoundFileTestWriter.U32(miniImage, entryAt + 116, (uint)i);
            CompoundFileTestWriter.U32(miniImage, entryAt + 120, 100);
        }
        var miniSource = new PeTestBuilder.Source(miniImage);
        var miniBudget = new HostBudget(miniSource.Length);
        using (var file = CompoundFileReader.Open(miniSource, miniBudget, Ct))
        {
            long allocated = AllocatedWhile(() =>
            {
                foreach (var entry in file.RootStreams)
                    Assert.Throws<InvalidDataException>(() => file.OpenStream(entry, Ct));
            });
            // Measured 14.4 MB for the 16,383 refusals; bound 32 MiB. A root chain sized from the declared 2 GiB and
            // rebuilt for each stream would allocate 16 MiB per refusal.
            Bounded(allocated, 32L << 20, "the 16,383 mini refusals");
            Assert.False(miniBudget.Exhausted);
            Assert.True(miniBudget.TryRetainIndices(HostBudget.MaxRetainedIndices));
            miniBudget.ReleaseIndices(HostBudget.MaxRetainedIndices);
        }
        var miniFiles = new HostOnly("mini.msi", miniImage);
        long miniOpening = AllocatedWhile(() =>
        {
            using var reader = EmbeddedCabinetHostReader.Open(miniFiles.Path, miniFiles, Ct);
            Assert.Equal(0, reader.CabinetCount);
        });
        // Measured 24.2 MB; bound 64 MiB (16 MiB per stream before the fix).
        Bounded(miniOpening, 64L << 20, "opening the mini package");

        // The MSI tables: a _StringData stream that declares 16 MiB in a file of a few sectors is refused before its
        // bytes are allocated, so the external names are unusable (null) at a small cost.
        byte[] tables = MsiTestTableWriter.Build(["one.cab"]);
        using (var original = Open(tables))
        {
            var data = original.RootStreams.Single(entry =>
                MsiCabinetIndex.DecodeStreamName(entry.RawName, out bool table) == "_StringData" && table);
            var pool = original.RootStreams.Single(entry =>
                MsiCabinetIndex.DecodeStreamName(entry.RawName, out bool table) == "_StringPool" && table);
            int index = original.RootStreams.ToList().IndexOf(data);
            CompoundFileTestWriter.U64(tables, 4096 + (index + 1) * 128 + 120,
                (ulong)(MsiCabinetIndex.MaxPoolBytes - pool.Size));
        }
        using (var file = Open(tables))
        {
            Assert.True(file.RootStreams.Max(entry => entry.Size) > tables.Length);
            long allocated = AllocatedWhile(() => Assert.Null(MsiCabinetIndex.ExternalCabinets(file, Ct)));
            // Measured 7 KB; bound 4 MiB. An array sized from the declared length would be 16 MiB.
            Bounded(allocated, 4L << 20, "reading the tables");
        }
    }

    private static void Bounded(long allocated, long bound, string what)
    {
        string measured = FormattableString.Invariant($"Allocated by {what}: {allocated:N0} bytes (bound {bound:N0}).");
        TestContext.Current.TestOutputHelper?.WriteLine(measured);
        Assert.True(allocated < bound, measured);
    }

    /// <summary>The bytes the current thread allocated while <paramref name="work"/> ran (it does not change threads).</summary>
    private static long AllocatedWhile(Action work)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        work();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>The built cabinet of <c>H:cfb-mini</c>: exactly 1,000 bytes, one stored file of letters.</summary>
    private static byte[] MiniCabinet()
    {
        byte[] probe = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([]))
            .AddFile("a.txt", 0, 0, 0).Build();
        int payload = 1000 - probe.Length;
        byte[] data = Enumerable.Range(0, payload).Select(i => (byte)('a' + i % 26)).ToArray();
        return new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(data))
            .AddFile("a.txt", 0, 0, (uint)payload).Build();
    }

    /// <summary>
    /// <c>H:cfb-fragmented</c>: a version-3 file with <paramref name="cabinet"/> as <c>sample.cab</c> and a second stream of
    /// the same length, whose sectors alternate: the cabinet in the odd places, the other stream in the even ones.
    /// </summary>
    private static byte[] Fragmented(byte[] cabinet, out uint[] chain)
    {
        byte[] other = Enumerable.Range(0, cabinet.Length).Select(i => (byte)(255 - i % 251)).ToArray();
        byte[] image = new CompoundFileTestWriter().AddStream("sample.cab", cabinet).AddStream("other", other).Build(3);
        int sectors = (cabinet.Length + 511) / 512;
        uint first = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(512 + 128 + 116));
        uint second = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(512 + 256 + 116));
        Assert.Equal(first + sectors, second);
        // The writer puts the FAT sectors one after another, so entry n of the FAT lies 4n bytes after the first.
        int fatAt = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(76)) + 1) * 512;
        byte[] original = (byte[])image.Clone();
        chain = new uint[sectors];
        for (int i = 0; i < sectors; i++)
        {
            uint mine = first + 2 * (uint)i, theirs = mine + 1;
            chain[i] = mine;
            original.AsSpan((int)(first + i + 1) * 512, 512).CopyTo(image.AsSpan((int)(mine + 1) * 512, 512));
            original.AsSpan((int)(second + i + 1) * 512, 512).CopyTo(image.AsSpan((int)(theirs + 1) * 512, 512));
            CompoundFileTestWriter.U32(image, fatAt + (int)mine * 4, i + 1 == sectors ? 0xffff_fffe : mine + 2);
            CompoundFileTestWriter.U32(image, fatAt + (int)theirs * 4, i + 1 == sectors ? 0xffff_fffe : theirs + 2);
        }
        CompoundFileTestWriter.U32(image, 512 + 256 + 116, first + 1);
        return image;
    }

    /// <summary>A directory that holds one host file.</summary>
    private sealed class HostOnly(string name, byte[] bytes) : ICabFileAccess
    {
        internal string Path => System.IO.Path.Combine("virtual", name);
        public Stream OpenRead(string path, bool followFinalLink) => followFinalLink && path == Path
            ? new MemoryStream(bytes, writable: false)
            : throw new FileNotFoundException("Not in the test directory.");
        public IReadOnlyList<string> ListNames(string directory) => [name];
        public CabLeafState ObserveLeaf(string leaf) => new(leaf, false, null, 0, null);
    }

    [Fact]
    public void Mini_streams_whose_root_chain_is_broken_walk_it_once()
    {
        // E-03 (CABE follow-up question 3): the root mini stream's chain is built once; when it fails, the later mini
        // streams fail at once instead of walking it again each: they use no further chain step.
        var writer = new CompoundFileTestWriter();
        for (int i = 0; i < 20; i++) writer.AddStream($"s{i:D2}", new byte[100]);
        byte[] bytes = writer.Build(3);
        uint rootStart = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(512 + 116));
        uint fatSector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(76));
        Assert.InRange(rootStart, 0u, 127u);
        // The root's first sector now points to itself: its chain is a cycle, which the reader refuses as damage.
        CompoundFileTestWriter.U32(bytes, (int)((fatSector + 1) * 512 + rootStart * 4), rootStart);
        var budget = new HostBudget(bytes.Length);
        using var file = CompoundFileReader.Open(new CountingSource(bytes, 0), budget, Ct);
        var streams = file.RootStreams.ToArray();
        Assert.Equal(20, streams.Length);
        long before = budget.ChainSteps;
        Assert.Throws<InvalidDataException>(() => file.OpenStream(streams[0], Ct));
        long first = budget.ChainSteps;
        Assert.True(first > before, "The first mini stream walks the root chain.");
        foreach (var entry in streams.Skip(1)) Assert.Throws<InvalidDataException>(() => file.OpenStream(entry, Ct));
        Assert.Equal(first, budget.ChainSteps);
    }

    private static CompoundFileReader Open(byte[] bytes)
    {
        var source = new PeTestBuilder.Source(bytes);
        return CompoundFileReader.Open(source, new HostBudget(source.Length), Ct);
    }
    private static byte[] ReadAll(Stream source)
    {
        using var output = new MemoryStream();
        source.CopyTo(output);
        return output.ToArray();
    }
    private static byte[] ReadBytes(Stream source, int count)
    {
        byte[] bytes = new byte[count];
        source.ReadExactly(bytes);
        return bytes;
    }

    private sealed class LongSource(byte[] start, long length) : ICabSource
    {
        public long Length => length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            buffer.Clear();
            if (offset < start.Length)
                start.AsSpan((int)offset, (int)Math.Min(buffer.Length, start.Length - offset)).CopyTo(buffer);
        }
    }

    private sealed class CountingSource(byte[] bytes, long firstFatAt) : ICabSource
    {
        public long Length => bytes.Length;
        internal int FirstFatReads { get; private set; }
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (offset == firstFatAt && buffer.Length == 512) FirstFatReads++;
            bytes.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        }
    }
}
