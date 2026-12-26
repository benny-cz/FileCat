using System.Buffers.Binary;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

/// <summary>
/// The writer's rows of TESTS.md §2.18 (WP-W4). A test-only driver plans and feeds the writer as the engine does: one
/// CAB folder per group of files, each file at the running offset of its CAB folder, its frames of 32,768 bytes as
/// stored or MSZIP blocks. A raw copy plans a cabinet's tables from its own entries and copies each record as stored.
/// The bytes are checked with <see cref="CabTestParser"/> and <see cref="CabTestBuilder.Checksum"/>, which share no code
/// with the product.
/// </summary>
public sealed partial class CabArchiveWriterTests
{
    private const ushort Date = 0x5c2f, Time = 0x6c5d;

    private sealed record DriverFile(string Name, byte[] Bytes);
    private sealed record DriverFolder(ushort TypeCompress, DriverFile[] Files);

    [Fact]
    public void A_created_cabinet_has_the_standard_layout_and_the_header_it_was_given()
    {
        // A creation's header (flags 0) and a rebuild's that keeps the reserve flag with three zero sizes.
        CabOutputHeader[] headers =
        [
            new(0, 0x6866, 0, 0, 0, 0, Hash([])),
            new(CabFormat.HasReserve, 0xfffe, 0x8001, 0, 0, 0, Hash([])),
        ];
        foreach (var given in headers)
        {
            using var stage = new MemoryStream();
            long length = Drive(stage, given, Layout());
            byte[] bytes = stage.ToArray();
            Assert.Equal(bytes.Length, length);
            var header = CabTestParser.Parse(bytes).Header;
            Assert.Equal("MSCF"u8.ToArray(), bytes[..4]);
            Assert.Equal((0u, 0u, 0u), (header.Reserved1, header.Reserved2, header.Reserved3));
            Assert.Equal(bytes.Length, header.CabinetLength);
            Assert.Equal(((byte)1, (byte)3), (header.VersionMajor, header.VersionMinor));
            Assert.Equal((given.Flags, given.SetId, given.ICabinet), (header.Flags, header.SetId, header.Index));
            Assert.Equal(((ushort)3, (ushort)7), (header.FolderCount, header.FileCount));
            AssertStandardLayout(bytes);
        }
    }

    [Fact]
    public void The_stage_is_written_once_in_order_plus_one_rewrite_of_the_header_and_CAB_folder_array()
    {
        byte[] reserve = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab"));
        // The driver's three CAB folders, and M:Reserve copied raw, whose header and CAB folder reserves lie in the
        // rewritten range.
        Func<Stream, CabArchiveWriter>[] cabinets = [stage => WriteData(stage, Header(), Layout()), stage => RawData(stage, reserve)];
        foreach (var write in cabinets)
        {
            using var stage = new RecordingStream();
            var writer = write(stage);
            var pass = stage.Writes.ToArray();
            long end = 0;
            foreach (var (offset, length) in pass)
            {
                // Each write starts where the previous one ended: ascending, and no byte written twice.
                Assert.Equal(end, offset);
                end += length;
            }
            Assert.Equal(end, stage.Length);
            Assert.Equal(end, writer.Complete());
            Assert.Equal((end, end), (stage.Position, stage.Length));

            var rewrite = stage.Writes.Skip(pass.Length).ToArray();
            long rewritten = 0;
            foreach (var (offset, length) in rewrite)
            {
                Assert.Equal(rewritten, offset);
                rewritten += length;
            }
            stage.Position = 0;
            using var bytes = new MemoryStream();
            stage.CopyTo(bytes);
            // One rewrite of [0, coffFiles): the header and the CAB folder array, each byte once.
            Assert.Equal(CabTestParser.Parse(bytes.ToArray()).Header.FilesAt, rewritten);
        }
    }

