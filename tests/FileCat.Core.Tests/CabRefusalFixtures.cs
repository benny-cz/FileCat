using System.Buffers.Binary;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Tests;

/// <summary>
/// One refusal fixture of TESTS.md §3.2 and its row of the table of §5.4: the text ID, the rule, the level that finds it
/// (H <c>ClassifyHeader</c>, B <c>ClassifyBlocks</c>, D decoding in the strict catalog), the wire reason and the place
/// that the classifier of its level names. A fixture that the parser refuses (<paramref name="ParserRefuses"/>) has no
/// finding; <c>CabRules.ExplainRefusal</c> names it <c>InvalidHeader</c>, as it names a row of level D by its wire
/// reason, both without a place.
/// </summary>
internal sealed record CabRefusalRow(string Name, byte[] Bytes, string Id, CabRefusal Rule, char Level,
    ArchiveWriteReason Wire, int Folder = -1, int File = -1, bool ParserRefuses = false)
{
    public override string ToString() => Name;
}

/// <summary>
/// The refusal fixtures of TESTS.md §3.2 that the provider rows of §5.4 and the job rows of §5.6 use, built as the table
/// there describes them.
/// </summary>
internal static class CabRefusalFixtures
{
    /// <summary><c>R:ro01a</c>: flag 0x0002 with next strings (CAB-RO-01, level H).</summary>
    internal static byte[] Ro01a() => CabFixtures.B0().Set(13, 0, null, "", "next.cab", "disk").Build();

    /// <summary><c>R:ro04</c>: 16 bytes <c>Random</c> after <c>cbCabinet</c> (CAB-RO-04, level H).</summary>
    internal static byte[] Ro04() => CabFixtures.B0().Trailing(CabFixtureInputs.Random(16)).Build();

