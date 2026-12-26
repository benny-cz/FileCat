using System.Buffers.Binary;
using System.Text.Json;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Token = FileCat.Tests.LzxTestStream.Token;

namespace FileCat.Tests;

internal static class CabFixtures
{
    internal static string FixtureDirectory => Path.Combine(AppContext.BaseDirectory, "TestData", "Archives");
    internal static string Committed(string name) => Path.Combine(FixtureDirectory, name);
    internal static JsonDocument Pins() => JsonDocument.Parse(File.ReadAllBytes(Committed("FileCat.Cab.json")));

    internal static CabTestBuilder B0()
    {
        byte[] bytes = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(0, Block.Stored(bytes[..32768]), Block.Stored(bytes[32768..]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5);
    }

    internal static CabTestBuilder B1()
    {
        byte[] m1 = CabFixtureInputs.Lines(50000, 101), m2 = CabFixtureInputs.Lines(10, 102), m3 = CabFixtureInputs.Lines(20000, 103);
        byte[] l1 = CabFixtureInputs.Lines(70000, 104), l2 = CabFixtureInputs.Lines(5, 105);
        byte[] s1 = CabFixtureInputs.Lines(5, 106), s2 = CabFixtureInputs.Lines(40000, 107);
        return new CabTestBuilder()
            .AddFolder(1, Joined(m1, m2, m3).Chunk(32768).Select(Block.Mszip).ToArray())
            .AddFolder(0x1003, Joined(l1, l2).Chunk(32768).Select((frame, index) => Block.LzxRaw(frame, index == 0)).ToArray())
            .AddFolder(0, Joined(s1, s2).Chunk(32768).Select(Block.Stored).ToArray())
            .AddFile(@"m\one.txt", 0, 0, 50000).AddFile(@"m\two.txt", 0, 50000, 10).AddFile(@"m\three.txt", 0, 50010, 20000)
            .AddFile(@"l\one.bin", 1, 0, 70000).AddFile(@"l\two.bin", 1, 70000, 5)
            .AddFile(@"s\one.txt", 2, 0, 5).AddFile(@"s\two.txt", 2, 5, 40000);
    }

    internal static CabTestBuilder Empties() => B1()
        .AddFolder(1, Block.Mszip("ten letters"u8.ToArray()))
        .AddFile("e/data.txt", 3, 0, 11)
        .AddFile("e/zero1.txt", 3, 11, 0)
        .AddFile("e/zero2.txt", 3, 11, 0);

    internal static CabTestBuilder DataAndEmpty() => new CabTestBuilder()
        .AddFolder(0, Block.Stored("data"u8.ToArray()))
        .AddFile("d.txt", 0, 0, 4).AddFile("z.txt", 0, 4, 0);

    internal static CabTestBuilder LastEmpty() => new CabTestBuilder()
        .AddFolder(0x1203, Block.LzxRaw(CabFixtureInputs.Lines(100)))
        .AddFolder(0).AddFile("text.txt", 0, 0, 100)
        .AddFile("empty.txt", 1, 0, 0);

    internal static CabTestBuilder Folders1024()
    {
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored([1, 2]))
            .AddFile("a0", 0, 0, 1).AddFile("b0", 0, 1, 1);
        for (ushort i = 1; i < 1024; i++)
            builder.AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D4}", i, 0, 1);
        return builder;
    }

    internal static CabTestBuilder PlanAttributes() => new CabTestBuilder()
        .AddFolder(0, Block.Stored(CabFixtureInputs.Lines(25)))
        .AddFile("old-ro.txt", 0, 0, 5, 0x01)
        .AddFile("old-all.txt", 0, 5, 5, 0xE7)
        .AddFile("old-exec.txt", 0, 10, 5, 0x40)
        .AddFile("old-c6.txt", 0, 15, 5, 0xC6)
        .AddFile("old-none.txt", 0, 20, 5, 0x00, 0, 0xFFFF);

    /// <summary>
    /// P:names (TESTS.md §5.3): one stored CAB folder with eight files of 5 bytes and the stored names of the rename
    /// table, the name flag (0x80) set where the table says. The other attribute bits are not a new file's 0x20, so a
    /// rename that keeps them is told from one that resets them.
    /// </summary>
    internal static CabTestBuilder PlanNames()
    {
        (string Hex, bool Utf8, ushort Attributes)[] names =
        [
            ("636166E95C612E747874", false, 0x21), // café\a.txt
            ("636166E95C9E2E747874", false, 0x22), // café\ž.txt (Windows-1252)
            ("7468C3A95C612E747874", true, 0x24), // thé\a.txt
            ("C3A92E747874", true, 0x61), // é.txt
            ("612E747874", false, 0x41), // a.txt
            ("6469722F612E747874", false, 0x27), // dir/a.txt, stored with "/"
            ("706C61696E2E747874", false, 0x01), // plain.txt
            ("74E92E747874", false, 0x60), // té.txt (Windows-1252)
        ];
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(CabFixtureInputs.Lines(5 * names.Length)));
        for (int i = 0; i < names.Length; i++)
            builder.AddFile(new CabTestBuilder.Entry(Convert.FromHexString(names[i].Hex), 0, (uint)(5 * i), 5,
                (ushort)(names[i].Attributes | (names[i].Utf8 ? 0x80 : 0))));
        return builder;
    }

    /// <summary>P:reserve-header: <c>B0</c> with the reserve sizes (40, 0, 0) and 40 reserve bytes of <c>Random</c>.</summary>
    internal static CabTestBuilder PlanReserveHeader() => B0().Reserve(40, 0, 0, PlanHeaderReserve);
    internal static byte[] PlanHeaderReserve => CabFixtureInputs.Random(40);

    /// <summary>P:set-fields: <c>B0</c> with <c>setID</c> 0x1234 and <c>iCabinet</c> 7 and no set flag.</summary>
    internal static CabTestBuilder PlanSetFields() => B0().Field("setID", 0x1234).Field("iCabinet", 7);

    /// <summary>B:files-65535: 65,535 file entries, of which the last has the CAB folder's one byte.</summary>
    internal static CabTestBuilder Files65535()
    {
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored([7]));
        for (int i = 0; i < 65534; i++) builder.AddFile(FormattableString.Invariant($"{i:D5}.txt"), 0, 0, 0);
        return builder.AddFile("65534.txt", 0, 0, 1);
    }

    internal static byte[] Signed() => B0().Sign(CabSignedFixture.Build).Build();
    internal static byte[] InstallShield()
    {
        byte[] bytes = new byte[64];
        "ISc("u8.CopyTo(bytes);
        return bytes;
    }
    internal static byte[] TableCut() => B0().Field("cFiles", 3).Build();
    internal static byte[] Name256() => B0().AddFile(new string('z', 256), 0, 40005, 0).Build();
    internal static byte[] NameEmpty() => B0().AddFile("", 0, 40005, 0).Build();

    internal static byte[] BadRange(ushort folder) => new CabTestBuilder()
        .AddFolder(0, Block.Stored([1, 2, 3])).AddFile("a.txt", 0, 0, 2)
        .AddFile("b.txt", folder, 2, 2).Build();

    internal static byte[] UnsupportedMethod(ushort method) => new CabTestBuilder()
        .AddFolder(method, Block.Stored([5])).AddFile("data", 0, 0, 1)
        .AddFile("empty", 0, 1, 0).Build();

    internal static byte[] QuantumUnavailable() => new CabTestBuilder()
        .AddFolder(0x0a72, Block.Raw([0], 1)).AddFolder(0, Block.Stored([6]))
        .AddFile("q.bin", 0, 0, 1).AddFile("s.txt", 1, 0, 1).Build();

    internal static byte[] DamagedBlocks(ushort method)
    {
        byte[] content = CabFixtureInputs.Lines(32768);
        Block[] blocks = Enumerable.Range(0, 3).Select(i => method switch
        {
            0 => Block.Stored(content),
            1 => Block.Mszip(content),
            _ => Block.LzxRaw(content, firstFrame: i == 0),
        }).ToArray();
        var builder = new CabTestBuilder().AddFolder(method, blocks);
        for (int i = 0; i < blocks.Length; i++) builder.AddFile($"f{i}", 0, (uint)(i * content.Length), (uint)content.Length);
        byte[] bytes = builder.Build();
        bytes[CabTestParser.Parse(bytes).Folders[0].Blocks[1].Start + 8] ^= 1;
        return bytes;
    }

    internal static byte[] BadUtf8()
    {
        byte[] content = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(0, Block.Stored(content[..32768]), Block.Stored(content[32768..]))
            .AddFile("a.txt", 0, 0, 40000)
            .AddFile(new CabTestBuilder.Entry([0xC0, 0xAF, 0x2E, 0x74, 0x78, 0x74], 0, 40000, 5, 0xA0)).Build();
    }

    internal static byte[] Slash()
    {
        byte[] content = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(0, Block.Stored(content[..32768]), Block.Stored(content[32768..]))
            .AddFile("dir/a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build();
    }

    internal static byte[] ShortFrames()
    {
        byte[] content = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(1, content.Chunk(5000).Select(Block.Mszip).ToArray())
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build();
    }

    internal static byte[] RunOutOfBounds(bool pastEnd, bool reserved = false)
    {
        var first = Block.Stored(new byte[1000]);
        var second = Block.Stored(Enumerable.Repeat((byte)7, 1000).ToArray());
        var builder = new CabTestBuilder();
        if (reserved) builder.Reserve(0, 0, 5);
        builder.AddFolder(0, reserved ? first.Reserve([1, 2, 3, 4, 5]) : first)
            .AddFolder(0, reserved ? second.Reserve([6, 7, 8, 9, 10]) : second)
            .AddFile("one", 0, 0, 1000).AddFile("two", 1, 0, 1000);
        return builder.Field(pastEnd ? "cCFData[1]" : "cCFData[0]", reserved ? 78u : 127u).Build();
    }

    internal static byte[] Block40000() => new CabTestBuilder()
        .AddFolder(0, Block.Stored(new byte[40000])).AddFile("data", 0, 0, 40000).Build();

    internal static byte[] CabinetLength(int change)
    {
        byte[] bytes = B0().Build();
        int length = change == int.MinValue ? 0 : bytes.Length + change;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), checked((uint)length));
        return bytes;
    }

    internal static byte[] ControlNames() => B0()
        .AddFile(new CabTestBuilder.Entry([0x63, 0x7f, 0x2e, 0x74, 0x78, 0x74], 0, 0, 1))
        .AddFile(new CabTestBuilder.Entry([0x63, 0x81, 0x2e, 0x74, 0x78, 0x74], 0, 1, 1)).Build();

    internal static byte[] NotesAll() => new CabTestBuilder().AddFolder(0, Block.Stored([5, 6, 7, 8]))
        .AddFile(new CabTestBuilder.Entry([0x63, 0x61, 0x66, 0xe9, 0x2e, 0x74, 0x78, 0x74], 0, 0, 1))
        .AddFile(new CabTestBuilder.Entry([0xc0, 0xaf, 0x2e, 0x74, 0x78, 0x74], 0, 1, 1, 0xa0))
        .AddFile(@"d\one", 0, 2, 1).AddFile(@"d\two", 0, 3, 1)
        .Sign(CabSignedFixture.Build).Build();

    internal static byte[] OverlapGap(string variant)
    {
        if (variant is not ("overlap" or "gap" or "unknown-bits")) throw new ArgumentOutOfRangeException(nameof(variant));
        byte[] plain = [.. CabFixtureInputs.Lines(40000), .. (variant == "gap" ? new byte[10] : []), .. "bravo"u8];
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(plain[..32768]), Block.Stored(plain[32768..]))
            .AddFile("a.txt", 0, 0, 40000)
            .AddFile("b.txt", 0, variant == "overlap" ? 39995u : variant == "gap" ? 40010u : 40000u,
                5, variant == "unknown-bits" ? (ushort)0x0120 : (ushort)0x20);
        if (variant == "unknown-bits") builder.Field("flags", 0x0008);
        return builder.Build();
    }

    internal static byte[] MszipTrailing()
    {
        byte[] plain = CabFixtureInputs.Lines(50000);
        Block first = Block.Mszip(plain[..32768]);
        Block second = Block.Mszip(plain[32768..]);
        return new CabTestBuilder().AddFolder(1, first with { Payload = [.. first.Payload, 0, 0] },
                second with { Payload = [.. second.Payload, 0xff] })
            .AddFile("first.bin", 0, 0, 32768).AddFile("second.bin", 0, 32768, 17232).Build();
    }

    internal static byte[] Oversized(ushort method)
    {
        if (method == 1)
        {
            byte[] plain = CabFixtureInputs.Lines(32768);
            using var payload = new MemoryStream();
            payload.Write("CK"u8);
            int offset = 0;
            Span<byte> header = stackalloc byte[4];
            foreach (int length in new[] { 1024, 1024, 30720 })
            {
                payload.WriteByte((byte)(offset + length == plain.Length ? 1 : 0));
                BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)length);
                BinaryPrimitives.WriteUInt16LittleEndian(header[2..], unchecked((ushort)~length));
                payload.Write(header);
                payload.Write(plain.AsSpan(offset, length));
                offset += length;
            }
            if (payload.Length != 32785) throw new InvalidOperationException("Unexpected MSZIP block size.");
            return new CabTestBuilder().AddFolder(1, Block.Raw(payload.ToArray(), plain.Length))
                .AddFile("data", 0, 0, (uint)plain.Length).Build();
        }
        byte[] lzxPlain = "abc"u8.ToArray();
        Block source = Block.LzxRaw(lzxPlain);
        Block block = source with { Payload = [.. source.Payload, .. new byte[40000 - source.Payload.Length]] };
        return new CabTestBuilder().AddFolder(method, block).AddFile("data", 0, 0, (uint)lzxPlain.Length).Build();
    }

    internal static byte[] ChecksumComputesZero() => new CabTestBuilder()
        .AddFolder(0, Block.Stored([4, 0, 4, 0]).Checksum(0))
        .AddFile("z.bin", 0, 0, 4).Build();

    internal static byte[] BlockZero() => new CabTestBuilder()
        .AddFolder(0, Block.Stored([1]), Block.Stored([2]).CbUncomp(0))
        .AddFile("one", 0, 0, 1).AddFile("two", 0, 1, 1).Build();

    internal static byte[] ReserveGarbage(bool wrongChecksum)
    {
        byte[] plain = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        var random = new Random(23);
        Block[] blocks = plain.Chunk(32768).Select(chunk =>
        {
            int length = Block.Mszip(chunk).Payload.Length;
            byte[] payload = new byte[length];
            random.NextBytes(payload);
            payload[0] = 0x43; payload[1] = 0x4b; payload[2] = 7;
            return Block.Raw(payload, chunk.Length).Reserve([1, 2, 3, 4]).Checksum(wrongChecksum ? 1u : 0u);
        }).ToArray();
        return new CabTestBuilder().Reserve(8, 0, 4).AddFolder(1, blocks)
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build();
    }

    internal static byte[] UnsafeNames()
    {
        string[] names = [@"\abs.txt", @"..\escape.txt", @"C:\abs.txt", "a.txt:stream",
            "ctl\u0001.txt", "CON", "dot.", "space ", "safe.txt"];
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored([7]));
        foreach (string name in names) builder.AddFile(name, 0, 0, 1);
        return builder.Build();
    }

    internal static byte[] SingleFileFolders(string variant)
    {
        if (variant is not ("plain" or "zero-length" or "large-length" or "reserve"))
            throw new ArgumentOutOfRangeException(nameof(variant));
        bool reserve = variant == "reserve";
        var builder = new CabTestBuilder();
        if (reserve) builder.Reserve(0, 0, 4);
        builder.AddFolder(1, reserve ? Block.Mszip([5]).Reserve([1, 2, 3, 4]) : Block.Mszip([5]))
            .AddFolder(0x0f03, reserve ? Block.LzxRaw([6]).Reserve([5, 6, 7, 8]) : Block.LzxRaw([6]))
            .AddFolder(0, reserve ? Block.Stored([7]).Reserve([9, 10, 11, 12]) : Block.Stored([7]))
            .AddFile("m.bin", 0, 0, 1).AddFile("l.bin", 1, 0, 1).AddFile("s.bin", 2, 0, 1);
        if (variant == "zero-length") builder.Field("cbCabinet", 0);
        if (variant == "large-length") builder.Field("cbCabinet", uint.MaxValue);
        return builder.Build();
    }

    internal static byte[] CacheShort(bool badLastBlock)
    {
        byte[] plain = CabFixtureInputs.Lines(90000);
        byte[] bytes = new CabTestBuilder().AddFolder(0, Block.Stored(plain[..32768]),
                Block.Stored(plain[32768..65536]), Block.Stored(plain[65536..]))
            .AddFile("first.bin", 0, 0, 20000).AddFile("second.bin", 0, 20000, 20000).Build();
        if (badLastBlock)
        {
            int start = CabTestParser.Parse(bytes).Folders[0].Blocks[2].Start;
            bytes[start + 8] ^= 1;
        }
        return bytes;
    }

    internal static byte[] CacheClaim()
    {
        byte[] plain = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        return new CabTestBuilder().AddFolder(0, Block.Stored(plain[..32768]), Block.Stored(plain[32768..]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 16777000, 5).Build();
    }

    internal static byte[] LzxOddFrame(string variant)
    {
        if (variant is not ("sound" or "early" or "none")) throw new ArgumentOutOfRangeException(nameof(variant));
        byte[] plain = new byte[65536];
        new Random(23).NextBytes(plain);
        var frames = LzxTestStream.Build(15, [32768, 32768],
            [LzxTestStream.Block.Raw(plain[..1]), LzxTestStream.Block.Raw(plain[1..32768]),
                LzxTestStream.Block.Raw(plain[32768..])]);
        byte[] first = variant == "early" ? [.. frames[0].Payload, 0] : frames[0].Payload;
        byte[] second = variant == "sound" ? frames[1].Payload : frames[1].Payload[1..];
        return new CabTestBuilder().AddFolder(0x0f03, Block.Raw(first, 32768), Block.Raw(second, 32768))
            .AddFile("a.bin", 0, 0, 32768).AddFile("b.bin", 0, 32768, 32768).Build();
    }

    internal static byte[] CacheReverse()
    {
        byte[] plain = CabFixtureInputs.Lines(100000);
        var builder = new CabTestBuilder().AddFolder(0, plain.Chunk(32768).Select(Block.Stored).ToArray());
        for (int i = 0; i < 1000; i++) builder.AddFile($"f{i:D4}.bin", 0, (uint)((999 - i) * 100), 100);
        return builder.Build();
    }

    internal static byte[] CacheOver(bool atLimit, bool badBlock = false)
    {
        var builder = new CabTestBuilder().AddFolder(0x0f03, Block.Lzx(HighExpansionLzx(513)))
            .AddFile("first.bin", 0, 0, 100)
            .AddFile("last.bin", 0, atLimit ? 16777116u : 16777117u, 100);
        byte[] bytes = builder.Build();
        if (badBlock)
        {
            int start = CabTestParser.Parse(bytes).Folders[0].Blocks[299].Start;
            bytes[start + 8] ^= 1;
        }
        return bytes;
    }

    internal static byte[] Damaged250()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 250; i++)
            builder.AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D3}.bin", (ushort)i, 0, 1);
        byte[] bytes = builder.Build();
        foreach (var folder in CabTestParser.Parse(bytes).Folders) bytes[folder.Blocks[0].Start + 8] ^= 1;
        return bytes;
    }

    internal static byte[] Folders70()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 70; i++)
            builder.AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D2}.bin", (ushort)i, 0, 1);
        return builder.Build();
    }

    internal static byte[] RunShared()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 4096; i++)
            builder.AddFolder(0, Block.Stored(new byte[1000]))
                .AddFile($"bad{i:D4}.bin", (ushort)i, 0, 1000);
        builder.AddFolder(0, Block.Stored([7])).AddFile("ok.txt", 4096, 0, 1);
        byte[] bytes = builder.Build();
        uint shared = checked((uint)CabTestParser.Parse(bytes).Folders[0].Start);
        for (int i = 1; i < 4096; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36 + 8 * i), shared);
        return bytes;
    }

    internal static byte[][] SetTwo(ushort method, string name)
    {
        if (method is not (0 or 1 or 0x0f03)) throw new ArgumentOutOfRangeException(nameof(method));
        byte[] plain = CabFixtureInputs.Lines(105000);
        byte[][] frames = plain.Chunk(32768).ToArray();
        Block[] blocks = frames.Select((frame, index) => method switch
        {
            0 => Block.Stored(frame),
            1 => Block.Mszip(frame),
            _ => Block.LzxRaw(frame, index == 0),
        }).ToArray();
        Block[] split = Block.Split(blocks[1], Math.Max(1, blocks[1].Payload.Length / 2));
        return CabTestBuilder.BuildSet(42,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(method, blocks[0], split[0])
                .AddFile("x.txt", 0xfffe, 0, 60000).AddFile("y.txt", 0xfffe, 60000, 40000)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(method, split[1], blocks[2], blocks[3])
                .AddFile("x.txt", 0xfffd, 0, 60000).AddFile("y.txt", 0xfffd, 60000, 40000)
                .AddFile("z.txt", 0, 100000, 5000)));
    }

    internal static byte[][] SetTwoVariant(string name, string variant)
    {
        byte[][] parts = SetTwo(1, name);
        var first = CabTestParser.Parse(parts[0]);
        var second = CabTestParser.Parse(parts[1]);
        int folder = second.Header.HeaderEnd;
        int firstContinuation = second.Entries[0].Start;
        int yContinuation = second.Entries[1].Start;
        switch (variant)
        {
            case "split-zero":
                BinaryPrimitives.WriteUInt32LittleEndian(parts[0].AsSpan(first.Folders[0].Blocks[1].Start), 0);
                break;
            case "split-bad":
                parts[1][second.Folders[0].Blocks[0].Start + 8] ^= 1;
                break;
            case "other-id":
                BinaryPrimitives.WriteUInt16LittleEndian(parts[1].AsSpan(32), 43);
                break;
            case "skip-index":
                BinaryPrimitives.WriteUInt16LittleEndian(parts[1].AsSpan(34), 2);
                break;
            case "no-flag":
                BinaryPrimitives.WriteUInt16LittleEndian(parts[1].AsSpan(30), 0);
                break;
            case "not-cabinet":
                parts[1] = "This is not a cabinet."u8.ToArray();
                break;
            case "other-method":
                BinaryPrimitives.WriteUInt16LittleEndian(parts[1].AsSpan(folder + 6), 0);
                break;
            case "other-entry-name": parts[1][yContinuation + 16] = (byte)'q'; break;
            case "other-entry-size": BinaryPrimitives.WriteUInt32LittleEndian(parts[1].AsSpan(yContinuation), 40001); break;
            case "other-entry-offset": BinaryPrimitives.WriteUInt32LittleEndian(parts[1].AsSpan(yContinuation + 4), 60001); break;
            case "other-entry-date": parts[1][yContinuation + 10] ^= 1; break;
            case "other-entry-time": parts[1][yContinuation + 12] ^= 1; break;
            case "other-entry-attributes": parts[1][yContinuation + 14] ^= 1; break;
            case "order":
                byte[] x = parts[1].AsSpan(firstContinuation, yContinuation - firstContinuation).ToArray();
                byte[] y = parts[1].AsSpan(yContinuation, second.Entries[2].Start - yContinuation).ToArray();
                if (x.Length != y.Length) throw new InvalidOperationException("Unequal continuation entry sizes.");
                y.CopyTo(parts[1].AsSpan(firstContinuation));
                x.CopyTo(parts[1].AsSpan(yContinuation));
                break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }
        return parts;
    }

    internal static byte[][] SetCount(string name)
    {
        byte[][] parts = SetTwo(1, name);
        Block[] blocks = CabTestParser.Parse(parts[1]).Folders[0].Blocks
            .Select(block => Block.Raw(block.Payload, block.Plain)).ToArray();
        parts[1] = new CabTestBuilder().Set(42, 1, $"{name}.1.cab", "Disk1", null, "Disk3")
            .AddFolder(1, blocks).AddFile("x.txt", 0xfffd, 0, 60000)
            .AddFile("z.txt", 0, 100000, 5000).Build();
        return parts;
    }

    internal static byte[][] SetThree(string name)
    {
        byte[] plain = CabFixtureInputs.Lines(100000);
        return CabTestBuilder.BuildSet(42,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(1, Block.Mszip(plain[..32768]))
                .AddFile("big.bin", 0xfffe, 0, 100000)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(1, Block.Mszip(plain[32768..65536]))
                .AddFile("big.bin", 0xffff, 0, 100000)),
            new($"{name}.3.cab", new CabTestBuilder().AddFolder(1, Block.Mszip(plain[65536..98304]),
                    Block.Mszip(plain[98304..]))
                .AddFile("big.bin", 0xfffd, 0, 100000), $"{name}.1.cab"));
    }

    internal static byte[][] SetNoLeadBack()
    {
        byte[] plain = CabFixtureInputs.Lines(105000);
        Block[] blocks = plain.Chunk(32768).Select(Block.Stored).ToArray();
        Block[] split = Block.Split(blocks[1], 16384);
        return [
            new CabTestBuilder().Set(42, 0, null, "", "w.cab", "Disk2")
                .AddFolder(0, blocks[0], split[0])
                .AddFile("x.txt", 0xfffe, 0, 60000).AddFile("y.txt", 0xfffe, 60000, 40000).Build(),
            new CabTestBuilder().Set(42, 1, "x.cab", "Disk1", null, "")
                .AddFolder(0, split[1], blocks[2], blocks[3]).AddFolder(0, Block.Stored([9]))
                .AddFile("x.txt", 0xfffd, 0, 60000).AddFile("y.txt", 0xfffd, 60000, 40000)
                .AddFile("z.txt", 0, 100000, 5000).AddFile("own.txt", 1, 0, 1).Build(),
        ];
    }

    internal static byte[][] SetUnsafeName(string invalidName, bool previous, byte? invalidByte = null)
    {
        string neighbour = invalidByte is null ? invalidName : "x.cab";
        byte[] selected = (previous
            ? new CabTestBuilder().Set(42, 1, neighbour, "Disk1", null, "")
            : new CabTestBuilder().Set(42, 0, null, "", neighbour, "Disk2"))
            .AddFolder(0, Block.Stored([5])).AddFile("p.txt", 0, 0, 1).Build();
        if (invalidByte is { } value) selected[36] = value;
        byte[] ordinary = (previous
            ? new CabTestBuilder().Set(42, 0, null, "", "p.cab", "Disk2")
            : new CabTestBuilder().Set(42, 1, "p.cab", "Disk1", null, ""))
            .AddFolder(0, Block.Stored([6])).AddFile("x.txt", 0, 0, 1).Build();
        return [selected, ordinary];
    }

    internal static byte[][] SetCycle() =>
    [
        new CabTestBuilder().Set(42, 0, null, "", "b.cab", "Disk2")
            .AddFolder(0, Block.Stored([5])).AddFile("a.txt", 0, 0, 1).Build(),
        new CabTestBuilder().Set(42, 1, "a.cab", "Disk1", "a.cab", "Disk1")
            .AddFolder(0, Block.Stored([6])).AddFile("b.txt", 0, 0, 1).Build(),
    ];

    internal static byte[][] Set1025(string name)
    {
        var parts = new CabTestBuilder.SetPart[1025];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = new($"{name}.{i + 1}.cab", new CabTestBuilder()
                .AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D4}.bin", 0, 0, 1));
        return CabTestBuilder.BuildSet(42, parts);
    }

    internal static byte[][] SetJoinBig(string name)
    {
        byte[][] source = SetTwo(1, name);
        var first = CabTestParser.Parse(source[0]).Folders[0].Blocks;
        var second = CabTestParser.Parse(source[1]).Folders[0].Blocks;
        Block padded(CabTestParser.Block block) => Block.Raw(
            [.. block.Payload, .. new byte[40000 - block.Payload.Length]], block.Plain);
        return CabTestBuilder.BuildSet(42,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(1, Block.Raw(first[0].Payload, first[0].Plain),
                    padded(first[1]))
                .AddFile("x.txt", 0xfffe, 0, 60000).AddFile("y.txt", 0xfffe, 60000, 40000)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(1, padded(second[0]),
                    Block.Raw(second[1].Payload, second[1].Plain), Block.Raw(second[2].Payload, second[2].Plain))
                .AddFile("x.txt", 0xfffd, 0, 60000).AddFile("y.txt", 0xfffd, 60000, 40000)
                .AddFile("z.txt", 0, 100000, 5000)));
    }

    internal static byte[][] SetNotes(string name)
    {
        var first = new CabTestBuilder().AddFolder(0, Block.Stored([5, 6]))
            .AddFile(new CabTestBuilder.Entry([0x63, 0x61, 0x66, 0xe9, 0x2e, 0x74, 0x78, 0x74], 0, 0, 1))
            .AddFile(new CabTestBuilder.Entry([0xc0, 0xaf, 0x2e, 0x74, 0x78, 0x74], 0, 1, 1, 0xa0))
            .Sign(CabSignedFixture.Build);
        var second = new CabTestBuilder().AddFolder(0, Block.Stored([7, 8]))
            .AddFile(@"d\one", 0, 0, 1).AddFile(@"d\two", 0, 1, 1)
            .Sign(CabSignedFixture.Build);
        return CabTestBuilder.BuildSet(42, new($"{name}.1.cab", first), new($"{name}.2.cab", second));
    }

    internal static byte[][] SetManyBlocks(string name)
    {
        Block one = Block.Stored([0x61]);
        Block[] first = [.. Enumerable.Repeat(one, 65534), Block.Raw([0x61], 0)];
        return CabTestBuilder.BuildSet(42,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(0, first)
                .AddFile("all.bin", 0xfffe, 0, 65537)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(0, Block.Raw([0x61], 2), one)
                .AddFile("all.bin", 0xfffd, 0, 65537)));
    }

    internal static byte[][] SetLength(string name)
    {
        Block[] original = Block.Lzx(HighExpansionLzx(2240));
        // Tree headers at the start of each compressed block need up to 80 bytes;
        // the intervening frames are padded to 40 so the whole set stays below 700:1.
        Block[] blocks = original.Select(block => block with
            { Payload = [.. block.Payload, .. new byte[Math.Max(0, 40 - block.Payload.Length)]] }).ToArray();
        Block[] split = Block.Split(blocks[400], 20);
        return CabTestBuilder.BuildSet(42,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(0x0f03,
                    [.. blocks[..400], split[0]])
                .AddFile("big.bin", 0xfffe, 0, 73400320)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(0x0f03,
                    [split[1], .. blocks[401..]])
                .AddFile("big.bin", 0xfffd, 0, 73400320)));
    }

    internal static byte[][] SetOversizedMszip(string name)
    {
        var block = CabTestParser.Parse(Oversized(1)).Folders[0].Blocks[0];
        Block[] fragments = Block.Split(Block.Raw(block.Payload, block.Plain), 11000, 11000);
        return CabTestBuilder.BuildSet(7,
            new($"{name}.1.cab", new CabTestBuilder().AddFolder(1, fragments[0])
                .AddFile("data", 0xfffe, 0, 32768)),
            new($"{name}.2.cab", new CabTestBuilder().AddFolder(1, fragments[1])
                .AddFile("data", 0xffff, 0, 32768)),
            new($"{name}.3.cab", new CabTestBuilder().AddFolder(1, fragments[2])
                .AddFile("data", 0xfffd, 0, 32768)));
    }

    internal static byte[] StoredFourBad2(bool withoutChecksum = false)
    {
        byte[] data = CabFixtureInputs.Lines(90000);
        var builder = new CabTestBuilder().AddFolder(0,
            Block.Stored(data[..32768]), Block.Stored(data[32768..65536]), Block.Stored(data[65536..]))
            .AddFile("one.txt", 0, 0, 20000).AddFile("two.txt", 0, 20000, 30000)
            .AddFile("three.txt", 0, 50000, 20000).AddFile("four.txt", 0, 70000, 20000);
        byte[] bytes = builder.Build();
        int second = CabTestParser.Parse(bytes).Folders[0].Blocks[1].Start;
        if (withoutChecksum) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(second), 0);
        else bytes[second + 8] ^= 1;
        return bytes;
    }

    internal static byte[] ZeroChecksums(bool secondOnly = false)
    {
        byte[] bytes = B0().Build();
        var blocks = CabTestParser.Parse(bytes).Folders[0].Blocks;
        for (int i = secondOnly ? 1 : 0; i < blocks.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(blocks[i].Start), 0);
        return bytes;
    }

    /// <summary><c>B:zero-csum-b1</c>: <c>B1</c> with every checksum 0 (TESTS.md §3.2, WP-W6).</summary>
    internal static byte[] ZeroChecksumB1()
    {
        byte[] bytes = B1().Build();
        foreach (var folder in CabTestParser.Parse(bytes).Folders)
            foreach (var block in folder.Blocks)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(block.Start), 0);
        return bytes;
    }

    internal static byte[] BadChecksum2()
    {
        byte[] bytes = B0().Build();
        var second = CabTestParser.Parse(bytes).Folders[0].Blocks[1];
        bytes[second.Start + 8] ^= 1;
        return bytes;
    }

    internal static LzxTestStream.Frame[] HighExpansionLzx(int frames)
    {
        int[] sizes = Enumerable.Repeat(32768, frames).ToArray();
        var literal = Token.Literal(0);
        var longMatch = Token.Repeated(257, 0);
        var shortMatch = Token.Repeated(255, 0);
        Token[] firstFrame = [literal, literal, .. Enumerable.Repeat(longMatch, 63), .. Enumerable.Repeat(shortMatch, 65)];
        Token[] otherFrame = [.. Enumerable.Repeat(longMatch, 64), .. Enumerable.Repeat(shortMatch, 64)];
        var blocks = sizes.Chunk(511).Select((batch, block) =>
            LzxTestStream.Block.Compressed(1, Enumerable.Range(0, batch.Length)
                .SelectMany(frame => block == 0 && frame == 0 ? firstFrame : otherFrame).ToArray())).ToArray();
        return LzxTestStream.Build(15, sizes, blocks);
    }

    private static byte[] Joined(params byte[][] chunks) => chunks.SelectMany(bytes => bytes).ToArray();
}