    [Fact]
    public void Every_block_it_encodes_carries_its_checksum()
    {
        // Stored frames, MSZIP frames (text, and an incompressible frame that takes the stored fallback), and a stored
        // block 04 00 04 00 whose checksum computes to 0 (B:csum-computes-zero, TESTS.md §3.2).
        DriverFolder[] folders =
        [
            new(0, [new("a.txt", CabFixtureInputs.Lines(40005))]),
            new(1, [new("t.txt", CabFixtureInputs.Lines(40000, 104)), new("r.bin", CabFixtureInputs.Random(32768, 105))]),
            new(0, [new("z.bin", [4, 0, 4, 0])]),
        ];
        using var stage = new MemoryStream();
        Drive(stage, Header(), folders);
        byte[] bytes = stage.ToArray();
        var blocks = CabTestParser.Parse(bytes).Folders.Select(folder => folder.Blocks).ToArray();
        Assert.Equal([2, 3, 1], blocks.Select(folder => folder.Length));
        foreach (var block in blocks.SelectMany(folder => folder))
        {
            Assert.Empty(block.Reserve);
            Assert.Equal(CabTestBuilder.Checksum(block.Payload, bytes.AsSpan(block.Start + 4, 4)), block.Checksum);
        }
        Assert.All(blocks[..2].SelectMany(folder => folder), block => Assert.NotEqual(0u, block.Checksum));
        // The block whose checksum computes to 0 carries that 0: it is written, not left out.
        var zero = Assert.Single(blocks[2]);
        Assert.Equal(0u, CabTestBuilder.Checksum(zero.Payload, bytes.AsSpan(zero.Start + 4, 4)));
        Assert.Equal(0u, zero.Checksum);
        // The strict catalog finds no zero field in place of another checksum (CAB-V-02); the one zero is the computed one.
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal([0, 0, 0], catalog.Witnesses.Select(witness => witness.IncorrectZeroChecksums));
        Assert.Equal([0, 0, 1], catalog.Witnesses.Select(witness => witness.BlocksWithoutChecksum));
    }

    [Fact]
    public void Stored_and_MSZIP_cabinets_pass_the_strict_catalog_and_read_back()
    {
        ushort[][] methods = [[0, 0], [1, 1], [0, 1]];
        foreach (ushort[] method in methods)
        {
            DriverFolder[] folders =
            [
                new(method[0], [new("text.txt", CabFixtureInputs.Lines(70000)), new("empty.txt", []),
                    new("small.txt", CabFixtureInputs.Small.ToArray())]),
                new(method[1], [new(@"bin\random.bin", CabFixtureInputs.Random(40000)),
                    new(@"bin\exact.bin", CabFixtureInputs.Lines(32768, 0x46434206))]),
            ];
            var inputs = folders.SelectMany(folder => folder.Files)
                .Select(file => (Path: file.Name.Replace('\\', '/'), file.Bytes)).ToArray();
            using var stage = new MemoryStream();
            Drive(stage, Header(), folders);
            byte[] bytes = stage.ToArray();

            // Admitted: the strict catalog returns, with the inputs' names, lengths and SHA-256.
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
            Assert.Equal(method, catalog.Header.Folders.Select(folder => folder.TypeCompress));
            Assert.Equal(inputs.Select(input => (input.Path, (long)input.Bytes.Length, Hash(input.Bytes))),
                catalog.Files.Select(file => (file.Name, file.Length, file.Sha256)));

            using var reader = CabReader.Open("created.cab", new CabMemoryFiles(bytes), Ct);
            Assert.Equal(inputs.Select(input => input.Path),
                reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(member => member.Path));
            for (int i = 0; i < inputs.Length; i++)
            {
                using var content = reader.Open(i, Ct);
                using var read = new MemoryStream();
                content.CopyTo(read);
                Assert.Equal(inputs[i].Bytes, read.ToArray());
            }
        }
    }