    /// <summary><c>R:ro16b</c>: the CAB folder holds 40,015 bytes; the files cover 40,005 (CAB-RO-16, level B).</summary>
    internal static byte[] Ro16b()
    {
        byte[] data = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8, .. new byte[10]];
        return new CabTestBuilder().AddFolder(0, Block.Stored(data[..32768]), Block.Stored(data[32768..]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build();
    }

    /// <summary>
    /// <c>R:ro17a</c>: one LZX CAB folder (window 15) whose one block is vector 2 of <c>CODECS.md</c> §4.6 followed by two
    /// zero bytes, file <c>abc.txt</c> of 3 bytes (CAB-RO-17, level D).
    /// </summary>
    internal static byte[] Ro17a() => new CabTestBuilder().AddFolder(0x0f03, Block.Raw([.. CabLzxDecoderTests.VectorTwo(), 0, 0], 3))
        .AddFile("abc.txt", 0, 0, 3).Build();

    /// <summary><c>R:ro05j</c>: <c>B:bad-csum-2</c> (CAB-RO-05, level D).</summary>
    internal static byte[] Ro05j() => CabFixtures.BadChecksum2();

    /// <summary>The name of the first cabinet of <c>M:SetMszip</c> (CAB-RO-01 whether or not its neighbours are present).</summary>
    internal const string SetMszipFirst = "FileCat.CabSet.Mszip.1.cab";

    /// <summary>The four cabinets of <c>M:SetMszip</c>, in set order.</summary>
    internal static string[] SetMszip => [.. Enumerable.Range(1, 4).Select(part => $"FileCat.CabSet.Mszip.{part}.cab")];

    /// <summary>
    /// Every <c>R:</c> fixture of the table "One fixture per row of plan §4.5" of TESTS.md §3.2, each variant on its own
    /// row, in the order of the table of §5.4. In <c>B0</c>, <c>a.txt</c> is entry 0 and <c>b.txt</c> entry 1 of CAB
    /// folder 0.
    /// </summary>
    internal static IEnumerable<CabRefusalRow> All()
    {
        const ArchiveWriteReason Invalid = ArchiveWriteReason.InvalidArchive, Unsupported = ArchiveWriteReason.UnsupportedFeature;
        int b0Length = CabFixtures.B0().Build().Length;

        // CAB-RO-05, InvalidHeader, level H.
        yield return new("R:ro05a", CabFixtures.B0().Field("coffFiles", checked((uint)b0Length + 1)).Build(), "CAB-RO-05",
            CabRefusal.InvalidHeader, 'H', Invalid, ParserRefuses: true);
        yield return new("R:ro05n", CabFixtures.B0().Set(13, 0, null, "", new string('n', 256), "disk").Build(), "CAB-RO-05",
            CabRefusal.InvalidHeader, 'H', Invalid, ParserRefuses: true);
        yield return new("R:ro05b", CabFixtures.B0().Field("cbCabinet", checked((uint)b0Length + 1)).Build(), "CAB-RO-05",
            CabRefusal.InvalidHeader, 'H', Invalid);
        yield return new("R:ro05c", CabFixtures.B0().Reserve(60001, 0, 0).Build(), "CAB-RO-05", CabRefusal.InvalidHeader, 'H', Invalid);
        yield return new("R:ro05d", CabFixtures.TableCut(), "CAB-RO-05", CabRefusal.InvalidHeader, 'H', Invalid);

        // CAB-RO-01, SetMember, level H.
        yield return new("R:ro01a", Ro01a(), "CAB-RO-01", CabRefusal.SetMember, 'H', Unsupported);
        yield return new("R:ro01b", CabFixtures.B0().Set(13, 1, "previous.cab", "disk", null, "").Build(), "CAB-RO-01",
            CabRefusal.SetMember, 'H', Unsupported);
        foreach (ushort marker in new ushort[] { 0xfffd, 0xfffe, 0xffff })
            yield return new($"R:ro01c 0x{marker:X4}", B0(b: new(Name("b.txt"), marker, 40000, 5)), "CAB-RO-01",
                CabRefusal.SetMember, 'H', Unsupported, -1, 1);

        // CAB-RO-03, UnknownHeaderFlags; CAB-RO-02, ReservedFieldInUse.
        foreach (uint flags in new uint[] { 0x0008, 0x8000 })
            yield return new($"R:ro03 0x{flags:X4}", CabFixtures.B0().Field("flags", flags).Build(), "CAB-RO-03",
                CabRefusal.UnknownHeaderFlags, 'H', Unsupported);
        foreach (string field in new[] { "reserved1", "reserved2", "reserved3" })
            yield return new($"R:ro02 {field}", CabFixtures.B0().Field(field, 1).Build(), "CAB-RO-02",
                CabRefusal.ReservedFieldInUse, 'H', Unsupported);

        // CAB-RO-20, BrokenSignatureReference: a reserve that refers to a signature that is not where it says.
        foreach (var (label, offset, length, after) in new (string, int, uint, int)[]
        {
            ("offset cbCabinet + 8", 8, 56, 64),
            ("area 8 short of the end", 0, 56, 64),
            ("length 1", 0, 1, 64),
            ("length 4 MiB + 8", 0, CabSignatureLocator.MaxBytes + 8, CabSignatureLocator.MaxBytes + 8),
        })
            yield return new($"R:ro20 {label}", SignatureReference(offset, length, after), "CAB-RO-20",
                CabRefusal.BrokenSignatureReference, 'H', Unsupported);

        // CAB-RO-14, SignedWithExtraReserve.
        yield return new("R:ro14a", SignedWithReserve(20, 3), "CAB-RO-14", CabRefusal.SignedWithExtraReserve, 'H', Unsupported);
        byte[] nonzero = CabFixtures.Signed();
        nonzero[CabHeaderBytes + 4 + 12] = 1;
        yield return new("R:ro14b", nonzero, "CAB-RO-14", CabRefusal.SignedWithExtraReserve, 'H', Unsupported);
        yield return new("R:ro14c", SignedWithReserve(24, 0), "CAB-RO-14", CabRefusal.SignedWithExtraReserve, 'H', Unsupported);

        // CAB-RO-04, TrailingData; CAB-RO-07, TooManyCabFolders.
        yield return new("R:ro04", Ro04(), "CAB-RO-04", CabRefusal.TrailingData, 'H', Unsupported);
        var folders = new CabTestBuilder();
        for (ushort i = 0; i < 1025; i++) folders.AddFolder(0).AddFile($"f{i:D4}", i, 0, 0);
        yield return new("R:ro07", folders.Build(), "CAB-RO-07", CabRefusal.TooManyCabFolders, 'H', Unsupported);

        // CAB-RO-09, UnknownCompressionMethod; CAB-RO-08, UnknownCompressionBits; CAB-RO-18, QuantumUnavailable.
        foreach (ushort method in new ushort[] { 0x0004, 0x000f })
            yield return new($"R:ro09 0x{method:X4}", CabFixtures.B0().Field("typeCompress[0]", method).Build(), "CAB-RO-09",
                CabRefusal.UnknownCompressionMethod, 'H', Unsupported, 0);
        foreach (ushort bits in new ushort[] { 0x8000, 0x0100, 0x0101, 0x0e03, 0x1603, 0x1513, 0x3503 })
            yield return new($"R:ro08 0x{bits:X4}", CabFixtures.B0().Field("typeCompress[0]", bits).Build(), "CAB-RO-08",
                CabRefusal.UnknownCompressionBits, 'H', Unsupported, 0);
        foreach (ushort quantum in new ushort[] { 0x0a02, 0x0a82, 0x0972, 0x1672 })
            yield return new($"R:ro08 0x{quantum:X4}", QuantumQ(quantum), "CAB-RO-08", CabRefusal.UnknownCompressionBits, 'H', Unsupported, 0);
        yield return new("R:ro18", CabFixtures.QuantumUnavailable(), "CAB-RO-18", CabRefusal.QuantumUnavailable, 'H', Unsupported, 0);

        // CAB-RO-06, NonStandardLayout, level H.
        yield return new("R:ro06a", CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeFiles, new byte[4]).Build(), "CAB-RO-06",
            CabRefusal.NonStandardLayout, 'H', Unsupported);
        yield return new("R:ro06b", CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeBlocks, new byte[4]).Build(), "CAB-RO-06",
            CabRefusal.NonStandardLayout, 'H', Unsupported);
        yield return new("R:ro06c", B0(first: new(Name("b.txt"), 0, 40000, 5), b: new(Name("a.txt"), 0, 0, 40000)), "CAB-RO-06",
            CabRefusal.NonStandardLayout, 'H', Unsupported, 0, 1);
        yield return new("R:ro06d", new CabTestBuilder().AddFolder(0, Block.Stored("one"u8.ToArray()))
                .AddFolder(0, Block.Stored("two"u8.ToArray())).AddFile("second.txt", 1, 0, 3).AddFile("first.txt", 0, 0, 3).Build(),
            "CAB-RO-06", CabRefusal.NonStandardLayout, 'H', Unsupported, 0, 1);

