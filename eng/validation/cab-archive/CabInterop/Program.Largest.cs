using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

internal static partial class Program
{
    private const long LargestStoredBytes = 2_146_959_315;
    private const long LargestMszipBytes = 0x7fff_8000;
    private const int LargestMszipBlocks = 65_535;

    private static MatrixCabinet[] WriteLargest(string work, MatrixTool[] tools, CancellationToken ct)
    {
        var results = new List<MatrixCabinet>(2);
        results.Add(WriteLargestStored(work, tools, ct));
        results.Add(WriteLargestRawMszip(work, tools, ct));
        return results.ToArray();
    }

    private static MatrixCabinet WriteLargestStored(string work, MatrixTool[] tools, CancellationToken ct)
    {
        const string name = "W-18-largest-stored.cab";
        string path = Path.Combine(work, name);
        byte[] marker = CabFixtureInputs.Small.ToArray();
        using var zeros = new ZeroReadStream(LargestStoredBytes);
        string zeroSha = Convert.ToHexString(SHA256.HashData(zeros));
        var inputs = new[]
        {
            new ArchiveTransformInput(1, LargestStoredBytes, zeroSha, MatrixTimestamp,
                localOffsetMinutes: 0, dosAttributes: 0x20),
            new ArchiveTransformInput(2, marker.Length, Convert.ToHexString(SHA256.HashData(marker)),
                MatrixTimestamp, localOffsetMinutes: 0, dosAttributes: 0x20),
        };
        using (var stage = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            CabRewriteEngine.Rebuild(null, null, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), stage, [],
                [new("big.bin", ArchiveMemberType.File, 1),
                    new("marker.txt", ArchiveMemberType.File, 2)],
                inputs, id => id == 1 ? new ZeroReadStream(LargestStoredBytes) :
                    new MemoryStream(marker, writable: false), ct);
            if (stage.Length != 2_147_483_615)
                throw new InvalidDataException("W-18(a) did not produce the admitted boundary size.");
            VerifyLargestCatalog(stage, ["big.bin", "marker.txt"], [LargestStoredBytes, marker.Length],
                [zeroSha, Convert.ToHexString(SHA256.HashData(marker))], ct);
        }
        string expected = path + ".expected";
        Directory.CreateDirectory(expected);
        using (var sparse = new FileStream(Path.Combine(expected, "big.bin"), FileMode.CreateNew,
                   FileAccess.Write, FileShare.None))
            sparse.SetLength(LargestStoredBytes);
        File.WriteAllBytes(Path.Combine(expected, "marker.txt"), marker);
        return RecordLargest("W-18", path, expected, work, tools, ct);
    }

    private static MatrixCabinet WriteLargestRawMszip(string work, MatrixTool[] tools, CancellationToken ct)
    {
        const string name = "W-18-largest-raw-mszip.cab";
        string sourceFolder = Directory.CreateDirectory(Path.Combine(work, ".sources")).FullName;
        string sourcePath = Path.Combine(sourceFolder, "largest-raw-mszip.cab");
        byte[] random = CabFixtureInputs.Random(2048, 0x46434257);
        byte[] payload = LargestMszipPayload(random);
        byte[] marker = CabFixtureInputs.Small.ToArray();
        BuildLargestMszipSource(sourcePath, payload, marker);
        string path = Path.Combine(work, name);
        string bigSha;
        using (var repeated = new RepeatedFrameStream(LargestMszipBytes, random))
            bigSha = Convert.ToHexString(SHA256.HashData(repeated));
        using (var source = File.OpenRead(sourcePath))
        using (var stage = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            string revision = Convert.ToHexString(SHA256.HashData(source));
            source.Position = 0;
            CabRewriteEngine.Rebuild(source, revision,
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), stage,
                [new(ArchiveChangeKind.Rename,
                    new ArchiveMemberKey(revision, "big.bin", ArchiveMemberType.File, 0),
                    newName: "renamed-big.bin")], [], [],
                _ => throw new InvalidOperationException("W-18(b) has no added inputs."), ct);
            VerifyLargestCatalog(stage, ["renamed-big.bin", "marker.txt"],
                [LargestMszipBytes, marker.Length],
                [bigSha, Convert.ToHexString(SHA256.HashData(marker))], ct);
        }
        string expected = path + ".expected";
        Directory.CreateDirectory(expected);
        using (var sparse = new FileStream(Path.Combine(expected, "renamed-big.bin"), FileMode.CreateNew,
                   FileAccess.Write, FileShare.None))
        {
            sparse.SetLength(LargestMszipBytes);
            for (int i = 0; i < LargestMszipBlocks; i++)
            {
                ct.ThrowIfCancellationRequested();
                sparse.Position = (long)i * 32768;
                sparse.Write(random);
            }
        }
        File.WriteAllBytes(Path.Combine(expected, "marker.txt"), marker);
        return RecordLargest("W-18", path, expected, work, tools, ct);
    }

    private static MatrixCabinet RecordLargest(string id, string path, string expected, string work,
        MatrixTool[] tools, CancellationToken ct)
    {
        ObservedFile[] members = EnumerateFiles(expected);
        MatrixExtraction[] extractions = OperatingSystem.IsWindows()
            ? ExtractAvailable(id, path, expected, Path.Combine(work, ".extract"), tools, ct)
            : SkipLargestExtraction(tools, members.Length);
        return new(id, Path.GetFileName(path), new FileInfo(path).Length, FileSha256(path),
            MatrixTablesSha256(path),
            members.Select(file => new MatrixMember(file.Name, file.Bytes, file.Sha256)).ToArray(),
            extractions, ExtractionsPassed(extractions) ? "passed" : "failed");
    }

    private static void VerifyLargestCatalog(Stream stage, string[] names, long[] lengths,
        string[] hashes, CancellationToken ct)
    {
        stage.Flush();
        stage.Position = 0;
        string revision = Convert.ToHexString(SHA256.HashData(stage));
        stage.Position = 0;
        CabWriteCatalog catalog = StrictCabCatalog.Read(stage, revision, ct);
        if (catalog.Files.Count != names.Length ||
            catalog.Files.Where((file, index) => file.Name != names[index] ||
                file.Length != lengths[index] || file.Sha256 != hashes[index]).Any())
            throw new InvalidDataException("A W-18 cabinet did not retain the boundary members.");
    }

    private static byte[] LargestMszipPayload(byte[] random)
    {
        var deflate = new DeflateTestBits();
        deflate.Stored(random, final: false);
        deflate.StartFixed(final: true);
        deflate.Literal(0);
        int zeros = 32768 - random.Length - 1;
        while (zeros >= 258) { deflate.Match(258, 1); zeros -= 258; }
        if (zeros >= 3) { deflate.Match(zeros, 1); zeros = 0; }
        while (zeros-- > 0) deflate.Literal(0);
        deflate.EndFixed();
        byte[] payload = [.. "CK"u8, .. deflate.ToArray()];
        using var input = new MemoryStream(payload, 2, payload.Length - 2, writable: false);
        using var inflater = new DeflateStream(input, CompressionMode.Decompress);
        byte[] plain = new byte[32768];
        inflater.ReadExactly(plain);
        if (inflater.ReadByte() != -1 || !plain.AsSpan(0, random.Length).SequenceEqual(random) ||
            plain.AsSpan(random.Length).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The independent W-18 MSZIP block has wrong content.");
        return payload;
    }

    private static void BuildLargestMszipSource(string path, byte[] payload, byte[] marker)
    {
        byte[] firstRecord = DataRecord(payload, 32768);
        byte[] lastRecord = DataRecord(marker, marker.Length);
        const int firstStart = 36 + 16 + (16 + 8) + (16 + 11);
        long secondStart = firstStart + (long)firstRecord.Length * LargestMszipBlocks;
        long total = secondStart + lastRecord.Length;
        if (total > uint.MaxValue) throw new InvalidDataException("W-18 source exceeds CAB offsets.");
        ushort date = (ushort)(((2026 - 1980) << 9) | (1 << 5) | 15);
        ushort time = (ushort)((12 << 11) | (34 << 5) | (56 / 2));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 1 << 20);
        using var writer = new BinaryWriter(output);
        writer.Write("MSCF"u8);
        writer.Write(0u);
        writer.Write((uint)total);
        writer.Write(0u);
        writer.Write(52u);
        writer.Write(0u);
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)2);
        writer.Write((ushort)2);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((uint)firstStart);
        writer.Write((ushort)LargestMszipBlocks);
        writer.Write((ushort)1);
        writer.Write((uint)secondStart);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        Entry("big.bin"u8, (uint)LargestMszipBytes, 0);
        Entry("marker.txt"u8, (uint)marker.Length, 1);
        if (output.Position != firstStart) throw new InvalidDataException("W-18 source table length changed.");
        for (int i = 0; i < LargestMszipBlocks; i++) writer.Write(firstRecord);
        writer.Write(lastRecord);
        if (output.Position != total) throw new InvalidDataException("W-18 source physical length changed.");

        void Entry(ReadOnlySpan<byte> name, uint length, ushort folder)
        {
            writer.Write(length);
            writer.Write(0u);
            writer.Write(folder);
            writer.Write(date);
            writer.Write(time);
            writer.Write((ushort)0x20);
            writer.Write(name);
            writer.Write((byte)0);
        }
    }

    private static byte[] DataRecord(ReadOnlySpan<byte> payload, int plain)
    {
        byte[] record = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), checked((ushort)payload.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), checked((ushort)plain));
        payload.CopyTo(record.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(record,
            CabChecksum.Compute(record.AsSpan(4, 4), record.AsSpan(8)));
        return record;
    }

    private sealed class ZeroReadStream(long length) : Stream
    {
        private long position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = value is >= 0 && value <= length ?
            value : throw new ArgumentOutOfRangeException(nameof(value)); }
        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, length - position);
            buffer[..count].Clear();
            position += count;
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(position + offset),
                SeekOrigin.End => checked(length + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            return position;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RepeatedFrameStream(long length, byte[] prefix) : Stream
    {
        private long position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = value is >= 0 && value <= length ?
            value : throw new ArgumentOutOfRangeException(nameof(value)); }
        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, length - position);
            int filled = 0;
            while (filled < count)
            {
                int within = (int)(position % 32768);
                int take = Math.Min(count - filled, 32768 - within);
                Span<byte> destination = buffer.Slice(filled, take);
                destination.Clear();
                if (within < prefix.Length)
                    prefix.AsSpan(within, Math.Min(take, prefix.Length - within)).CopyTo(destination);
                filled += take;
                position += take;
            }
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(position + offset),
                SeekOrigin.End => checked(length + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            return position;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
