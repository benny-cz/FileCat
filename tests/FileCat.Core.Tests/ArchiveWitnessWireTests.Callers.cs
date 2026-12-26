using System.Buffers.Binary;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Tests;
using static FileCat.Tests.ProcessAuthorityScopes;
using Block = FileCat.Tests.CabTestBuilder.Block;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;
using Scripted = FileCat.Core.Tests.ArchiveAssessmentClientTests.Scripted;

namespace FileCat.Core.Tests;

/// <summary>TESTS.md §5.7: the comparisons of <c>ArchiveVerificationClient.VerifyAsync</c> and what its callers pass.</summary>
public sealed partial class ArchiveWitnessWireTests
{
    private static readonly ArchiveWriteProfile Preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    [Fact]
    public async Task Verification_requires_each_required_witness_and_a_checksum_on_every_encoded_block()
    {
        string log = Path.Combine(logs.Path, Guid.NewGuid().ToString("N"));
        using (Ordinary()) AppLog.Initialize(log);
        // Two stored CAB folders: output 0 is encoded, output 1 a raw copy of the held source's CAB folder 1.
        byte[] source = TwoFolders(Block.Stored("abcd"u8.ToArray()), Block.Stored("efgh"u8.ToArray()));
        var held = new Held(source);
        var proof = ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(1, 1)]);
        var sourceWitnesses = Catalog(source).Witnesses;
        IReadOnlyList<(int Output, string Witness)> required = [(1, sourceWitnesses[1].Sha256)];
        int[] encoded = [0];
        var failures = new List<string>();

        // The unchanged stage, with the worker's honest witnesses, passes.
        Assert.Equal(Manifest(source).Digest, (await Verify(source, Witnesses(source), required, encoded, proof)).ManifestDigest);

        // A raw CAB folder whose hash differs from the required witness: CAB-V-01 (its block's checksum stored as 0).
        byte[] rawChanged = WithChecksum(source, folder: 1, value: 0);
        failures.Add(await Fails("CAB-V-01", rawChanged, Witnesses(rawChanged), required, encoded, proof));
        // A witness whose run length differs from the physical run: CAB-V-01.
        var longer = Witnesses(source).ToArray();
        longer[1] = longer[1] with { RunBytes = longer[1].RunBytes + 1 };
        failures.Add(await Fails("CAB-V-01", source, longer, required, encoded, proof));
        // An encoded CAB folder with an incorrect zero checksum field, which the worker reports: CAB-V-02.
        byte[] zero = WithChecksum(source, folder: 0, value: 0);
        Assert.Equal((1, 1), (Witnesses(zero)[0].BlocksWithoutChecksum, Witnesses(zero)[0].IncorrectZeroChecksums));
        failures.Add(await Fails("CAB-V-02", zero, Witnesses(zero), required, encoded, proof));
        // (1, 0) passes when the stored zero is the value the record computes to.
        byte[] computedZero = TwoFolders(Block.Stored([4, 0, 4, 0]).Checksum(0), Block.Stored("efgh"u8.ToArray()));
        Assert.Equal((1, 0), (Witnesses(computedZero)[0].BlocksWithoutChecksum, Witnesses(computedZero)[0].IncorrectZeroChecksums));
        Assert.Equal(Manifest(computedZero).Digest,
            (await Verify(computedZero, Witnesses(computedZero), required, encoded, proof)).ManifestDigest);

        // The result also requires both independent byte checks. The raw comparison with the held source: a stage whose raw
        // CAB folder holds another payload, under a required witness that the worker's report satisfies.
        byte[] otherPayload = (byte[])source.Clone();
        int payloadAt = CabTestParser.Parse(otherPayload).Folders[1].Blocks[0].Start + 8;
        otherPayload[payloadAt] ^= 1;
        RechecksumFolder(otherPayload, folder: 1);
        int opens = held.Opens;
        failures.Add(await Fails("CAB-V-01", otherPayload, Witnesses(otherPayload), [(1, Witnesses(otherPayload)[1].Sha256)],
            encoded, proof));
        // One view of the held source counts its CAB folders before the worker starts, the other is the raw comparison.
        Assert.Equal(opens + 2, held.Opens);
        // The parent's own checksum calculation for an encoded CAB folder: an incorrect zero field, and a wrong nonzero
        // field, that the worker's report calls sound.
        var soundZero = Witnesses(zero).ToArray();
        soundZero[0] = soundZero[0] with { IncorrectZeroChecksums = 0 };
        failures.Add(await Fails("CAB-V-02", zero, soundZero, required, encoded, proof));
        byte[] wrong = WithChecksum(source, folder: 0, value: CabTestParser.Parse(source).Folders[0].Blocks[0].Checksum ^ 1);
        failures.Add(await Fails("CAB-V-02", wrong, Witnesses(source), required, encoded, proof, Manifest(source)));

        // Before any worker is started: a null proof or list, a missing, duplicate or out-of-range index, a raw source map
        // that does not match the raw outputs, and an output that is both raw and encoded are InvalidRequest.
        int launches = 0;
        var unlaunched = new ArchiveVerificationClient((_, _) => { launches++; throw new InvalidOperationException("Launched."); });
        foreach (var (label, requiredList, encodedList, cabProof) in new (string, IReadOnlyList<(int, string)>?, IReadOnlyList<int>?, ArchiveCabVerificationProof?)[]
        {
            ("no proof", required, encoded, null),
            ("no required list", null, encoded, proof),
            ("no encoded list", required, null, proof),
            ("a missing index", required, [], proof),
            ("a duplicate index", required, [0, 0], proof),
            ("an index out of range", required, [0, 2], proof),
            ("a raw map to another output", required, encoded, ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 1)])),
            ("a raw map to no source CAB folder", required, encoded, ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(1, 2)])),
            ("raw and encoded", required, [0, 1], proof),
        })
        {
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => unlaunched.VerifyAsync(Version(source), Manifest(source),
                () => throw new InvalidOperationException("The stage was opened."), Ct, requiredWitnesses: requiredList,
                encodedFolders: encodedList, cabProof: cabProof));
            Assert.True(error.Reason == ArchiveWriteReason.InvalidRequest, label);
        }
        // A cabinet without CAB folders requires a proof and two empty lists.
        byte[] empty = new CabTestBuilder().Build();
        foreach (var (requiredList, encodedList, cabProof) in new (IReadOnlyList<(int, string)>?, IReadOnlyList<int>?, ArchiveCabVerificationProof?)[]
        {
            ([], [], null), (null, [], ArchiveCabVerificationProof.ForTransform(null, [])), ([], null, ArchiveCabVerificationProof.ForTransform(null, [])),
        })
            Assert.Equal(ArchiveWriteReason.InvalidRequest, (await Assert.ThrowsAsync<ArchiveWriteException>(() =>
                unlaunched.VerifyAsync(Version(empty), Manifest(empty), () => new MemoryStream(empty, false), Ct,
                    requiredWitnesses: requiredList, encodedFolders: encodedList, cabProof: cabProof))).Reason);
        Assert.Equal(0, launches);
        Assert.Equal(Manifest(empty).Digest,
            (await Verify(empty, [], [], [], ArchiveCabVerificationProof.ForTransform(null, []))).ManifestDigest);

        // Each verification failure logs its ID, and nothing else is logged as one.
        string[] lines = File.ReadAllLines(AppLog.CurrentLogFile).Where(line => line.Contains("CAB verification failed: ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(failures.Count, lines.Length);
        for (int i = 0; i < failures.Count; i++)
            Assert.EndsWith(" Warning CAB verification failed: " + failures[i], lines[i], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("transform")]
    [InlineData("snapshot")]
    public async Task The_callers_pass_what_the_plan_requires(string caller)
    {
        if (caller == "snapshot")
        {
            await SnapshotCaller();
            return;
        }
        var transform = new ArchiveTransformClient((nonce, _) => Child.Start(nonce, "archive-transform"));
        var verifier = new ArchiveVerificationClient((nonce, _) => Child.Start(nonce, "archive-verify"));

        // An update of B1 whose plan has an encoded CAB folder (a replacement in CAB folder 0) and two raw ones.
        byte[] original = CabFixtures.B1().Build();
        var source = new Held(original);
        var assessed = await new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce)).AssessAsync(
            new(Preserve, original.Length, Hash(original)), () => source.OpenReadView(source.Observe(Ct), Ct), Ct);
        byte[] replacement = "replaces m/one.txt"u8.ToArray();
        var input = new MemoryInput(replacement);
        var member = assessed.Manifest.Members[0];
        var update = ArchiveCabTransformPlan.Create(Preserve, assessed, [input.Observe(Ct).Input(1)],
            [new(ArchiveChangeKind.Replace, new(assessed.CatalogRevision, member.Name, member.Type, member.Occurrence), inputId: 1)], [], Ct);
        Assert.Equal([0], update.EncodedFolders);
        Assert.Equal([1, 2], update.RequiredWitnesses.Select(pair => pair.Output));
        Assert.Equal([1, 2], update.RequiredWitnesses.Select(pair => update.Folders[pair.Output].SourceFolder));
        var inputs = new Dictionary<int, ArchiveRetainedBinding> { [1] = new(input, input.Observe(Ct)) };

        // The plan's two lists, and a scope that borrows the held original with the raw source map: the parent compares
        // the raw CAB folders of the stage with the original, which it reads while the stage is verified.
        int opens = 0;
        using (var stage = new MemoryStage())
        {
            var result = await ArchiveRetainedContainerPipeline.RebuildAndVerifyAsync(update, new(source, source.Observe(Ct)), inputs,
                stage, transform, verifier, Ct, beforeVerification: _ => opens = source.Opens);
            Assert.Equal(update.Expected.Digest, result.Verification.ManifestDigest);
            // One view counts the original's CAB folders before the verifier starts, the other is the raw comparison.
            Assert.Equal(opens + 2, source.Opens);
            byte[] bytes = stage.Bytes;
            var catalog = Catalog(bytes);
            Assert.All(update.RequiredWitnesses, pair => Assert.Equal(pair.Witness, catalog.Witnesses[pair.Output].Sha256));
            Assert.Equal(0, catalog.Witnesses[0].IncorrectZeroChecksums);
        }

        // A scripted verifier that reports another witness for a raw CAB folder than the plan requires: CAB-V-01. The stage
        // was sealed with that CAB folder's first checksum stored as 0, and the verifier reports it as it is.
        using (var stage = new MemoryStage { Tamper = bytes => SetChecksum(bytes, folder: 2, value: 0) })
        {
            var scripted = new ArchiveVerificationClient((nonce, _) => new Scripted(ScriptedVerification(nonce, stage.Bytes,
                update.Expected, Catalog(stage.Bytes).Witnesses)));
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => ArchiveRetainedContainerPipeline.RebuildAndVerifyAsync(update,
                new(source, source.Observe(Ct)), inputs, stage, transform, scripted, Ct));
            Assert.Equal(ArchiveWriteReason.VerificationFailed, error.Reason);
            Assert.Equal("CAB-V-01", error.Data[CabTexts.RefusalIdKey]);
        }

        // A creation has no original, and every output CAB folder is encoded, the synthesized empty one included.
        var emptyInput = new MemoryInput([]);
        var created = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
            [emptyInput.Observe(Ct).Input(1)], [], [new("empty.txt", ArchiveMemberType.File, 1)], Ct);
        var synthesized = Assert.Single(created.Folders);
        Assert.Equal((-1, 0L), (synthesized.SourceFolder, synthesized.UncompressedBytes));
        Assert.Empty(created.RequiredWitnesses);
        Assert.Equal([0], created.EncodedFolders);
        using (var stage = new MemoryStage())
        {
            var result = await ArchiveRetainedContainerPipeline.RebuildAndVerifyAsync(created, null,
                new Dictionary<int, ArchiveRetainedBinding> { [1] = new(emptyInput, emptyInput.Observe(Ct)) },
                stage, transform, verifier, Ct);
            Assert.Equal(created.Expected.Digest, result.Verification.ManifestDigest);
            var catalog = Catalog(stage.Bytes);
            Assert.Equal(0, Assert.Single(catalog.Witnesses).RunBytes);
        }

        // Every other format: no proof and no lists, which the verifier would refuse for any format but CAB.
        var tar = ArchiveTarTransformPlan.Create(null, [], [], [], Ct);
        using (var stage = new MemoryStage())
        {
            var result = await ArchiveRetainedContainerPipeline.RebuildAndVerifyAsync(tar, null,
                new Dictionary<int, ArchiveRetainedBinding>(), stage, transform, verifier, Ct);
            Assert.Equal(tar.Expected.Digest, result.Verification.ManifestDigest);
            Assert.Equal(ArchiveWriteFormat.Tar, result.Verification.ObservedManifest.Profile.Format);
        }
        byte[] tarStage = Tar();
        var tarManifest = (await new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce)).AssessAsync(
            new(new(ArchiveWriteFormat.Tar), tarStage.Length, Hash(tarStage)), () => new MemoryStream(tarStage, false), Ct)).Manifest;
        Assert.Equal(ArchiveWriteReason.InvalidRequest, (await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(
            Version(tarStage), tarManifest, () => new MemoryStream(tarStage, false), Ct, requiredWitnesses: [], encodedFolders: [],
            cabProof: ArchiveCabVerificationProof.ForTransform(null, [])))).Reason);
    }

    /// <summary>
    /// The snapshot row (WP-W7): <c>ArchiveJournaledSnapshotPreparation.PrepareAsync</c> verifies a retained snapshot's
    /// copy with <c>ForSnapshot</c>, every witness of its assessment and no encoded index. Native Unix storage.
    /// </summary>
    private async Task SnapshotCaller()
    {
        CabJobLane.Native();
        byte[] b1 = CabFixtures.B1().Build();
        var witnesses = Catalog(b1).Witnesses;

        // B1 prepares.
        using (var restored = await PrepareSnapshot(b1, new((nonce, _) => Child.Start(nonce, CabJobLane.VerifyRole), protocolVersion: 2)))
            Assert.Equal(b1, File.ReadAllBytes(restored.Prepared.Facts.StagePath));

        // A scripted verifier that reports another witness for one CAB folder: CAB-V-01.
        var other = witnesses.ToArray();
        other[1] = other[1] with { Sha256 = Hash("another CAB folder"u8.ToArray()) };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(async () =>
        {
            using var restored = await PrepareSnapshot(b1, new((nonce, _) => new Scripted(ScriptedVerification2(nonce, b1, Manifest(b1), other)),
                protocolVersion: 2));
        });
        Assert.Equal(ArchiveWriteReason.VerificationFailed, error.Reason);
        Assert.Equal("CAB-V-01", error.Data[CabTexts.RefusalIdKey]);

        // The held snapshot and the stage must also have the same length and SHA-256: a stage that differs only in its setID
        // (its own manifest and witnesses, every one required) is not the snapshot.
        byte[] otherSet = CabFixtures.B1().Field("setID", 0x1357).Build();
        Assert.Equal(b1.Length, otherSet.Length);
        var held = new Held(b1);
        var verifier = new ArchiveVerificationClient((nonce, _) => Child.Start(nonce, "archive-verify"));
        var required = Catalog(otherSet).Witnesses.Select((witness, index) => (index, witness.Sha256)).ToArray();
        var mismatch = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(otherSet), Manifest(otherSet),
            () => new MemoryStream(otherSet, false), Ct, requiredWitnesses: required, encodedFolders: [],
            cabProof: ArchiveCabVerificationProof.ForSnapshot(new(held, held.Observe(Ct)))));
        Assert.Equal("CAB-V-01", mismatch.Data[CabTexts.RefusalIdKey]);
        var same = new Held(otherSet);
        Assert.Equal(Manifest(otherSet).Digest, (await verifier.VerifyAsync(Version(otherSet), Manifest(otherSet),
            () => new MemoryStream(otherSet, false), Ct, requiredWitnesses: required, encodedFolders: [],
            cabProof: ArchiveCabVerificationProof.ForSnapshot(new(same, same.Observe(Ct))))).ManifestDigest);
    }

    private static byte[] ScriptedVerification2(Guid nonce, byte[] stage, ArchiveWriteManifest manifest,
        IReadOnlyList<ArchiveCabFolderWitness> witnesses)
    {
        // The snapshot caller's verifier speaks protocol 2.
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, 1 << 20, ArchiveWorkerProtocol.SecretVersion);
        wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.HelloFor(true, ArchiveWorkerProtocol.SecretVersion));
        for (int at = 0; at < stage.Length; at += ArchiveIoAuthority.MaximumReadBytes)
        {
            byte[] read = new byte[16];
            BinaryPrimitives.WriteInt64LittleEndian(read.AsSpan(4), at);
            BinaryPrimitives.WriteInt32LittleEndian(read.AsSpan(12), Math.Min(ArchiveIoAuthority.MaximumReadBytes, stage.Length - at));
            wire.Write(output, ArchiveWorkerMessage.Read, read);
        }
        var records = new ArchiveWorkerRecords(wire, output, writing: true);
        string digest = Hash(stage);
        records.Write(ArchiveControlRecord.Catalog, ArchiveAssessmentWire.Catalog(new(manifest, digest, stage.Length, digest)));
        foreach (var member in manifest.Members) records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(member));
        records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses(witnesses));
        wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
        return output.ToArray();
    }

    /// <summary>A retained-snapshot preparation of <paramref name="snapshot"/> over a target of B1, in a lane of its own.</summary>
    private static async Task<RestoredSnapshot> PrepareSnapshot(byte[] snapshot, ArchiveVerificationClient verifier)
    {
        var lane = new CabJobLane();
        try
        {
            string folder = lane.Folder("restore");
            string targetPath = Path.Combine(folder, "target.cab");
            foreach (var (path, bytes) in new[] { (targetPath, CabFixtures.B1().Build()), (Path.Combine(folder, "snapshot"), snapshot) })
            {
                File.WriteAllBytes(path, bytes);
                File.SetLastWriteTimeUtc(path, CabJobLane.Ordinary);
                File.SetUnixFileMode(path, (UnixFileMode)0x1a4);
            }
            var directory = UnixArchiveDirectory.Open(folder);
            var targetFile = directory.OpenSource("target.cab");
            var snapshotFile = directory.OpenSource("snapshot");
            var journal = JobJournal.Create(lane.Journals, new Job(new JobRequest
            {
                Kind = JobKind.ArchiveUpdate,
                Archive = new ArchivePlan(targetPath, null, [], Profile: Preserve),
            }, LocalizedText.Rendered("restore a retained snapshot"), "restore", [], []));
            var restored = new RestoredSnapshot(lane, directory, targetFile, snapshotFile, journal);
            try
            {
                restored.Prepared = await ArchiveJournaledSnapshotPreparation.PrepareAsync(journal, targetPath, Preserve,
                    new(targetFile, ((IArchiveRetainedFile)targetFile).Observe(Ct)), new(snapshotFile, ((IArchiveRetainedFile)snapshotFile).Observe(Ct)),
                    (nonce, kind, maximum) => directory.ReserveArtifact(nonce, (UnixArchiveArtifactKind)kind, maximum),
                    reservation => directory.CreateArtifact(reservation),
                    new((nonce, _) => Child.Start(nonce, CabJobLane.AssessRole), protocolVersion: 2), verifier, Ct);
                return restored;
            }
            catch { restored.Dispose(); throw; }
        }
        catch { lane.Dispose(); throw; }
    }

    private sealed class RestoredSnapshot(CabJobLane lane, UnixArchiveDirectory directory, UnixArchiveFile target, UnixArchiveFile snapshot,
        JobJournal journal) : IDisposable
    {
        internal ArchivePreparedContainer<UnixArchiveFile> Prepared { get; set; } = null!;

        public void Dispose()
        {
            Prepared?.Dispose();
            journal.Dispose();
            snapshot.Dispose();
            target.Dispose();
            directory.Dispose();
            lane.Dispose();
        }
    }

    /// <summary>
    /// A scripted verification worker that reads <paramref name="stage"/> and reports its manifest (or the one given, for a
    /// stage that the strict catalog refuses) and <paramref name="witnesses"/>.
    /// </summary>
    private static async Task<ArchiveVerificationResult> Verify(byte[] stage, IReadOnlyList<ArchiveCabFolderWitness> witnesses,
        IReadOnlyList<(int Output, string Witness)> required, IReadOnlyList<int> encoded, ArchiveCabVerificationProof proof,
        ArchiveWriteManifest? manifest = null)
    {
        manifest ??= Manifest(stage);
        Scripted? worker = null;
        var verifier = new ArchiveVerificationClient((nonce, _) => worker = new Scripted(ScriptedVerification(nonce, stage, manifest, witnesses)));
        try
        {
            return await verifier.VerifyAsync(Version(stage), manifest, () => new MemoryStream(stage, false), Ct,
                requiredWitnesses: required, encodedFolders: encoded, cabProof: proof);
        }
        finally { Assert.True(worker is null || worker.Disposed); }
    }

    /// <summary>Asserts that the verification fails with <paramref name="id"/> attached, as its text and its ID.</summary>
    private static async Task<string> Fails(string id, byte[] stage, IReadOnlyList<ArchiveCabFolderWitness> witnesses,
        IReadOnlyList<(int Output, string Witness)> required, IReadOnlyList<int> encoded, ArchiveCabVerificationProof proof,
        ArchiveWriteManifest? manifest = null)
    {
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Verify(stage, witnesses, required, encoded, proof, manifest));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, error.Reason);
        Assert.Equal(id, error.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(CabUiText.Text(id), ArchiveWriteMessages.Attached(error));
        return id;
    }

    private static byte[] TwoFolders(Block first, Block second) => new CabTestBuilder()
        .AddFolder(0, first).AddFolder(0, second)
        .AddFile("a.bin", 0, 0, first.PlainLength).AddFile("b.bin", 1, 0, second.PlainLength).Build();

    private static CabWriteCatalog Catalog(byte[] bytes) => StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
    private static ArchiveWriteManifest Manifest(byte[] bytes) => StrictCabCatalog.Manifest(Preserve, Catalog(bytes), Ct);
    private static IReadOnlyList<ArchiveCabFolderWitness> Witnesses(byte[] bytes) => Catalog(bytes).Witnesses;

    /// <summary>A copy of <paramref name="bytes"/> whose first block of <paramref name="folder"/> stores the checksum given.</summary>
    private static byte[] WithChecksum(byte[] bytes, int folder, uint value)
    {
        byte[] copy = (byte[])bytes.Clone();
        SetChecksum(copy, folder, value);
        return copy;
    }

    private static void SetChecksum(byte[] bytes, int folder, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(CabTestParser.Parse(bytes).Folders[folder].Blocks[0].Start), value);

    /// <summary>Stores the computed checksum in the first block of <paramref name="folder"/> (no data block reserve).</summary>
    private static void RechecksumFolder(byte[] bytes, int folder)
    {
        var block = CabTestParser.Parse(bytes).Folders[folder].Blocks[0];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(block.Start), TestChecksum(bytes.AsSpan(block.Start, block.TotalBytes), 0));
    }

    private static byte[] Tar()
    {
        using var output = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(output, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: true))
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "x.txt")
            { DataStream = new MemoryStream("abc"u8.ToArray()) });
        return output.ToArray();
    }
}