        // CAB-RO-05, InvalidArchive, level H; CAB-RO-10, CAB-RO-11, CAB-RO-12, CAB-RO-19, CAB-RO-13, CAB-RO-16 (level H).
        yield return new("R:ro05m", B0(b: new(Name("b.txt"), 5, 40000, 5)), "CAB-RO-05", CabRefusal.InvalidArchive, 'H', Invalid, -1, 1);
        yield return new("R:ro10", B0(b: new(Name("b.txt"), 0, 40000, 5, 0x0120)), "CAB-RO-10",
            CabRefusal.UnknownAttributes, 'H', Unsupported, 0, 1);
        yield return new("R:ro11", B0(b: new([0xc0, 0xaf, 0x2e, 0x74, 0x78, 0x74], 0, 40000, 5, 0xa0)), "CAB-RO-11",
            CabRefusal.NameNotUtf8, 'H', Unsupported, 0, 1);
        foreach (byte[] unsafeName in new[]
        {
            Name(@"..\escape.txt"), Name(@"\abs.txt"), Name(@"C:\abs.txt"), Name("a.txt:stream"),
            [0x63, 0x7f, 0x2e, 0x74, 0x78, 0x74], [0x63, 0x81, 0x2e, 0x74, 0x78, 0x74],
        })
            yield return new($"R:ro12 {Convert.ToHexString(unsafeName)}", B0(b: new(unsafeName, 0, 40000, 5)), "CAB-RO-12",
                CabRefusal.UnsafeName, 'H', Unsupported, 0, 1);
        yield return new("R:ro19", B0(first: new(Name("a"), 0, 0, 40000), b: new(Name(@"a\b.txt"), 0, 40000, 5)), "CAB-RO-19",
            CabRefusal.NameClash, 'H', Unsupported, 0, 0);
        yield return new("R:ro13", CabFixtures.OverlapGap("overlap"), "CAB-RO-13", CabRefusal.OverlappingFiles, 'H', Unsupported, 0, 1);
        yield return new("R:ro16a", CabFixtures.OverlapGap("gap"), "CAB-RO-16", CabRefusal.UnownedBytes, 'H', Unsupported, 0, 1);
        byte[] leading = [.. new byte[10], .. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        yield return new("R:ro16c", new CabTestBuilder().AddFolder(0, Block.Stored(leading[..32768]), Block.Stored(leading[32768..]))
                .AddFile("a.txt", 0, 10, 40000).AddFile("b.txt", 0, 40010, 5).Build(), "CAB-RO-16",
            CabRefusal.UnownedBytes, 'H', Unsupported, 0, 0);

        // CAB-RO-05, InvalidArchive, level B.
        yield return new("R:ro05r", CabFixtures.RunOutOfBounds(pastEnd: false), "CAB-RO-05", CabRefusal.InvalidArchive, 'B', Invalid, 0);
        yield return new("R:ro05e", B0(blocks: (first, second) => [first.CbUncomp(0), second]), "CAB-RO-05",
            CabRefusal.InvalidArchive, 'B', Invalid, 0);
        yield return new("R:ro05f", new CabTestBuilder().AddFolder(0, Block.Raw(CabFixtureInputs.Lines(100), 101))
            .AddFile("f.txt", 0, 0, 101).Build(), "CAB-RO-05", CabRefusal.InvalidArchive, 'B', Invalid, 0);
        yield return new("R:ro05g", new CabTestBuilder().AddFolder(1, Block.Raw("CK"u8.ToArray(), 32769))
            .AddFile("g.txt", 0, 0, 32769).Build(), "CAB-RO-05", CabRefusal.InvalidArchive, 'B', Invalid, 0);
        yield return new("R:ro05h", CabFixtures.B0().Field("cCFData[0]", 3).Build(), "CAB-RO-05", CabRefusal.InvalidArchive, 'B', Invalid, 0);
        yield return new("R:ro05i", B0(b: new(Name("b.txt"), 0, 40000, 10)), "CAB-RO-05", CabRefusal.InvalidArchive, 'B', Invalid, 0, 1);

        // CAB-RO-06, NonStandardLayout, level B; CAB-RO-15, OversizedBlock; CAB-RO-16, UnownedBytes, level B.
        yield return new("R:ro06e", CabFixtures.B1().Gap(CabTestBuilder.GapPlace.BetweenFolders, new byte[8], 0).Build(), "CAB-RO-06",
            CabRefusal.NonStandardLayout, 'B', Unsupported, 1);
        yield return new("R:ro06f", CabFixtures.B1().Gap(CabTestBuilder.GapPlace.AfterBlocks, new byte[8]).Build(), "CAB-RO-06",
            CabRefusal.NonStandardLayout, 'B', Unsupported, 2);
        yield return new("R:ro06s", CabFixtures.ShortFrames(), "CAB-RO-06", CabRefusal.NonStandardLayout, 'B', Unsupported, 0);
        yield return new("R:ro15a", Ro15a(), "CAB-RO-15", CabRefusal.OversizedBlock, 'B', Unsupported, 0);
        yield return new("R:ro15b", Ro15b(), "CAB-RO-15", CabRefusal.OversizedBlock, 'B', Unsupported, 0);
        yield return new("R:ro16b", Ro16b(), "CAB-RO-16", CabRefusal.UnownedBytes, 'B', Unsupported, 0);

        // Level D: no finding of either classifier.
        yield return new("R:ro05j", Ro05j(), "CAB-RO-05", CabRefusal.InvalidArchive, 'D', Invalid);
        yield return new("R:ro05k", Ro05k(), "CAB-RO-05", CabRefusal.InvalidArchive, 'D', Invalid);
        yield return new("R:ro17a", Ro17a(), "CAB-RO-17", CabRefusal.UnusedBlockBytes, 'D', Unsupported);
        yield return new("R:ro17n", Ro17n(), "CAB-RO-17", CabRefusal.UnusedBlockBytes, 'D', Unsupported);
        yield return new("R:ro17m", CabFixtures.MszipTrailing(), "CAB-RO-17", CabRefusal.UnusedBlockBytes, 'D', Unsupported);
    }

