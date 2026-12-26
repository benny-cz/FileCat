using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed partial class CabRulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static CabHeader Parse(byte[] bytes) => CabTestSource.Header(bytes, Ct);
    private static CabFinding? Classify(byte[] bytes) => CabRules.ClassifyHeader(Parse(bytes), bytes.Length);

    [Fact]
    public void A_makecab_cabinet_without_set_flags_has_no_finding()
    {
        foreach (string path in Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "FileCat.Cab.*.cab"))
            Assert.Null(Classify(File.ReadAllBytes(path)));
        Assert.Null(Classify(EmptyFolders(1024)));
    }

    [Fact]
    public void Each_header_level_fixture_names_exactly_its_rule_and_place()
    {
        Finding(CabFixtures.TableCut(), CabRefusal.InvalidHeader);
        Finding(CabFixtures.B0().Field("cbCabinet", uint.MaxValue).Build(), CabRefusal.InvalidHeader);
        Finding(CabFixtures.B0().Reserve(60001, 0, 0).Build(), CabRefusal.InvalidHeader);
        Finding(CabFixtures.B0().Set(13, 0, null, "", "next.cab", "disk").Build(), CabRefusal.SetMember);
        Finding(CabFixtures.B0().AddFile("at-marker", 0xfffe, 0, 0).Build(), CabRefusal.SetMember, file: 2);
        Finding(CabFixtures.B0().Field("flags", 8).Build(), CabRefusal.UnknownHeaderFlags);
        foreach (string reserved in new[] { "reserved1", "reserved2", "reserved3" })
            Finding(CabFixtures.B0().Field(reserved, 1).Build(), CabRefusal.ReservedFieldInUse);
        Finding(CabFixtures.B0().Trailing([0x20]).Build(), CabRefusal.TrailingData);
        Finding(EmptyFolders(1025), CabRefusal.TooManyCabFolders);
        foreach (ushort method in new ushort[] { 4, 15 })
            Finding(CabFixtures.B0().Field("typeCompress[0]", method).Build(), CabRefusal.UnknownCompressionMethod, 0);
        foreach (ushort compression in new ushort[] { 0x4000, 0x0101, 0x0e03, 0x1603, 0x1003 | 0x0010, 0x0972, 0x1672, 0x0a02, 0x0a82 })
            Finding(CabFixtures.B0().Field("typeCompress[0]", compression).Build(), CabRefusal.UnknownCompressionBits, 0);
        Finding(CabFixtures.B0().Field("typeCompress[0]", 0x0a72).Build(), CabRefusal.QuantumUnavailable, 0);
        Finding(CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeFiles, [1]).Build(), CabRefusal.NonStandardLayout);
        Finding(CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeBlocks, [1]).Build(), CabRefusal.NonStandardLayout);
        Finding(CabFixtures.B0().AddFile("out-of-order", 0, 2, 0).Build(), CabRefusal.NonStandardLayout, 0, 2);
        Finding(CabFixtures.B0().AddFile("missing-folder", 1, 0, 0).Build(), CabRefusal.InvalidArchive, file: 2);
        Finding(CabFixtures.B0().AddFile("unknown-attributes", 0, 40005, 0, 0x0120).Build(), CabRefusal.UnknownAttributes, 0, 2);
        Finding(CabFixtures.B0().AddFile(new CabTestBuilder.Entry([0xc0, 0xaf], 0, 40005, 0, 0x80)).Build(), CabRefusal.NameNotUtf8, 0, 2);
        foreach (string unsafeName in new[] { "/abs", "a/../b", "d:x", "a:name", "ctl\u0001", "ctl\u007f", "CON", "dot.", "space " })
            Finding(CabFixtures.B0().AddFile(unsafeName, 0, 40005, 0).Build(), CabRefusal.UnsafeName, 0, 2);
        Finding(CabFixtures.B0().AddFile("a.txt/child.txt", 0, 40005, 0).Build(), CabRefusal.NameClash, 0, 0);
        Finding(CabFixtures.B0().AddFile("overlap.txt", 0, 40003, 3).Build(), CabRefusal.OverlappingFiles, 0, 2);
        Finding(CabFixtures.B0().AddFile("gap.txt", 0, 40006, 3).Build(), CabRefusal.UnownedBytes, 0, 2);

        byte[] broken = CabFixtures.Signed();
        broken[44] ^= 1;
        Finding(broken, CabRefusal.BrokenSignatureReference);
        byte[] extra = CabFixtures.Signed();
        extra[52] = 1;
        Finding(extra, CabRefusal.SignedWithExtraReserve);
    }

    [Fact]
    public void The_place_is_the_first_entry_or_CAB_folder_that_breaks_the_rule()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var header = Parse(bytes);
        var files = header.Files.ToArray();
        files[3] = files[3] with { Attribs = 0x0100 };
        files[5] = files[5] with { Attribs = 0x0100 };
        Assert.Equal(new CabFinding(CabRefusal.UnknownAttributes, 1, 3), CabRules.ClassifyHeader(header with { Files = files }, bytes.Length));
        var folders = header.Folders.ToArray();
        folders[1] = folders[1] with { TypeCompress = 4 };
        folders[2] = folders[2] with { TypeCompress = 5 };
        Assert.Equal(new CabFinding(CabRefusal.UnknownCompressionMethod, 1, -1), CabRules.ClassifyHeader(header with { Folders = folders }, bytes.Length));
    }

    [Fact]
    public void The_first_matching_row_in_table_order_wins()
    {
        byte[] bytes = CabFixtures.B0().Build();
        var header = Parse(bytes);
        Assert.Equal(CabRefusal.SetMember, CabRules.ClassifyHeader(header with { Flags = 10, Reserved2 = 1 }, bytes.Length)?.Rule);
        Assert.Equal(CabRefusal.UnknownHeaderFlags, CabRules.ClassifyHeader(header with { Flags = 8, Reserved2 = 1 }, bytes.Length)?.Rule);
        Assert.Equal(CabRefusal.ReservedFieldInUse, CabRules.ClassifyHeader(header with { Reserved2 = 1 }, bytes.Length + 8)?.Rule);
        byte[] signed = CabFixtures.Signed();
        Assert.Equal(CabRefusal.BrokenSignatureReference, CabRules.ClassifyHeader(Parse(signed), signed.Length + 8)?.Rule);
        Finding(CabFixtures.B0().AddFile("bad.", 0, 40005, 0, 0x0100).Build(), CabRefusal.UnknownAttributes, 0, 2);
        var malformed = CabFixtures.B0().Field("flags", 8).Field("cFiles", 8).Build();
        Finding(malformed, CabRefusal.InvalidHeader);
    }

    [Fact]
    public void WireReason_is_InvalidArchive_for_two_rules_and_UnsupportedFeature_for_the_rest()
    {
        Assert.Equal(21, Enum.GetValues<CabRefusal>().Length);
        foreach (CabRefusal rule in Enum.GetValues<CabRefusal>())
            Assert.Equal(rule is CabRefusal.InvalidHeader or CabRefusal.InvalidArchive ? ArchiveWriteReason.InvalidArchive : ArchiveWriteReason.UnsupportedFeature,
                CabRules.WireReason(rule));
    }

    [Fact]
    public void Text_gives_the_CAB_RO_text_of_each_rule()
    {
        int[] ids = [5, 1, 3, 2, 20, 14, 4, 7, 9, 8, 18, 6, 5, 10, 11, 12, 19, 13, 16, 15, 17];
        Assert.Equal(ids.Select(id => CabUiText.Text($"CAB-RO-{id:D2}")), Enum.GetValues<CabRefusal>().Select(rule => CabRules.Text(rule).ToString()));
    }

    [Fact]
    public void Runs_that_can_lie_one_after_another_are_sound()
    {
        foreach (string path in Directory.EnumerateFiles(CabFixtures.FixtureDirectory, "FileCat.Cab.*.cab"))
        {
            byte[] bytes = File.ReadAllBytes(path);
            Assert.All(CabRules.DamagedRuns(Parse(bytes), bytes.Length), value => Assert.False(value));
        }
        foreach (byte reserve in new byte[] { 0, 5 })
        {
            int records = (1008 + reserve) / (8 + reserve);
            byte[] bytes = TwoFolders(reserve).Field("cCFData[0]", (uint)records).Gap(CabTestBuilder.GapPlace.BetweenFolders, [0, 0, 0], 0).Build();
            Assert.Equal([false, false], CabRules.DamagedRuns(Parse(bytes), bytes.Length));
        }
        byte[] empty = EmptyFolders(1);
        var blank = Parse(empty);
        Assert.False(Assert.Single(CabRules.DamagedRuns(blank with { Folders = [blank.Folders[0] with { CoffCabStart = 1 }] }, empty.Length)));
    }

    [Fact]
    public void A_run_that_reaches_into_the_next_run_or_past_the_file_is_damaged()
    {
        foreach (byte reserve in new byte[] { 0, 5 })
        {
            uint records = (uint)((1008 + reserve) / (8 + reserve) + 1);
            byte[] first = TwoFolders(reserve).Field("cCFData[0]", records).Build();
            byte[] second = TwoFolders(reserve).Field("cCFData[1]", records).Build();
            Assert.Equal([true, false], CabRules.DamagedRuns(Parse(first), first.Length));
            Assert.Equal([false, true], CabRules.DamagedRuns(Parse(second), second.Length));
        }
    }

    [Fact]
    public void CAB_folders_that_share_a_start_are_all_damaged()
    {
        const int shared = 4096;
        var builder = new CabTestBuilder();
        for (ushort i = 0; i <= shared; i++)
            builder.AddFolder(0, Block.Stored(new byte[4])).AddFile($"f{i}", i, 0, 4);
        byte[] bytes = builder.Build();
        var actual = Parse(bytes);
        var folders = actual.Folders.ToArray();
        for (int i = 1; i < shared; i++) folders[i] = folders[i] with { CoffCabStart = folders[0].CoffCabStart };
        bool[] damaged = CabRules.DamagedRuns(actual with { Folders = folders }, bytes.Length);
        Assert.Equal(shared, damaged.Count(value => value));
        Assert.False(damaged[^1]);
    }

    private static void Finding(byte[] bytes, CabRefusal rule, int folder = -1, int file = -1)
        => Assert.Equal(new CabFinding(rule, folder, file), Classify(bytes));

    private static byte[] EmptyFolders(int count)
    {
        var builder = new CabTestBuilder();
        for (ushort i = 0; i < count; i++)
            builder.AddFolder(0).AddFile($"f{i}", i, 0, 0);
        return builder.Build();
    }

    private static CabTestBuilder TwoFolders(byte reserve) => new CabTestBuilder().Reserve(0, 0, reserve)
        .AddFolder(0, Block.Stored(new byte[1000])).AddFolder(0, Block.Stored(new byte[1000]))
        .AddFile("a", 0, 0, 1000).AddFile("b", 1, 0, 1000);
}
