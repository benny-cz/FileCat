using System.Buffers.Binary;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;

namespace FileCat.Core.Tests;

/// <summary>TESTS.md §2.25 (WP-W6): the rows of <c>CabRewriteEngineTests</c> under their catalog names.</summary>
public sealed partial class CabRewriteEngineTests
{
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    private static ArchiveTransformEdit Edit(ArchiveChangeKind kind, string revision, string name, string? renamed = null,
        int? inputId = null) => new(kind, new(revision, name, ArchiveMemberType.File, 0), newName: renamed, inputId: inputId);

    [Fact]
    public void A_CAB_folder_without_checksums_is_encoded_with_them_and_a_raw_one_keeps_none()
    {
        byte[] original = CabFixtures.ZeroChecksumB1();
        string revision = Hash(original);
        var source = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var before = CabTestParser.Parse(original);
        Assert.Equal(before.Folders.Select(folder => (folder.Blocks.Length, folder.Blocks.Length)),
            source.Witnesses.Select(witness => (witness.BlocksWithoutChecksum, witness.IncorrectZeroChecksums)));

        // A delete in the first CAB folder: that CAB folder is encoded again, the two others are copied raw.
        var changed = Run(original, Preserve, [Edit(ArchiveChangeKind.Delete, revision, "m/two.txt")], []);
        Assert.Equal([0], changed.Plan.EncodedFolders);
        Assert.Equal([1, 2], changed.Plan.RequiredWitnesses.Select(pair => pair.Output));
        var output = CabTestParser.Parse(changed.Bytes);
        // Every checksum field of the encoded CAB folder holds the value the builder's own routine computes for its record.
        Assert.NotEmpty(output.Folders[0].Blocks);
        foreach (var block in output.Folders[0].Blocks)
            Assert.Equal(CabTestBuilder.Checksum(block.Payload, changed.Bytes.AsSpan(block.Start + 4, 4 + output.Header.DataReserve)),
                block.Checksum);
        Assert.Equal((0, 0), (changed.Catalog.Witnesses[0].BlocksWithoutChecksum, changed.Catalog.Witnesses[0].IncorrectZeroChecksums));
        // The raw CAB folders keep their records, so their blocks keep their zero fields and their counts.
        for (int folder = 1; folder < 3; folder++)
        {
            Assert.Equal(source.Witnesses[folder], changed.Catalog.Witnesses[folder]);
            Assert.All(output.Folders[folder].Blocks, block => Assert.Equal(0u, block.Checksum));
        }
    }

