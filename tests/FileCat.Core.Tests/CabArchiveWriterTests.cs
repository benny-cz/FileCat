using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class CabArchiveWriterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static CabOutputHeader Header(ushort set = 17, ushort index = 2) =>
        new(0, set, index, 0, 0, 0, Hash([]));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Created_stored_and_MSZIP_cabinets_have_standard_layout_and_pass_strict_catalog(bool mszip)
    {
        byte[] plain = CabFixtureInputs.Lines(40005);
        ushort method = (ushort)(mszip ? 1 : 0);
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(method, -1, 2)],
            [new(40000, 0, 0, 0x5c2f, 0x6c5d, 0x20, "a.txt"u8.ToArray()),
             new(5, 40000, 0, 0x5c2f, 0x6c5d, 0x20, "b.txt"u8.ToArray())], null, Ct);
        writer.WriteTables();
        writer.BeginFolder(0);
        foreach (byte[] frame in plain.Chunk(32768))
        {
            if (mszip)
            {
                byte[] payload = new byte[CabMszipEncoder.MaxBlock];
                int payloadSize = CabMszipEncoder.EncodeFrame(frame, 2, payload);
                writer.WriteBlock(payload.AsSpan(0, payloadSize), frame.Length);
            }
            else writer.WriteBlock(frame, frame.Length);
        }
        writer.EndFolder();
        Assert.Equal(stage.Length, writer.Complete());
        byte[] bytes = stage.ToArray();
        var source = new CabTestSource(bytes);
        var parsed = CabHeader.Read(source, 0, bytes.Length, Ct);
        Assert.Equal((uint)bytes.Length, parsed.CbCabinet);
        Assert.Equal(17, parsed.SetId); Assert.Equal(2, parsed.ICabinet);
        Assert.Equal(0, parsed.Flags);
        Assert.Equal(parsed.FolderTableEnd, parsed.CoffFiles);
        Assert.Equal(parsed.FileTableEnd, parsed.Folders[0].CoffCabStart);
        Assert.Null(CabRules.ClassifyHeader(parsed, bytes.Length));
        Assert.Null(CabRules.ClassifyBlocks(source, parsed, Ct, out _));
        foreach (var block in CabTestParser.Parse(bytes).Folders[0].Blocks)
        {
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(block.Start));
            Assert.NotEqual(0u, stored);
        }
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(Hash(plain[..40000]), catalog.Files[0].Sha256);
        Assert.Equal(Hash(plain[40000..]), catalog.Files[1].Sha256);
        using var reader = CabReader.Open("created.cab", new CabMemoryFiles(bytes), Ct);
        Assert.Equal(["a.txt", "b.txt"], reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(file => file.Path));
        using (var first = reader.Open(0, Ct))
            Assert.Equal(Hash(plain[..40000]), Convert.ToHexString(SHA256.HashData(first)));
        using (var second = reader.Open(1, Ct))
            Assert.Equal(Hash(plain[40000..]), Convert.ToHexString(SHA256.HashData(second)));
    }

    [Fact]
    public void Empty_cabinet_and_one_folder_of_empty_files_have_exact_offsets()
    {
        using var empty = new MemoryStream();
        var noFiles = new CabArchiveWriter(empty, Header(), [], [], null, Ct);
        noFiles.WriteTables(); Assert.Equal(36, noFiles.Complete());
        var zero = StrictCabCatalog.Read(new MemoryStream(empty.ToArray(), false), Hash(empty.ToArray()), Ct);
        Assert.Empty(zero.Files); Assert.Empty(zero.Header.Folders);

        using var onlyEmpty = new MemoryStream();
        var writer = new CabArchiveWriter(onlyEmpty, Header(), [new(0, -1, 0)],
            [new(0, 0, 0, 0, 0, 0x20, "empty"u8.ToArray())], null, Ct);
        writer.WriteTables(); writer.BeginFolder(0); writer.EndFolder(); writer.Complete();
        var catalog = StrictCabCatalog.Read(new MemoryStream(onlyEmpty.ToArray(), false), Hash(onlyEmpty.ToArray()), Ct);
        Assert.Equal(catalog.Header.CbCabinet, catalog.Header.Folders[0].CoffCabStart);
        Assert.Equal(0, catalog.Witnesses[0].RunBytes);
    }

    [Fact]
    public void EndFolder_requires_the_planned_count_and_plain_size()
    {
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(0, -1, 1)],
            [new(3, 0, 0, 0, 0, 0, "file"u8.ToArray())], null, Ct);
        writer.WriteTables(); writer.BeginFolder(0);
        Assert.Throws<InvalidOperationException>(() => writer.EndFolder());
        writer.WriteBlock([1, 2], 2);
        Assert.Throws<InvalidOperationException>(() => writer.EndFolder());
        Assert.Throws<InvalidOperationException>(() => writer.WriteBlock([4], 1));
    }

    [Fact]
    public void The_stage_is_written_once_in_order_plus_one_header_and_folder_rewrite()
    {
        using var stage = new RecordingStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(0, -1, 1)],
            [new(4, 0, 0, 0, 0, 0x20, "f"u8.ToArray())], null, Ct);
        writer.WriteTables(); writer.BeginFolder(0); writer.WriteBlock([1, 2, 3, 4], 4); writer.EndFolder();
        var beforeRewrite = stage.Writes.ToArray();
        long end = 0;
        foreach (var (offset, length) in beforeRewrite)
        {
            Assert.Equal(end, offset);
            end += length;
        }
        Assert.Equal(end, writer.Complete());
        Assert.Equal([(0L, CabFormat.HeaderBytes),
            ((long)CabFormat.HeaderBytes, CabFormat.FolderEntryBytes)], stage.Writes.Skip(beforeRewrite.Length));
        Assert.Equal(end, stage.Position);
    }

    [Fact]
    public void Every_encoded_block_carries_its_computed_checksum_even_when_zero()
    {
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(0, -1, 1), new(0, -1, 1)],
            [new(4, 0, 0, 0, 0, 0x20, "a"u8.ToArray()),
             new(4, 0, 1, 0, 0, 0x20, "b"u8.ToArray())], null, Ct);
        writer.WriteTables();
        writer.BeginFolder(0); writer.WriteBlock([1, 2, 3, 4], 4); writer.EndFolder();
        writer.BeginFolder(1); writer.WriteBlock([4, 0, 4, 0], 4); writer.EndFolder();
        writer.Complete();
        byte[] bytes = stage.ToArray();
        var blocks = CabTestParser.Parse(bytes).Folders.SelectMany(folder => folder.Blocks).ToArray();
        Assert.Equal(2, blocks.Length);
        Assert.NotEqual(0u, blocks[0].Checksum);
        Assert.Equal(0u, blocks[1].Checksum);
        foreach (var block in blocks)
            Assert.Equal(CabChecksum.Compute(bytes.AsSpan(block.Start + 4, 4), block.Payload), block.Checksum);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(0, catalog.Witnesses[1].IncorrectZeroChecksums);
    }

    [Fact]
    public void An_empty_folder_takes_the_offset_of_the_next_folder()
    {
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, Header(), [new(0, -1, 0), new(0, -1, 1)],
            [new(0, 0, 0, 0, 0, 0x20, "empty"u8.ToArray()),
             new(1, 0, 1, 0, 0, 0x20, "full"u8.ToArray())], null, Ct);
        writer.WriteTables(); writer.BeginFolder(0); writer.EndFolder();
        writer.BeginFolder(1); writer.WriteBlock([7], 1); writer.EndFolder(); writer.Complete();
        byte[] bytes = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(catalog.Header.Folders[1].CoffCabStart, catalog.Header.Folders[0].CoffCabStart);
        Assert.Equal(catalog.Header.FileTableEnd, catalog.Header.Folders[1].CoffCabStart);
        Assert.Equal(0, catalog.Witnesses[0].RunBytes);
    }

    [Fact]
    public void Raw_records_keep_reserves_and_an_encoded_block_requires_zero_data_reserve()
    {
        byte[] original = CabFixtures.B0().Reserve(40, 2, 5).Build();
        var parsed = CabTestParser.Parse(original);
        var sourceHeader = CabHeader.Read(new CabTestSource(original), 0, original.Length, Ct);
        var sourceCatalog = StrictCabCatalog.Read(new MemoryStream(original, false), Hash(original), Ct);
        using var stage = new MemoryStream();
        var outputHeader = new CabOutputHeader(4, sourceHeader.SetId, sourceHeader.ICabinet, 40, 2, 5,
            Hash(sourceHeader.HeaderReserve.ToArray()));
        var writer = new CabArchiveWriter(stage, outputHeader, [new(0, 0, 2)],
            parsed.Entries.Select(e => new CabOutputEntry(e.Length, e.Offset, e.Folder, e.Date, e.Time,
                e.Attributes, e.Name)).ToArray(), sourceHeader, Ct);
        writer.WriteTables(); writer.BeginFolder(0);
        Assert.Throws<InvalidOperationException>(() => writer.WriteBlock([1], 1));
        foreach (var block in parsed.Folders[0].Blocks)
            writer.WriteRawRecord(original.AsSpan(block.Start, block.TotalBytes));
        writer.EndFolder(); writer.Complete();
        byte[] result = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(result, false), Hash(result), Ct);
        Assert.Equal(sourceCatalog.Witnesses[0], catalog.Witnesses[0]);
        Assert.Equal(sourceHeader.HeaderReserve.ToArray(), catalog.Header.HeaderReserve.ToArray());
    }

    [Fact]
    public void The_reserve_flag_with_three_zero_sizes_is_kept()
    {
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, new(4, 0, 0, 0, 0, 0, Hash([])), [], [], null, Ct);
        writer.WriteTables(); Assert.Equal(40, writer.Complete());
        var parsed = CabHeader.Read(new CabTestSource(stage.ToArray()), 0, stage.Length, Ct);
        Assert.Equal(4, parsed.Flags);
        Assert.Equal(0, parsed.CbCFHeader);
        Assert.Null(CabRules.ClassifyHeader(parsed, stage.Length));
    }

    [Fact]
    public void Complete_refuses_a_cabinet_above_the_format_maximum()
    {
        using var stage = new LargePositionStream();
        var writer = new CabArchiveWriter(stage, Header(), [], [], null, Ct);
        writer.WriteTables();
        stage.Position = (long)CabFormat.MaxCabinetBytes + 1;
        Assert.Equal(ArchiveWriteReason.BudgetExceeded,
            Assert.Throws<ArchiveWriteException>(() => writer.Complete()).Reason);
    }

    private sealed class LargePositionStream : MemoryStream
    {
        private long? fake;
        public override long Position
        {
            get => fake ?? base.Position;
            set
            {
                if (value > int.MaxValue) fake = value;
                else { fake = null; base.Position = value; }
            }
        }
    }

    private sealed class RecordingStream : Stream
    {
        private readonly MemoryStream inner = new();
        internal List<(long Offset, int Length)> Writes { get; } = [];
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count)
        {
            Writes.Add((Position, count));
            inner.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Writes.Add((Position, buffer.Length));
            inner.Write(buffer);
        }
        public override void WriteByte(byte value)
        {
            Writes.Add((Position, 1));
            inner.WriteByte(value);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
