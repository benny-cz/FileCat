using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class CabWorkerPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ArchiveTransformInput Input(int id, byte[] bytes) =>
        new(id, bytes.Length, Hash(bytes), DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task Real_workers_create_a_cabinet_of_each_method()
    {
        byte[] content = CabFixtureInputs.Lines(40000);
        byte[] tail = "tail"u8.ToArray();
        foreach (var profile in new[]
        {
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2),
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2),
        })
        {
            var plan = ArchiveCabTransformPlan.Create(profile, null,
                [Input(1, content), Input(2, tail)], [],
                [new("z.txt", ArchiveMemberType.File, 2),
                    new("a.bin", ArchiveMemberType.File, 1)], Ct);
            var invocation = ArchiveTransformWire.Prepare(plan, Ct);
            using var stage = new MemoryStream();
            var transform = await new ArchiveTransformClient((nonce, _) =>
                ArchiveAssessmentClientTests.Child.Start(nonce, "archive-transform"))
                .RebuildAsync(invocation, stage, () => throw new InvalidOperationException(),
                    id => new MemoryStream(id == 1 ? content : tail, false), Ct);
            byte[] bytes = stage.ToArray();
            Assert.Equal(plan.Expected.Digest, transform.ManifestDigest);
            var verify = await new ArchiveVerificationClient((nonce, _) =>
                ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"))
                .VerifyAsync(new("stage", bytes.Length, Hash(bytes)), plan.Expected,
                    () => new MemoryStream(bytes, false), Ct,
                    requiredWitnesses: plan.RequiredWitnesses,
                    encodedFolders: plan.EncodedFolders,
                    cabProof: ArchiveCabVerificationProof.ForTransform(null, []));
            Assert.Equal(plan.Expected.Digest, verify.ManifestDigest);
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
            Assert.Equal(["a.bin", "z.txt"], catalog.Files.Select(file => file.Name));
            Assert.Equal([Hash(content), Hash(tail)], catalog.Files.Select(file => file.Sha256));
            Assert.Equal(0, Assert.Single(catalog.Witnesses).IncorrectZeroChecksums);
            using var reader = CabReader.Open("created.cab", new CabMemoryFiles(bytes), Ct);
            Assert.Equal(["a.bin", "z.txt"],
                reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Select(member => member.Path));
        }
    }

    [Fact]
    public async Task Real_workers_change_a_cabinet_and_verify_its_raw_CAB_folders()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var assessment = await new ArchiveAssessmentClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce)).AssessAsync(
            new(profile, original.Length, revision), () => new MemoryStream(original, false), Ct);
        byte[] replacement = "changed by worker"u8.ToArray();
        var old = assessment.Manifest.Members[0];
        var plan = ArchiveCabTransformPlan.Create(profile, assessment, [Input(1, replacement)],
            [new(ArchiveChangeKind.Replace,
                new(revision, old.Name, old.Type, old.Occurrence), inputId: 1)], [], Ct);
        using var stage = new MemoryStream();
        var transform = await new ArchiveTransformClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce, "archive-transform"))
            .RebuildAsync(ArchiveTransformWire.Prepare(plan, Ct), stage,
                () => new MemoryStream(original, false),
                _ => new MemoryStream(replacement, false), Ct);
        byte[] bytes = stage.ToArray();
        Assert.Equal(plan.Expected.Digest, transform.ManifestDigest);
        var held = new Held(original);
        var rawMap = plan.RequiredWitnesses.Select(pair =>
            (pair.Output, Source: plan.Folders[pair.Output].SourceFolder)).ToArray();
        var verified = await new ArchiveVerificationClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"))
            .VerifyAsync(new("stage", bytes.Length, Hash(bytes)), plan.Expected,
                () => new MemoryStream(bytes, false), Ct,
                requiredWitnesses: plan.RequiredWitnesses,
                encodedFolders: plan.EncodedFolders,
                cabProof: ArchiveCabVerificationProof.ForTransform(
                    new(held, held.Observe(Ct)), rawMap));
        Assert.Equal(plan.Expected.Digest, verified.ManifestDigest);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(Hash(replacement), catalog.Files[0].Sha256);
        Assert.Equal(0, catalog.Witnesses[0].IncorrectZeroChecksums);
        foreach (var (output, witness) in plan.RequiredWitnesses)
            Assert.Equal(witness, catalog.Witnesses[output].Sha256);
    }

    [Fact]
    public void A_request_with_format_10_passes_the_allowlist_and_one_with_11_does_not()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        byte[] content = [1];
        var plan = ArchiveCabTransformPlan.Create(profile, null, [Input(1, content)], [],
            [new("file", ArchiveMemberType.File, 1)], Ct);
        var request = ArchiveTransformWire.Prepare(plan, Ct).Request;
        var nonce = Guid.NewGuid();
        using var valid = new MemoryStream();
        ArchiveTransformWire.WriteRequest(new(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes),
            valid, writing: true), request, Ct);
        using var read = new MemoryStream(valid.ToArray(), false);
        var accepted = ArchiveTransformWire.ReadRequest(new(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes),
            read, writing: false), Ct);
        Assert.Equal(ArchiveWriteFormat.Cab, accepted.Profile.Format);

        valid.Position = 0;
        var input = new ArchiveWorkerRecords(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes),
            valid, writing: false);
        byte[] header = input.Read(ArchiveControlRecord.TransformRequest);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(2), 11);
        using var wrong = new MemoryStream();
        new ArchiveWorkerRecords(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wrong,
            writing: true).Write(ArchiveControlRecord.TransformRequest, header);
        using var wrongRead = new MemoryStream(wrong.ToArray(), false);
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveTransformWire.ReadRequest(
            new(new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), wrongRead, writing: false), Ct));
        Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
    }

    private sealed class Held(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)),
            "parent", "cabinet.cab", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, writable: false); }
    }
}