    [Fact]
    public void A_source_that_is_not_the_assessed_one_is_SourceChanged()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);

        // A source whose SHA-256 is not expectedRevision: one pass over the source for the engine's own digest, then
        // SourceChanged, before the strict catalog reads anything and before anything is written.
        using (var counted = new CountedSource(original))
        using (var stage = new MemoryStream())
        {
            var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(counted, Hash([1]), Preserve, stage,
                [], [], [], _ => throw new InvalidOperationException("No input is read."), Ct));
            Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
            Assert.Equal(original.Length, counted.ReadBytes);
            Assert.Equal(1, counted.MaximumOverlappingReads());
            Assert.Equal(0, stage.Length);
        }

        // An input with another length, and one with the declared length and another hash.
        byte[] declared = "declared input"u8.ToArray();
        foreach (byte[] supplied in new[] { "declared input!"u8.ToArray(), "Declared input"u8.ToArray() })
        {
            using var stage = new MemoryStream();
            var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(new MemoryStream(original, false),
                revision, Preserve, stage, [], [new("new.txt", ArchiveMemberType.File, 1)], [Input(1, declared)],
                _ => new MemoryStream(supplied, false), Ct));
            Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
        }

        // A surviving source file whose bytes differ from the catalog's hash: the source changes after the strict catalog
        // read it and before its CAB folder is decoded again. B:zero-csum-b1 has no checksum that would see the change.
        byte[] zero = CabFixtures.ZeroChecksumB1();
        string zeroRevision = Hash(zero);
        using var baseline = new CountedSource((byte[])zero.Clone());
        Assert.Equal(zeroRevision, ArchiveAssessmentWorker.PhysicalDigest(baseline, Ct));
        _ = StrictCabCatalog.Read(baseline, zeroRevision, Ct);
        int catalogReads = baseline.Reads.Count;
        byte[] changing = (byte[])zero.Clone();
        // A byte of s/two.txt, in the second block of the stored CAB folder.
        int at = CabTestParser.Parse(changing).Folders[2].Blocks[1].Start + 8 + 100;
        using var source = new CountedSource(changing);
        bool switched = false;
        source.BeforeTopLevelRead = () =>
        {
            if (!switched && source.Reads.Count == catalogReads) { changing[at] ^= 1; switched = true; }
        };
        using var rebuilt = new MemoryStream();
        var changedFile = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(source, zeroRevision, Preserve, rebuilt,
            [Edit(ArchiveChangeKind.Delete, zeroRevision, "s/one.txt")], [], [], _ => throw new InvalidOperationException(), Ct));
        Assert.True(switched);
        Assert.Equal(ArchiveWriteReason.SourceChanged, changedFile.Reason);
    }

    [Fact]
    public async Task The_worker_derives_the_CAB_folder_plan_from_the_request_alone()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var assessed = new ArchiveAssessment(StrictCabCatalog.Manifest(Preserve, catalog, Ct), revision, original.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
        byte[] replacement = "replaces m/two.txt"u8.ToArray(), added = "a new file"u8.ToArray();
        var data = new Dictionary<int, byte[]> { [11] = replacement, [12] = added };
        // Every kind of output CAB folder: CAB folder 0 is encoded again, 1 stays raw under a rename, 2 is removed with both
        // of its files, and the addition forms a new CAB folder.
        ArchiveTransformEdit[] edits =
        [
            Edit(ArchiveChangeKind.Replace, revision, "m/two.txt", inputId: 11),
            Edit(ArchiveChangeKind.Rename, revision, "l/one.bin", "l/renamed.bin"),
            Edit(ArchiveChangeKind.Delete, revision, "s/one.txt"),
            Edit(ArchiveChangeKind.Delete, revision, "s/two.txt"),
        ];
        var plan = ArchiveCabTransformPlan.Create(Preserve, assessed, [Input(11, replacement), Input(12, added)], edits,
            [new("new.txt", ArchiveMemberType.File, 12)], Ct);
        Assert.Equal([(true, 0), (false, 1), (true, -1)], plan.Folders.Select(folder => (!folder.Raw, folder.SourceFolder)));

        // What the worker receives, read back from the wire: the profile, the source's length and hash, the edits, the
        // additions and the inputs, and no CAB folder plan.
        var invocation = ArchiveTransformWire.Prepare(plan, Ct);
        var nonce = Guid.NewGuid();
        using var wire = new MemoryStream();
        ArchiveTransformWire.WriteRequest(new(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wire, writing: true),
            invocation.Request, Ct);
        wire.Position = 0;
        var request = ArchiveTransformWire.ReadRequest(new(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wire, writing: false), Ct);
        Assert.Equal((Preserve, (long)original.Length, revision), (request.Profile, request.Source!.SourceLength, request.Source.SourceSha256));

        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(new MemoryStream(original, false), request.Source.SourceSha256, request.Profile, stage,
            request.Edits, request.Additions, request.Inputs.Values.ToArray(),
            alias => new MemoryStream(data[invocation.CapturedInputIds[alias]], false), Ct);
        Assert.Equal((plan.Expected.Digest, plan.Expected.ContentDigest, plan.Expected.MetadataDigest),
            (manifest.Digest, manifest.ContentDigest, manifest.MetadataDigest));
        // The output has the parent's CAB folders: methods and block counts of the features, raw ones under their witnesses
        // and encoded ones with a checksum on every block.
        byte[] bytes = stage.ToArray();
        var written = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(plan.Expected.Features.ToArray(), written.Features);
        foreach (var (output, witness) in plan.RequiredWitnesses) Assert.Equal(witness, written.Witnesses[output].Sha256);
        foreach (int output in plan.EncodedFolders) Assert.Equal(0, written.Witnesses[output].IncorrectZeroChecksums);

        // The confined worker given the same request returns the parent's expectation and the same bytes.
        using var confined = new MemoryStream();
        var receipt = await new ArchiveTransformClient((child, _) => Child.Start(child, "archive-transform")).RebuildAsync(invocation,
            confined, () => new MemoryStream(original, false), id => new MemoryStream(data[id], false), Ct);
        Assert.Equal(plan.Expected.Digest, receipt.ManifestDigest);
        Assert.Equal(bytes, confined.ToArray());
    }

    [Fact]
    public void A_signed_source_gives_the_unsigned_shape()
    {
        byte[] signed = CabFixtures.Signed();
        string revision = Hash(signed);
        var source = StrictCabCatalog.Read(new MemoryStream(signed, false), revision, Ct);
        Assert.True(ArchiveCabFeatures.CarriesSignature(source.Features));
        byte[] replacement = "replaced"u8.ToArray();
        foreach (var (edits, inputs) in new (ArchiveTransformEdit[], (ArchiveTransformInput, byte[])[])[]
        {
            ([Edit(ArchiveChangeKind.Rename, revision, "a.txt", "renamed.txt")], []),
            ([Edit(ArchiveChangeKind.Replace, revision, "b.txt", inputId: 1)], [(Input(1, replacement), replacement)]),
        })
        {
            var unsigned = Run(signed, Preserve, edits, [], inputs);
            Assert.True(unsigned.Plan.RemovesSignature);
            var parsed = CabTestParser.Parse(unsigned.Bytes);
            // No reserve and flag 0x0004 clear.
            Assert.Equal((ushort)0, parsed.Header.Flags);
            Assert.Empty(parsed.Header.HeaderReserve);
            Assert.Equal((0, 0), (parsed.Header.FolderReserve, parsed.Header.DataReserve));
            Assert.Equal(36, parsed.Header.HeaderEnd);
            // cbCabinet is the length, and nothing follows the last record.
            Assert.Equal(unsigned.Bytes.Length, parsed.Header.CabinetLength);
            var last = parsed.Folders.Last(folder => folder.Blocks.Length != 0).Blocks[^1];
            Assert.Equal(unsigned.Bytes.Length, last.Start + last.TotalBytes);
            Assert.False(ArchiveCabFeatures.CarriesSignature(unsigned.Catalog.Features));
        }
    }

    [Fact]
    public void A_header_reserve_setID_and_iCabinet_are_kept()
    {
        byte[] reserve = Enumerable.Range(0, 40).Select(i => (byte)(i * 7 + 3)).ToArray();
        byte[] replacement = "replaced"u8.ToArray();
        foreach (var (bytes, headerReserve) in new (byte[], byte[])[]
        {
            // Built with the reserves (40, 0, 0), and with the flag and three zero sizes.
            (CabFixtures.B0().Reserve(40, 0, 0, reserve).Field("setID", 0x4321).Field("iCabinet", 9).Build(), reserve),
            (CabFixtures.B0().Reserve(0, 0, 0).Field("setID", 0x4321).Field("iCabinet", 9).Build(), []),
        })
        {
            string revision = Hash(bytes);
            var source = CabTestParser.Parse(bytes).Header;
            Assert.Equal(((ushort)4, headerReserve.Length), (source.Flags, source.HeaderReserve.Length));
            foreach (var (edits, inputs) in new (ArchiveTransformEdit[], (ArchiveTransformInput, byte[])[])[]
            {
                ([Edit(ArchiveChangeKind.Rename, revision, "b.txt", "renamed.txt")], []),
                ([Edit(ArchiveChangeKind.Replace, revision, "a.txt", inputId: 1)], [(Input(1, replacement), replacement)]),
            })
            {
                var result = Run(bytes, Preserve, edits, [], inputs);
                var header = CabTestParser.Parse(result.Bytes).Header;
                Assert.Equal((ushort)4, header.Flags);
                Assert.Equal(headerReserve, header.HeaderReserve);
                Assert.Equal((0, 0), (header.FolderReserve, header.DataReserve));
                // The four bytes of the sizes are written also when all three are zero.
                Assert.Equal(36 + 4 + headerReserve.Length, header.HeaderEnd);
                Assert.Equal(((ushort)0x4321, (ushort)9), (header.SetId, header.Index));
                Assert.False(result.Plan.RemovesSignature);
            }
        }
    }

    [Fact]
    public async Task The_source_is_read_in_at_most_four_passes_and_each_input_once()
    {
        // The real proxy fills a short native completion inside the request (plan §5.7.1): one request of 65,524 bytes over
        // a view that completes at most 4,096 bytes a read is answered whole and charged once, so a grant of one pass is
        // then spent.
        byte[] page = CabFixtureInputs.Random(ArchiveIoAuthority.MaximumReadBytes);
        var pageView = new ProxiedView(page, int.MaxValue);
        using (var none = new MemoryStream())
        using (var authority = new ArchiveIoAuthority([new(0, page.Length)], _ => pageView.Open(), new ArchiveStageProxy(none, 0, 0),
                   page.Length))
        {
            var reply = authority.Handle(new(ArchiveWorkerMessage.Read, ReadFrame(0, page.Length)));
            Assert.Equal(page, reply.Payload[12..]);
            Assert.Equal(page.Length, pageView.Requested);
            Assert.Equal(ArchiveWriteReason.ProtocolViolation,
                Assert.Throws<ArchiveWriteException>(() => authority.Handle(new(ArchiveWorkerMessage.Read, ReadFrame(0, 1)))).Reason);
        }

        // B1 with a replacement in its MSZIP CAB folder and two additions from one captured file. That file is larger than
        // five times the source, so that the transform's I/O allowance (five source passes and each alias once) holds only
        // when the expression counts the length of both aliases.
        byte[] b1 = CabFixtures.B1().Build();
        string revision = Hash(b1);
        byte[] replacement = CabFixtureInputs.Lines(3000, 5);
        byte[] shared = CabFixtureInputs.Lines(5 * b1.Length + 1, 6);
        var assessed = Assessment(b1);
        var plan = ArchiveCabTransformPlan.Create(Preserve, assessed, [Input(1, replacement), Input(2, shared)],
            [Edit(ArchiveChangeKind.Replace, revision, "m/one.txt", inputId: 1)],
            [new("u.bin", ArchiveMemberType.File, 2), new("v.bin", ArchiveMemberType.File, 2)], Ct);
        var invocation = ArchiveTransformWire.Prepare(plan, Ct);
        // Two aliases of the one captured file: two lengths in the request the CPU and I/O allowances are computed from.
        Assert.Equal(3, invocation.Request.Inputs.Count);
        int[] aliases = invocation.CapturedInputIds.Where(pair => pair.Value == 2).Select(pair => pair.Key).Order().ToArray();
        Assert.Equal(2, aliases.Length);
        Assert.All(aliases, alias => Assert.Equal(shared.Length, invocation.Request.Inputs[alias].Length));
        Assert.Equal(replacement.Length + 2L * shared.Length, invocation.Request.Inputs.Values.Sum(input => input.Length));
        Assert.True(shared.Length > 5L * b1.Length);

        var run = await Proxied(invocation, b1, new Dictionary<int, byte[]> { [1] = replacement, [2] = shared });
        Assert.Equal(plan.Expected.Digest, run.Receipt.ManifestDigest);
        Assert.InRange(run.Source.Requested, 1, 4L * b1.Length);
        Assert.Equal(replacement.Length, run.Inputs[1].Requested);
        Assert.Equal(1, run.Inputs[1].MaximumOverlap);
        // One traversal of each alias: the captured file's bytes were asked for exactly twice.
        Assert.Equal(2L * shared.Length, run.Inputs[2].Requested);
        Assert.Equal(2, run.Inputs[2].MaximumOverlap);

        // The direct parent's physical comparison of the raw CAB folders is counted apart: at least the raw runs, and at most
        // one traversal of the held source plus one fixed read of its header (one read buffer, C-CAB-READ-BUFFER).
        var held = new CountedHeld(b1);
        var verified = await new ArchiveVerificationClient((nonce, _) => Child.Start(nonce, "archive-verify")).VerifyAsync(
            new("stage", run.Stage.Length, Hash(run.Stage)), plan.Expected, () => new MemoryStream(run.Stage, false), Ct,
            requiredWitnesses: plan.RequiredWitnesses, encodedFolders: plan.EncodedFolders,
            cabProof: ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)),
                plan.RequiredWitnesses.Select(pair => (pair.Output, plan.Folders[pair.Output].SourceFolder)).ToArray()));
        Assert.Equal(plan.Expected.Digest, verified.ManifestDigest);
        long rawRuns = plan.RequiredWitnesses.Sum(pair => assessed.FolderWitnesses![plan.Folders[pair.Output].SourceFolder].RunBytes);
        Assert.True(rawRuns > 0);
        Assert.InRange(held.Requested, rawRuns, b1.Length + CabFormat.ReadBufferBytes);

        // An admitted cabinet of 1,024 tiny consecutive CAB folders, and stored cabinets whose length lies at, before and
        // after an edge of the 65,524-byte reads, or whose last record holds one byte: a rename (every CAB folder raw) and a
        // delete (a CAB folder decoded and encoded again).
        foreach (byte[] cabinet in new[]
        {
            CabFixtures.Folders1024().Build(),
            StoredOfLength(2 * ArchiveIoAuthority.MaximumReadBytes), StoredOfLength(2 * ArchiveIoAuthority.MaximumReadBytes - 1),
            StoredOfLength(2 * ArchiveIoAuthority.MaximumReadBytes + 1), StoredWithContent(3 * 32768 + 1),
        })
        {
            var source = Assessment(cabinet);
            var members = source.Manifest.Members;
            foreach (var edit in new[]
            {
                Edit(ArchiveChangeKind.Rename, source.SourceSha256, members[^1].Name, "renamed.bin"),
                Edit(ArchiveChangeKind.Delete, source.SourceSha256, members[0].Name),
            })
            {
                var changed = ArchiveCabTransformPlan.Create(Preserve, source, [], [edit], [], Ct);
                var counted = await Proxied(ArchiveTransformWire.Prepare(changed, Ct), cabinet, new Dictionary<int, byte[]>());
                Assert.Equal(changed.Expected.Digest, counted.Receipt.ManifestDigest);
                Assert.InRange(counted.Source.Requested, 1, 4L * cabinet.Length);
            }
        }

        // A source that ends early fails.
        var early = await Assert.ThrowsAsync<ArchiveWriteException>(() =>
            Proxied(invocation, b1, new Dictionary<int, byte[]> { [1] = replacement, [2] = shared }, endOfFileAt: b1.Length / 2));
        Assert.Equal(ArchiveWriteReason.SourceChanged, early.Reason);
    }

    [Fact]
    public void The_returned_manifest_carries_the_hashes_observed_while_writing()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        byte[] replacement = "observed while writing"u8.ToArray(), added = CabFixtureInputs.Lines(70000, 9);
        ArchiveTransformEdit[] edits = [Edit(ArchiveChangeKind.Replace, revision, "m/three.txt", inputId: 1)];
        ArchiveTransformAddition[] additions = [new("new.txt", ArchiveMemberType.File, 2)];
        ArchiveTransformInput[] inputs = [Input(1, replacement), Input(2, added)];
        var plan = ArchiveCabTransformPlan.Create(Preserve, Assessment(original), inputs, edits, additions, Ct);
        using var stage = new MemoryStream();
        var returned = CabRewriteEngine.Rebuild(new MemoryStream(original, false), revision, Preserve, stage, edits, additions, inputs,
            id => new MemoryStream(id == 1 ? replacement : added, false), Ct);
        Assert.Equal((plan.Expected.Digest, plan.Expected.ContentDigest, plan.Expected.MetadataDigest),
            (returned.Digest, returned.ContentDigest, returned.MetadataDigest));
        Assert.Equal(plan.Expected.Members.Select(member => (member.Name, member.Length, member.Sha256)),
            returned.Members.Select(member => (member.Name, member.Length, member.Sha256)));
        // Those hashes are the hashes of the bytes that were written.
        byte[] bytes = stage.ToArray();
        var written = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(returned.Members.Select(member => member.Sha256), written.Files.Select(file => file.Sha256));
        Assert.Contains(returned.Members, member => member.Name == "m/three.txt" && member.Sha256 == Hash(replacement));

        // An input whose bytes differ from its declared hash, at its declared length: SourceChanged, and no manifest.
        byte[] other = (byte[])added.Clone();
        other[^1] ^= 1;
        ArchiveWriteManifest? none = null;
        using var failed = new MemoryStream();
        var error = Assert.Throws<ArchiveWriteException>(() => none = CabRewriteEngine.Rebuild(new MemoryStream(original, false), revision,
            Preserve, failed, edits, additions, inputs, id => new MemoryStream(id == 1 ? replacement : other, false), Ct));
        Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
        Assert.Null(none);
    }

    /// <summary>A worker's read request of grant 0: <paramref name="count"/> bytes at <paramref name="offset"/>.</summary>
    private static byte[] ReadFrame(long offset, int count)
    {
        byte[] request = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(4), offset);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(12), count);
        return request;
    }

    private static ArchiveAssessment Assessment(byte[] bytes)
    {
        string revision = Hash(bytes);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), revision, Ct);
        return new(StrictCabCatalog.Manifest(Preserve, catalog, Ct), revision, bytes.Length, revision) { FolderWitnesses = catalog.Witnesses };
    }

    /// <summary>A stored cabinet of two files whose length is exactly <paramref name="length"/> bytes.</summary>
    private static byte[] StoredOfLength(int length)
    {
        // 36 header, 8 CAB folder, two file entries of 22 bytes, and 8 per block.
        for (int blocks = 1; blocks < 64; blocks++)
        {
            int content = length - 88 - 8 * blocks;
            if (content > 0 && (content + 32767) / 32768 == blocks)
            {
                byte[] bytes = StoredWithContent(content);
                Assert.Equal(length, bytes.Length);
                return bytes;
            }
        }
        throw new ArgumentOutOfRangeException(nameof(length));
    }

    private static byte[] StoredWithContent(int length)
    {
        byte[] content = CabFixtureInputs.Lines(length, 13);
        uint half = (uint)(length / 2);
        return new CabTestBuilder().AddFolder(0, content.Chunk(32768).Select(Block.Stored).ToArray())
            .AddFile("a.bin", 0, 0, half).AddFile("b.bin", 0, half, (uint)length - half).Build();
    }

    private sealed record ProxiedRun(ArchiveTransformReceipt Receipt, byte[] Stage, ProxiedView Source,
        IReadOnlyDictionary<int, ProxiedView> Inputs);

    /// <summary>
    /// Runs the confined transform worker through the real parent proxy, over views that complete each native read with
    /// at most 4,096 bytes (short completions), and counts the bytes the proxy was asked for, per captured file.
    /// </summary>
    private static async Task<ProxiedRun> Proxied(ArchiveTransformInvocation invocation, byte[] source,
        IReadOnlyDictionary<int, byte[]> captured, int endOfFileAt = int.MaxValue)
    {
        var sourceView = new ProxiedView(source, endOfFileAt);
        var inputViews = captured.ToDictionary(pair => pair.Key, pair => new ProxiedView(pair.Value, int.MaxValue));
        using var stage = new MemoryStream();
        var receipt = await new ArchiveTransformClient((nonce, _) => Child.Start(nonce, "archive-transform")).RebuildAsync(invocation,
            stage, () => sourceView.Open(), id => inputViews[id].Open(), Ct);
        return new(receipt, stage.ToArray(), sourceView, inputViews);
    }

    /// <summary>
    /// The bytes of one native file as the parent proxy reads them. Each request of the proxy positions the view and reads
    /// once; a later read without a new position completes the same request. Every read returns at most 4,096 bytes.
    /// </summary>
    private sealed class ProxiedView(byte[] bytes, int endOfFileAt)
    {
        private readonly byte[] content = bytes;
        private readonly long end = endOfFileAt;
        private readonly List<(long At, int Count)> requests = [];
        internal long Requested { get { lock (requests) return requests.Sum(request => (long)request.Count); } }

        /// <summary>The largest number of requests that asked for one byte.</summary>
        internal int MaximumOverlap
        {
            get
            {
                var edges = new int[content.Length + 1];
                lock (requests)
                    foreach (var (at, count) in requests) { edges[at]++; edges[at + count]--; }
                int current = 0, maximum = 0;
                foreach (int edge in edges) maximum = Math.Max(maximum, current += edge);
                return maximum;
            }
        }

        internal Stream Open() => new View(this);

        private sealed class View(ProxiedView owner) : MemoryStream(owner.content, writable: false)
        {
            private bool positioned;

            public override long Position
            {
                get => base.Position;
                set { base.Position = value; positioned = true; }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                long at = Position;
                if (positioned && count > 0) lock (owner.requests) owner.requests.Add((at, (int)Math.Min(count, Length - at)));
                positioned = false;
                int allowed = (int)Math.Clamp(Math.Min(owner.end - at, 4096), 0, count);
                return base.Read(buffer, offset, allowed);
            }

            public override int Read(Span<byte> buffer)
            {
                byte[] bytes = new byte[buffer.Length];
                int read = Read(bytes, 0, bytes.Length);
                bytes.AsSpan(0, read).CopyTo(buffer);
                return read;
            }
        }
    }

    /// <summary>A held source whose views count every byte the parent asks of them.</summary>
    private sealed class CountedHeld(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)), "parent", "cabinet.cab",
            new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        private long requested;
        internal long Requested => Interlocked.Read(ref requested);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new Counting(this, bytes); }

        private sealed class Counting(CountedHeld owner, byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = base.Read(buffer, offset, count);
                Interlocked.Add(ref owner.requested, read);
                return read;
            }

            public override int Read(Span<byte> buffer)
            {
                byte[] bytes = new byte[buffer.Length];
                int read = Read(bytes, 0, bytes.Length);
                bytes.AsSpan(0, read).CopyTo(buffer);
                return read;
            }
        }
    }
}
