using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Archives.Writing;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.7 <c>ArchiveWitnessWireTests</c>. Each CAB verification failure writes one line to the process-wide log, which
/// one method counts, so the class runs in the isolated diagnostics collection, whose cases run on their own (that also
/// keeps its real workers from competing with another class for the shared worker queue).
/// </summary>
[Collection(nameof(RootDiagnosticsCollection))]
public sealed partial class ArchiveWitnessWireTests : IDisposable
{
    private readonly TempDir logs = new();

    public void Dispose()
    {
        // The log is the process's: leave it pointing nowhere rather than into a removed folder.
        using (ProcessAuthorityScopes.ElevatedOrRoot(assumed: true)) AppLog.Initialize(logs.Path);
        logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ArchiveObjectVersion Version(byte[] bytes) => new("sealed-stage", bytes.Length, Hash(bytes));

    [Fact]
    public void Witness_record_has_exact_schema_and_bounded_counter_rules()
    {
        var item = new ArchiveCabFolderWitness(new string('A', 64), 39, 2, 1);
        byte[] record = ArchiveAssessmentWire.FolderWitnesses([item]);
        Assert.Equal(9, (int)ArchiveControlRecord.FolderWitnesses);
        Assert.Equal(50, record.Length);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(record));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(2)));
        Assert.Equal(Convert.FromHexString(item.Sha256), record.AsSpan(6, 32).ToArray());
        Assert.Equal(39, BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(38)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(46)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(48)));
        Assert.Equal(item, Assert.Single(ArchiveAssessmentWire.ReadFolderWitnesses(record, 1)));

        byte[] empty = ArchiveAssessmentWire.FolderWitnesses([]);
        Assert.Equal(6, empty.Length);
        Assert.Empty(ArchiveAssessmentWire.ReadFolderWitnesses(empty, 0));
        var maximum = ArchiveAssessmentWire.FolderWitnesses(Enumerable.Repeat(item, 1024).ToArray());
        Assert.Equal(45_062, maximum.Length);
        Assert.Equal(1024, ArchiveAssessmentWire.ReadFolderWitnesses(maximum, 1024).Count);
        Assert.Equal(ArchiveWriteReason.ProtocolViolation,
            Assert.Throws<ArchiveWriteException>(() =>
                ArchiveAssessmentWire.FolderWitnesses(Enumerable.Repeat(item, 1025).ToArray())).Reason);

        static void Fault(byte[] bytes, int expectedCount) =>
            Assert.Equal(ArchiveWriteReason.ProtocolViolation,
                Assert.Throws<ArchiveWriteException>(() =>
                    ArchiveAssessmentWire.ReadFolderWitnesses(bytes, expectedCount)).Reason);
        Fault(record, 0);
        Fault(record[..^1], 1);
        Fault([.. record, 0], 1);
        Fault([], 0);
        byte[] bad = (byte[])record.Clone(); bad[0] = 2;
        Fault(bad, 1);
        bad = (byte[])empty.Clone(); BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(2), -1);
        Fault(bad, 0);
        bad = (byte[])empty.Clone(); BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(2), 1025);
        Fault(bad, 0);
        bad = (byte[])record.Clone(); BinaryPrimitives.WriteInt64LittleEndian(bad.AsSpan(38), -1);
        Fault(bad, 1);
        bad = (byte[])record.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(bad.AsSpan(48), 3);
        Fault(bad, 1);
    }

    [Fact]
    public async Task The_record_is_kind_9_with_schema_count_and_44_bytes_per_witness()
    {
        Assert.Equal(9, (int)ArchiveControlRecord.FolderWitnesses);
        ArchiveCabFolderWitness[] pair =
        [
            new(Hash("first"u8.ToArray()), 0x0102030405060708, 0x1122, 0x0011),
            new(Hash("second"u8.ToArray()), 9, 3, 2),
        ];
        // u16 schema 1, i32 count, then per CAB folder 32 bytes of SHA-256, an i64 run length and two u16 counts: blocks
        // without a checksum (every stored zero field) and incorrect zero fields, in that order.
        byte[] expected =
        [
            1, 0, 2, 0, 0, 0,
            .. Convert.FromHexString(pair[0].Sha256), 8, 7, 6, 5, 4, 3, 2, 1, 0x22, 0x11, 0x11, 0x00,
            .. Convert.FromHexString(pair[1].Sha256), 9, 0, 0, 0, 0, 0, 0, 0, 3, 0, 2, 0,
        ];
        Assert.Equal(6 + 2 * 44, expected.Length);
        Assert.Equal(expected, ArchiveAssessmentWire.FolderWitnesses(pair));
        Assert.Equal(pair, ArchiveAssessmentWire.ReadFolderWitnesses(expected, 2));

        // Counts 0 and 1,024 are read, the latter in 45,062 bytes; the writer refuses 1,025.
        byte[] none = ArchiveAssessmentWire.FolderWitnesses([]);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0 }, none);
        Assert.Empty(ArchiveAssessmentWire.ReadFolderWitnesses(none, 0));
        byte[] most = ArchiveAssessmentWire.FolderWitnesses(Enumerable.Repeat(pair[1], 1024).ToArray());
        Assert.Equal(45_062, most.Length);
        Assert.All(ArchiveAssessmentWire.ReadFolderWitnesses(most, 1024), witness => Assert.Equal(pair[1], witness));
        Assert.Equal(ArchiveWriteReason.ProtocolViolation, Assert.Throws<ArchiveWriteException>(() =>
            ArchiveAssessmentWire.FolderWitnesses(Enumerable.Repeat(pair[1], 1025).ToArray())).Reason);

        // The reader faults a count of 1,025 or -1, a run length of -1, more incorrect zero fields than zero fields,
        // schema 2, a short payload and a trailing byte.
        static void Fault(byte[] bytes, int expectedCount) => Assert.Equal(ArchiveWriteReason.ProtocolViolation,
            Assert.Throws<ArchiveWriteException>(() => ArchiveAssessmentWire.ReadFolderWitnesses(bytes, expectedCount)).Reason);
        byte[] one = ArchiveAssessmentWire.FolderWitnesses([pair[1]]);
        byte[] tooMany = [.. most, .. one[6..]];
        BinaryPrimitives.WriteInt32LittleEndian(tooMany.AsSpan(2), 1025);
        Fault(tooMany, 1025);
        byte[] negative = (byte[])none.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negative.AsSpan(2), -1);
        Fault(negative, 0);
        byte[] run = (byte[])one.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(run.AsSpan(38), -1);
        Fault(run, 1);
        byte[] incorrect = (byte[])one.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(incorrect.AsSpan(48), 4);
        Fault(incorrect, 1);
        byte[] schema = (byte[])one.Clone();
        schema[0] = 2;
        Fault(schema, 1);
        Fault(one[..^1], 1);
        Fault([.. one, 0], 1);

        // In the parent's conversation each witness is bound to its CAB folder in the features and to the assessed source:
        // blocks without a checksum may not outnumber cCFData, no run may be longer than the source, and the runs together
        // may not be either. The honest record of the worker is admitted.
        byte[] cabinet = new CabTestBuilder()
            .AddFolder(0, CabTestBuilder.Block.Stored([1])).AddFile("a", 0, 0, 1)
            .AddFolder(0, CabTestBuilder.Block.Stored([2])).AddFile("b", 1, 0, 1).Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false), Hash(cabinet), Ct);
        var manifest = StrictCabCatalog.Manifest(profile, catalog, Ct);
        var honest = catalog.Witnesses;
        var admitted = await Assessed(cabinet, profile, manifest, honest);
        Assert.Equal(honest, admitted.Result!.FolderWitnesses);
        foreach (var (label, witnesses) in new (string, ArchiveCabFolderWitness[])[]
        {
            ("blocks without a checksum above cCFData", [honest[0] with { BlocksWithoutChecksum = 2 }, honest[1]]),
            ("a run longer than the source", [honest[0] with { RunBytes = cabinet.Length + 1 }, honest[1]]),
            ("runs longer than the source together",
                [honest[0] with { RunBytes = cabinet.Length - 1 }, honest[1] with { RunBytes = cabinet.Length - 1 }]),
        })
        {
            var refused = await Assessed(cabinet, profile, manifest, witnesses);
            Assert.True(refused.Error?.Reason == ArchiveWriteReason.ProtocolViolation, label);
            Assert.Equal(0, refused.Opens);
        }
    }

    /// <summary>
    /// A scripted assessment worker that reports the catalog of <paramref name="manifest"/> and the given witness record;
    /// returns the result or the refusal, and how often the source was opened.
    /// </summary>
    private static async Task<(ArchiveAssessment? Result, ArchiveWriteException? Error, int Opens)> Assessed(byte[] bytes,
        ArchiveWriteProfile profile, ArchiveWriteManifest manifest, IReadOnlyList<ArchiveCabFolderWitness> witnesses)
    {
        ArchiveAssessmentClientTests.Scripted? worker = null;
        int opens = 0;
        var client = new ArchiveAssessmentClient((nonce, _) => worker = new(Script(nonce)));
        try
        {
            var result = await client.AssessAsync(new(profile, bytes.Length, Hash(bytes)),
                () => { opens++; return new MemoryStream(bytes, writable: false); }, Ct);
            return (result, null, opens);
        }
        catch (ArchiveWriteException error) { return (null, error, opens); }
        finally { Assert.True(worker!.Disposed); }

        byte[] Script(Guid nonce)
        {
            using var output = new MemoryStream();
            var wire = new ArchiveWorkerProtocol(nonce, 1 << 20);
            wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.Hello);
            var records = new ArchiveWorkerRecords(wire, output, writing: true);
            records.Write(ArchiveControlRecord.Catalog, ArchiveAssessmentWire.Catalog(new(manifest, Hash(bytes), bytes.Length, Hash(bytes))));
            foreach (var member in manifest.Members) records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(member));
            records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses(witnesses));
            wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
            return output.ToArray();
        }
    }

    [Fact]
    public void Witnesses_are_outside_the_manifest_its_digests_the_sidecar_and_the_journal()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var first = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, Ct), Hash(bytes), bytes.Length, Hash(bytes))
        { FolderWitnesses = catalog.Witnesses };
        var altered = catalog.Witnesses.ToArray();
        altered[0] = altered[0] with { Sha256 = new string('D', 64) };
        var second = first with { FolderWitnesses = altered };
        Assert.NotEqual(ArchiveAssessmentWire.FolderWitnesses(first.FolderWitnesses!),
            ArchiveAssessmentWire.FolderWitnesses(second.FolderWitnesses!));
        Assert.Equal(first.Manifest.Digest, second.Manifest.Digest);
        Assert.Equal(first.Manifest.ContentDigest, second.Manifest.ContentDigest);
        Assert.Equal(first.Manifest.MetadataDigest, second.Manifest.MetadataDigest);

        var nonce = Guid.Parse("2c11fdc3-0d82-4472-956b-1948d4e42ad9");
        static byte[] Sidecar(ArchiveAssessment assessment, Guid nonce, CancellationToken ct)
        {
            using var output = new MemoryStream();
            ArchiveManifestSidecar.Write(output, nonce, ArchiveManifestPurpose.AssessedSource, assessment.Manifest, ct);
            return output.ToArray();
        }
        Assert.Equal(Sidecar(first, nonce, Ct), Sidecar(second, nonce, Ct));

        var facts = new ArchiveTransactionFacts(nonce, 1, profile, ArchiveTransactionPhase.Reserved,
            Path.GetFullPath("witness-contract.cab"), "parent", null,
            Path.GetFullPath(".witness-contract.stage"), null);
        string journal = facts.ToJson().ToJsonString();
        Assert.DoesNotContain("FolderWitnesses", journal, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(altered[0].Sha256, journal, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(catalog.Witnesses[0].Sha256, journal, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tar")]
    [InlineData("zip")]
    [InlineData("7z")]
    [InlineData("rar5")]
    [InlineData("gzip")]
    public async Task The_ten_formats_are_assessed_and_verified_as_before(string format)
    {
        (ArchiveWriteProfile profile, byte[] bytes) = format switch
        {
            "tar" => (new(ArchiveWriteFormat.Tar), Tar()),
            "zip" => (new(ArchiveWriteFormat.Zip), Zip()),
            "7z" => ProductArchive(ArchiveWriteProfile.ForSevenZip(new(ArchiveSevenZipCodec.Copy), 0, 8 << 20)),
            "rar5" => ProductArchive(ArchiveWriteProfile.ForRar5()),
            _ => (new(ArchiveWriteFormat.Gzip), Gzip()),
        };
        var assessor = new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce));
        var result = await assessor.AssessAsync(new(profile, bytes.Length, Hash(bytes)),
            () => new MemoryStream(bytes, writable: false), Ct);
        Assert.Null(result.FolderWitnesses);
        var verifier = new ArchiveVerificationClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"));
        var verified = await verifier.VerifyAsync(Version(bytes), result.Manifest,
            () => new MemoryStream(bytes, writable: false), Ct);
        Assert.Equal(result.Manifest.Digest, verified.ManifestDigest);

        static (ArchiveWriteProfile Profile, byte[] Bytes) ProductArchive(ArchiveWriteProfile profile)
        {
            byte[] data = "abc"u8.ToArray();
            var input = new ArchiveTransformInput(1, data.Length, Hash(data), new ArchiveTimestamp(1_700_000_000, 0), 0x1a4);
            using var output = new MemoryStream();
            var additions = new[] { new ArchiveTransformAddition("x.txt", ArchiveMemberType.File, 1) };
            if (profile.Format == ArchiveWriteFormat.SevenZip)
                SevenZipRewriteEngine.Rebuild(null, null, profile, output, [], additions, [input],
                    _ => new MemoryStream(data, writable: false), Ct);
            else
                Rar5RewriteEngine.Rebuild(null, null, profile, output, [], additions, [input],
                    _ => new MemoryStream(data, writable: false), Ct);
            return (profile, output.ToArray());
        }

        static byte[] Tar()
        {
            using var output = new MemoryStream();
            using (var writer = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true))
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "x.txt")
                { DataStream = new MemoryStream("abc"u8.ToArray()) });
            return output.ToArray();
        }
        static byte[] Zip()
        {
            using var output = new MemoryStream();
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = archive.CreateEntry("x.txt").Open()) entry.Write("abc"u8);
            return output.ToArray();
        }
        static byte[] Gzip()
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.NoCompression, leaveOpen: true))
                gzip.Write("abc"u8);
            return output.ToArray();
        }
    }

    [Fact]
    public async Task The_assessment_and_verification_hellos_carry_record_schema_2()
    {
        Assert.Equal(new byte[] { 1, 0, 2, 0, 0, 0, 0, 0 }, ArchiveAssessmentWire.Hello.ToArray());
        Assert.Equal(new byte[] { 1, 0, 2, 0, 3, 0, 0, 0 }, ArchiveAssessmentWire.VerificationHello.ToArray());
        Assert.Equal(new byte[] { 2, 0, 2, 0, 1, 0, 0, 0 },
            ArchiveAssessmentWire.HelloFor(false, ArchiveWorkerProtocol.SecretVersion).ToArray());
        Assert.Equal(new byte[] { 2, 0, 2, 0, 3, 0, 0, 0 },
            ArchiveAssessmentWire.HelloFor(true, ArchiveWorkerProtocol.SecretVersion).ToArray());

        // A worker that answers with record schema 1 is refused: an assessment and a verification worker, under both
        // protocol versions.
        byte[] bytes = CabFixtures.B0().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var manifest = StrictCabCatalog.Manifest(profile, StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct), Ct);
        foreach (var (verification, protocol) in new[] { (false, ArchiveWorkerProtocol.Version), (true, ArchiveWorkerProtocol.Version),
                     (false, ArchiveWorkerProtocol.SecretVersion), (true, ArchiveWorkerProtocol.SecretVersion) })
        {
            byte[] hello = ArchiveAssessmentWire.HelloFor(verification, protocol).ToArray();
            hello[2] = 1;
            ArchiveAssessmentClientTests.Scripted? worker = null;
            Func<Guid, TimeSpan, IArchiveWorkerProcess> launch = (nonce, _) =>
            {
                using var output = new MemoryStream();
                new ArchiveWorkerProtocol(nonce, 1 << 20, protocol).Write(output, ArchiveWorkerMessage.Hello, hello);
                return worker = new(output.ToArray());
            };
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => verification
                ? new ArchiveVerificationClient(launch, protocolVersion: protocol).VerifyAsync(Version(bytes), manifest,
                    () => new MemoryStream(bytes, false), Ct, requiredWitnesses: [], encodedFolders: [0],
                    cabProof: ArchiveCabVerificationProof.ForTransform(null, []))
                : (Task)new ArchiveAssessmentClient(launch, protocolVersion: protocol).AssessAsync(new(profile, bytes.Length, Hash(bytes)),
                    () => new MemoryStream(bytes, false), Ct));
            Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
            Assert.True(worker!.Disposed);
            Assert.True(worker.Killed);
        }
    }

    [Theory]
    [InlineData("in-order")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("before-catalog")]
    [InlineData("between-members")]
    [InlineData("wrong-count")]
    [InlineData("refused")]
    [InlineData("refused-member")]
    public async Task A_cabinet_s_assessment_carries_it_exactly_once_after_the_last_member(string variant)
    {
        byte[] bytes = CabFixtures.B0().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var manifest = StrictCabCatalog.Manifest(profile, catalog, Ct);
        var request = new ArchiveAssessmentRequest(profile, bytes.Length, Hash(bytes));
        ArchiveAssessmentClientTests.Scripted? worker = null;
        var client = new ArchiveAssessmentClient((nonce, _) => worker =
            new ArchiveAssessmentClientTests.Scripted(Script(nonce)));
        if (variant == "in-order")
        {
            // Catalog, the member records, the witness record, Completed: the assessment carries the witnesses.
            var result = await client.AssessAsync(request, () => new MemoryStream(bytes, writable: false), Ct);
            Assert.Equal(catalog.Witnesses, result.FolderWitnesses);
            Assert.True(worker!.Disposed);
            return;
        }
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(request,
            () => new MemoryStream(bytes, writable: false), Ct));
        // A refusal in the witness record's place ends the assessment as one in a member record's place does: with the
        // worker's reason. Anything else out of order is a fault of the conversation.
        Assert.Equal(variant is "refused" or "refused-member" ? ArchiveWriteReason.InvalidArchive : ArchiveWriteReason.ProtocolViolation,
            error.Reason);
        Assert.True(worker!.Disposed);
        Assert.True(worker.Killed);

        byte[] Script(Guid nonce)
        {
            using var output = new MemoryStream();
            var wire = new ArchiveWorkerProtocol(nonce, 1 << 20);
            wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.Hello);
            var records = new ArchiveWorkerRecords(wire, output, writing: true);
            byte[] witness = ArchiveAssessmentWire.FolderWitnesses(catalog.Witnesses);
            byte[] reason = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(reason, (int)ArchiveWriteReason.InvalidArchive);
            if (variant == "before-catalog") records.Write(ArchiveControlRecord.FolderWitnesses, witness);
            records.Write(ArchiveControlRecord.Catalog,
                ArchiveAssessmentWire.Catalog(new(manifest, Hash(bytes), bytes.Length, Hash(bytes))));
            for (int i = 0; i < manifest.Members.Count; i++)
            {
                if (variant == "refused-member" && i == 1)
                {
                    wire.Write(output, ArchiveWorkerMessage.Refused, reason);
                    return output.ToArray();
                }
                records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(manifest.Members[i]));
                if (variant == "between-members" && i == 0)
                    records.Write(ArchiveControlRecord.FolderWitnesses, witness);
            }
            if (variant == "refused")
            {
                wire.Write(output, ArchiveWorkerMessage.Refused, reason);
            }
            else
            {
                if (variant != "missing") records.Write(ArchiveControlRecord.FolderWitnesses,
                    variant == "wrong-count" ? ArchiveAssessmentWire.FolderWitnesses([]) : witness);
                if (variant == "duplicate") records.Write(ArchiveControlRecord.FolderWitnesses, witness);
                wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
            }
            return output.ToArray();
        }
    }

    [Theory]
    [InlineData(ArchiveWriteFormat.Zip)]
    [InlineData(ArchiveWriteFormat.Tar)]
    [InlineData(ArchiveWriteFormat.TarGzip)]
    [InlineData(ArchiveWriteFormat.TarBzip2)]
    [InlineData(ArchiveWriteFormat.TarZstd)]
    [InlineData(ArchiveWriteFormat.SevenZip)]
    [InlineData(ArchiveWriteFormat.Gzip)]
    [InlineData(ArchiveWriteFormat.Bzip2)]
    [InlineData(ArchiveWriteFormat.Zstd)]
    [InlineData(ArchiveWriteFormat.Rar5)]
    public async Task Every_other_format_s_conversation_faults_when_it_arrives(ArchiveWriteFormat format)
    {
        var profile = format == ArchiveWriteFormat.Rar5
            ? ArchiveWriteProfile.ForRar5() : new ArchiveWriteProfile(format);
        var manifest = new ArchiveWriteManifest(profile, [], [1, 2]);
        var request = new ArchiveAssessmentRequest(profile, 1024, Hash([]));
        ArchiveAssessmentClientTests.Scripted? worker = null;
        var client = new ArchiveAssessmentClient((nonce, _) => worker = new(Script(nonce)));
        int opens = 0;
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(request,
            () => { opens++; throw new InvalidOperationException("The script does not read the source."); }, Ct));
        Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
        Assert.Equal(0, opens);
        Assert.True(worker!.Disposed);
        Assert.True(worker.Killed);

        byte[] Script(Guid nonce)
        {
            using var output = new MemoryStream();
            var wire = new ArchiveWorkerProtocol(nonce, 1 << 20);
            wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.Hello);
            var records = new ArchiveWorkerRecords(wire, output, writing: true);
            records.Write(ArchiveControlRecord.Catalog,
                ArchiveAssessmentWire.Catalog(new(manifest, Hash([]), 1024, Hash([]))));
            records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses([]));
            wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
            return output.ToArray();
        }
    }

    [Fact]
    public async Task The_fresh_verifier_checks_raw_witness_and_encoded_checksum()
    {
        byte[] original = CabFixtures.B0().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var assessed = await new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce))
            .AssessAsync(new(profile, original.Length, Hash(original)), () => new MemoryStream(original, false), Ct);
        var held = new Held(original);
        var proof = ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 0)]);
        var verifier = new ArchiveVerificationClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"));
        var required = new[] { (Output: 0, Witness: assessed.FolderWitnesses![0].Sha256) };
        var passing = await verifier.VerifyAsync(Version(original), assessed.Manifest, () => new MemoryStream(original, false), Ct,
            requiredWitnesses: required, encodedFolders: [], cabProof: proof);
        Assert.Equal(assessed.Manifest.Digest, passing.ManifestDigest);

        byte[] changed = (byte[])original.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(CabTestParser.Parse(changed).Folders[0].Blocks[0].Start), 0);
        var raw = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(changed), assessed.Manifest,
            () => new MemoryStream(changed, false), Ct, requiredWitnesses: required, encodedFolders: [], cabProof: proof));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, raw.Reason);
        Assert.Equal("CAB-V-01", raw.Data[CabTexts.RefusalIdKey]);

        var encoded = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(changed), assessed.Manifest,
            () => new MemoryStream(changed, false), Ct, requiredWitnesses: [], encodedFolders: [0],
            cabProof: ArchiveCabVerificationProof.ForTransform(null, [])));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, encoded.Reason);
        Assert.Equal("CAB-V-02", encoded.Data[CabTexts.RefusalIdKey]);

        byte[] wrong = (byte[])original.Clone();
        int checksumAt = CabTestParser.Parse(wrong).Folders[0].Blocks[0].Start;
        uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(wrong.AsSpan(checksumAt));
        BinaryPrimitives.WriteUInt32LittleEndian(wrong.AsSpan(checksumAt), checksum ^ 1);
        var rejected = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(wrong), assessed.Manifest,
            () => new MemoryStream(wrong, false), Ct, requiredWitnesses: [], encodedFolders: [0],
            cabProof: ArchiveCabVerificationProof.ForTransform(null, [])));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, rejected.Reason);
        Assert.Equal("CAB-V-02", rejected.Data[CabTexts.RefusalIdKey]);
    }

    [Fact]
    public async Task Missing_or_overlapping_CAB_proof_is_refused_before_worker_launch()
    {
        byte[] original = CabFixtures.B0().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var assessed = await new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce))
            .AssessAsync(new(profile, original.Length, Hash(original)), () => new MemoryStream(original, false), Ct);
        int launches = 0;
        var verifier = new ArchiveVerificationClient((_, _) => { launches++; throw new InvalidOperationException(); });
        var missing = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(original), assessed.Manifest,
            () => new MemoryStream(original, false), Ct));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, missing.Reason);
        var overlap = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(original), assessed.Manifest,
            () => new MemoryStream(original, false), Ct, requiredWitnesses: [(0, assessed.FolderWitnesses![0].Sha256)],
            encodedFolders: [0], cabProof: ArchiveCabVerificationProof.ForTransform(null, [])));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, overlap.Reason);
        Assert.Equal(0, launches);
    }

    [Fact]
    public async Task The_parent_compares_raw_records_when_a_scripted_verifier_claims_matching_witnesses()
    {
        byte[] headerReserve = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        byte[] original = new CabTestBuilder().Reserve(40, 2, 5, headerReserve)
            .AddFolder(0, CabTestBuilder.Block.Stored("abcd"u8.ToArray()))
            .AddFile("one", 0, 0, 4).Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, writable: false), Hash(original), Ct);
        var expected = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), catalog, Ct);
        Assert.Equal(catalog.Witnesses[0], PhysicalWitness(original));
        var parsed = CabTestParser.Parse(original);
        int block = parsed.Folders[0].Blocks[0].Start;
        Assert.NotEqual(0u, parsed.Folders[0].Blocks[0].Checksum);
        var held = new Held(original);
        var proof = ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 0)]);

        foreach (string change in new[] { "unchanged", "folder reserve", "checksum", "block reserve", "payload", "header reserve" })
        {
            byte[] stage = (byte[])original.Clone();
            switch (change)
            {
                case "folder reserve": stage[parsed.Header.HeaderEnd + 8] ^= 1; break;
                case "checksum": BinaryPrimitives.WriteUInt32LittleEndian(stage.AsSpan(block), 0); break;
                case "block reserve": stage[block + 8] ^= 1; Rechecksum(stage, block); break;
                case "payload": stage[block + 8 + parsed.Header.DataReserve] ^= 1; Rechecksum(stage, block); break;
                case "header reserve": stage[40] ^= 1; break;
            }
            ArchiveAssessmentClientTests.Scripted? child = null;
            var witness = PhysicalWitness(stage);
            var verifier = new ArchiveVerificationClient((nonce, _) => child = new(ScriptedVerification(nonce, stage, expected, witness)));
            Task<ArchiveVerificationResult> operation = verifier.VerifyAsync(Version(stage), expected,
                () => new MemoryStream(stage, writable: false), Ct,
                requiredWitnesses: [(0, witness.Sha256)], encodedFolders: [], cabProof: proof);
            if (change == "unchanged")
                Assert.Equal(expected.Digest, (await operation).ManifestDigest);
            else
            {
                var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => operation);
                Assert.Equal(ArchiveWriteReason.VerificationFailed, error.Reason);
                Assert.Equal("CAB-V-01", error.Data[CabTexts.RefusalIdKey]);
            }
            Assert.True(child!.Disposed);
        }
    }

    [Fact]
    public async Task CAB_proof_index_errors_are_rejected_before_verifier_launch()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var manifest = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), catalog, Ct);
        var held = new Held(bytes);
        var binding = new ArchiveRetainedBinding(held, held.Observe(Ct));
        var proof = ArchiveCabVerificationProof.ForTransform(binding, [(0, 0)]);
        string witness = catalog.Witnesses[0].Sha256;
        var cases = new (string Label, IReadOnlyList<(int Output, string Witness)>? Required,
            IReadOnlyList<int>? Encoded, ArchiveCabVerificationProof? Proof)[]
        {
            ("missing required list", null, [0, 1, 2], proof),
            ("missing encoded list", [(0, witness)], null, proof),
            ("missing proof", [(0, witness)], [1, 2], null),
            ("uncovered folder", [(0, witness)], [1], proof),
            ("duplicate raw index", [(0, witness), (0, witness)], [1, 2], proof),
            ("duplicate encoded index", [(0, witness)], [1, 1, 2], proof),
            ("overlap", [(0, witness)], [0, 1, 2], proof),
            ("out of range", [(0, witness)], [1, 3], proof),
            ("wrong map output", [(0, witness)], [1, 2], ArchiveCabVerificationProof.ForTransform(binding, [(1, 0)])),
            ("wrong map source", [(0, witness)], [1, 2], ArchiveCabVerificationProof.ForTransform(binding, [(0, 9)])),
            ("duplicate map source", [(0, witness), (1, catalog.Witnesses[1].Sha256)], [2],
                ArchiveCabVerificationProof.ForTransform(binding, [(0, 0), (1, 0)])),
        };
        int launches = 0, opens = 0;
        var verifier = new ArchiveVerificationClient((_, _) => { launches++; throw new InvalidOperationException(); });
        foreach (var test in cases)
        {
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(Version(bytes), manifest,
                () => { opens++; return new MemoryStream(bytes, writable: false); }, Ct,
                requiredWitnesses: test.Required, encodedFolders: test.Encoded, cabProof: test.Proof));
            Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        }
        Assert.Equal(0, launches);
        Assert.Equal(0, opens);
    }

    [Fact]
    public async Task An_uncovered_zero_block_folder_is_rejected_and_a_zero_folder_cabinet_can_be_verified()
    {
        byte[] bytes = new CabTestBuilder().AddFolder(0).AddFolder(0, CabTestBuilder.Block.Stored([1]))
            .AddFile("one", 1, 0, 1).Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var manifest = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), catalog, Ct);
        int launches = 0;
        var invalid = new ArchiveVerificationClient((_, _) => { launches++; throw new InvalidOperationException(); });
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => invalid.VerifyAsync(Version(bytes), manifest,
            () => new MemoryStream(bytes, writable: false), Ct,
            requiredWitnesses: [], encodedFolders: [1], cabProof: ArchiveCabVerificationProof.ForTransform(null, [])));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal(0, launches);

        byte[] empty = new CabTestBuilder().Build();
        var emptyCatalog = StrictCabCatalog.Read(new MemoryStream(empty, writable: false), Hash(empty), Ct);
        var emptyManifest = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), emptyCatalog, Ct);
        var verifier = new ArchiveVerificationClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"));
        var accepted = await verifier.VerifyAsync(Version(empty), emptyManifest,
            () => new MemoryStream(empty, writable: false), Ct,
            requiredWitnesses: [], encodedFolders: [], cabProof: ArchiveCabVerificationProof.ForTransform(null, []));
        Assert.Equal(emptyManifest.Digest, accepted.ManifestDigest);
    }

    private static byte[] ScriptedVerification(Guid nonce, byte[] stage, ArchiveWriteManifest manifest,
        ArchiveCabFolderWitness witness) => ScriptedVerification(nonce, stage, manifest, [witness]);

    /// <summary>
    /// A verification worker that reads the whole stage, then reports <paramref name="manifest"/> and the given witness
    /// record over it.
    /// </summary>
    private static byte[] ScriptedVerification(Guid nonce, byte[] stage, ArchiveWriteManifest manifest,
        IReadOnlyList<ArchiveCabFolderWitness> witnesses)
    {
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, 1 << 20);
        wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.VerificationHello);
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
        foreach (var member in manifest.Members)
            records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(member));
        records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses(witnesses));
        wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
        return output.ToArray();
    }

    private static ArchiveCabFolderWitness PhysicalWitness(byte[] bytes)
    {
        var parsed = CabTestParser.Parse(bytes);
        var folder = Assert.Single(parsed.Folders);
        var block = Assert.Single(folder.Blocks);
        byte[] identity = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.Method);
        BinaryPrimitives.WriteUInt16LittleEndian(identity.AsSpan(2), 1);
        byte[] data = [.. "FCCABW1"u8, .. identity, .. folder.Reserve,
            .. bytes.AsSpan(block.Start, block.TotalBytes)];
        int without = block.Checksum == 0 ? 1 : 0;
        uint computed = TestChecksum(bytes.AsSpan(block.Start, block.TotalBytes), parsed.Header.DataReserve);
        return new(Hash(data), block.TotalBytes, without, without == 1 && computed != 0 ? 1 : 0);
    }

    private static void Rechecksum(byte[] bytes, int block)
    {
        var parsed = CabTestParser.Parse(bytes);
        uint checksum = TestChecksum(bytes.AsSpan(block, parsed.Folders[0].Blocks[0].TotalBytes), parsed.Header.DataReserve);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(block), checksum);
    }

    private static uint TestChecksum(ReadOnlySpan<byte> record, int reserve)
    {
        static uint Fold(ReadOnlySpan<byte> bytes, uint value)
        {
            while (bytes.Length >= 4)
            { value ^= BinaryPrimitives.ReadUInt32LittleEndian(bytes); bytes = bytes[4..]; }
            uint tail = 0;
            foreach (byte item in bytes) tail = (tail << 8) | item;
            return value ^ tail;
        }
        return Fold(record.Slice(4, 4 + reserve), Fold(record[(8 + reserve)..], 0));
    }

    private sealed class Held(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)), "parent", "cabinet.cab",
            new string('A', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        private int opens;
        /// <summary>How often a read view of the held cabinet was opened.</summary>
        internal int Opens => Volatile.Read(ref opens);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); Interlocked.Increment(ref opens); return new MemoryStream(bytes, writable: false); }
    }

    private sealed class MemoryInput(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("input", bytes.Length, Hash(bytes)),
            "parent", "input", new string('B', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new ArchiveTimestamp(1700000000, 0), 0x1a4);
        public string ObjectIdentity => "input";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, writable: false); }
    }

    private sealed class MemoryStage : IArchiveRetainedStage
    {
        private MemoryStream? output;
        private ArchiveFileObservation? sealedObservation;
        public string ObjectIdentity => "stage";
        public byte[] Bytes => output!.ToArray();
        /// <summary>Changes the written bytes as the stage is sealed, as a transform that wrote other bytes would have.</summary>
        internal Action<byte[]>? Tamper { get; init; }
        public Stream BeginRebuild(long exactMaximumLength, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(exactMaximumLength >= 1024);
            return output = new MemoryStream();
        }
        public ArchiveFileObservation SealForVerification(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            byte[] bytes = output!.ToArray();
            if (Tamper is not null)
            {
                Tamper(bytes);
                output.SetLength(0);
                output.Write(bytes);
            }
            return sealedObservation = new(new("stage", bytes.Length, Hash(bytes)), "parent", "stage",
                new string('C', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        }
        public ArchiveFileObservation Observe(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return sealedObservation!; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!sealedObservation!.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(output!.ToArray(), writable: false); }
        public void StopWrites() { }
        public void Dispose() => output?.Dispose();
        public string ReviewCreation(ArchiveArtifactReservation reservation, CancellationToken ct) => throw new NotSupportedException();
        public Stream BeginEvidence(ArchiveArtifactReservation reservation, CancellationToken ct) => throw new NotSupportedException();
        public ArchiveFileObservation SealEvidence(CancellationToken ct) => throw new NotSupportedException();
    }
}
