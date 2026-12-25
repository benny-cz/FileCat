using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabBudgetTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public void The_transform_allowance_adds_ExtraCpu_before_the_cap()
    {
        const long bytes = 25L << 20;
        var input = new ArchiveTransformInput(1, bytes, Hash([1]), DateTimeOffset.UnixEpoch);
        var cab = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3),
            null, [input], [], [new("file", ArchiveMemberType.File, 1)], TestContext.Current.CancellationToken);
        Assert.Equal(100, cab.ExtraCpu.TotalSeconds);
        var invocation = ArchiveTransformWire.Prepare(cab, TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(100), invocation.ExtraCpu);
        Assert.Equal(180.005, ArchiveAssessmentClient.CpuAllowance(bytes,
            invocation.Expected.Members.Count, invocation.ExtraCpu).TotalSeconds, 3);

        var tar = ArchiveTarTransformPlan.Create(null,
            [new ArchiveTransformInput(1, 1, Hash([1]), DateTimeOffset.UnixEpoch)], [],
            [new("file", ArchiveMemberType.File, 1)], TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.Zero, ArchiveTransformWire.Prepare(tar, TestContext.Current.CancellationToken).ExtraCpu);
        Assert.Equal(7200, ArchiveAssessmentClient.CpuAllowance(ArchiveWritePolicy.MaxPhysicalBytes,
            knownMembers: 100000, extra: TimeSpan.FromSeconds(100)).TotalSeconds);
    }

    [Fact]
    public void Repeated_input_aliases_are_charged_before_a_new_LZX_job_is_admitted()
    {
        const long mib = 1L << 20;
        var input = new ArchiveTransformInput(1, 600 * mib, Hash([1]), new ArchiveTimestamp(0, 0),
            localOffsetMinutes: 0);
        var additions = new[]
        {
            new ArchiveTransformAddition("a.bin", ArchiveMemberType.File, 1),
            new ArchiveTransformAddition("b.bin", ArchiveMemberType.File, 1),
        };
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3), null, [input], [], additions,
            TestContext.Current.CancellationToken));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Contains("processing time", error.Message);
    }

    [Fact]
    public void A_replacement_and_additions_charge_each_alias_beside_the_original()
    {
        const long mib = 1L << 20;
        byte[] bytes = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab"));
        string revision = Hash(bytes);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision,
            TestContext.Current.CancellationToken);
        var assessment = new ArchiveAssessment(
            StrictCabCatalog.Manifest(profile, catalog, TestContext.Current.CancellationToken),
            revision, bytes.Length, revision) { FolderWitnesses = catalog.Witnesses };
        var input = new ArchiveTransformInput(1, 400 * mib, Hash([1]), new ArchiveTimestamp(0, 0),
            localOffsetMinutes: 0);
        var edits = new[] { new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new ArchiveMemberKey(revision, "ladder.bin", ArchiveMemberType.File, 0), inputId: 1) };
        var additions = new[]
        {
            new ArchiveTransformAddition("a.bin", ArchiveMemberType.File, 1),
            new ArchiveTransformAddition("b.bin", ArchiveMemberType.File, 1),
        };
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(
            profile, assessment, [input], edits, additions, TestContext.Current.CancellationToken));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Contains("processing time", error.Message);
    }

    [Fact]
    public void The_CAB_planner_refuses_a_retained_heap_charge_above_its_own_limit()
    {
        var input = new ArchiveTransformInput(1, 0, Hash([]), new ArchiveTimestamp(0, 0),
            localOffsetMinutes: 0);
        var addition = new ArchiveTransformAddition("empty.txt", ArchiveMemberType.File, 1);
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.CreateCaptured(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null, [input], [], [addition],
            default, TestContext.Current.CancellationToken,
            retainedHeapBytes: ArchiveCabBudget.MaxWorkerRetainedBytes));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
    }

    [Fact]
    public void LZX_workspace_is_reserved_before_a_CAB_rewrite_is_admitted()
    {
        var input = new ArchiveTransformInput(1, 1, Hash([1]), new ArchiveTimestamp(0, 0),
            localOffsetMinutes: 0);
        var addition = new ArchiveTransformAddition("one.bin", ArchiveMemberType.File, 1);
        const long retained = ArchiveCabBudget.MaxWorkerRetainedBytes - ArchiveCabBudget.MaxLzxRetainedBytes / 2;
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.CreateCaptured(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, 2), null, [input], [], [addition],
            default, TestContext.Current.CancellationToken, retainedHeapBytes: retained));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
    }

    [Fact]
    public void A_strict_CAB_manifest_counts_the_catalog_it_keeps_live()
    {
        byte[] bytes = CabFixtures.B0().Build();
        string revision = Hash(bytes);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision,
            TestContext.Current.CancellationToken);
        var overBudget = catalog with { RetainedHeapBytes = ArchiveCabBudget.MaxWorkerRetainedBytes };
        var error = Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Manifest(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), overBudget,
            TestContext.Current.CancellationToken));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
    }

    [Fact]
    public void The_worker_keeps_the_decoded_request_in_its_CAB_memory_account()
    {
        var input = new ArchiveTransformInput(1, 0, Hash([]), new ArchiveTimestamp(0, 0),
            localOffsetMinutes: 0);
        using var stage = new MemoryStream();
        var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(null, null,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), stage, [],
            [new ArchiveTransformAddition("empty.txt", ArchiveMemberType.File, 1)], [input],
            _ => new MemoryStream([], writable: false), TestContext.Current.CancellationToken,
            retainedRequestBytes: ArchiveCabBudget.MaxWorkerRetainedBytes));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Equal(0, stage.Length);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    [Fact]
    public void The_dry_run_charges_the_catalog_figure_the_worker_holds()
    {
        // The strict catalog charges its figure from the header; the planner charges the same figure from the
        // assessment, in the parent's dry run and in the worker alike (plan §6.3, W-06). Every kind of CAB folder, a
        // signature, a header reserve and 65,535 file entries.
        foreach (byte[] bytes in new[] { CabFixtures.B1().Build(), CabFixtures.Signed(), CabFixtures.PlanReserveHeader().Build(),
                     CabFixtures.Files65535().Build() })
        {
            var (assessment, catalog) = Assess(bytes);
            Assert.Equal(catalog.RetainedHeapBytes,
                ArchiveCabBudget.CatalogRetainedBytes(assessment.Manifest.Members, assessment.Manifest.Features));
        }

        // The planner charges it: a request that leaves the figure less room than it needs is refused at the review, and
        // one that leaves it room passes.
        var (source, held) = Assess(CabFixtures.B1().Build());
        var input = new ArchiveTransformInput(1, 0, Hash([]), new ArchiveTimestamp(0, 0), localOffsetMinutes: 0);
        var addition = new ArchiveTransformAddition("new.txt", ArchiveMemberType.File, 1);
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.CreateCaptured(Preserve, source, [input], [],
            [addition], default, Ct, retainedHeapBytes: ArchiveCabBudget.MaxWorkerRetainedBytes - held.RetainedHeapBytes + 1));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        _ = ArchiveCabTransformPlan.CreateCaptured(Preserve, source, [input], [], [addition], default, Ct,
            retainedHeapBytes: ArchiveCabBudget.MaxWorkerRetainedBytes - held.RetainedHeapBytes - (1 << 20));
    }

    private static (ArchiveAssessment Assessment, CabWriteCatalog Catalog) Assess(byte[] bytes)
    {
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        return (new(StrictCabCatalog.Manifest(Preserve, catalog, Ct), catalog.Revision, catalog.Length, catalog.Revision)
            { FolderWitnesses = catalog.Witnesses }, catalog);
    }

    [Fact]
    public async Task An_assessment_of_a_cabinet_may_read_four_times_its_length()
    {
        byte[] cabinet = CabFixtures.B0().Build();
        var source = new CountingSource(cabinet);
        ArchiveAssessmentClientTests.Scripted? child = null;
        // Four whole passes (C-CAB-PASSES-ASSESS), then one byte more.
        var client = new ArchiveAssessmentClient((nonce, _) => child = new(Script(nonce, ArchiveAssessmentWire.HelloFor(false, 2),
            [.. Passes(0, cabinet.Length, 4), (0, 0L, 1)])), protocolVersion: 2);
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
            client.AssessAsync(new(Preserve, cabinet.Length, Hash(cabinet)), source.Open, Ct));
        Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
        Assert.Equal(4L * cabinet.Length, source.Served);
        Assert.Equal(4, ArchiveCabBudget.AssessmentSourcePasses);
        Assert.True(child!.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_transform_may_read_the_source_five_times_and_each_input_once(bool oneMoreOfTheOriginal)
    {
        byte[] cabinet = CabFixtures.B0().Build();
        byte[] payload = "a new file"u8.ToArray();
        var invocation = Invocation(cabinet, payload);
        int inputId = Assert.Single(invocation.Request.Inputs.Values).Id;
        var original = new CountingSource(cabinet);
        var input = new CountingSource(payload);
        (int, long, int) oneMore = oneMoreOfTheOriginal ? (0, 0L, 1) : (inputId, 0L, 1);
        ArchiveAssessmentClientTests.Scripted? child = null;
        // Five whole passes of the original and one of the input (C-CAB-PASSES-SOURCE, C-CAB-PASSES-INPUT), then one
        // byte more of either.
        var client = new ArchiveTransformClient((nonce, _) => child = new(Script(nonce, ArchiveTransformWire.HelloFor(2),
            [.. Passes(0, cabinet.Length, 5), .. Passes(inputId, payload.Length, 1), oneMore])), protocolVersion: 2);
        using var stage = new MemoryStream();
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
            client.RebuildAsync(invocation, stage, original.Open, _ => input.Open(), Ct));
        Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
        Assert.Equal(5L * cabinet.Length, original.Served);
        Assert.Equal(payload.Length, input.Served);
        Assert.Equal(0, stage.Length);
        Assert.True(child!.Disposed);
        Assert.Equal((5, 1), (ArchiveCabBudget.TransformSourcePasses, ArchiveCabBudget.InputPasses));
    }

    [Theory]
    [InlineData(35)]
    [InlineData(36)]
    public async Task The_smallest_cabinet_output_is_36_bytes(int length)
    {
        byte[] cabinet = CabFixtures.B0().Build();
        var invocation = Invocation(cabinet, "a new file"u8.ToArray());
        var expected = invocation.Expected;
        var client = new ArchiveTransformClient((nonce, _) =>
        {
            using var output = new MemoryStream();
            var wire = new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes, ArchiveWorkerProtocol.SecretVersion);
            wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveTransformWire.HelloFor(2));
            byte[] write = new byte[8 + length];
            wire.Write(output, ArchiveWorkerMessage.Write, write);
            new ArchiveWorkerRecords(wire, output, writing: true).Write(ArchiveControlRecord.Receipt,
                ArchiveTransformWire.Receipt(new(length, expected.Digest, expected.ContentDigest, expected.MetadataDigest)));
            wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(expected.Digest));
            return new ArchiveAssessmentClientTests.Scripted(output.ToArray());
        }, protocolVersion: 2);
        using var stage = new MemoryStream();
        Task<ArchiveTransformReceipt> Rebuild() => client.RebuildAsync(invocation, stage,
            () => new MemoryStream(cabinet, writable: false), _ => throw new InvalidOperationException("No input is read."), Ct);
        if (length < ArchiveTransformWire.MinimumOutputLength(ArchiveWriteFormat.Cab))
            Assert.Equal(ArchiveWriteReason.ProtocolViolation, (await Assert.ThrowsAsync<ArchiveWriteException>(Rebuild)).Reason);
        else
            Assert.Equal(length, (await Rebuild()).Length);
        Assert.Equal(36, ArchiveTransformWire.MinimumOutputLength(ArchiveWriteFormat.Cab));
    }

    [Fact]
    public void The_ten_formats_keep_their_pass_counts()
    {
        foreach (var format in Enum.GetValues<ArchiveWriteFormat>())
        {
            Assert.Equal(format switch { ArchiveWriteFormat.SevenZip => 5, _ => 4 }, ArchiveWorkerPasses.AssessmentSource(format));
            Assert.Equal(format switch { ArchiveWriteFormat.Tar => 3, ArchiveWriteFormat.SevenZip => 6, ArchiveWriteFormat.Cab => 5, _ => 4 },
                ArchiveWorkerPasses.TransformSource(format));
            Assert.Equal(format == ArchiveWriteFormat.Rar5 ? 2 : 1, ArchiveWorkerPasses.TransformInput(format, null));
        }
        Assert.Equal(4, ArchiveWorkerPasses.TransformInput(ArchiveWriteFormat.SevenZip, ArchiveSevenZipFilter.Bcj2));
        var unknown = (ArchiveWriteFormat)999;
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() => ArchiveWorkerPasses.AssessmentSource(unknown)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() => ArchiveWorkerPasses.TransformSource(unknown)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() => ArchiveWorkerPasses.TransformInput(unknown, null)).Reason);
    }

    /// <summary>A CAB update of B0 that adds one file: an original (ID 0) and one captured input.</summary>
    private static ArchiveTransformInvocation Invocation(byte[] cabinet, byte[] payload)
    {
        string revision = Hash(cabinet);
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false), revision, Ct);
        var source = new ArchiveAssessment(StrictCabCatalog.Manifest(Preserve, catalog, Ct), revision, cabinet.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
        var input = new ArchiveTransformInput(1, payload.Length, Hash(payload), new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var plan = ArchiveCabTransformPlan.Create(Preserve, source, [input], [], [new("added.txt", ArchiveMemberType.File, 1)], Ct);
        return ArchiveTransformWire.Prepare(plan, Ct);
    }

    /// <summary>Whole passes over one granted stream, in reads of at most one data frame.</summary>
    private static IEnumerable<(int Id, long Offset, int Count)> Passes(int id, long length, int passes)
    {
        for (int pass = 0; pass < passes; pass++)
            for (long offset = 0; offset < length; offset += ArchiveIoAuthority.MaximumReadBytes)
                yield return (id, offset, (int)Math.Min(ArchiveIoAuthority.MaximumReadBytes, length - offset));
    }

    /// <summary>A scripted worker's output: its hello, then one read request per entry.</summary>
    private static byte[] Script(Guid nonce, ReadOnlySpan<byte> hello, IEnumerable<(int Id, long Offset, int Count)> reads)
    {
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes, ArchiveWorkerProtocol.SecretVersion);
        wire.Write(output, ArchiveWorkerMessage.Hello, hello);
        foreach (var (id, offset, count) in reads)
        {
            byte[] request = new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(request, id);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(4), offset);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(12), count);
            wire.Write(output, ArchiveWorkerMessage.Read, request);
        }
        return output.ToArray();
    }

    /// <summary>A pinned stream that counts the bytes the parent's authority served from it.</summary>
    private sealed class CountingSource(byte[] bytes)
    {
        internal long Served { get; private set; }
        internal Stream Open() => new Counter(this, bytes);
        private sealed class Counter(CountingSource owner, byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            // A derived MemoryStream reads spans through this overload (Stream.Read(Span) rents and copies).
            public override int Read(byte[] buffer, int offset, int count) { int read = base.Read(buffer, offset, count); owner.Served += read; return read; }
        }
    }
}
