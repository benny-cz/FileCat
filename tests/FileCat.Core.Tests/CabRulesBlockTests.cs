using System.Buffers.Binary;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed partial class CabRulesTests
{
    [Fact]
    public void Each_block_level_fixture_names_exactly_its_rule()
    {
        AssertRule(TwoFolders(0).Field("cCFData[0]", 127).Build(), CabRefusal.InvalidArchive);
        AssertRule(OneBlock(0, Block.Stored([1]).CbUncomp(0), 1), CabRefusal.InvalidArchive);
        AssertRule(OneBlock(0, Block.Raw(new byte[100], 101), 101), CabRefusal.InvalidArchive);
        AssertRule(OneBlock(1, Block.Raw([0], 32769), 32769), CabRefusal.InvalidArchive);
        AssertRule(CabFixtures.B0().Field("cCFData[0]", 3).Build(), CabRefusal.InvalidArchive);
        byte[] tooLong = CabFixtures.B0().Build();
        BinaryPrimitives.WriteUInt32LittleEndian(tooLong.AsSpan(CabTestParser.Parse(tooLong).Entries[1].Start), 10);
        AssertRule(tooLong, CabRefusal.InvalidArchive, file: 1);
        AssertRule(CabFixtures.B1().Gap(CabTestBuilder.GapPlace.BetweenFolders, new byte[8], 0).Build(),
            CabRefusal.NonStandardLayout, folder: 1);
        AssertRule(CabFixtures.B1().Gap(CabTestBuilder.GapPlace.AfterBlocks, new byte[8]).Build(),
            CabRefusal.NonStandardLayout, folder: 2);
        byte[] shortFrames = new CabTestBuilder().AddFolder(0, Block.Stored(new byte[10000]), Block.Stored(new byte[16384]))
            .AddFile("a.bin", 0, 0, 26384).Build();
        AssertRule(shortFrames, CabRefusal.NonStandardLayout);
        AssertRule(OneBlock(0x0f03, Block.Raw(new byte[38913], 3), 3), CabRefusal.OversizedBlock);
        AssertRule(OneBlock(1, Block.Raw(new byte[32781], 3), 3), CabRefusal.OversizedBlock);
        byte[] quantum = OneBlock(0x0a72, Block.Raw(new byte[43009], 3), 3);
        Assert.Equal(new CabFinding(CabRefusal.QuantumUnavailable, 0, -1), Classify(quantum));
        Assert.Equal(new CabFinding(CabRefusal.OversizedBlock, 0, -1), ClassifyBlocks(quantum, out _));
        AssertRule(new CabTestBuilder().AddFolder(0, Block.Stored(new byte[32768]), Block.Stored(new byte[7247]))
            .AddFile("a.txt", 0, 0, 40000).AddFile("b.txt", 0, 40000, 5).Build(), CabRefusal.UnownedBytes);

        byte[] multi = CabFixtures.B1().Build();
        var parsed = CabTestParser.Parse(multi);
        BinaryPrimitives.WriteUInt16LittleEndian(multi.AsSpan(parsed.Folders[1].Start + 6), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(multi.AsSpan(parsed.Folders[2].Start + 6), 0);
        AssertRule(multi, CabRefusal.InvalidArchive, folder: 1);
        BinaryPrimitives.WriteUInt32LittleEndian(multi.AsSpan(parsed.Entries[2].Start), 30000);
        AssertRule(multi, CabRefusal.InvalidArchive, folder: 1);
        AssertRule(CabFixtures.B1().AddFolder(0, Block.Stored([6])).Build(), CabRefusal.UnownedBytes, folder: 3);
        _ = ClassifyBlocks(OneBlock(4, Block.Raw(new byte[50000], 1), 1), out var unknown);
        Assert.Equal(0, Assert.Single(unknown.FolderOversizedBlocks));
        byte[] allEmpty = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab"));
        byte[] extended = [.. allEmpty, .. new byte[8]];
        BinaryPrimitives.WriteInt32LittleEndian(extended.AsSpan(8), extended.Length);
        AssertRule(extended, CabRefusal.NonStandardLayout, folder: -1);
        byte[] firstBroken = CabFixtures.B1().Build();
        BinaryPrimitives.WriteUInt16LittleEndian(firstBroken.AsSpan(parsed.Folders[0].Start + 6), 0);
        Assert.Equal(new CabFinding(CabRefusal.InvalidArchive, 0, -1), ClassifyBlocks(firstBroken, out var facts));
        Assert.Equal([37242, 70005, 40005], facts.FolderUncompressed);
    }

    [Fact]
    public void Blocks_at_the_FDI_limit_pass_and_one_byte_more_is_OversizedBlock()
    {
        (ushort Method, int Limit)[] limits = [(1, 32780), (0x0f03, 38912), (0x0a72, 43008)];
        foreach (var pair in limits)
        {
            Assert.Null(ClassifyBlocks(OneBlock(pair.Method, Block.Raw(new byte[pair.Limit], 1), 1), out _));
            Assert.Equal(new CabFinding(CabRefusal.OversizedBlock, 0, -1),
                ClassifyBlocks(OneBlock(pair.Method, Block.Raw(new byte[pair.Limit + 1], 1), 1), out _));
        }
        AssertRule(OneBlock(0, Block.Stored(new byte[32769]), 32769), CabRefusal.InvalidArchive);
    }

    [Fact]
    public void The_first_matching_row_of_level_B_wins()
    {
        byte[] both = new CabTestBuilder().AddFolder(1, Block.Raw(new byte[32781], 3), Block.Raw([0], 4))
            .AddFile("f", 0, 0, 7).Build();
        AssertRule(both, CabRefusal.NonStandardLayout);
        byte[] outside = new CabTestBuilder().AddFolder(0, Block.Stored(new byte[32768]), Block.Stored([4]).CbData(2))
            .AddFile("f", 0, 0, 1).Build();
        AssertRule(outside, CabRefusal.InvalidArchive);
    }

    [Fact]
    public void Block_facts_count_sizes_data_bytes_and_oversized_blocks()
    {
        byte[] mszip = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Mszip.cab"));
        var parsed = CabTestParser.Parse(mszip);
        _ = ClassifyBlocks(mszip, out var facts);
        Assert.Equal(parsed.Folders.Select(folder => folder.Blocks.Sum(block => (long)block.Plain)), facts.FolderUncompressed);
        Assert.Equal(parsed.Folders.Select(folder => folder.Blocks.Sum(block => (long)block.TotalBytes)), facts.FolderDataBytes);
        Assert.All(facts.FolderOversizedBlocks, count => Assert.Equal(0, count));
        _ = ClassifyBlocks(CabFixtures.B0().Build(), out var original);
        _ = ClassifyBlocks(CabFixtures.ZeroChecksums(), out var noChecksums);
        Assert.Equal(original.FolderUncompressed, noChecksums.FolderUncompressed);
        Assert.Equal(original.FolderDataBytes, noChecksums.FolderDataBytes);
        Assert.Equal(original.FolderOversizedBlocks, noChecksums.FolderOversizedBlocks);
        byte[] oversized = OneBlock(0x0f03, Block.Raw(new byte[40000], 3), 3);
        _ = ClassifyBlocks(oversized, out var aboveLimit);
        Assert.Equal(1, Assert.Single(aboveLimit.FolderOversizedBlocks));
        Assert.Equal(40008, Assert.Single(aboveLimit.FolderDataBytes));
    }

    [Fact]
    public void Only_block_headers_are_walked_through_the_read_buffer()
    {
        foreach (var bytes in new[] { File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab")), ManyRecords() })
        {
            var source = new CabTestSource(bytes);
            _ = CabRules.ClassifyBlocks(source, Parse(bytes), Ct, out _);
            Assert.NotEmpty(source.Reads);
            Assert.All(source.Reads, read => Assert.InRange(read.Count, 8, 65524));
            Assert.InRange(source.Reads.Count, 1, bytes.Length / 65524 + 8);
        }
    }

    [Fact]
    public void Runs_that_DamagedRuns_refuses_are_not_walked()
    {
        byte[] bytes = TwoFolders(0).Field("cCFData[0]", 127).Build();
        var header = Parse(bytes);
        var source = new CabTestSource(bytes);
        Assert.Equal(new CabFinding(CabRefusal.InvalidArchive, 0, -1), CabRules.ClassifyBlocks(source, header, Ct, out var facts));
        Assert.Equal([0, 1000], facts.FolderUncompressed);
        Assert.All(source.Reads, read => Assert.True(read.Start >= header.Folders[1].CoffCabStart));

        var duplicate = header.Folders[0] with { CCFData = ushort.MaxValue };
        source = new CabTestSource(new byte[1 << 20]);
        Assert.Equal(new CabFinding(CabRefusal.InvalidArchive, 0, -1),
            CabRules.ClassifyBlocks(source, header with { Folders = Enumerable.Repeat(duplicate, 100).ToArray() }, Ct, out facts));
        Assert.Empty(source.Reads);
        Assert.All(facts.FolderUncompressed, size => Assert.Equal(0, size));

        source = new CabTestSource(bytes);
        var shared = header.Folders[0] with { CCFData = 1 };
        Assert.Equal(new CabFinding(CabRefusal.InvalidArchive, 0, -1),
            CabRules.ClassifyBlocks(source, header with { Folders = [shared, shared] }, Ct, out _));
        Assert.Empty(source.Reads);
    }

    [Fact]
    public void Cancellation_is_seen_within_4096_records()
    {
        byte[] bytes = ManyRecords();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var source = new CabTestSource(bytes) { OnRead = _ => canceled.Cancel() };
        var parsed = Parse(bytes);
        Assert.Throws<OperationCanceledException>(() => CabRules.ClassifyBlocks(source, parsed, canceled.Token, out _));
        Assert.Single(source.Reads);
    }

    [Fact]
    public void A_later_record_that_crosses_the_next_physical_run_keeps_earlier_facts()
    {
        byte[] bytes = new CabTestBuilder()
            .AddFolder(0, Block.Stored(new byte[32768]), Block.Stored([1]).CbData(100))
            .AddFolder(0, Block.Stored([2])).AddFile("first.bin", 0, 0, 32768).AddFile("last.bin", 1, 0, 1).Build();
        var parsed = Parse(bytes);
        var source = new CabTestSource(bytes);
        Assert.Equal(new CabFinding(CabRefusal.InvalidArchive, 0, -1), CabRules.ClassifyBlocks(source, parsed, Ct, out var facts));
        Assert.Equal([32768, 1], facts.FolderUncompressed);
        Assert.Equal([32776, 9], facts.FolderDataBytes);
        long nextRun = parsed.Folders[1].CoffCabStart;
        Assert.All(source.Reads.Where(read => read.Start < nextRun), read => Assert.True(read.Start + read.Count <= nextRun));
    }

    private static byte[] ManyRecords() => new CabTestBuilder().AddFolder(0, Enumerable.Repeat(Block.Stored([0]), 10000).ToArray())
        .AddFile("one", 0, 0, 10000).Build();

    private static byte[] OneBlock(ushort method, Block block, uint fileSize) =>
        new CabTestBuilder().AddFolder(method, block).AddFile("file", 0, 0, fileSize).Build();

    private static void AssertRule(byte[] bytes, CabRefusal rule, int folder = 0, int file = -1)
    {
        Assert.Null(Classify(bytes));
        Assert.Equal(new CabFinding(rule, folder, file), ClassifyBlocks(bytes, out _));
    }

    private static CabFinding? ClassifyBlocks(byte[] bytes, out CabBlockFacts facts) =>
        CabRules.ClassifyBlocks(new CabTestSource(bytes), Parse(bytes), Ct, out facts);
}