    [Fact]
    public void EndFolder_requires_the_planned_block_count()
    {
        byte[] plain = CabFixtureInputs.Lines(32773);
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(0, -1, 2)],
            [new(32773, 0, 0, Date, Time, CabFormat.Archive, "f.txt"u8.ToArray())], null, Ct);
        writer.WriteTables();
        writer.BeginFolder(0);
        writer.WriteBlock(plain.AsSpan(0, CabFormat.FrameBytes), CabFormat.FrameBytes);
        // One block fewer than the two planned.
        Assert.Throws<InvalidOperationException>(() => writer.EndFolder());
        writer.WriteBlock(plain.AsSpan(CabFormat.FrameBytes), 5);
        // One block more: the writer refuses it as it comes, encoded or raw, so EndFolder never meets more than the
        // plan, and nothing of it reaches the stage.
        long length = stage.Length;
        Assert.Throws<InvalidOperationException>(() => writer.WriteBlock(plain.AsSpan(0, 1), 1));
        Assert.Throws<InvalidOperationException>(() => writer.WriteRawRecord(StoredRecord(plain[..1])));
        Assert.Equal(length, stage.Length);
        writer.EndFolder();
        long total = writer.Complete();
        Assert.Equal(stage.Length, total);
        Assert.Equal(2, Assert.Single(CabTestParser.Parse(stage.ToArray()).Folders).Blocks.Length);

        // A CAB folder planned without blocks (its file is empty): one block more is refused the same way.
        using var empty = new MemoryStream();
        var none = new CabArchiveWriter(empty, Header(), [new(0, -1, 0)],
            [new(0, 0, 0, Date, Time, CabFormat.Archive, "e.txt"u8.ToArray())], null, Ct);
        none.WriteTables();
        none.BeginFolder(0);
        length = empty.Length;
        Assert.Throws<InvalidOperationException>(() => none.WriteBlock(plain.AsSpan(0, 1), 1));
        Assert.Throws<InvalidOperationException>(() => none.WriteRawRecord(StoredRecord(plain[..1])));
        Assert.Equal(length, empty.Length);
        none.EndFolder();
        total = none.Complete();
        Assert.Equal(empty.Length, total);
    }

    [Fact]
    public void Complete_refuses_a_length_above_the_maximum()
    {
        // One byte above C-CAB-MAX, and a length above 4 GiB whose low 32 bits would read as a small cabinet.
        long[] lengths = [(long)CabFormat.MaxCabinetBytes + 1, (1L << 32) + 200];
        foreach (long length in lengths)
        {
            using var stage = new GrowingStream();
            var writer = WriteData(stage, Header(), Layout());
            byte[] firstPass = stage.ToArray();
            stage.Grow(length - firstPass.Length);
            Assert.Equal(length, stage.Position);
            var error = Assert.Throws<ArchiveWriteException>(() => writer.Complete());
            Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
            // Refused before the rewrite: the header still has the first pass's cbCabinet of 0.
            Assert.Equal(firstPass, stage.ToArray());
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(firstPass.AsSpan(8)));
        }

        // At the maximum itself the cabinet is completed, with cbCabinet 0x7FFFFFFF.
        using (var stage = new GrowingStream())
        {
            var writer = WriteData(stage, Header(), Layout());
            stage.Grow(CabFormat.MaxCabinetBytes - stage.Length);
            Assert.Equal(CabFormat.MaxCabinetBytes, writer.Complete());
            Assert.Equal(CabFormat.MaxCabinetBytes, stage.Position);
            Assert.Equal(0x7fff_ffffu, BinaryPrimitives.ReadUInt32LittleEndian(stage.ToArray().AsSpan(8)));
        }
    }

    [Fact]
    public void Raw_records_are_copied_with_their_reserves_and_WriteBlock_needs_no_data_reserve()
    {
        byte[] reserve = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab"));
        var source = CabTestParser.Parse(reserve).Header;
        Assert.Equal((CabFormat.HasReserve, 40, (byte)3, (byte)5),
            (source.Flags, source.HeaderReserve.Length, source.FolderReserve, source.DataReserve));
        // The first frame of M:Reserve's first CAB folder (text.txt, input I1) as a valid MSZIP block.
        byte[] frame = CabFixtureInputs.Lines(CabFormat.FrameBytes);
        byte[] payload = new byte[CabMszipEncoder.MaxBlock];
        int size = CabMszipEncoder.EncodeFrame(frame, 2, payload);

        // M:Reserve as committed, whose reserve bytes are all zero, and with every reserve byte set.
        foreach (byte[] cabinet in new[] { reserve, WithMarkedReserves(reserve) })
        {
            using var stage = new MemoryStream();
            CopyRaw(stage, cabinet, (writer, folder) =>
            {
                if (folder != 0) return;
                // cbCFData is 5: an encoded block cannot carry the data reserve, and nothing of it is written.
                long length = stage.Length;
                Assert.Throws<InvalidOperationException>(() => writer.WriteBlock(payload.AsSpan(0, size), frame.Length));
                Assert.Equal(length, stage.Length);
            });
            // Each record, its checksum, sizes, five reserve bytes and payload, as given; so the cabinet as a whole.
            Assert.Equal(cabinet, stage.ToArray());
        }

        // The same block is written when the header has no data reserve: an 8-byte record header, then the payload.
        var pinned = CabHeader.Read(new CabTestSource(reserve), 0, reserve.Length, Ct);
        var parsed = CabTestParser.Parse(reserve);
        using var control = new MemoryStream();
        var noDataReserve = new CabArchiveWriter(control,
            new(CabFormat.HasReserve, pinned.SetId, pinned.ICabinet, 40, 3, 0, Hash(pinned.HeaderReserve.ToArray())),
            parsed.Folders.Select((folder, index) => new CabOutputFolderEntry(folder.Method, index, folder.Blocks.Length)).ToArray(),
            Entries(parsed), pinned, Ct);
        noDataReserve.WriteTables();
        noDataReserve.BeginFolder(0);
        long start = control.Length;
        noDataReserve.WriteBlock(payload.AsSpan(0, size), frame.Length);
        byte[] written = control.ToArray()[(int)start..];
        Assert.Equal(8 + size, written.Length);
        Assert.Equal((ushort)size, BinaryPrimitives.ReadUInt16LittleEndian(written.AsSpan(4)));
        Assert.Equal((ushort)frame.Length, BinaryPrimitives.ReadUInt16LittleEndian(written.AsSpan(6)));
        Assert.Equal(payload[..size], written[8..]);
    }

    [Fact]
    public void A_header_reserve_and_its_flag_are_written_as_given()
    {
        DriverFolder[] folders = [new(0, [new("a.txt", CabFixtureInputs.Lines(40000)), new("b.txt", "bravo"u8.ToArray())])];

        // Flag 0x0004 with the sizes (40, 0, 0) and the 40 bytes of the source's header reserve.
        byte[] reserve = CabFixtures.PlanHeaderReserve;
        byte[] source = CabFixtures.PlanReserveHeader().Build();
        var pinned = CabHeader.Read(new CabTestSource(source), 0, source.Length, Ct);
        Assert.Equal(reserve, pinned.HeaderReserve.ToArray());
        using (var stage = new MemoryStream())
        {
            Drive(stage, new(CabFormat.HasReserve, 0x0a02, 3, 40, 0, 0, Hash(reserve)), folders, pinned);
            byte[] bytes = stage.ToArray();
            Assert.Equal(CabFormat.HasReserve, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(30)));
            Assert.Equal(new byte[] { 40, 0, 0, 0 }, bytes[36..40]);
            Assert.Equal(reserve, bytes[40..80]);
            // The CAB folder array follows the reserve: coffFiles is 80 + 8.
            Assert.Equal(88u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
            AssertStandardLayout(bytes);
            var header = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct).Header;
            Assert.Equal((CabFormat.HasReserve, (ushort)40, (byte)0, (byte)0, 80L),
                (header.Flags, header.CbCFHeader, header.CbCFFolder, header.CbCFData, header.HeaderEnd));
            Assert.Equal(reserve, header.HeaderReserve.ToArray());
        }

        // The flag with three zero sizes keeps the flag and the four size bytes.
        using (var stage = new MemoryStream())
        {
            Drive(stage, new(CabFormat.HasReserve, 0x0a02, 3, 0, 0, 0, Hash([])), folders);
            byte[] bytes = stage.ToArray();
            Assert.Equal(CabFormat.HasReserve, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(30)));
            Assert.Equal(new byte[4], bytes[36..40]);
            Assert.Equal(48u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
            AssertStandardLayout(bytes);
            var header = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct).Header;
            Assert.Equal((CabFormat.HasReserve, (ushort)0, (byte)0, (byte)0, 40L),
                (header.Flags, header.CbCFHeader, header.CbCFFolder, header.CbCFData, header.HeaderEnd));
        }
    }

    [Fact]
    public void All_empty_files_give_one_CAB_folder_without_data_and_no_files_give_36_bytes()
    {
        // Three empty files: the one CAB folder FileCat creates for them (plan §4.6 rule 7) has typeCompress 0.
        using (var stage = new MemoryStream())
        {
            long length = Drive(stage, Header(), [new(0, [new("a.txt", []), new("b.txt", []), new(@"d\c.txt", [])])]);
            byte[] bytes = stage.ToArray();
            Assert.Equal(bytes.Length, length);
            var cabinet = CabTestParser.Parse(bytes);
            var folder = Assert.Single(cabinet.Folders);
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cabinet.Header.HeaderEnd + 4)));
            Assert.Empty(folder.Blocks);
            Assert.Equal(0, folder.Method);
            Assert.Equal(cabinet.Header.CabinetLength, folder.Start);
            Assert.Equal(bytes.Length, cabinet.Header.CabinetLength);
            Assert.All(cabinet.Entries, entry => Assert.Equal((0u, 0u, (ushort)0), (entry.Length, entry.Offset, entry.Folder)));
            AssertStandardLayout(bytes);
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
            Assert.Equal(["a.txt", "b.txt", "d/c.txt"], catalog.Files.Select(file => file.Name));
            Assert.Equal(0, Assert.Single(catalog.Witnesses).RunBytes);
            using var reader = CabReader.Open("empty.cab", new CabMemoryFiles(bytes), Ct);
            Assert.Equal(3, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            for (int i = 0; i < 3; i++)
            {
                using var content = reader.Open(i, Ct);
                Assert.Equal(-1, content.ReadByte());
            }
        }

        // No file: the 36-byte header alone, with coffFiles and cbCabinet 36 and no CAB folder.
        using (var stage = new MemoryStream())
        {
            Assert.Equal(CabFormat.HeaderBytes, Drive(stage, Header(), []));
            byte[] bytes = stage.ToArray();
            Assert.Equal(36, bytes.Length);
            Assert.Equal((36u, 36u), (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16))));
            Assert.Equal(((ushort)0, (ushort)0), (BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26)),
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28))));
            AssertStandardLayout(bytes);
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
            Assert.Empty(catalog.Files);
            Assert.Empty(catalog.Header.Folders);
        }
    }

    [Fact]
    public void A_raw_CAB_folder_without_data_takes_the_offset_of_the_next_CAB_folder()
    {
        // M:EmptyFolder (EX2-3): its second CAB folder holds two empty files and no record.
        byte[] makecab = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.EmptyFolder.cab"));
        // Built with a CAB folder reserve of two set bytes, so that each CAB folder, also one without data, is copied
        // from its source CAB folder: CAB folders 1 and 2 have no record, then CAB folder 3 has data, and the last one,
        // CAB folder 4, has none.
        byte[] built = new CabTestBuilder().Reserve(0, 2, 0)
            .AddFolder(0, Block.Stored(CabFixtureInputs.Lines(100)))
            .AddFolder(0)
            .AddFolder(1)
            .AddFolder(1, Block.Mszip(CabFixtureInputs.Lines(5000, 106)))
            .AddFolder(1)
            .AddFile("a.txt", 0, 0, 100).AddFile("e1.txt", 1, 0, 0).AddFile("e2.txt", 2, 0, 0)
            .AddFile("b.txt", 3, 0, 5000).AddFile("e3.txt", 4, 0, 0).Build();
        for (int i = 0; i < 5; i++)
        {
            built[40 + i * 10 + 8] = (byte)(0xf0 + i);
            built[40 + i * 10 + 9] = (byte)(0x0f + i);
        }

        foreach (byte[] source in new[] { makecab, built })
        {
            using var stage = new MemoryStream();
            CopyRaw(stage, source);
            byte[] bytes = stage.ToArray();
            Assert.Equal(source, bytes);
            AssertStandardLayout(bytes);
        }
        var original = CabTestParser.Parse(makecab).Folders;
        Assert.Equal((0, original[2].Start), (original[1].Blocks.Length, original[1].Start));
        var folders = CabTestParser.Parse(built).Folders;
        Assert.Equal([0, 0, 0], new[] { folders[1], folders[2], folders[4] }.Select(folder => folder.Blocks.Length));
        Assert.Equal((folders[3].Start, folders[3].Start, built.Length), (folders[1].Start, folders[2].Start, folders[4].Start));
        Assert.Equal(new byte[] { 0xf1, 0x10 }, folders[1].Reserve);
        Assert.Equal(new byte[] { 0xf4, 0x13 }, folders[4].Reserve);
    }

    /// <summary>The five rules of FORMAT.md A.1, read from the bytes with the test parser.</summary>
    private static void AssertStandardLayout(byte[] bytes)
    {
        var cabinet = CabTestParser.Parse(bytes);
        var header = cabinet.Header;
        // 1. The CFFOLDER array starts at the end of CFHEADER: 36 bytes, plus the four size bytes and the header reserve
        //    when flag 0x0004 is set (FileCat writes no names of neighbouring cabinets).
        int headerEnd = CabFormat.HeaderBytes + ((header.Flags & CabFormat.HasReserve) != 0 ? 4 + header.HeaderReserve.Length : 0);
        Assert.Equal(headerEnd, header.HeaderEnd);
        // 2. coffFiles equals the end of the CFFOLDER array.
        Assert.Equal(headerEnd + header.FolderCount * (CabFormat.FolderEntryBytes + header.FolderReserve), header.FilesAt);
        // 3. The first CAB folder's records start at the end of the last CFFILE entry.
        int position = cabinet.Entries.Length == 0 ? header.FilesAt
            : cabinet.Entries[^1].Start + CabFormat.FileEntryBytes + cabinet.Entries[^1].Name.Length + 1;
        // 4. Each later CAB folder's records start where the previous CAB folder's last record ends; a CAB folder without
        //    a record takes the offset where the next record starts, or cbCabinet.
        foreach (var folder in cabinet.Folders.Where(folder => folder.Blocks.Length != 0))
        {
            Assert.Equal(position, folder.Start);
            position = folder.Blocks[^1].Start + folder.Blocks[^1].TotalBytes;
        }
        for (int i = 0; i < cabinet.Folders.Length; i++)
        {
            if (cabinet.Folders[i].Blocks.Length != 0) continue;
            var next = cabinet.Folders.Skip(i + 1).FirstOrDefault(folder => folder.Blocks.Length != 0);
            Assert.Equal(next?.Start ?? header.CabinetLength, cabinet.Folders[i].Start);
        }
        // 5. The last record ends at cbCabinet, which is the length of the file.
        Assert.Equal(header.CabinetLength, position);
        Assert.Equal(bytes.Length, header.CabinetLength);
    }

    // Three CAB folders: stored (a frame, then a short one), MSZIP (a text frame, an incompressible frame that takes the
    // stored fallback, a short last frame), stored again (a small file and an empty one).
    private static DriverFolder[] Layout() =>
    [
        new(0, [new("a.txt", CabFixtureInputs.Lines(40000)), new("b.txt", "bravo"u8.ToArray())]),
        new(1, [new(@"m\text.txt", CabFixtureInputs.Lines(CabFormat.FrameBytes, 101)),
            new(@"m\random.bin", CabFixtureInputs.Random(CabFormat.FrameBytes, 102)),
            new(@"m\tail.txt", CabFixtureInputs.Lines(1000, 103))]),
        new(0, [new("small.txt", CabFixtureInputs.Small.ToArray()), new("empty.txt", [])]),
    ];

    private static long Drive(Stream stage, CabOutputHeader header, IReadOnlyList<DriverFolder> folders, CabHeader? pinned = null) =>
        WriteData(stage, header, folders, pinned).Complete();

    /// <summary>The driver up to <see cref="CabArchiveWriter.Complete"/>: the tables, then every CAB folder's blocks.</summary>
    private static CabArchiveWriter WriteData(Stream stage, CabOutputHeader header, IReadOnlyList<DriverFolder> folders,
        CabHeader? pinned = null)
    {
        var planned = new CabOutputFolderEntry[folders.Count];
        var entries = new List<CabOutputEntry>();
        for (int i = 0; i < folders.Count; i++)
        {
            long offset = 0;
            foreach (var file in folders[i].Files)
            {
                entries.Add(new((uint)file.Bytes.Length, (uint)offset, (ushort)i, Date, Time, CabFormat.Archive,
                    Encoding.ASCII.GetBytes(file.Name)));
                offset += file.Bytes.Length;
            }
            planned[i] = new(folders[i].TypeCompress, -1, (int)((offset + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes));
        }
        var writer = new CabArchiveWriter(stage, header, planned, entries, pinned, Ct);
        writer.WriteTables();
        byte[] payload = new byte[CabMszipEncoder.MaxBlock];
        for (int i = 0; i < folders.Count; i++)
        {
            writer.BeginFolder(i);
            byte[] plain = [.. folders[i].Files.SelectMany(file => file.Bytes)];
            foreach (byte[] frame in plain.Chunk(CabFormat.FrameBytes))
            {
                if (CabFormat.Method(folders[i].TypeCompress) == 1)
                    writer.WriteBlock(payload.AsSpan(0, CabMszipEncoder.EncodeFrame(frame, 2, payload)), frame.Length);
                else writer.WriteBlock(frame, frame.Length);
            }
            writer.EndFolder();
        }
        return writer;
    }

    private static long CopyRaw(Stream stage, byte[] source, Action<CabArchiveWriter, int>? beforeRecords = null) =>
        RawData(stage, source, beforeRecords).Complete();

    /// <summary>
    /// A raw copy of a cabinet in the standard layout up to <see cref="CabArchiveWriter.Complete"/>: its header fields,
    /// reserves and entries as planned output, the source's header pinned, and each CAB folder's records as stored.
    /// </summary>
    private static CabArchiveWriter RawData(Stream stage, byte[] source, Action<CabArchiveWriter, int>? beforeRecords = null)
    {
        var parsed = CabTestParser.Parse(source);
        var pinned = CabHeader.Read(new CabTestSource(source), 0, source.Length, Ct);
        var writer = new CabArchiveWriter(stage,
            new(pinned.Flags, pinned.SetId, pinned.ICabinet, pinned.CbCFHeader, pinned.CbCFFolder, pinned.CbCFData,
                Hash(pinned.HeaderReserve.ToArray())),
            parsed.Folders.Select((folder, index) =>
                new CabOutputFolderEntry(folder.Method, pinned.CbCFFolder == 0 ? -1 : index, folder.Blocks.Length)).ToArray(),
            Entries(parsed), pinned, Ct);
        writer.WriteTables();
        for (int i = 0; i < parsed.Folders.Length; i++)
        {
            writer.BeginFolder(i);
            beforeRecords?.Invoke(writer, i);
            foreach (var block in parsed.Folders[i].Blocks)
                writer.WriteRawRecord(source.AsSpan(block.Start, block.TotalBytes));
            writer.EndFolder();
        }
        return writer;
    }

    private static CabOutputEntry[] Entries(CabTestParser.Cabinet cabinet) => cabinet.Entries
        .Select(entry => new CabOutputEntry(entry.Length, entry.Offset, entry.Folder, entry.Date, entry.Time, entry.Attributes, entry.Name))
        .ToArray();

    /// <summary>
    /// M:Reserve with every reserve byte set to a value of its own: the header reserve, each CAB folder's and each data
    /// block's. The block checksums, whose second pass covers the data reserve (FORMAT.md A.7), are computed again with
    /// the builder's routine, so the cabinet stays sound.
    /// </summary>
    private static byte[] WithMarkedReserves(byte[] cabinet)
    {
        byte[] bytes = (byte[])cabinet.Clone();
        var parsed = CabTestParser.Parse(bytes);
        var header = parsed.Header;
        int reserveAt = CabFormat.HeaderBytes + 4;
        for (int i = 0; i < header.HeaderReserve.Length; i++) bytes[reserveAt + i] = (byte)(0xa0 + i);
        int folderBytes = CabFormat.FolderEntryBytes + header.FolderReserve;
        for (int i = 0; i < parsed.Folders.Length; i++)
            for (int j = 0; j < header.FolderReserve; j++)
                bytes[header.HeaderEnd + i * folderBytes + CabFormat.FolderEntryBytes + j] = (byte)(0xc0 + i * 16 + j);
        int number = 0;
        foreach (var block in parsed.Folders.SelectMany(folder => folder.Blocks))
        {
            number++;
            for (int j = 0; j < block.Reserve.Length; j++) bytes[block.Start + CabFormat.DataHeaderBytes + j] = (byte)(number * 8 + j + 1);
            uint checksum = CabTestBuilder.Checksum(block.Payload, bytes.AsSpan(block.Start + 4, 4 + block.Reserve.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(block.Start), checksum);
        }
        var marked = CabTestParser.Parse(bytes);
        Assert.DoesNotContain((byte)0, marked.Header.HeaderReserve);
        Assert.All(marked.Folders, folder => Assert.DoesNotContain((byte)0, folder.Reserve));
        Assert.All(marked.Folders.SelectMany(folder => folder.Blocks), block => Assert.DoesNotContain((byte)0, block.Reserve));
        return bytes;
    }

    /// <summary>A complete stored CFDATA record without a reserve.</summary>
    private static byte[] StoredRecord(byte[] payload)
    {
        byte[] record = new byte[CabFormat.DataHeaderBytes + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), (ushort)payload.Length);
        payload.CopyTo(record, CabFormat.DataHeaderBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(record, CabTestBuilder.Checksum(payload, record.AsSpan(4, 4)));
        return record;
    }

    /// <summary>
    /// A stage that, after <see cref="Grow"/>, reports that many bytes more after its last written byte, as if they had
    /// been written there: a cabinet can pass C-CAB-MAX without 2 GiB of data. Positions before the gap reach the bytes
    /// written; a position after it maps back by its size.
    /// </summary>
    private sealed class GrowingStream : MemoryStream
    {
        private long gapAt = long.MaxValue, gap;

        internal void Grow(long bytes)
        {
            gapAt = base.Length;
            gap = bytes;
            base.Position = gapAt;
        }

        public override long Length => base.Length + gap;

        public override long Position
        {
            get => base.Position >= gapAt ? base.Position + gap : base.Position;
            set => base.Position = value >= gapAt + gap ? value - gap
                : value < gapAt ? value : throw new IOException("The position lies inside the reported gap.");
        }
    }
}
