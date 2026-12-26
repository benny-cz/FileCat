using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using LzxBlock = FileCat.Tests.LzxTestStream.Block;
using LzxToken = FileCat.Tests.LzxTestStream.Token;

namespace FileCat.Core.Tests;

public sealed class CabTestBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_builder_s_checksum_gives_the_three_makecab_vectors()
    {
        byte[] small = CabFixtureInputs.Small.ToArray();
        Assert.Equal(0x58152957u, Sum(small));
        Assert.Equal(0xe16c454cu, Sum(Convert.FromHexString("434bcb48cdc9c957484e4ccacc4b2dd151c0c7e5e50200")));
        Assert.Equal(0xd7459366u, Sum([.. Convert.FromHexString("5b80808d0030d0020f0000000100000001000000"), .. small, 0]));

        static uint Sum(byte[] payload) => CabTestBuilder.Checksum(payload, [(byte)payload.Length, 0, 45, 0]);
    }

    [Fact]
    public void The_builder_reproduces_the_stored_makecab_cabinet_byte_for_byte()
    {
        byte[] expected = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Stored.cab"));
        var catalog = CabTestParser.Parse(expected);
        var inputs = CabFixtureInputs.All().ToDictionary(input => input.Name, input => input.Bytes, StringComparer.Ordinal);
        var recipe = CabFixtureRecipes.All().Single(recipe => recipe.Id == "Stored");
        var names = recipe.Files.OfType<CabFixtureRecipes.Placement>().ToArray();
        var builder = new CabTestBuilder().Set(catalog.Header.SetId, catalog.Header.Index, null, "", null, "");
        for (ushort folder = 0; folder < catalog.Folders.Length; folder++)
        {
            using var body = new MemoryStream();
            for (int i = 0; i < catalog.Entries.Length; i++)
            {
                var entry = catalog.Entries[i];
                if (entry.Folder != folder) continue;
                byte[] bytes = inputs[names[i].Input];
                builder.AddFile(new CabTestBuilder.Entry(entry.Name, folder, (uint)body.Length, (uint)bytes.Length, entry.Attributes, entry.Date, entry.Time));
                body.Write(bytes);
            }
            builder.AddFolder(0, body.ToArray().Chunk(32768).Select(Block.Stored).ToArray());
        }
        Assert.Equal(expected, builder.Build());
    }

    [Fact]
    public void The_parser_reads_back_what_the_builder_wrote()
    {
        var b0 = CabTestParser.Parse(CabFixtures.B0().Build());
        Assert.Equal((36, 1, 2, 0, 0), (b0.Header.HeaderEnd, (int)b0.Header.FolderCount, (int)b0.Header.FileCount, (int)b0.Header.Flags, (int)b0.Header.Index));
        var folder = Assert.Single(b0.Folders);
        Assert.Equal([32768, 7237], folder.Blocks.Select(block => (int)block.Plain));
        Assert.Equal(CabFixtureInputs.Lines(40000), folder.Blocks.SelectMany(block => block.Payload).Take(40000));
        Assert.Equal("bravo"u8.ToArray(), folder.Blocks[^1].Payload[^5..]);
        Assert.Equal(["a.txt", "b.txt"], b0.Entries.Select(entry => entry.TextName));
        Assert.Equal([0u, 40000u], b0.Entries.Select(entry => entry.Offset));
        Assert.All(b0.Entries, entry => Assert.Equal((0x20, 0x5c2f, 0x6c5d), ((int)entry.Attributes, (int)entry.Date, (int)entry.Time)));

        var b1 = CabTestParser.Parse(CabFixtures.B1().Build());
        Assert.Equal([1, 0x1003, 0], b1.Folders.Select(part => (int)part.Method));
        Assert.Equal([70010, 70005, 40005], b1.Folders.Select(part => part.Blocks.Sum(block => block.Plain)));
        Assert.Equal([50000u, 10u, 20000u, 70000u, 5u, 5u, 40000u], b1.Entries.Select(entry => entry.Length));
        Assert.Equal([0u, 50000u, 50010u, 0u, 70000u, 0u, 5u], b1.Entries.Select(entry => entry.Offset));
        Assert.Equal([0, 0, 0, 1, 1, 2, 2], b1.Entries.Select(entry => (int)entry.Folder));
        Assert.All(new[] { b0, b1 }, cabinet =>
            Assert.All(cabinet.Folders.SelectMany(part => part.Blocks), block => Assert.Equal(
                CabTestBuilder.Checksum(block.Payload, [(byte)block.Packed, (byte)(block.Packed >> 8), (byte)block.Plain, (byte)(block.Plain >> 8)]),
                block.Checksum)));
    }

    [Fact]
    public void BuildSet_splits_blocks_and_writes_continuation_entries_by_FORMAT_A_8()
    {
        byte[] content = CabFixtureInputs.Lines(104);
        foreach (var (method, block) in new[] { (0, Block.Stored(content)), (1, Block.Mszip(content)), (0x1103, Block.LzxRaw(content)) })
        {
            Block[] split = Block.Split(block, 4, 5);
            byte[][] created = CabTestBuilder.BuildSet(531,
                new("p1.cab", Part(0, 0xfffe)), new("p2.cab", Part(1, 0xffff)), new("p3.cab", Part(2, 0xfffd), "p1.cab"));
            var cabinets = created.Select(CabTestParser.Parse).ToArray();
            Assert.Equal([2, 3, 1], cabinets.Select(cabinet => (int)cabinet.Header.Flags));
            Assert.Equal([0, 1, 2], cabinets.Select(cabinet => (int)cabinet.Header.Index));
            Assert.Equal("p1.cab", cabinets[2].Header.Previous);
            Assert.All(cabinets, cabinet => Assert.Equal(531, cabinet.Header.SetId));
            Assert.Equal([0, 0, content.Length], cabinets.Select(cabinet => (int)Assert.Single(Assert.Single(cabinet.Folders).Blocks).Plain));
            Assert.Equal(block.Payload, cabinets.SelectMany(cabinet => Assert.Single(Assert.Single(cabinet.Folders).Blocks).Payload));
            for (int i = 1; i < cabinets.Length; i++)
            {
                var left = Assert.Single(cabinets[i - 1].Entries, entry => entry.ToNext);
                var right = Assert.Single(cabinets[i].Entries, entry => entry.FromPrevious);
                Assert.Equal(left.Name, right.Name);
                Assert.Equal((left.Length, left.Offset, left.Date, left.Time, left.Attributes),
                    (right.Length, right.Offset, right.Date, right.Time, right.Attributes));
            }

            CabTestBuilder Part(int index, ushort fileIndex) => new CabTestBuilder()
                .AddFolder((ushort)method, split[index]).AddFile("continued.txt", fileIndex, 0, (uint)content.Length);
        }
    }

    [Fact]
    public void The_LZX_stream_writer_reproduces_vectors_1_and_2_byte_for_byte()
    {
        byte[] small = CabFixtureInputs.Small.ToArray();
        var one = Assert.Single(LzxTestStream.Build(15, [45], [LzxBlock.Raw(small, r0: 15)], translate: true, translationSize: 12000000));
        Assert.Equal([.. Convert.FromHexString("5b80808d0030d0020f0000000100000001000000"), .. small, 0], one.Payload);
        var two = Assert.Single(LzxTestStream.Build(15, [3], [LzxBlock.Raw("abc"u8.ToArray())]));
        Assert.Equal(Convert.FromHexString("0030300001000000010000000100000061626300"), two.Payload);
    }

    [Fact]
    public void Token_mode_codes_are_complete()
    {
        bool[] used = new bool[656];
        Assert.All(LzxTestStream.CompleteLengths(used), length => Assert.Equal(0, length));
        foreach (int count in new[] { 1, 2, 3, 5, 300 })
        {
            Array.Clear(used);
            for (int i = 0; i < count; i++) used[i * 2 + 1] = true;
            byte[] lengths = LzxTestStream.CompleteLengths(used);
            Assert.Equal(1 << 16, lengths.Where(length => length > 0).Sum(length => 1 << (16 - length)));
            if (count == 1) { Assert.Equal(1, lengths[0]); Assert.Equal(1, lengths[1]); continue; }
            int bits = 1;
            while ((1 << bits) < count) bits++;
            int shorter = (1 << bits) - count;
            Assert.Equal(Enumerable.Range(0, count).Select(i => i < shorter ? bits - 1 : bits),
                lengths.Where(length => length > 0).Select(length => (int)length));
        }
    }

    [Fact]
    public void Hand_assembled_deflate_blocks_inflate_with_the_runtime_s_inflater()
    {
        var writer = new DeflateTestBits();
        byte[] prefix = "stored-data:"u8.ToArray();
        writer.Stored(prefix, final: false);
        writer.StartFixed(final: true);
        writer.Literal((byte)'z');
        writer.Match(258, 1);
        writer.EndFixed();
        using var deflate = new DeflateStream(new MemoryStream(writer.ToArray()), CompressionMode.Decompress);
        using var expected = new MemoryStream();
        deflate.CopyTo(expected);
        Assert.Equal([.. prefix, .. Enumerable.Repeat((byte)'z', 259)], expected.ToArray());
    }

    [Fact]
    public void The_signed_fixture_has_the_layout_of_FORMAT_A_9()
    {
        byte[] file = CabFixtures.Signed();
        var header = CabTestParser.Parse(file).Header;
        Assert.Equal((4, 20, 0, 0), ((int)header.Flags, header.HeaderReserve.Length, (int)header.FolderReserve, (int)header.DataReserve));
        Assert.Equal(new byte[] { 0, 0, 16, 0 }, header.HeaderReserve[..4]);
        int signAt = BinaryPrimitives.ReadInt32LittleEndian(header.HeaderReserve.AsSpan(4));
        int size = BinaryPrimitives.ReadInt32LittleEndian(header.HeaderReserve.AsSpan(8));
        Assert.Equal(header.CabinetLength, signAt);
        Assert.Equal(file.Length, signAt + size);
        Assert.Equal(0, size % 8);

        var explicitZero = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        var signature = new AsnReader(file.AsMemory(signAt, size), AsnEncodingRules.DER);
        var contentInfo = signature.ReadSequence();
        Assert.Equal("1.2.840.113549.1.7.2", contentInfo.ReadObjectIdentifier());
        var signedData = contentInfo.ReadSequence(explicitZero).ReadSequence();
        Assert.Equal(1, (int)signedData.ReadInteger());
        _ = signedData.ReadSetOf();
        var content = signedData.ReadSequence();
        Assert.Equal("1.3.6.1.4.1.311.2.1.4", content.ReadObjectIdentifier());
        var indirect = content.ReadSequence(explicitZero).ReadEncodedValue();
        Assert.Equal(142, indirect.Length);
        Assert.Equal(SHA256.HashData(file.AsSpan(8, 4)), indirect.Span.Slice(59, 32).ToArray());
        _ = signedData.ReadEncodedValue(); // Certificate set.
        var signer = signedData.ReadSetOf().ReadSequence();
        _ = signer.ReadInteger(); _ = signer.ReadSequence(); _ = signer.ReadSequence();
        var attributes = signer.ReadSequence(explicitZero);
        bool sawDigest = false;
        while (attributes.HasData)
        {
            var item = attributes.ReadSequence();
            if (item.ReadObjectIdentifier() != "1.2.840.113549.1.9.4") continue;
            Assert.Equal(SHA256.HashData(indirect.Span[3..]), item.ReadSetOf().ReadOctetString());
            sawDigest = true;
        }
        Assert.True(sawDigest);
    }

    [Fact]
    public async Task Windows_extracts_what_the_builders_build()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_FDI") != "1")
            Assert.Skip("The pinned Windows extraction control requires FILECAT_CAB_FDI=1.");
        using var temp = new TempDir();
        Assert.Equal(CabFixtureRecipes.CabinetDllHash, Hash(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "cabinet.dll"))));
        await Extract("b0", CabFixtures.B0().Build(), [("a.txt", CabFixtureInputs.Lines(40000)), ("b.txt", "bravo"u8.ToArray())]);
        await Extract("b1", CabFixtures.B1().Build(), [
            (@"m\one.txt", CabFixtureInputs.Lines(50000, 101)), (@"m\two.txt", CabFixtureInputs.Lines(10, 102)), (@"m\three.txt", CabFixtureInputs.Lines(20000, 103)),
            (@"l\one.bin", CabFixtureInputs.Lines(70000, 104)), (@"l\two.bin", CabFixtureInputs.Lines(5, 105)),
            (@"s\one.txt", CabFixtureInputs.Lines(5, 106)), (@"s\two.txt", CabFixtureInputs.Lines(40000, 107))]);

        byte[] start = CabFixtureInputs.Random(32768);
        var match = new List<byte>(start);
        foreach (int offset in new[] { 23, 23, 3, 23 })
            for (int i = 0; i < 9; i++) match.Add(match[^offset]);
        match.Add((byte)'!');
        LzxTestStream.Frame[] frames = LzxTestStream.Build(15, [32768, 37],
            [LzxBlock.Compressed(1, start.Select(LzxToken.Literal).ToArray()),
                LzxBlock.Compressed(2, LzxToken.Match(9, 23), LzxToken.Repeated(9, 0), LzxToken.Match(9, 3), LzxToken.Repeated(9, 1), LzxToken.Literal((byte)'!'))]);
        byte[] token = new CabTestBuilder().AddFolder(0x0f03, Block.Lzx(frames))
            .AddFile("start.bin", 0, 0, 32768).AddFile("end.bin", 0, 32768, 37).Build();
        await Extract("tokens", token, [("start.bin", start), ("end.bin", match.Skip(start.Length).ToArray())]);

        byte[] plain = CabFixtureInputs.Lines(32768);
        Block[] fragments = Block.Split(Block.Stored(plain), 12000);
        byte[][] volumes = CabTestBuilder.BuildSet(153,
            new("p1.cab", new CabTestBuilder().AddFolder(0, fragments[0]).AddFile("across.txt", 0xfffe, 0, 32768)),
            new("p2.cab", new CabTestBuilder().AddFolder(0, fragments[1]).AddFolder(0, Block.Stored("middle"u8.ToArray()))
                .AddFile("across.txt", 0xfffd, 0, 32768).AddFile("middle.txt", 1, 0, 6)),
            new("p3.cab", new CabTestBuilder().AddFolder(0, Block.Stored("last"u8.ToArray())).AddFile("last.txt", 0, 0, 4)));
        for (int i = 0; i < volumes.Length; i++)
            File.WriteAllBytes(Path.Combine(temp.Path, $"p{i + 1}.cab"), volumes[i]);
        string folder = temp.Dir("set");
        await Run("extrac32.exe", "/Y", "/A", "/E", "/L", folder, Path.Combine(temp.Path, "p1.cab"));
        Assert.Equal(plain, File.ReadAllBytes(Path.Combine(folder, "across.txt")));
        Assert.Equal("middle", File.ReadAllText(Path.Combine(folder, "middle.txt")));
        Assert.Equal("last", File.ReadAllText(Path.Combine(folder, "last.txt")));

        async Task Extract(string id, byte[] bytes, (string Name, byte[] Content)[] expected)
        {
            string file = Path.Combine(temp.Path, id + ".cab"), output = temp.Dir(id);
            File.WriteAllBytes(file, bytes);
            await Run("expand.exe", "-F:*", file, output);
            foreach (var (name, content) in expected)
                Assert.Equal(content, File.ReadAllBytes(Path.Combine(output, name)));
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task Run(string path, params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, path)) { UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, (await output) + (await error));
    }
}