    /// <summary>The fixed header (36 bytes) that the reserve fields follow (<c>FORMAT.md</c> A.2).</summary>
    private const int CabHeaderBytes = 36;

    private static byte[] Name(string name) => System.Text.Encoding.UTF8.GetBytes(name);

    /// <summary>
    /// <c>B0</c> with its two entries or its two blocks replaced: the same 40,005 bytes of <c>a.txt</c> and <c>bravo</c>
    /// in blocks of 32,768 and 7,237 bytes.
    /// </summary>
    private static byte[] B0(CabTestBuilder.Entry? first = null, CabTestBuilder.Entry? b = null,
        Func<Block, Block, Block[]>? blocks = null)
    {
        byte[] content = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        Block one = Block.Stored(content[..32768]), two = Block.Stored(content[32768..]);
        return new CabTestBuilder().AddFolder(0, blocks?.Invoke(one, two) ?? [one, two])
            .AddFile(first ?? new(Name("a.txt"), 0, 0, 40000))
            .AddFile(b ?? new(Name("b.txt"), 0, 40000, 5)).Build();
    }

    /// <summary>
    /// <c>R:ro20</c>: <c>B0</c> with a 20-byte reserve that begins <c>00 00 10 00</c> (it refers to a signature),
    /// <paramref name="after"/> zero bytes after the cabinet, the signature offset <c>cbCabinet</c> +
    /// <paramref name="offsetFromEnd"/> and the length <paramref name="length"/>.
    /// </summary>
    private static byte[] SignatureReference(int offsetFromEnd, uint length, int after)
    {
        byte[] reserve = new byte[20];
        reserve[2] = 0x10;
        int cabinet = CabFixtures.B0().Reserve(20, 0, 0, reserve).Build().Length;
        BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(4), checked((uint)(cabinet + offsetFromEnd)));
        BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(8), length);
        return CabFixtures.B0().Reserve(20, 0, 0, reserve).Trailing(new byte[after]).Build();
    }

    /// <summary>
    /// <c>R:ro14a</c> and <c>R:ro14c</c>: <c>S:structural</c>, with the reserve sizes (<paramref name="header"/>,
    /// <paramref name="folder"/>, 0) and the signature area of TESTS.md §3.6 at <c>cbCabinet</c>, reaching the end of the
    /// file (<c>FORMAT.md</c> A.9).
    /// </summary>
    private static byte[] SignedWithReserve(ushort header, byte folder)
    {
        byte[] reserve = new byte[header];
        reserve[2] = 0x10;
        byte[] unsigned = CabFixtures.B0().Reserve(header, folder, 0, reserve).Build();
        int cabinet = unsigned.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(4), checked((uint)cabinet));
        // The area's length is not part of the signed digest, so the signature is computed once with it in place.
        int area = (CabSignedFixture.Build(unsigned).Length + 7) & ~7;
        BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(8), checked((uint)area));
        byte[] cabinetBytes = CabFixtures.B0().Reserve(header, folder, 0, reserve).Build();
        byte[] signature = CabSignedFixture.Build(cabinetBytes);
        if (((signature.Length + 7) & ~7) != area) throw new InvalidOperationException("The signature area changed its length.");
        return [.. cabinetBytes, .. signature, .. new byte[area - signature.Length]];
    }

    /// <summary><c>B:quantum-q</c> with the <c>typeCompress</c> of its Quantum CAB folder set to <paramref name="value"/>.</summary>
    private static byte[] QuantumQ(ushort value) => new CabTestBuilder()
        .AddFolder(value, Block.Raw([0], 1)).AddFolder(0, Block.Stored([6]))
        .AddFile("q.bin", 0, 0, 1).AddFile("s.txt", 1, 0, 1).Build();

    /// <summary><c>R:ro15a</c>: an LZX block followed by zero bytes to <c>cbData</c> 38,913 (one more than C-CAB-BLOCK-LZX).</summary>
    private static byte[] Ro15a()
    {
        Block source = Block.LzxRaw("abc"u8.ToArray());
        return new CabTestBuilder().AddFolder(0x0f03, source with { Payload = [.. source.Payload, .. new byte[38913 - source.Payload.Length]] })
            .AddFile("abc.txt", 0, 0, 3).Build();
    }

    /// <summary>
    /// <c>R:ro15b</c>: an MSZIP block (EX5-1) of <c>CK</c>, an empty fixed-Huffman deflate block and two stored deflate
    /// blocks that hold one frame of 32,768 bytes: <c>cbData</c> 32,781, one more than C-CAB-BLOCK-MSZIP.
    /// </summary>
    private static byte[] Ro15b()
    {
        byte[] frame = CabFixtureInputs.Lines(32768);
        var deflate = new DeflateTestBits();
        deflate.StartFixed(final: false);
        deflate.EndFixed();
        deflate.Stored(frame.AsSpan(0, 16384), final: false);
        deflate.Stored(frame.AsSpan(16384), final: true);
        byte[] payload = [.. "CK"u8, .. deflate.ToArray()];
        if (payload.Length != 32781) throw new InvalidOperationException("Unexpected MSZIP block size.");
        return new CabTestBuilder().AddFolder(1, Block.Raw(payload, frame.Length)).AddFile("frame.txt", 0, 0, 32768).Build();
    }

    /// <summary><c>R:ro05k</c>: an MSZIP block with the checksum 0 whose deflate stream lacks its last byte.</summary>
    private static byte[] Ro05k()
    {
        byte[] plain = CabFixtureInputs.Lines(1000);
        Block whole = Block.Mszip(plain);
        return new CabTestBuilder().AddFolder(1, Block.Raw(whole.Payload[..^1], plain.Length).Checksum(0))
            .AddFile("k.txt", 0, 0, 1000).Build();
    }

    /// <summary>
    /// <c>R:ro17n</c>: <c>B1</c> with one zero byte after the first payload of its LZX CAB folder (checksum recomputed by
    /// the builder).
    /// </summary>
    private static byte[] Ro17n()
    {
        byte[] m1 = CabFixtureInputs.Lines(50000, 101), m2 = CabFixtureInputs.Lines(10, 102), m3 = CabFixtureInputs.Lines(20000, 103);
        byte[] l1 = CabFixtureInputs.Lines(70000, 104), l2 = CabFixtureInputs.Lines(5, 105);
        byte[] s1 = CabFixtureInputs.Lines(5, 106), s2 = CabFixtureInputs.Lines(40000, 107);
        Block[] lzx = ((byte[])[.. l1, .. l2]).Chunk(32768).Select((frame, index) => Block.LzxRaw(frame, index == 0)).ToArray();
        lzx[0] = lzx[0] with { Payload = [.. lzx[0].Payload, 0] };
        return new CabTestBuilder()
            .AddFolder(1, ((byte[])[.. m1, .. m2, .. m3]).Chunk(32768).Select(Block.Mszip).ToArray())
            .AddFolder(0x1003, lzx)
            .AddFolder(0, ((byte[])[.. s1, .. s2]).Chunk(32768).Select(Block.Stored).ToArray())
            .AddFile(@"m\one.txt", 0, 0, 50000).AddFile(@"m\two.txt", 0, 50000, 10).AddFile(@"m\three.txt", 0, 50010, 20000)
            .AddFile(@"l\one.bin", 1, 0, 70000).AddFile(@"l\two.bin", 1, 70000, 5)
            .AddFile(@"s\one.txt", 2, 0, 5).AddFile(@"s\two.txt", 2, 5, 40000).Build();
    }
}
