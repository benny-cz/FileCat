using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.4: the catalog half (WP-W3) and the parent half (WP-W7). The parent rows count the lines of the
/// process-wide log and start real assessment children, so the class runs in the isolated diagnostics collection, whose
/// cases run on their own.
/// </summary>
[Collection(nameof(RootDiagnosticsCollection))]
public sealed partial class CabRefusalWordingTests : IDisposable
{
    private readonly TempDir logs = new();

    public void Dispose()
    {
        // The log is the process's: leave it pointing nowhere rather than into a removed folder.
        using (ProcessAuthorityScopes.ElevatedOrRoot(assumed: true)) AppLog.Initialize(logs.Path);
        logs.Dispose();
    }

    [Fact]
    public void A_refused_set_member_gets_the_specific_source_explanation()
    {
        byte[] bytes = CabFixtures.SetTwo(1, "parts")[0];
        var error = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "Worker refused.");
        ArchiveWriteMessages.ExplainCabRefusal(error, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            () => new MemoryStream(bytes, false), TestContext.Current.CancellationToken);
        Assert.Equal(CabUiText.Refusal("CAB-RO-01"), ArchiveWriteMessages.Attached(error));
        Assert.Equal(CabRefusal.SetMember.ToString(), error.Data[CabTexts.RefusalIdKey]);
    }

    [Fact]
    public void A_source_explanation_never_overwrites_an_existing_message()
    {
        byte[] bytes = CabFixtures.SetTwo(1, "parts")[0];
        var error = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "Worker refused.");
        ArchiveWriteMessages.Word(error, LocalizedText.Rendered("Already classified"));
        ArchiveWriteMessages.ExplainCabRefusal(error, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            () => new MemoryStream(bytes, false), TestContext.Current.CancellationToken);
        Assert.Equal("Already classified", ArchiveWriteMessages.Attached(error));
    }

    [Fact]
    public void Every_read_only_rule_has_its_text_and_place()
    {
        foreach (var test in Cases())
        {
            var explanation = CabRules.ExplainRefusal(() => new MemoryStream(test.Bytes, false), test.Reason,
                TestContext.Current.CancellationToken);
            Assert.Equal((test.Rule, test.Folder, test.File, CabUiText.Refusal(test.Id)), Shown(explanation));
        }
    }

    [Fact]
    public void The_strict_catalog_refuses_each_fixture_with_its_wire_reason()
    {
        foreach (var test in Cases())
        {
            var error = Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(
                new MemoryStream(test.Bytes, writable: false), new string('A', 64),
                TestContext.Current.CancellationToken));
            Assert.Equal(test.Reason, error.Reason);
        }
    }

    [Fact]
    public void The_classifiers_name_the_rule_of_each_fixture()
    {
        foreach (var test in Cases())
        {
            if (test.Rule == CabRefusal.InvalidHeader)
            {
                Assert.Throws<InvalidDataException>(() => CabTestSource.Header(test.Bytes,
                    TestContext.Current.CancellationToken));
                continue;
            }
            var header = CabTestSource.Header(test.Bytes, TestContext.Current.CancellationToken);
            var expected = new CabFinding(test.Rule, test.Folder, test.File);
            var levelH = CabRules.ClassifyHeader(header, test.Bytes.Length);
            if (test.Rule is not (CabRefusal.OversizedBlock or CabRefusal.UnownedBytes or CabRefusal.UnusedBlockBytes))
            {
                Assert.Equal(expected, levelH);
                continue;
            }
            Assert.Null(levelH);
            var levelB = CabRules.ClassifyBlocks(new CabTestSource(test.Bytes), header,
                TestContext.Current.CancellationToken, out _);
            if (test.Rule == CabRefusal.UnusedBlockBytes) Assert.Null(levelB);
            else Assert.Equal(expected, levelB);
        }
    }

    [Fact]
    public void An_unclassified_refusal_uses_the_wire_reason_and_a_canceled_explanation_propagates()
    {
        byte[] bytes = CabFixtures.B0().Build();
        Assert.Equal(CabRefusal.InvalidArchive, CabRules.ExplainRefusal(() => new MemoryStream(bytes, false),
            ArchiveWriteReason.InvalidArchive, TestContext.Current.CancellationToken)?.Rule);
        Assert.Null(CabRules.ExplainRefusal(() => throw new InvalidOperationException(),
            ArchiveWriteReason.BudgetExceeded, TestContext.Current.CancellationToken));

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var error = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "Worker refused.");
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveWriteMessages.ExplainCabRefusal(error,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            () => new MemoryStream(bytes, false), canceled.Token));
    }

    [Fact]
    public void A_read_failure_keeps_the_workers_generic_refusal()
    {
        var error = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "Worker refused.");
        ArchiveWriteMessages.ExplainCabRefusal(error, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            () => throw new IOException("Source went away."), TestContext.Current.CancellationToken);
        Assert.Null(ArchiveWriteMessages.Attached(error));
    }

    internal static IEnumerable<(byte[] Bytes, ArchiveWriteReason Reason, CabRefusal Rule, int Folder, int File, string Id)> Cases()
    {
        static (byte[], ArchiveWriteReason, CabRefusal, int, int, string) Row(byte[] bytes, CabRefusal rule,
            string id, int folder = -1, int file = -1) => (bytes, CabRules.WireReason(rule), rule, folder, file, id);

        yield return Row(CabFixtures.B0().Build()[..35], CabRefusal.InvalidHeader, "CAB-RO-05");
        yield return Row(CabFixtures.B0().Set(13, 0, null, "", "next.cab", "disk").Build(), CabRefusal.SetMember, "CAB-RO-01");
        yield return Row(CabFixtures.B0().Field("flags", 8).Build(), CabRefusal.UnknownHeaderFlags, "CAB-RO-03");
        yield return Row(CabFixtures.B0().Field("reserved1", 1).Build(), CabRefusal.ReservedFieldInUse, "CAB-RO-02");
        byte[] broken = CabFixtures.Signed();
        broken[44] ^= 1;
        yield return Row(broken, CabRefusal.BrokenSignatureReference, "CAB-RO-20");
        byte[] extra = CabFixtures.Signed();
        extra[52] = 1;
        yield return Row(extra, CabRefusal.SignedWithExtraReserve, "CAB-RO-14");
        yield return Row(CabFixtures.B0().Trailing([0x20]).Build(), CabRefusal.TrailingData, "CAB-RO-04");
        var many = new CabTestBuilder();
        for (ushort i = 0; i < 1025; i++) many.AddFolder(0).AddFile($"f{i}", i, 0, 0);
        yield return Row(many.Build(), CabRefusal.TooManyCabFolders, "CAB-RO-07");
        yield return Row(CabFixtures.B0().Field("typeCompress[0]", 4).Build(), CabRefusal.UnknownCompressionMethod, "CAB-RO-09", 0);
        yield return Row(CabFixtures.B0().Field("typeCompress[0]", 0x4000).Build(), CabRefusal.UnknownCompressionBits, "CAB-RO-08", 0);
        yield return Row(CabFixtures.B0().Field("typeCompress[0]", 0x0a72).Build(), CabRefusal.QuantumUnavailable, "CAB-RO-18", 0);
        yield return Row(CabFixtures.B0().Gap(CabTestBuilder.GapPlace.BeforeFiles, [1]).Build(), CabRefusal.NonStandardLayout, "CAB-RO-06");
        yield return Row(CabFixtures.B0().AddFile("missing-folder", 1, 0, 0).Build(), CabRefusal.InvalidArchive, "CAB-RO-05", file: 2);
        yield return Row(CabFixtures.B0().AddFile("unknown-attributes", 0, 40005, 0, 0x0120).Build(), CabRefusal.UnknownAttributes, "CAB-RO-10", 0, 2);
        yield return Row(CabFixtures.B0().AddFile(new CabTestBuilder.Entry([0xc0, 0xaf], 0, 40005, 0, 0x80)).Build(),
            CabRefusal.NameNotUtf8, "CAB-RO-11", 0, 2);
        yield return Row(CabFixtures.B0().AddFile("CON", 0, 40005, 0).Build(), CabRefusal.UnsafeName, "CAB-RO-12", 0, 2);
        yield return Row(CabFixtures.B0().AddFile("a.txt/child.txt", 0, 40005, 0).Build(), CabRefusal.NameClash, "CAB-RO-19", 0, 0);
        yield return Row(CabFixtures.B0().AddFile("overlap.txt", 0, 40003, 3).Build(), CabRefusal.OverlappingFiles, "CAB-RO-13", 0, 2);
        yield return Row(new CabTestBuilder().AddFolder(0, Block.Stored([1, 2]))
            .AddFile("file", 0, 0, 1).Build(), CabRefusal.UnownedBytes, "CAB-RO-16", 0);
        yield return Row(new CabTestBuilder().AddFolder(1, Block.Raw(new byte[32781], 3))
            .AddFile("file", 0, 0, 3).Build(), CabRefusal.OversizedBlock, "CAB-RO-15", 0);
        yield return Row(new CabTestBuilder().AddFolder(0x0f03,
                Block.Raw([.. CabLzxDecoderTests.VectorTwo(), 0, 0], 3))
            .AddFile("abc.txt", 0, 0, 3).Build(), CabRefusal.UnusedBlockBytes, "CAB-RO-17");
    }
}
