using System.Buffers.Binary;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Tests;

// Test-only CAB targets. Virtual files and sources keep every input in memory.
internal static class CabReadTargets
{
    internal static readonly string[] Names = [
        "cab-header", "cab-reader", "cab-set", "cab-mszip-decoder", "cab-lzx-decoder",
        "cab-lzx-tokens", "cab-test", "cab-inspector", "authenticode-signature"
    ];

    internal static bool Exercise(string name, ReadOnlySpan<byte> input)
    {
        try
        {
            return name switch
            {
                "cab-header" => Header(input),
                "cab-reader" => Reader(input),
                "cab-set" => Set(input),
                "cab-mszip-decoder" => Mszip(input),
                "cab-lzx-decoder" => Lzx(input),
                "cab-lzx-tokens" => Tokens(input),
                "cab-test" => Test(input),
                "cab-inspector" => Inspector(input),
                "authenticode-signature" => Signature(input),
                _ => throw new ArgumentException("Unknown CAB read target.", nameof(name))
            };
        }
        catch (Exception error) when (error is InvalidDataException or IOException or AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds(string target)
    {
        byte[] stored = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("first-second"u8.ToArray()))
            .AddFile("first.txt", 0, 0, 5).AddFile("second.txt", 0, 5, 7).Build();
        byte[] mszip = new CabTestBuilder().AddFolder(1, CabTestBuilder.Block.Mszip("first-second"u8.ToArray()))
            .AddFile("first.txt", 0, 0, 5).AddFile("second.txt", 0, 5, 7).Build();
        byte[] lzx = new CabTestBuilder().AddFolder(0x0f03, CabTestBuilder.Block.LzxRaw("first-second"u8.ToArray()))
            .AddFile("first.txt", 0, 0, 5).AddFile("second.txt", 0, 5, 7).Build();
        if (target == "cab-reader")
            yield return ("empty-outside-folder.bin", new CabTestBuilder()
                .AddFolder(0, CabTestBuilder.Block.Stored("x"u8.ToArray()))
                .AddFile("empty.txt", 0, 65536, 0).Build());
        if (target == "cab-set")
        {
            byte[][] set = CabTestBuilder.BuildSet(42,
                new("part1.cab", new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("first"u8.ToArray()))
                    .AddFile("first.txt", 0, 0, 5)),
                new("part2.cab", new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("second"u8.ToArray()))
                    .AddFile("second.txt", 0, 0, 6)));
            yield return ("set-stored.bin", SetSeed(set));
            var fragments = CabTestBuilder.Block.Split(CabTestBuilder.Block.Stored("joined-value"u8.ToArray()), 3, 5);
            byte[][] split = CabTestBuilder.BuildSet(43,
                new("part1.cab", new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("prefix"u8.ToArray()), fragments[0])
                    .AddFile("prefix", 0, 0, 6).AddFile("joined", CabFormat.ToNext, 6, 12)),
                new("part2.cab", new CabTestBuilder().AddFolder(0, fragments[1])
                    .AddFile("joined", CabFormat.Continued, 6, 12)),
                new("part3.cab", new CabTestBuilder().AddFolder(0, fragments[2])
                    .AddFile("joined", CabFormat.FromPrevious, 6, 12)));
            yield return ("set-split.bin", SetSeed(split));
            foreach (string kind in new[] { "Stored", "Mszip", "Lzx" })
            {
                var pinned = Enumerable.Range(1, 2).Select(index =>
                {
                    string name = $"FileCat.CabSet.{kind}.{index}.cab";
                    return (name, Fixture(name));
                }).ToArray();
                yield return ($"makecab-set-{kind}.bin", SetSeed(pinned));
            }
            yield break;
        }
        if (target == "cab-mszip-decoder")
        {
            byte[] payload = CabTestBuilder.Block.Mszip("first-second"u8.ToArray()).Payload;
            yield return ("mszip.bin", BlockSeed(12, payload));
            var folder = CabTestParser.Parse(Fixture("FileCat.Cab.Mszip.cab")).Folders[0];
            yield return ("makecab-mszip.bin", BlockSequence(folder.Blocks.Take(20)));
            byte[] history = Enumerable.Range(0, CabFormat.FrameBytes).Select(i => (byte)(i * 31 + 7)).ToArray();
            var first = new DeflateTestBits();
            first.Stored(history, final: true);
            var back = new DeflateTestBits();
            back.StartFixed(final: true); back.Match(258, 32768); back.EndFixed();
            yield return ("history.bin", [.. BlockSeed(history.Length, [0x43, 0x4b, .. first.ToArray()]),
                .. BlockSeed(258, [0x43, 0x4b, .. back.ToArray()])]);
            yield break;
        }
        if (target is "cab-lzx-decoder" or "cab-lzx-tokens")
        {
            if (target == "cab-lzx-decoder")
            {
                var frame = LzxTestStream.Build(15, [12], [LzxTestStream.Block.Raw("first-second"u8.ToArray())])[0];
                yield return ("lzx-raw.bin", BlockSeed(12, frame.Payload, 0));
                for (int window = 15; window <= 21; window++)
                {
                    var folder = CabTestParser.Parse(Fixture($"FileCat.Cab.Lzx{window}.cab")).Folders[0];
                    yield return ($"makecab-lzx{window}.bin", BlockSequence(folder.Blocks.Take(24), (byte)(window - 15)));
                }
            }
            if (target == "cab-lzx-tokens")
            {
                for (int scenario = 0; scenario < 6; scenario++)
                    yield return ($"grammar-{scenario}.bin", TokenGrammarSeed(scenario));
            }
            yield break;
        }
        if (target == "authenticode-signature")
        {
            byte[] signed = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("signed"u8.ToArray()))
                .AddFile("signed.txt", 0, 0, 6).Sign(CabSignedFixture.Build).Build();
            var signedSource = new CabFuzzSource(signed);
            var signedHeader = CabHeader.Read(signedSource, 0, signed.Length, CancellationToken.None);
            var signature = CabSignatureLocator.Find(signedHeader, signed.Length, out _)!;
            byte[] blob = signed.AsSpan((int)signature.Offset, signature.Length).ToArray();
            yield return ("signed-cab.bin", [1, .. signed]);
            yield return ("signed-blob.bin", [0, .. blob]);
            yield return ("signed-pe-table.bin", [2, .. PeCertificateTable(blob)]);
            yield return ("signed-pe-nine.bin", [2, .. PeCertificateTable(blob, 9)]);
            yield return ("unsigned.bin", [1, .. stored]);
            yield return ("asn.bin", [0, 0x30, 0]);
            yield break;
        }
        if (target == "cab-test")
        {
            byte[] noChecksum = (byte[])stored.Clone();
            byte[] damaged = (byte[])stored.Clone();
            int blockStart = CabTestParser.Parse(stored).Folders[0].Blocks[0].Start;
            BinaryPrimitives.WriteUInt32LittleEndian(noChecksum.AsSpan(blockStart), 0);
            damaged[blockStart + 8] ^= 1;
            yield return ("decoded-only.bin", noChecksum);
            yield return ("damaged.bin", damaged);
            for (byte mode = 0; mode < 3; mode++)
                yield return ($"test-generated-{mode}.bin", [0xF3, mode, .. "mutable-cab-test-data"u8]);
            yield return ("test-details-dropped.bin", [0xF3, 0xFF, .. "many-damaged-files"u8]);
        }
        foreach (var (name, bytes) in new[] { ("stored", stored), ("mszip", mszip), ("lzx", lzx) })
            yield return (name + ".bin", bytes);
        foreach (string name in new[] { "Stored", "Mszip", "Lzx15", "Lzx16", "Lzx17", "Lzx18", "Lzx19", "Lzx20",
                                        "Lzx21", "Names", "Names1252", "EmptyFolder", "OnlyEmpty", "Reserve" })
        {
            byte[] bytes = Fixture($"FileCat.Cab.{name}.cab");
            if (target == "cab-header")
            {
                var parsed = CabTestParser.Parse(bytes);
                bytes = bytes.AsSpan(0, (int)Math.Min(bytes.Length, parsed.Folders.Where(folder => folder.Blocks.Length != 0)
                    .Select(folder => folder.Start).DefaultIfEmpty(bytes.Length).Min())).ToArray();
            }
            yield return ($"makecab-{name}.bin", bytes);
        }
        if (target == "cab-inspector")
            yield return ("signed.bin", new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("signed"u8.ToArray()))
                .AddFile("signed.txt", 0, 0, 6).Sign(CabSignedFixture.Build).Build());
    }

    private static byte[] BlockSeed(int plain, byte[] payload, byte? window = null) =>
        window is null ? [(byte)(plain - 1), (byte)((plain - 1) >> 8), (byte)payload.Length, (byte)(payload.Length >> 8), .. payload]
        : [window.Value, (byte)(plain - 1), (byte)((plain - 1) >> 8), (byte)payload.Length, (byte)(payload.Length >> 8), .. payload];

    private static byte[] TokenGrammarSeed(int scenario)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((byte)7); // window 15
        writer.Write((byte)(scenario == 4 ? 1 : 0));
        writer.Write(scenario == 4 ? 12_000_000u : 0u);
        writer.Write((byte)(scenario is 3 or 5 ? 1 : 0)); // one or two blocks
        void Raw(byte[] bytes, uint r0 = 1)
        {
            writer.Write((byte)2); writer.Write((ushort)(bytes.Length - 1));
            writer.Write(r0); writer.Write(1u); writer.Write(1u); writer.Write(bytes);
        }
        switch (scenario)
        {
            case 0: // verbatim: literal plus an R0 match
                writer.Write((byte)0); writer.Write((byte)1);
                writer.Write((byte)0); writer.Write((byte)'a');
                writer.Write((byte)1); writer.Write((byte)1); writer.Write((byte)0);
                break;
            case 1: // aligned: two literals plus an explicit offset-two match
                writer.Write((byte)1); writer.Write((byte)2);
                writer.Write((byte)0); writer.Write((byte)'a');
                writer.Write((byte)0); writer.Write((byte)'b');
                writer.Write((byte)1); writer.Write((byte)1); writer.Write((byte)3);
                writer.Write((byte)1); writer.Write((byte)0); writer.Write((byte)0);
                break;
            case 2: Raw("abcde"u8.ToArray()); break;
            case 3:
                Raw("abc"u8.ToArray());
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((byte)0); writer.Write((byte)'d');
                break;
            case 4:
                byte[] e8 = Enumerable.Repeat((byte)'a', 100).ToArray();
                e8[5] = 0xe8;
                BinaryPrimitives.WriteInt32LittleEndian(e8.AsSpan(6), 20);
                Raw(e8);
                break;
            case 5: // R0=0 is an invalid repeated offset
                Raw("a"u8.ToArray(), 0);
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((byte)1); writer.Write((byte)0); writer.Write((byte)0);
                break;
        }
        writer.Write((byte)(scenario is 2 or 3 ? 1 : 0));
        if (scenario is 2 or 3) writer.Write((ushort)(scenario == 2 ? 1 : 2));
        return output.ToArray();
    }

    private static byte[] BlockSequence(IEnumerable<CabTestParser.Block> blocks, byte? window = null)
    {
        using var output = new MemoryStream();
        if (window is { } value) output.WriteByte(value);
        foreach (var block in blocks)
        {
            if (block.Plain == 0 || block.Plain > CabFormat.FrameBytes) continue;
            output.Write(BlockSeed(block.Plain, block.Payload));
        }
        return output.ToArray();
    }

    private static byte[] Fixture(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FileCat.slnx"))) root = root.Parent;
        if (root is null) throw new IOException("The CAB fuzz seeds require a candidate source checkout.");
        return File.ReadAllBytes(Path.Combine(root.FullName, "tests", "FileCat.Core.Tests", "TestData", "Archives", name));
    }

    private static byte[] SetSeed(byte[][] parts) => SetSeed(parts.Select((bytes, index) => ($"part{index + 1}.cab", bytes)).ToArray());

    private static byte[] SetSeed((string Name, byte[] Bytes)[] parts)
    {
        using var output = new MemoryStream();
        output.WriteByte((byte)(parts.Length - 2)); output.WriteByte(0); output.WriteByte(1);
        for (int i = 0; i < parts.Length; i++)
        {
            byte[] name = System.Text.Encoding.ASCII.GetBytes(parts[i].Name);
            output.WriteByte((byte)name.Length); output.Write(name);
            output.Write(BitConverter.GetBytes(parts[i].Bytes.Length)); output.Write(parts[i].Bytes);
        }
        return output.ToArray();
    }

    private static bool Header(ReadOnlySpan<byte> input)
    {
        byte[] bytes = input.ToArray();
        var first = new CabFuzzSource(bytes);
        CabHeader header = CabHeader.Read(first, 0, first.Length, CancellationToken.None);
        byte[] offset = new byte[bytes.Length + 512]; bytes.CopyTo(offset, 512);
        var second = new CabFuzzSource(offset);
        CabHeader shifted = CabHeader.Read(second, 512, second.Length, CancellationToken.None);
        if (header.Folders.Count != shifted.Folders.Count || header.Files.Count != shifted.Files.Count ||
            header.CoffFiles != shifted.CoffFiles || header.TableBytes != shifted.TableBytes ||
            header.FileTableEnd != shifted.FileTableEnd || header.Flags != shifted.Flags ||
            header.CbCabinet != shifted.CbCabinet || header.FileTableDamage != shifted.FileTableDamage ||
            !header.Folders.Zip(shifted.Folders).All(pair => pair.First.CoffCabStart == pair.Second.CoffCabStart &&
                pair.First.CCFData == pair.Second.CCFData && pair.First.TypeCompress == pair.Second.TypeCompress &&
                pair.First.Reserve.Span.SequenceEqual(pair.Second.Reserve.Span)) ||
            !header.Files.Zip(shifted.Files).All(pair => pair.First.CbFile == pair.Second.CbFile &&
                pair.First.UoffFolderStart == pair.Second.UoffFolderStart && pair.First.IFolder == pair.Second.IFolder &&
                pair.First.Attribs == pair.Second.Attribs && pair.First.NameBytes.Span.SequenceEqual(pair.Second.NameBytes.Span)) ||
            first.MaxRead > CabFormat.ReadBufferBytes || second.MaxRead > CabFormat.ReadBufferBytes ||
            header.Files.Count > (first.Length - header.CoffFiles) / 18 || header.TableBytes > first.Length)
            throw Oracle("CAB header changed after a bounded offset shift.");
        var a = CabRules.ClassifyHeader(header, first.Length);
        var b = CabRules.ClassifyHeader(header, first.Length);
        var damage = CabRules.DamagedRuns(header, first.Length, out long[] runEnds);
        if (a != b || !damage.SequenceEqual(CabRules.DamagedRuns(header, first.Length)) || damage.Length != header.Folders.Count)
            throw Oracle("CAB header classification was not stable.");
        long previousEnd = header.FileTableEnd;
        foreach (int index in Enumerable.Range(0, header.Folders.Count)
            .Where(index => !damage[index] && header.Folders[index].CCFData != 0)
            .OrderBy(index => header.Folders[index].CoffCabStart))
        {
            long start = header.Folders[index].CoffCabStart, end = runEnds[index];
            if (start < previousEnd || end <= start || end > first.Length ||
                (long)header.Folders[index].CCFData * (CabFormat.DataHeaderBytes + header.CbCFData) > end - start)
                throw Oracle("An undamaged CAB folder run overlaps another range or leaves the file.");
            previousEnd = end;
        }
        foreach (var entry in header.Files)
        {
            string decoded = CabNames.Decode(entry.NameBytes.Span, entry.Attribs, out bool invalid, out _);
            if (decoded.Contains('\\')) throw Oracle("A CAB name contains a backslash after decoding.");
            if (CabNames.TryEncode(decoded, out byte[] encoded, out bool flag) &&
                CabNames.Decode(encoded, flag ? CabFormat.Utf8Name : (ushort)0, out _, out _) != decoded)
                throw Oracle("CAB name round trip changed its display path.");
            if (!invalid && CabNames.TryRename(entry.NameBytes.Span, (entry.Attribs & CabFormat.Utf8Name) != 0,
                    decoded, out byte[] renamed, out bool renamedFlag, out bool reencoded) &&
                (reencoded || !renamed.AsSpan().SequenceEqual(entry.NameBytes.Span) ||
                 CabNames.Decode(renamed, renamedFlag ? CabFormat.Utf8Name : (ushort)0, out _, out _) != decoded))
                throw Oracle("Renaming a CAB name to itself changed its bytes or display path.");
        }
        var area = CabSignatureLocator.Find(header, first.Length, out _);
        if (area is not null && (area.Offset < 0 || area.Length > CabSignatureLocator.MaxBytes ||
                                  area.Offset + area.Length > first.Length))
            throw Oracle("A CAB signature area lies outside its source.");
        return true;
    }

    private static bool Reader(ReadOnlySpan<byte> input)
    {
        var files = new CabFuzzFiles([("one.cab", input.ToArray())]);
        using var reader = CabReader.Open(files.Path("one.cab"), files, CancellationToken.None);
        var first = reader.List(_ => { }, CancellationToken.None).ToArray();
        var second = reader.List(_ => { }, CancellationToken.None).ToArray();
        if (!first.SequenceEqual(second)) throw Oracle("CAB listing changed between reads.");
        int count = Math.Min(first.Length, 64);
        var expected = new CabReadResult[count];
        for (int i = 0; i < count; i++)
        {
            expected[i] = ReadMember(reader, i, first[i].Size);
            if (expected[i].Hash is not null && first[i].Size > 0 &&
                reader.Layout.Members[i].Folder is { } folder &&
                (long)reader.Layout.Members[i].Entry.UoffFolderStart + first[i].Size >
                folder.Runs.Sum(run => (long)run.Entry.CCFData) * CabFormat.FrameBytes)
                throw Oracle("A CAB folder yielded more than its block count permits.");
        }
        long readsBeforeReverse = files.ReadCalls;
        for (int i = count - 1; i >= 0; i--)
            if (expected[i] != ReadMember(reader, i, first[i].Size))
                throw Oracle("A CAB member changed when read in reverse order.");
        if (count >= 2 && reader.Layout.Members[0].Folder?.Number == reader.Layout.Members[1].Folder?.Number &&
            expected[0].Hash is not null && expected[1].Hash is not null && files.ReadCalls == readsBeforeReverse)
            Stats.MarkReach("folder-cache");
        if (files.Opened.Any(open => !CabNames.IsNeighbourName(open.Name)))
            throw Oracle("The reader opened an unsafe neighbour name.");
        return true;
    }

    private readonly record struct CabReadResult(long Bytes, string? Hash, string? Error);
    private static CabReadResult ReadMember(CabReader reader, int index, long size)
    {
        if (size > 8 * 1024 * 1024) return new(-1, null, "budget");
        try
        {
            using var stream = reader.Open(index, CancellationToken.None);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[32768];
            long total = 0;
            for (int count; (count = stream.Read(buffer)) > 0;)
            {
                total += count;
                if (total > size || total > 8 * 1024 * 1024) throw Oracle("CAB member passed its declared size.");
                digest.AppendData(buffer, 0, count);
            }
            if (total != size) throw Oracle("CAB member ended before its declared size.");
            return new(total, Convert.ToHexString(digest.GetHashAndReset()), null);
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        { return new(size, null, error.GetType().Name + ": " + error.Message); }
    }

    private static bool Set(ReadOnlySpan<byte> input)
    {
        var scan = new FuzzReader(input);
        int count = 2 + scan.Byte() % 3, start = scan.Byte() % count;
        bool caseSensitive = (scan.Byte() & 1) != 0;
        StringComparer comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var parts = new List<(string Name, byte[] Bytes)>();
        for (int i = 0; i < count; i++)
        {
            string name = scan.Text(32);
            int size = Math.Clamp(scan.Int32(), 0, 1024 * 1024);
            byte[] bytes = scan.Bytes(size);
            if (name.Length == 0 || !CabNames.IsNeighbourName(name) ||
                parts.Any(part => comparer.Equals(part.Name, name))) return false;
            parts.Add((name, bytes));
        }
        var files = new CabFuzzFiles(parts, comparer);
        using var reader = CabReader.Open(files.Path(parts[start].Name), files, CancellationToken.None);
        var listed = reader.List(_ => { }, CancellationToken.None).ToArray();
        if (files.Listings > 1 || files.Opened.Count > CabSetResolver.MaxCabinets ||
            files.Opened.Count(open => open.Follow) != 1 || files.Opened.Skip(1).Any(open => open.Follow) ||
            files.Opened.Any(open => !CabNames.IsNeighbourName(open.Name) ||
                files.Opened.Count(item => comparer.Equals(item.Name, open.Name)) > 1) ||
            reader.VolumePaths.Count > CabSetResolver.MaxCabinets ||
            reader.ArchiveLength != (reader.CoveredBy is null
                ? reader.VolumePaths.Sum(path => parts.Single(part => comparer.Equals(part.Name, Path.GetFileName(path))).Bytes.Length)
                : parts[start].Bytes.Length))
            throw Oracle("The CAB set walk exceeded a bound or misreported its volumes.");
        if (reader.CoveredBy is not null && listed.Length != 0)
            throw Oracle("A later CAB set part listed the set's files.");
        if (reader.CoveredBy is not null && reader.Notes.All(note =>
                !parts.Any(part => note.ToEnglish().Contains(part.Name, StringComparison.OrdinalIgnoreCase))))
            throw Oracle("A covered cabinet did not name the directory entry that lists its files.");
        if (!reader.Rediscover().SequenceEqual(reader.VolumePaths) || files.Listings > 2)
            throw Oracle("CAB set rediscovery changed the ordered volume paths.");
        bool joined = false;
        long beforeSplit = -1;
        if (parts.Count > 0)
        {
            var firstPart = CabTestParser.Parse(parts[0].Bytes);
            if (firstPart.Folders.Length != 0 && firstPart.Folders[^1].Blocks.Any(block => block.Plain == 0))
                beforeSplit = firstPart.Folders[^1].Blocks.Sum(block => (long)block.Plain);
        }
        for (int i = 0; i < Math.Min(64, listed.Length); i++)
        {
            var member = reader.Layout.Members[i];
            var result = ReadMember(reader, i, listed[i].Size);
            joined |= result.Hash is not null && member.Folder?.Runs.Count > 1 && beforeSplit >= 0 &&
                (long)member.Entry.UoffFolderStart + member.Entry.CbFile > beforeSplit;
        }
        if (joined)
            Stats.MarkReach("set-split-joined");
        return true;
    }

    private static bool Test(ReadOnlySpan<byte> input)
    {
        // The F3 grammar varies file bytes while preserving a valid CAB frame. Raw CAB
        // inputs below it still exercise header and checksum corruption directly.
        byte[] bytes = input.Length >= 2 && input[0] == 0xF3 ? TestCabinet(input) : input.ToArray();
        var files = new CabFuzzFiles([("one.cab", bytes)]);
        var a = CabTester.Run(files.Path("one.cab"), files, null, CancellationToken.None);
        var b = CabTester.Run(files.Path("one.cab"), files, null, CancellationToken.None);
        static bool FolderDetail(ArchiveTestLine line) => line.Member is null &&
            line.Text.ToEnglish().Contains(", CAB folder ", StringComparison.Ordinal) &&
            line.Text.ToEnglish().Contains(", data that belongs to no file:", StringComparison.Ordinal);
        if (a.Files != a.Checked + a.DecodedOnly + a.Damaged + a.NotChecked ||
            a.Files != b.Files || a.Checked != b.Checked || a.DecodedOnly != b.DecodedOnly ||
            a.Damaged != b.Damaged || a.NotChecked != b.NotChecked || !a.Lines.SequenceEqual(b.Lines) ||
            a.Lines.Count(line => line.Member is not null || FolderDetail(line)) > CabTester.MaxDetailLines ||
            a.Lines.Where(line => line.Member is null && !FolderDetail(line) &&
                !line.Text.ToEnglish().StartsWith("The file list of ", StringComparison.Ordinal))
                .GroupBy(line => line.Text, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw Oracle("CAB Test returned inconsistent totals or details.");
        if (input.Length >= 2 && input[0] == 0xF3)
        {
            int mode = input[1] == 0xFF ? 3 : input[1] % 3;
            if (mode == 3)
            {
                if (a.Files != 210 || a.Damaged != 210 || a.Lines.Count(line => line.Member is not null) != 200 ||
                    a.Lines.Count(line => line.Text == CabTexts.TestOmitted(10)) != 1)
                    throw Oracle("CAB Test did not report all ten dropped details exactly once.");
            }
            else
            {
                if (a.Files != 1 || a.Checked != (mode == 0 ? 1 : 0) ||
                    a.DecodedOnly != (mode == 1 ? 1 : 0) || a.Damaged != (mode == 2 ? 1 : 0) ||
                    a.Lines.Any(line => line.Text.ToEnglish().Contains("more line", StringComparison.Ordinal)))
                    throw Oracle("CAB Test changed the known outcome of a generated cabinet.");
                if (mode != 2)
                {
                    using var reader = CabReader.Open(files.Path("one.cab"), files, CancellationToken.None);
                    var member = reader.List(_ => { }, CancellationToken.None).Single();
                    if (ReadMember(reader, 0, member.Size).Hash is null)
                        throw Oracle("A checked or decoded-only CAB member did not read completely.");
                }
            }
        }
        var source = new CabFuzzSource(bytes);
        var header = CabHeader.Read(source, 0, source.Length, CancellationToken.None);
        if ((header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) == 0 && a.CoveredBy is not null)
            throw Oracle("A cabinet without set flags was reported as covered by a set.");
        if (a.Checked > 0) Stats.MarkReach("test-checked");
        if (a.DecodedOnly > 0) Stats.MarkReach("test-decoded-only");
        if (a.Damaged > 0) Stats.MarkReach("test-damaged");
        return true;
    }

    private static byte[] TestCabinet(ReadOnlySpan<byte> input)
    {
        if (input[1] == 0xFF)
        {
            byte[] pattern = input.Length > 2 ? input[2..Math.Min(input.Length, 258)].ToArray() : [0x51];
            byte[] many = Expand(pattern, 210);
            var builder = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(many));
            for (int i = 0; i < many.Length; i++)
                builder.AddFile($"file{i:D3}.bin", 0, (uint)i, 1);
            byte[] cabinet = builder.Build();
            cabinet[CabTestParser.Parse(cabinet).Folders[0].Blocks[0].Start + 8] ^= 1;
            return cabinet;
        }
        byte[] plain = input.Length > 2 ? input[2..Math.Min(input.Length, 4098)].ToArray() : [0x51];
        byte mode = (byte)(input[1] % 3);
        var block = CabTestBuilder.Block.Stored(plain);
        if (mode == 1) block = block.Checksum(0);
        byte[] bytes = new CabTestBuilder().AddFolder(0, block).AddFile("fuzz.bin", 0, 0, (uint)plain.Length).Build();
        if (mode == 2)
        {
            int payload = CabTestParser.Parse(bytes).Folders[0].Blocks[0].Start + 8;
            bytes[payload] ^= 1;
        }
        return bytes;
    }

    private static bool Inspector(ReadOnlySpan<byte> input)
    {
        byte[] bytes = input.ToArray();
        using var source = new MemoryContentSource("cabinet", bytes);
        InspectionReport? first, second;
        try
        {
            first = CabInspector.Inspect(source, CancellationToken.None);
            second = CabInspector.Inspect(source, CancellationToken.None);
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        { throw Oracle("CAB inspection leaked a parser exception: " + error.Message); }
        if ((first is null) != !CabHeader.LooksLikeCabinet(bytes) || first?.ToText() != second?.ToText() ||
            Inspectors.TrustVerifier is not null)
            throw Oracle("CAB inspection changed or exceeded its folder limit.");
        if (first is not null)
        {
            var folders = first.Sections.SingleOrDefault(section => section.Title == "CAB folders");
            if (folders is not null && (folders.Lines.Count > CabInspector.MaxDetailsFolders + 1 ||
                folders.Lines.Count == CabInspector.MaxDetailsFolders + 1 &&
                !folders.Lines[^1].ToEnglish().StartsWith("… and ", StringComparison.Ordinal)))
                throw Oracle("CAB inspection exceeded its folder detail limit.");
            var signature = first.Sections.SingleOrDefault(section => section.Title == "Signature");
            if (signature is null)
            {
                if (first.Sections.Count != 0)
                    throw Oracle("CAB inspection produced sections but no signature status.");
                return true; // The magic/version matched, but the rest of the header was malformed.
            }
            string? status = signature.Fields.SingleOrDefault(field => field.Name == "Status").Value;
            if (status is not ("The header refers to a signature that is not where it says. FileCat reads no signature from this file."
                or "Signature area present. Windows verification is unavailable on this platform."
                or "Signature area present. Windows verification requires the original cabinet as a file on a local NTFS or ReFS volume."
                or "No signature in the file."))
                throw Oracle("CAB inspection gave an unexpected non-local signature status.");
            string? compared = signature.Fields.SingleOrDefault(field => field.Name == "Signed hash matches the file").Value;
            if (compared is "yes, the recorded digest matches the bytes FileCat covers" or
                "no, the recorded digest differs from the bytes FileCat covers")
            {
                var cabinet = new CabFuzzSource(bytes);
                var header = CabHeader.Read(cabinet, 0, cabinet.Length, CancellationToken.None);
                var area = CabSignatureLocator.Find(header, bytes.Length, out _) ??
                    throw Oracle("CAB inspection compared a signature without an area.");
                var facts = new AuthenticodeSignatureFacts();
                AuthenticodeSignature.ReadCab(bytes.AsMemory((int)area.Offset, area.Length), facts);
                if (facts.Algorithm is not { } algorithm || facts.SignedHash is null ||
                    (OwnCabDigest(bytes, header, algorithm).SequenceEqual(facts.SignedHash) != compared.StartsWith("yes,", StringComparison.Ordinal)))
                    throw Oracle("CAB inspection disagreed with the independent four-range digest.");
            }
        }
        return first is not null;
    }

    private static bool Signature(ReadOnlySpan<byte> input)
    {
        var scan = new FuzzReader(input);
        int mode = scan.Byte() % 3;
        byte[] bytes = scan.Bytes(input.Length);
        if (mode == 2)
        {
            byte[] pe = PeWithCertificateTable(bytes);
            using var peSource = new MemoryContentSource("signature.exe", pe);
            InspectionReport? first = PeInspector.Inspect(peSource, CancellationToken.None);
            InspectionReport? second = PeInspector.Inspect(peSource, CancellationToken.None);
            InspectionSection? signatureSection = first?.Sections.SingleOrDefault(section => section.Title == "Signature");
            if (first is null || second is null || first.ToText() != second.ToText() || signatureSection is null ||
                signatureSection.Fields.Any(field => field.Name == "Status" &&
                    field.Value.ToEnglish().StartsWith("Present, not verified", StringComparison.Ordinal)) != (bytes.Length > 0))
                throw Oracle("PE certificate table changed between reads or was not inspected.");
            if (TwoIdenticalPeCertificates(bytes) && !signatureSection
                .Fields.Any(field => field.Name == "Signatures" && field.Value.ToEnglish().StartsWith("2 ", StringComparison.Ordinal)))
                throw Oracle("The two-entry PE certificate table was not parsed.");
            if (NineIdenticalPeCertificates(bytes) && !signatureSection
                .Fields.Any(field => field.Name == "Signatures" && field.Value.ToEnglish().StartsWith("8 ", StringComparison.Ordinal)))
                throw Oracle("PE certificate table processing did not stop at eight entries.");
            return true;
        }
        if (mode == 0)
        {
            var first = new AuthenticodeSignatureFacts();
            var second = new AuthenticodeSignatureFacts();
            AuthenticodeSignature.Read(bytes, first);
            AuthenticodeSignature.Read(bytes, second);
            if (first.Algorithm != second.Algorithm || first.Signatures != second.Signatures ||
                !first.Fields.SequenceEqual(second.Fields) || first.Certificates.Count != second.Certificates.Count ||
                first.Certificates.Where((certificate, index) => !certificate.SequenceEqual(second.Certificates[index])).Any() ||
                first.SignedHash is null != second.SignedHash is null ||
                first.SignedHash is not null && !first.SignedHash.SequenceEqual(second.SignedHash!))
                throw Oracle("Signature facts changed between reads of the same blob.");
            return true;
        }
        var source = new CabFuzzSource(bytes);
        var header = CabHeader.Read(source, 0, source.Length, CancellationToken.None);
        var area = CabSignatureLocator.Find(header, source.Length, out _);
        if (area is null) return false;
        byte[] blob = bytes.AsSpan((int)area.Offset, area.Length).ToArray();
        var facts = new AuthenticodeSignatureFacts();
        AuthenticodeSignature.ReadCab(blob, facts);
        if (facts.Algorithm is { } algorithm && CabAuthenticodeDigest.NotComparedReason(header, algorithm) is null)
        {
            byte[] actual = CabAuthenticodeDigest.Compute(source, header, algorithm, CancellationToken.None);
            if (!actual.SequenceEqual(OwnCabDigest(bytes, header, algorithm)))
                throw Oracle("CAB signed digest differs from the four ranges.");
            if (header.CbCabinet < bytes.Length)
            {
                byte[] changed = (byte[])bytes.Clone();
                changed[^1] ^= 0x80;
                if (!actual.SequenceEqual(CabAuthenticodeDigest.Compute(new CabFuzzSource(changed), header,
                        algorithm, CancellationToken.None)))
                    throw Oracle("The CAB digest included bytes at or after cbCabinet.");
            }
        }
        return true;
    }

    private static byte[] OwnCabDigest(byte[] bytes, CabHeader header, HashAlgorithmName algorithm)
    {
        if (header.CbCabinet < 60 || header.CbCabinet > bytes.Length)
            throw Oracle("A CAB digest was computed outside the cabinet body.");
        using var own = IncrementalHash.CreateHash(algorithm);
        own.AppendData(bytes.AsSpan(0, 4));
        own.AppendData(bytes.AsSpan(8, 28));
        own.AppendData(bytes.AsSpan(40, 2));
        own.AppendData(bytes.AsSpan(60, (int)header.CbCabinet - 60));
        return own.GetHashAndReset();
    }

    private static byte[] PeCertificateTable(byte[] blob, int count = 2)
    {
        int entry = checked((blob.Length + 8 + 7) & ~7);
        byte[] table = new byte[checked(entry * count)];
        for (int i = 0; i < count; i++)
        {
            Span<byte> row = table.AsSpan(i * entry, entry);
            BinaryPrimitives.WriteUInt32LittleEndian(row, checked((uint)(blob.Length + 8)));
            BinaryPrimitives.WriteUInt16LittleEndian(row[4..], 0x200);
            BinaryPrimitives.WriteUInt16LittleEndian(row[6..], 2);
            blob.CopyTo(row[8..]);
        }
        return table;
    }

    private static byte[] PeWithCertificateTable(byte[] table)
    {
        const int offset = 0x200;
        byte[] pe = new byte[checked(offset + table.Length)];
        Span<byte> bytes = pe;
        "MZ"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[0x3c..], 0x80);
        "PE\0\0"u8.CopyTo(bytes[0x80..]);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x84..], 0x14c);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x94..], 0xe0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x96..], 0x102);
        const int optional = 0x98;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[optional..], 0x10b);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[(optional + 60)..], offset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[(optional + 92)..], 16);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[(optional + 96 + 4 * 8)..], offset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[(optional + 96 + 4 * 8 + 4)..], checked((uint)table.Length));
        table.CopyTo(bytes[offset..]);
        return pe;
    }

    private static bool TwoIdenticalPeCertificates(ReadOnlySpan<byte> table)
    {
        if (table.Length < 16) return false;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (length < 10 || length > (uint)table.Length / 2 || (length & 7) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(table[4..]) != 0x200 ||
            BinaryPrimitives.ReadUInt16LittleEndian(table[6..]) != 2) return false;
        int next = (int)length;
        return next * 2 == table.Length &&
            BinaryPrimitives.ReadUInt32LittleEndian(table[next..]) == length &&
            table[..next].SequenceEqual(table[next..]);
    }

    private static bool NineIdenticalPeCertificates(ReadOnlySpan<byte> table)
    {
        if (table.Length < 9 * 8) return false;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (length < 10 || (length & 7) != 0 || (long)length * 9 != table.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(table[4..]) != 0x200 ||
            BinaryPrimitives.ReadUInt16LittleEndian(table[6..]) != 2) return false;
        for (int i = 1; i < 9; i++)
            if (!table[..(int)length].SequenceEqual(table.Slice(i * (int)length, (int)length))) return false;
        return true;
    }

    private static bool Mszip(ReadOnlySpan<byte> input)
    {
        var scan = new FuzzReader(input);
        var first = new CabMszipDecoder();
        var second = new CabMszipDecoder();
        int blocks = 0;
        bool historyReached = false;
        byte[] history = [];
        Span<byte> length = stackalloc byte[4];
        while (!scan.End && blocks++ < 256)
        {
            int plain = 1 + scan.UInt16() % CabFormat.FrameBytes;
            int size = scan.UInt16();
            byte[] payload = scan.Bytes(size);
            byte[] a = new byte[plain], b = new byte[plain];
            first.DecodeBlock(payload, a); second.DecodeBlock(payload, b);
            if (!a.SequenceEqual(b) || first.LastConsumed is < 2 or > 65535 || first.LastConsumed > payload.Length ||
                first.LastConsumed != second.LastConsumed)
                throw Oracle("MSZIP decoders disagreed about a CAB block.");
            using var joined = new MemoryStream();
            if (history.Length != 0)
            {
                joined.WriteByte(0); // non-final stored block, byte-aligned for the next deflate block
                BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)history.Length);
                BinaryPrimitives.WriteUInt16LittleEndian(length[2..], (ushort)~history.Length);
                joined.Write(length);
                joined.Write(history);
            }
            joined.Write(payload, 2, first.LastConsumed - 2);
            joined.Position = 0;
            using var runtime = new DeflateStream(joined, CompressionMode.Decompress, leaveOpen: true);
            using var plainStream = new MemoryStream();
            runtime.CopyTo(plainStream);
            byte[] inflated = plainStream.ToArray();
            if (inflated.Length != history.Length + a.Length ||
                !inflated.AsSpan(history.Length).SequenceEqual(a))
                throw Oracle("The runtime inflater and CAB MSZIP decoder disagreed with the same history.");
            if (blocks > 1 && history.Length != 0)
            {
                try
                {
                    using var standalone = new MemoryStream(payload, 2, first.LastConsumed - 2, writable: false);
                    using var withoutHistory = new DeflateStream(standalone, CompressionMode.Decompress);
                    using var plainWithoutHistory = new MemoryStream();
                    withoutHistory.CopyTo(plainWithoutHistory);
                    if (!plainWithoutHistory.ToArray().SequenceEqual(a)) historyReached = true;
                }
                catch (InvalidDataException) { historyReached = true; }
            }
            history = inflated.AsSpan(Math.Max(0, inflated.Length - CabFormat.FrameBytes)).ToArray();
        }
        if (historyReached) Stats.MarkReach("mszip-history");
        return blocks > 0;
    }

    private static bool Lzx(ReadOnlySpan<byte> input)
    {
        var scan = new FuzzReader(input);
        int window = 15 + scan.Byte() % 7;
        var first = new CabLzxDecoder(window);
        var second = new CabLzxDecoder(window);
        int blocks = 0;
        while (!scan.End && blocks++ < 256)
        {
            int plain = 1 + scan.UInt16() % CabFormat.FrameBytes;
            int size = scan.UInt16();
            byte[] payload = scan.Bytes(size);
            byte[] a = new byte[plain], b = new byte[plain];
            InvalidDataException? firstFailure = null, secondFailure = null;
            try { first.DecodeBlock(payload, a); }
            catch (InvalidDataException error) { firstFailure = error; }
            try { second.DecodeBlock(payload, b); }
            catch (InvalidDataException error) { secondFailure = error; }
            if ((firstFailure is null) != (secondFailure is null) ||
                firstFailure is not null && firstFailure.Message != secondFailure!.Message)
                throw Oracle("LZX decoders refused at different blocks.");
            if (firstFailure is not null) return true;
            if (!a.SequenceEqual(b) || first.LastConsumed > payload.Length || first.LastConsumed != second.LastConsumed ||
                first.PadPending != second.PadPending)
                throw Oracle("LZX decoders disagreed about a CAB block.");
        }
        return blocks > 0;
    }

    private static bool Tokens(ReadOnlySpan<byte> input) => TokensGrammar(input);

    // Frame cuts are rounded to token boundaries, or to byte boundaries inside raw blocks.
    private static bool TokensGrammar(ReadOnlySpan<byte> input)
    {
        if (input.Length < 8) return false;
        var scan = new FuzzReader(input);
        int window = 15 + scan.Byte() % 7;
        bool translate = (scan.Byte() & 1) != 0;
        uint translationSize = unchecked((uint)scan.Int32());
        int count = 1 + scan.Byte() % 3;
        var blocks = new List<LzxTestStream.Block>(count);
        var plain = new List<byte>();
        var boundaries = new SortedSet<int>();
        var rawRanges = new List<(int Start, int End)>();
        var oddRawEnds = new List<int>();
        uint r0 = 1, r1 = 1, r2 = 1;
        int invalidAt = -1;
        bool verbatim = false, aligned = false;
        int previousRawLength = 0;
        for (int block = 0; block < count; block++)
        {
            int type = 1 + scan.Byte() % 3;
            if (previousRawLength != 0 && (previousRawLength & 1) != 0)
                oddRawEnds.Add(plain.Count);
            previousRawLength = 0;
            if (type == 3)
            {
                int size = 1 + scan.UInt16() % 512;
                r0 = unchecked((uint)scan.Int32());
                r1 = unchecked((uint)scan.Int32());
                r2 = unchecked((uint)scan.Int32());
                byte[] source = scan.Bytes(size);
                byte[] bytes = Expand(source.Length == 0 ? [0x61] : source, size);
                blocks.Add(LzxTestStream.Block.Raw(bytes, r0, r1, r2));
                int rawStart = plain.Count;
                for (int i = 0; i < bytes.Length; i++)
                {
                    plain.Add(bytes[i]);
                    boundaries.Add(plain.Count);
                }
                rawRanges.Add((rawStart, plain.Count));
                previousRawLength = bytes.Length;
                continue;
            }
            verbatim |= type == 1;
            aligned |= type == 2;
            int tokenCount = 1 + scan.Byte() % 16;
            var tokens = new List<LzxTestStream.Token>(tokenCount);
            for (int token = 0; token < tokenCount; token++)
            {
                if ((scan.Byte() & 1) == 0)
                {
                    byte value = scan.Byte();
                    tokens.Add(LzxTestStream.Token.Literal(value));
                    plain.Add(value);
                    boundaries.Add(plain.Count);
                    continue;
                }
                int length = 2 + scan.Byte() % 256;
                int choice = scan.Byte() % 4;
                uint offset;
                if (choice == 0) offset = r0;
                else if (choice == 1) { offset = r1; (r0, r1) = (r1, r0); }
                else if (choice == 2) { offset = r2; (r0, r2) = (r2, r0); }
                else
                {
                    uint rawOffset = (uint)(scan.Byte() | scan.Byte() << 8 | scan.Byte() << 16);
                    offset = 1 + rawOffset % ((1u << window) - 3);
                    (r0, r1, r2) = (offset, r0, r1);
                }
                tokens.Add(choice == 3 ? LzxTestStream.Token.Match(length, (int)offset)
                    : LzxTestStream.Token.Repeated(length, choice));
                if (offset == 0 || offset > (1u << window) - 3 || offset > plain.Count)
                {
                    invalidAt = plain.Count;
                    plain.AddRange(Enumerable.Repeat((byte)0, length));
                    boundaries.Add(plain.Count);
                    break;
                }
                for (int i = 0; i < length; i++) plain.Add(plain[plain.Count - (int)offset]);
                boundaries.Add(plain.Count);
            }
            blocks.Add(LzxTestStream.Block.Compressed(type, [.. tokens]));
            if (invalidAt >= 0) break;
        }
        if (plain.Count == 0) return false;
        int desiredFrames = 1 + scan.Byte() % 4;
        var frameSizes = new List<int>(desiredFrames);
        int at = 0;
        for (int i = 1; i < desiredFrames; i++)
        {
            int target = at + 1 + scan.UInt16() % CabFormat.FrameBytes;
            int[] cuts = boundaries.Where(boundary => boundary > at && boundary < plain.Count).ToArray();
            if (cuts.Length == 0) break;
            int cut = cuts.FirstOrDefault(boundary => boundary >= target);
            if (cut == 0) cut = cuts[^1];
            frameSizes.Add(cut - at);
            at = cut;
        }
        frameSizes.Add(plain.Count - at);
        LzxTestStream.Frame[] frames;
        try { frames = LzxTestStream.Build(window, [.. frameSizes], [.. blocks], translate, translationSize); }
        catch (ArgumentException) { return false; }
        var decoder = new CabLzxDecoder(window);
        int position = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            byte[] actual = new byte[frameSizes[i]];
            if (invalidAt >= position && invalidAt < position + actual.Length)
            {
                try { decoder.DecodeBlock(frames[i].Payload, actual); }
                catch (InvalidDataException) { return true; }
                throw Oracle("LZX accepted a token whose offset is outside its produced window.");
            }
            try { decoder.DecodeBlock(frames[i].Payload, actual); }
            catch (InvalidDataException error) { throw Oracle("LZX refused a valid token before its model: " + error.Message); }
            byte[] expected = plain.GetRange(position, actual.Length).ToArray();
            if (translate) UntranslateModel(expected, position, i, translationSize);
            int expectedConsumed = frames[i].Payload.Length -
                (i == frames.Length - 1 && blocks[^1].Type == 3 && (blocks[^1].Length & 1) != 0 ? 1 : 0);
            if (!actual.SequenceEqual(expected) || decoder.LastConsumed != expectedConsumed)
                throw Oracle("LZX token grammar differed from its independent window model.");
            position += actual.Length;
        }
        decoder.FinishFolder();
        var frameCuts = new List<int>();
        int frameEnd = 0;
        foreach (int size in frameSizes.Take(frameSizes.Count - 1))
        {
            frameEnd += size;
            frameCuts.Add(frameEnd);
        }
        if (verbatim) Stats.MarkReach("lzx-verbatim");
        if (aligned) Stats.MarkReach("lzx-aligned");
        if (frameCuts.Any(cut => rawRanges.Any(run => cut > run.Start && cut < run.End)))
            Stats.MarkReach("lzx-uncompressed-across-frames");
        if (frameCuts.Any(oddRawEnds.Contains))
            Stats.MarkReach("lzx-odd-uncompressed-at-frame-end");
        if (translate)
        {
            byte[] changed = plain.ToArray();
            UntranslateModel(changed, 0, 0, translationSize);
            if (!changed.SequenceEqual(plain)) Stats.MarkReach("lzx-e8-changed");
        }
        return true;
    }

    private static byte[] Expand(byte[] source, int length)
    {
        byte[] value = new byte[length];
        for (int i = 0; i < value.Length; i++) value[i] = source[i % source.Length];
        return value;
    }

    private static void UntranslateModel(Span<byte> frame, long offset, int blockIndex, uint size)
    {
        if (blockIndex >= 32768 || frame.Length <= 10) return;
        for (int i = 0; i < frame.Length - 10;)
        {
            if (frame[i] != 0xe8) { i++; continue; }
            int value = BinaryPrimitives.ReadInt32LittleEndian(frame[(i + 1)..]);
            long current = offset + i;
            if (value >= -current && value < size)
            {
                long relative = value >= 0 ? value - current : value + size;
                BinaryPrimitives.WriteUInt32LittleEndian(frame[(i + 1)..], unchecked((uint)relative));
            }
            i += 5;
        }
    }

    private static InvalidOperationException Oracle(string message) => new("CAB oracle: " + message);

    private sealed class CabFuzzSource(byte[] bytes) : ICabSource
    {
        internal int MaxRead { get; private set; }
        public long Length => bytes.Length;
        public void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset < 0 || destination.Length > Length - offset) throw Oracle("CAB source read outside its bound.");
            MaxRead = Math.Max(MaxRead, destination.Length);
            bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);
        }
    }

    private sealed class CabFuzzFiles(IEnumerable<(string Name, byte[] Bytes)> source,
        StringComparer? comparer = null) : ICabFileAccess
    {
        private readonly Dictionary<string, byte[]> contents = source.ToDictionary(entry => entry.Name, entry => entry.Bytes,
            comparer ?? StringComparer.Ordinal);
        internal int Listings { get; private set; }
        internal long ReadCalls { get; private set; }
        internal List<(string Name, bool Follow)> Opened { get; } = [];
        internal string Path(string leaf) => System.IO.Path.Combine("virtual", leaf);
        public Stream OpenRead(string path, bool followFinalLink)
        {
            string leaf = System.IO.Path.GetFileName(path);
            Opened.Add((leaf, followFinalLink));
            if (!contents.TryGetValue(leaf, out byte[]? data)) throw new IOException("Virtual CAB file was absent.");
            return new CountedStream(this, data);
        }
        public IReadOnlyList<string> ListNames(string directory)
        {
            Listings++;
            return contents.Keys.ToArray();
        }
        public CabLeafState ObserveLeaf(string leaf) => contents.TryGetValue(leaf, out byte[]? data)
            ? new(leaf, true, leaf, data.Length, Convert.ToHexString(SHA256.HashData(data)))
            : new(leaf, false, null, 0, null);
        private sealed class CountedStream(CabFuzzFiles owner, byte[] data) : MemoryStream(data, writable: false)
        {
            public override int Read(Span<byte> buffer)
            {
                owner.ReadCalls++;
                return base.Read(buffer);
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                owner.ReadCalls++;
                return base.Read(buffer, offset, count);
            }
        }
    }
}
