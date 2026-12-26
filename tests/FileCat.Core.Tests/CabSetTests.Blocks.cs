using System.Buffers.Binary;
using FileCat.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

// TESTS.md §4.3: rules 3, 4 and 6 of FORMAT.md A.8, CAB folders and data blocks that cross cabinets.
public sealed partial class CabSetTests
{
    [Fact]
    public void Files_that_cross_cabinets_read_whole_and_split_blocks_are_joined()
    {
        // The three makecab sets: every file whole, by the pins. In the MSZIP and LZX sets the decoder's history and state
        // carry across each boundary that a CAB folder crosses.
        foreach (string method in new[] { "Stored", "Mszip", "Lzx" })
        {
            var pins = Pinned(method);
            using var reader = Open(Committed(method), Name(method, 1));
            var members = reader.List(_ => Assert.Fail("Unexpected warning."), Ct).ToArray();
            Assert.Equal(pins.Keys.Order(StringComparer.Ordinal), members.Select(member => member.Path));
            for (int index = 0; index < members.Length; index++)
            {
                byte[] content = Read(reader, index);
                Assert.Equal(pins[members[index].Path], (content.LongLength, Sha(content)));
            }
        }

        // B:set-two, stored, MSZIP and LZX: block 2 is split between the two cabinets, and x.txt and y.txt cross the boundary.
        byte[] plain = CabFixtureInputs.Lines(105000);
        byte[][] expected = [plain[..60000], plain[60000..100000], plain[100000..]];
        foreach (ushort method in new ushort[] { 0, 1, 0x0f03 })
        {
            var files = Parts("set-two", CabFixtures.SetTwo(method, "set-two"));
            using (var reader = Open(files, "set-two.1.cab"))
            {
                Assert.Equal(["x.txt", "y.txt", "z.txt"], reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(member => member.Path));
                Assert.Equal(Texts.Complete(2), Assert.Single(reader.Notes));
                for (int index = 0; index < expected.Length; index++) Assert.Equal(expected[index], Read(reader, index));
            }
            // Each part's checksum matches its own record, so Test checks every file.
            Assert.Equal((3, 3, 0, 0, 0), Counts(CabTester.Run(Fake("set-two.1.cab"), files, null, Ct)));
        }

        // B:set-split-zero: the first part of the split block has the checksum 0. The block reads and counts as a block
        // without a checksum; MSZIP's history makes the files after it depend on it, so Test decodes all three only.
        var zero = Parts("set-split-zero", CabFixtures.SetTwoVariant("set-split-zero", "split-zero"));
        using (var reader = Open(zero, "set-split-zero.1.cab"))
        {
            Assert.Equal(3, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            for (int index = 0; index < expected.Length; index++) Assert.Equal(expected[index], Read(reader, index));
        }
        var report = CabTester.Run(Fake("set-split-zero.1.cab"), zero, null, Ct);
        Assert.Equal((3, 0, 3, 0, 0), Counts(report));
        Assert.Equal([new ShownTestLine(IssueSeverity.Warning, null, CabTestReportText.WithoutChecksum("set-split-zero.1.cab", 3))],
            report.Shown());

        // B:set-split-bad: the split block's second part no longer matches its own checksum.
        using (var reader = Open(Parts("set-split-bad", CabFixtures.SetTwoVariant("set-split-bad", "split-bad")), "set-split-bad.1.cab"))
        {
            Assert.Equal(3, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
            for (int index = 0; index < 3; index++) Assert.Equal(CabTestReportText.DataError(2, 1), ReadError(reader, index));
        }
    }

    [Fact]
    public void A_joined_payload_above_65535_bytes_is_damage()
    {
        // B:set-join-big: the two records of the split block 2 carry 40,000 payload bytes each, 80,000 joined.
        byte[] plain = CabFixtureInputs.Lines(105000);
        byte[][] parts = CabFixtures.SetJoinBig("set-join-big");
        using (var reader = Open(Parts("set-join-big", parts), "set-join-big.1.cab"))
        {
            Assert.Equal(["x.txt", "y.txt", "z.txt"], reader.List(_ => Assert.Fail("The physical set is intact."), Ct).Select(member => member.Path));
            Assert.Equal(Texts.Complete(2), Assert.Single(reader.Notes));
            for (int index = 0; index < 3; index++) Assert.Equal(CabTestReportText.BlockError(2, 1), ReadError(reader, index));
        }

        // The fixture has no file that ends before block 2. With w.txt, the CAB folder's first 32,768 bytes (block 1),
        // added to the first cabinet: w.txt reads, and the files from block 2 on still fail.
        parts[0] = WithLeadingFile(parts[0], "w.txt", 32768);
        using (var reader = Open(Parts("set-join-big", parts), "set-join-big.1.cab"))
        {
            Assert.Equal(["w.txt", "x.txt", "y.txt", "z.txt"], reader.List(_ => Assert.Fail("The physical set is intact."), Ct).Select(member => member.Path));
            Assert.Equal(plain[..32768], Read(reader, 0));
            for (int index = 1; index < 4; index++) Assert.Equal(CabTestReportText.BlockError(2, 1), ReadError(reader, index));
        }
    }

    [Fact]
    public void Three_fragments_form_one_block_and_counts_are_per_cabinet()
    {
        // B:set-fragments (EX-ASTRA-1): five cabinets of at most 16,384 bytes holding data.bin. Logical block 1 has its
        // fragments in p1, p2 and p3 (its first record); logical block 2 in p3 (its second record), p4 and p5.
        const string sourceHash = "0e78cdde542702e10646e9765aa0d7e597a268e8e56756c5974a38fafd5bf0ad";
        (int Cabinet, int Record, int Block)[] fragments = [(0, 0, 1), (1, 0, 1), (2, 0, 1), (2, 1, 2), (3, 0, 2), (4, 0, 2)];
        foreach (string method in new[] { "Stored", "Mszip", "Lzx" })
        {
            byte[][] original = Enumerable.Range(1, 5)
                .Select(index => File.ReadAllBytes(CabFixtures.Committed(Path.Combine("CabFragments", method, $"p{index}.cab"))))
                .ToArray();
            var layout = original.Select(CabTestParser.Parse).ToArray();
            // cCFData counts each cabinet's own records.
            Assert.Equal([1, 1, 2, 1, 2], layout.Select(cabinet => Assert.Single(cabinet.Folders).Blocks.Length));
            Assert.All(fragments, fragment => Assert.Equal(fragment == (2, 0, 1) || fragment == (4, 0, 2) ? 32768 : 0,
                layout[fragment.Cabinet].Folders[0].Blocks[fragment.Record].Plain));

            using (var reader = Open(Fragments(original), "p1.cab"))
            {
                Assert.Equal("data.bin", Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct)).Path);
                Assert.Equal(Texts.Complete(5), Assert.Single(reader.Notes));
                Assert.Equal(sourceHash, Sha(Read(reader, 0)));
            }
            Assert.Equal((1, 1, 0, 0, 0), Counts(CabTester.Run(Fake("p1.cab"), Fragments(original), null, Ct)));

            // Every fragment's checksum covers its own record: a changed payload byte, and a checksum over the payload
            // alone (without the record's cbData and cbUncomp), are damage of the logical block the fragment belongs to.
            foreach (var (cabinet, record, block) in fragments)
            {
                var fragment = layout[cabinet].Folders[0].Blocks[record];
                byte[][] changed = Copy(original);
                changed[cabinet][fragment.Start + 8] ^= 1;
                Assert.Equal(CabTestReportText.DataError(block, 1), ReadFailure(changed));
                uint payloadOnly = CabTestBuilder.Checksum(fragment.Payload, []);
                Assert.NotEqual(0u, payloadOnly);
                Assert.NotEqual(fragment.Checksum, payloadOnly);
                byte[][] uncovered = Copy(original);
                BinaryPrimitives.WriteUInt32LittleEndian(uncovered[cabinet].AsSpan(fragment.Start), payloadOnly);
                Assert.Equal(CabTestReportText.DataError(block, 1), ReadFailure(uncovered));
            }

            // The middle fragment of block 1 without a checksum: data.bin reads and is decoded only.
            byte[][] noChecksum = Copy(original);
            BinaryPrimitives.WriteUInt32LittleEndian(noChecksum[1].AsSpan(layout[1].Folders[0].Blocks[0].Start), 0);
            using (var reader = Open(Fragments(noChecksum), "p1.cab"))
            {
                Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
                Assert.Equal(sourceHash, Sha(Read(reader, 0)));
            }
            Assert.Equal((1, 0, 1, 0, 0), Counts(CabTester.Run(Fake("p1.cab"), Fragments(noChecksum), null, Ct)));

            // Without the middle cabinet, block 1 misses a fragment and data.bin is unavailable.
            using (var reader = Open(Fragments(original, without: 2), "p1.cab"))
            {
                var warnings = new List<string>();
                Assert.Equal("data.bin", Assert.Single(reader.List(warning => warnings.Add(warning), Ct)).Path);
                Assert.Equal(Texts.Incomplete(Reason.NotFound("p2.cab"), 1), Assert.Single(warnings));
                Assert.Equal(Texts.SetError, ReadError(reader, 0));
            }
        }

        // B:set-oversized-mszip-fragments: one MSZIP block of 32,785 payload bytes in three parts, each below 32,780
        // bytes, is larger than Windows accepts only once it is joined, and Test counts it once.
        var oversized = Parts("set-oversized", CabFixtures.SetOversizedMszip("set-oversized"));
        using (var reader = Open(oversized, "set-oversized.1.cab"))
        {
            Assert.Equal("data", Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct)).Path);
            Assert.Equal(CabFixtureInputs.Lines(32768), Read(reader, 0));
        }
        var oversizedReport = CabTester.Run(Fake("set-oversized.1.cab"), oversized, null, Ct);
        Assert.Equal((1, 1, 0, 0, 0), Counts(oversizedReport));
        Assert.Equal([new ShownTestLine(IssueSeverity.Info, null, CabTestReportText.Passed("set-oversized.1.cab", 1, 1)),
            new ShownTestLine(IssueSeverity.Info, null, CabTestReportText.Oversize("set-oversized.1.cab", 1))], oversizedReport.Shown());

        // B:set-many-blocks: the first cabinet has 65,535 records, the most cCFData counts; with the second the CAB folder
        // has 65,536 logical frames and 65,537 bytes, beyond both the 16-bit count and the writer's size limit.
        byte[][] many = CabFixtures.SetManyBlocks("set-many-blocks");
        Assert.Equal(ushort.MaxValue, CabTestParser.Parse(many[0]).Folders[0].Blocks.Length);
        using (var reader = Open(Parts("set-many-blocks", many), "set-many-blocks.1.cab"))
        {
            var member = Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(("all.bin", 65537L), (member.Path, member.Size));
            Assert.Equal(Enumerable.Repeat((byte)0x61, 65537), Read(reader, 0));
        }

        static MemorySet Fragments(byte[][] parts, int without = 0) => new(parts.Select((bytes, index) => ($"p{index + 1}.cab", bytes))
            .Where((_, index) => index + 1 != without).ToArray());

        static string ReadFailure(byte[][] parts)
        {
            using var reader = Open(Fragments(parts), "p1.cab");
            Assert.Single(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            return ReadError(reader, 0);
        }
    }

    [Fact]
    public void Continued_entries_are_confirmed_by_position_and_a_mismatch_is_damage()
    {
        // B:set-other-entry (the k-th continued entry differs in its name bytes, cbFile, uoffFolderStart, date, time or
        // attribs), B:set-count (one continued entry fewer) and B:set-order (the continued entries in the other order).
        foreach (string variant in new[] { "other-entry-name", "other-entry-size", "other-entry-offset", "other-entry-date",
                     "other-entry-time", "other-entry-attributes", "order" })
            BrokenAtTheBoundary($"set-{variant}", CabFixtures.SetTwoVariant($"set-{variant}", variant));
        BrokenAtTheBoundary("set-count", CabFixtures.SetCount("set-count"));
    }

    [Fact]
    public void A_continuation_with_another_method_is_damage()
    {
        // B:set-other-method: the second cabinet's first CAB folder is stored; the first cabinet's last one is MSZIP.
        BrokenAtTheBoundary("set-other-method", CabFixtures.SetTwoVariant("set-other-method", "other-method"));
    }

    /// <summary>
    /// A set of two intact cabinets whose one logical CAB folder is broken at the boundary: the listing is complete, and
    /// x.txt, y.txt and z.txt all need the part after the boundary.
    /// </summary>
    private static void BrokenAtTheBoundary(string name, byte[][] parts)
    {
        using var reader = Open(Parts(name, parts), $"{name}.1.cab");
        Assert.Equal(["x.txt", "y.txt", "z.txt"], reader.List(_ => Assert.Fail("The physical set is intact."), Ct).Select(member => member.Path));
        Assert.Equal(Texts.Complete(2), Assert.Single(reader.Notes));
        Assert.Equal(Texts.Format(2), reader.Format);
        for (int index = 0; index < 3; index++) Assert.Equal(Texts.SetError, ReadError(reader, index));
    }

    /// <summary>The cabinets of a built set in memory, named <c>{name}.1.cab</c> and on.</summary>
    private static MemorySet Parts(string name, byte[][] parts) =>
        new(parts.Select((bytes, index) => ($"{name}.{index + 1}.cab", bytes)).ToArray());

    private static byte[][] Copy(byte[][] parts) => parts.Select(part => part.ToArray()).ToArray();

    private static (int Files, int Checked, int DecodedOnly, int Damaged, int NotChecked) Counts(ArchiveTestReport report) =>
        (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked);

    /// <summary>A built cabinet of one CAB folder with a plain file entry for the folder's first bytes before its entries.</summary>
    private static byte[] WithLeadingFile(byte[] cabinet, string name, uint length)
    {
        var parsed = CabTestParser.Parse(cabinet);
        var header = parsed.Header;
        var folder = Assert.Single(parsed.Folders);
        var builder = new CabTestBuilder()
            .Set(header.SetId, header.Index, header.Previous, header.PreviousDisk ?? "", header.Next, header.NextDisk ?? "")
            .AddFolder(folder.Method, folder.Blocks.Select(block => Block.Raw(block.Payload, block.Plain)).ToArray())
            .AddFile(name, 0, 0, length);
        foreach (var entry in parsed.Entries)
            builder.AddFile(new CabTestBuilder.Entry(entry.Name, entry.Folder, entry.Offset, entry.Length, entry.Attributes, entry.Date, entry.Time));
        return builder.Build();
    }
}
