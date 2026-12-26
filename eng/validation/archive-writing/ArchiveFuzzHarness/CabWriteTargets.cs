using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

/// <summary>Bounded, independent round-trip oracles for the production CAB encoders.</summary>
internal static class CabWriteTargets
{
    internal static readonly string[] Names = ["cab-strict-catalog", "cab-lzx-roundtrip", "cab-mszip-roundtrip", "cab-writer", "cab-plan-assessment"];
    // The harness asks for Names before selecting a target. Constructing the
    // encoder there makes even unrelated targets pay its full memory cost.
    private static readonly Lazy<CabLzxEncoder> SharedLzx = new(() => new CabLzxEncoder());

    internal static bool Exercise(string target, ReadOnlySpan<byte> input) => target switch
    {
        "cab-strict-catalog" => StrictCatalog(input),
        "cab-lzx-roundtrip" => Lzx(input),
        "cab-mszip-roundtrip" => Mszip(input),
        "cab-writer" => CabWriterTarget.Exercise(input),
        "cab-plan-assessment" => CabPlanAssessmentTarget.Exercise(input),
        _ => throw new ArgumentException("Unknown CAB write fuzz target.", nameof(target)),
    };

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds(string target)
    {
        if (target == "cab-writer")
        {
            foreach (var seed in CabWriterTarget.Seeds()) yield return seed;
            yield break;
        }
        if (target == "cab-plan-assessment")
        {
            foreach (var seed in CabPlanAssessmentTarget.Seeds()) yield return seed;
            yield break;
        }
        if (target == "cab-strict-catalog")
        {
            foreach (var (name, bytes) in CabReadTargets.Seeds("cab-reader"))
                if (bytes.Length <= 1048576) yield return (name, bytes);
            foreach (var (name, bytes) in CabReadTargets.Seeds("cab-inspector"))
                if (name == "signed.bin" && bytes.Length <= 1048576) yield return (name, bytes);
            yield return ("b0.bin", CabFixtures.B0().Build());
            yield return ("b1.bin", CabFixtures.B1().Build());
            yield return ("table-cut.bin", CabFixtures.TableCut());
            yield return ("set-member.bin", CabFixtures.B0().Set(13, 0, null, "", "next.cab", "disk").Build());
            yield return ("unknown-flags.bin", CabFixtures.B0().Field("flags", 8).Build());
            yield return ("reserved-field.bin", CabFixtures.B0().Field("reserved1", 1).Build());
            yield return ("trailing.bin", CabFixtures.B0().Trailing([0x20]).Build());
            var tooMany = new CabTestBuilder();
            for (int i = 0; i < 1025; i++) tooMany.AddFolder(0);
            yield return ("too-many-folders.bin", tooMany.Build());
            yield return ("unknown-method.bin", CabFixtures.B0().Field("typeCompress[0]", 4).Build());
            yield return ("unknown-bits.bin", CabFixtures.B0().Field("typeCompress[0]", 0x4000).Build());
            yield return ("quantum.bin", CabFixtures.B0().Field("typeCompress[0]", 0x0a72).Build());
            yield return ("layout.bin", CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeBlocks, [1]).Build());
            yield return ("missing-folder.bin", CabFixtures.B0().AddFile("missing-folder", 1, 0, 0).Build());
            yield return ("unknown-attributes.bin", CabFixtures.B0().AddFile("x", 0, 40005, 0, 0x0120).Build());
            yield return ("invalid-utf8.bin", CabFixtures.BadUtf8());
            yield return ("unsafe-name.bin", CabFixtures.B0().AddFile("../x", 0, 40005, 0).Build());
            yield return ("name-clash.bin", CabFixtures.B0().AddFile("a.txt/child", 0, 40005, 0).Build());
            yield return ("overlap.bin", CabFixtures.B0().AddFile("overlap", 0, 40003, 3).Build());
            yield return ("unowned.bin", CabFixtures.B0().AddFile("gap", 0, 40006, 3).Build());
            yield return ("bad-checksum.bin", CabFixtures.BadChecksum2());
            yield return ("oversized-block.bin", CabFixtures.Oversized(1));
            yield return ("unused-block.bin", CabFixtures.MszipTrailing());
            byte[] broken = CabFixtures.Signed(); broken[44] ^= 1;
            yield return ("broken-signature.bin", broken);
            byte[] extra = CabFixtures.Signed(); extra[52] = 1;
            yield return ("signed-extra.bin", extra);
            yield break;
        }
        if (target == "cab-lzx-roundtrip")
        {
            var random = new Random(1974);
            byte[] code = new byte[4096], lines = new byte[4096], noise = new byte[4096];
            const string line = "public static int Read(byte[] data) { return data.Length; }\n";
            for (int i = 0; i < code.Length; i++)
            {
                code[i] = (byte)((i * 17 + (i >> 5)) & 255);
                lines[i] = (byte)line[i % line.Length];
            }
            random.NextBytes(noise);
            var patterns = new[] { ("lines", lines), ("code", code), ("random", noise) };
            foreach (byte window in new byte[] { 15, 18, 21 })
                foreach (byte level in new byte[] { 2, 3 })
                    foreach (byte parser in new byte[] { 0, 1, 2 })
                        foreach (byte shape in new byte[] { 0, 1, 2, 3, 4, 5 })
                        {
                            var pattern = patterns[(window + level + parser + shape) % patterns.Length];
                            yield return ($"{pattern.Item1}-w{window}-l{level}-p{parser}-s{shape}.bin",
                                [(byte)(window - 15), (byte)(level - 2), parser, shape, .. pattern.Item2]);
                        }
            yield break;
        }
        if (target == "cab-mszip-roundtrip")
        {
            foreach (byte level in new byte[] { 1, 2, 3 })
                foreach (byte shape in new byte[] { 0, 1, 2, 3, 4 })
                    yield return ($"level{level}-shape{shape}.bin",
                        [(byte)(level - 1), shape, .. "bounded-mszip-frame-data"u8]);
            yield break;
        }
        throw new ArgumentException("Unknown CAB write fuzz target.", nameof(target));
    }

    private static bool StrictCatalog(ReadOnlySpan<byte> input)
    {
        if (input.Length is < 36 or > 1048576) return false;
        byte[] bytes = input.ToArray();
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        var source = new SpanSource(bytes);
        CabFinding? finding = null;
        bool damagedTable = false;
        try
        {
            CabHeader header = CabHeader.Read(source, 0, bytes.Length, CancellationToken.None);
            damagedTable = header.FileTableDamage is not null;
            if (!damagedTable)
            {
                finding = CabRules.ClassifyHeader(header, bytes.Length);
                if (finding is null)
                    finding = CabRules.ClassifyBlocks(source, header, CancellationToken.None, out _);
            }
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        { damagedTable = true; }

        CabWriteCatalog catalog;
        try { catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, CancellationToken.None); }
        catch (ArchiveWriteException error)
        {
            ArchiveWriteReason expected = damagedTable ? ArchiveWriteReason.InvalidArchive :
                finding is { } rule ? CabRules.WireReason(rule.Rule) : error.Reason;
            if (error.Reason != expected || finding is null && !damagedTable &&
                error.Reason is not (ArchiveWriteReason.InvalidArchive or ArchiveWriteReason.UnsupportedFeature or
                    ArchiveWriteReason.BudgetExceeded))
                throw new InvalidOperationException("Strict CAB admission disagreed with the CAB rules.", error);
            if (finding is { } issue) Stats.MarkReach("refusal-" + issue.Rule);
            else if (damagedTable) Stats.MarkReach("refusal-InvalidHeader");
            else if (error.Message == CabRules.Text(CabRefusal.UnusedBlockBytes))
                Stats.MarkReach("refusal-UnusedBlockBytes");
            else if (error.Reason == ArchiveWriteReason.InvalidArchive)
                Stats.MarkReach("refusal-InvalidArchive");
            return false;
        }
        if (finding is not null || damagedTable || catalog.Revision != revision || catalog.Length != bytes.Length)
            throw new InvalidOperationException("Strict CAB admission bypassed a structural refusal.");

        ArchiveWriteManifest manifest = StrictCabCatalog.Manifest(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), catalog, CancellationToken.None);
        ArchiveCabFeatures.Validate(manifest.Features, manifest.Members.Count);
        if (manifest.Features.Length != 46 + 10 * catalog.Header.Folders.Count ||
            catalog.Files.Count != manifest.Members.Count || catalog.Witnesses.Count != catalog.Header.Folders.Count)
            throw new InvalidOperationException("Strict CAB catalog counts or features changed.");
        CabTestParser.Cabinet physical;
        try { physical = CabTestParser.Parse(bytes); }
        catch (InvalidDataException error)
        { throw new InvalidOperationException("An admitted CAB failed the independent physical parser.", error); }
        if (physical.Header.CabinetLength != catalog.Header.CbCabinet ||
            physical.Entries.Length != catalog.Files.Count || physical.Folders.Length != catalog.Witnesses.Count)
            throw new InvalidOperationException("An admitted CAB disagreed with its physical tables.");
        long recordBytes = physical.Folders.Sum(folder => folder.Blocks.Sum(block => (long)block.TotalBytes));
        if (physical.Header.HeaderEnd + physical.TablesBytes + recordBytes != physical.Header.CabinetLength)
            throw new InvalidOperationException("An admitted CAB has bytes outside its tables and data records.");
        for (int i = 0; i < manifest.Members.Count; i++)
        {
            var member = manifest.Members[i];
            var entry = physical.Entries[i];
            var metadata = ArchiveCabMetadata.Decode(member.Metadata, member.Name);
            if (member.Name != catalog.Files[i].Name || member.Length != entry.Length ||
                member.Sha256 != catalog.Files[i].Sha256 || metadata.Attribs != entry.Attributes ||
                metadata.Date != entry.Date || metadata.Time != entry.Time ||
                !metadata.NameBytes.AsSpan().SequenceEqual(entry.Name))
                throw new InvalidOperationException("Strict CAB member facts changed in the manifest.");
        }
        Span<byte> identity = stackalloc byte[4];
        for (int i = 0; i < physical.Folders.Length; i++)
        {
            var folder = physical.Folders[i];
            var witness = catalog.Witnesses[i];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData("FCCABW1"u8);
            BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.Method);
            BinaryPrimitives.WriteUInt16LittleEndian(identity[2..], checked((ushort)folder.Blocks.Length));
            hash.AppendData(identity);
            hash.AppendData(folder.Reserve);
            long run = 0;
            int absent = 0, incorrectZero = 0;
            foreach (var block in folder.Blocks)
            {
                hash.AppendData(bytes.AsSpan(block.Start, block.TotalBytes));
                run += block.TotalBytes;
                if (block.Checksum != 0) continue;
                absent++;
                if (CabChecksum.Compute(bytes.AsSpan(block.Start + 4, 4 + block.Reserve.Length), block.Payload) != 0)
                    incorrectZero++;
            }
            if (witness.RunBytes != run || witness.BlocksWithoutChecksum != absent ||
                witness.IncorrectZeroChecksums != incorrectZero ||
                witness.Sha256 != Convert.ToHexString(hash.GetHashAndReset()))
                throw new InvalidOperationException("Strict CAB physical witness changed.");
        }
        if (manifest.LogicalBytes > 8 * 1048576) return true;
        using var reader = CabReader.Open("virtual/one.cab", new SingleCabFile(bytes), CancellationToken.None);
        var rows = reader.List(static _ => { }, CancellationToken.None).ToArray();
        if (rows.Length != manifest.Members.Count)
            throw new InvalidOperationException("CAB catalog and reader list different file counts.");
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Path != manifest.Members[i].Name || rows[i].Size != manifest.Members[i].Length)
                throw new InvalidOperationException("CAB catalog and reader list different members.");
            using var member = reader.Open(i, CancellationToken.None);
            if (Convert.ToHexString(SHA256.HashData(member)) != manifest.Members[i].Sha256)
                throw new InvalidOperationException("CAB catalog and reader hash different data.");
        }
        return true;
    }

    private sealed class SpanSource(byte[] bytes) : ICabSource
    {
        public long Length => bytes.Length;
        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > bytes.Length - destination.Length) throw new EndOfStreamException();
            bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);
        }
    }

    private sealed class SingleCabFile(byte[] bytes) : ICabFileAccess
    {
        public Stream OpenRead(string path, bool followFinalLink) => new MemoryStream(bytes, writable: false);
        public IReadOnlyList<string> ListNames(string directory) => ["one.cab"];
        public CabLeafState ObserveLeaf(string leaf) => new(leaf, true, leaf, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static bool Lzx(ReadOnlySpan<byte> input)
    {
        if (input.Length < 5) return false;
        int window = 15 + input[0] % 7;
        CabLzxLevel level = (CabLzxLevel)(2 + input[1] % 2);
        CabLzxParse parse = (CabLzxParse)(input[2] % 3);
        int shape = input[3] % 6;
        byte[] plain = LzxData(input[4..], shape, level == CabLzxLevel.Best ? 1 << 20 : 2 << 20);
        if (plain.Length == 0) return false;
        List<(byte[] Payload, int Plain)> Encode(CabLzxEncoder encoder)
        {
            encoder.Parse = parse;
            var blocks = new List<(byte[], int)>();
            encoder.Encode(window, level, new MemoryStream(plain, writable: false), plain.Length,
                (payload, length) => blocks.Add((payload.ToArray(), length)), CancellationToken.None);
            return blocks;
        }
        CabLzxEncoder shared = SharedLzx.Value;
        List<(byte[] Payload, int Plain)> first = Encode(shared);
        int guards = shared.FrameGuardCount;
        var fresh = new CabLzxEncoder();
        List<(byte[] Payload, int Plain)> secondEncoder = Encode(fresh);
        if (first.Count != secondEncoder.Count || guards != fresh.FrameGuardCount || guards >
            (plain.Length + CabLzxEncoder.UnitFrames * CabFormat.FrameBytes - 1) /
            (CabLzxEncoder.UnitFrames * CabFormat.FrameBytes))
            throw new InvalidOperationException("The LZX frame guard escaped its unit bound.");
        int total = 0;
        var decoder = new CabLzxDecoder(window);
        for (int i = 0; i < first.Count; i++)
        {
            var (payload, length) = first[i];
            if (payload.Length is < 1 or > CabLzxEncoder.MaxFramePayload ||
                length != Math.Min(CabFormat.FrameBytes, plain.Length - total) ||
                length != secondEncoder[i].Plain || !payload.AsSpan().SequenceEqual(secondEncoder[i].Payload))
                throw new InvalidOperationException("The LZX frame bound, framing or determinism changed.");
            if (i == 0)
            {
                var reader = new CabBitReader(payload, 0, words: true);
                if (reader.Read(1) != 1 || reader.Read(32) != CabLzxEncoder.TranslationSize)
                    throw new InvalidOperationException("The LZX stream header changed.");
            }
            byte[] actual = new byte[length];
            decoder.DecodeBlock(payload, actual);
            if (!actual.AsSpan().SequenceEqual(plain.AsSpan(total, length)))
                throw new InvalidOperationException("The LZX round trip changed data.");
            if (decoder.LastConsumed != payload.Length &&
                (i != first.Count - 1 || !decoder.PadPending || decoder.LastConsumed != payload.Length - 1))
                throw new InvalidOperationException("The LZX decoder left unexpected payload bytes.");
            total += length;
        }
        decoder.FinishFolder();
        if (total != plain.Length || guards < 0 || guards >
            (plain.Length + CabLzxEncoder.UnitFrames * CabFormat.FrameBytes - 1) /
            (CabLzxEncoder.UnitFrames * CabFormat.FrameBytes))
            throw new InvalidOperationException("The LZX frame total or guard count changed.");
        if (guards > 0) Stats.MarkReach("frame-guard");
        return true;
    }

    private static byte[] LzxData(ReadOnlySpan<byte> source, int shape, int limit)
    {
        if (source.IsEmpty) return [];
        if (shape == 0) return source[..Math.Min(source.Length, limit)].ToArray();
        int target = Math.Min(limit, Math.Max(4 * CabFormat.FrameBytes, Math.Min(limit, source.Length * 16)));
        if (shape == 5) target = 4 * CabFormat.FrameBytes;
        byte[] output = new byte[target];
        if (shape == 5)
        {
            for (int i = 0; i < CabFormat.FrameBytes; i++) output[i] = source[i % source.Length];
            for (int i = CabFormat.FrameBytes; i < output.Length; i++) output[i] = (byte)((i & 1) == 0 ? 'a' : 'b');
            return output;
        }
        for (int i = 0; i < output.Length; i++)
            output[i] = shape == 2 && (i & 8191) >= 4096 ? (byte)0 : source[i % source.Length];
        if (shape == 3)
        {
            int distance = 64 * (1 + BinaryPrimitives.ReadUInt16LittleEndian(source.Length >= 2 ? source[..2] :
                new byte[] { source[0], 0 }));
            distance = Math.Min(distance, output.Length / 2);
            output.AsSpan(0, output.Length - distance).CopyTo(output.AsSpan(distance));
        }
        if (shape == 4)
        {
            int step = 8 + source[0] % 33;
            for (int i = 0; i + 5 < output.Length; i += step)
            {
                output[i] = 0xe8;
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(i + 1), i + source[i % source.Length]);
            }
        }
        return output;
    }

    private static bool Mszip(ReadOnlySpan<byte> input)
    {
        if (input.Length < 3) return false;
        int level = 1 + input[0] % 3;
        int shape = input[1] % 5;
        byte[] plain = LzxData(input[2..], shape, 4 << 20);
        if (plain.Length == 0) return false;
        var decoder = new CabMszipDecoder();
        byte[] buffer = new byte[CabMszipEncoder.MaxBlock];
        for (int at = 0; at < plain.Length;)
        {
            int size = Math.Min(CabFormat.FrameBytes, plain.Length - at);
            int packed = CabMszipEncoder.EncodeFrame(plain.AsSpan(at, size), level, buffer);
            if (packed is < 3 or > CabMszipEncoder.MaxBlock || !buffer.AsSpan(0, packed).StartsWith("CK"u8))
                throw new InvalidOperationException("The MSZIP frame bound or signature changed.");
            byte[] runtime = new byte[size];
            using (var inflater = new DeflateStream(new MemoryStream(buffer, 2, packed - 2, writable: false),
                CompressionMode.Decompress))
            {
                inflater.ReadExactly(runtime);
                if (inflater.ReadByte() != -1) throw new InvalidOperationException("MSZIP produced extra bytes.");
            }
            byte[] actual = new byte[size];
            decoder.DecodeBlock(buffer.AsSpan(0, packed), actual);
            if (decoder.LastConsumed != packed || !actual.AsSpan().SequenceEqual(runtime) ||
                !actual.AsSpan().SequenceEqual(plain.AsSpan(at, size)))
                throw new InvalidOperationException("The MSZIP round trip changed data.");
            at += size;
        }
        return true;
    }
}
