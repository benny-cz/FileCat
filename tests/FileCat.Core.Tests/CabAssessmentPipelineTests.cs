using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class CabAssessmentPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ArchiveWriteProfile Profile => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);

    [Fact]
    public async Task A_real_worker_assesses_cabinets_with_members_features_and_witnesses()
    {
        foreach (byte[] bytes in new[]
        {
            CabFixtures.B1().Build(),
            File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab")),
            File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab")),
            File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.EmptyFolder.cab")),
            CabFixtures.ZeroChecksums(), CabFixtures.ChecksumComputesZero(),
        })
        {
            string revision = Hash(bytes);
            var expected = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
            ArchiveAssessmentClientTests.Child? child = null;
            var actual = await new ArchiveAssessmentClient((nonce, _) => child = ArchiveAssessmentClientTests.Child.Start(nonce))
                .AssessAsync(new(Profile, bytes.Length, revision), () => new MemoryStream(bytes, writable: false), Ct);
            Assert.True(child!.Reaped);
            Assert.True(child.Disposed);
            Assert.Equal(revision, actual.CatalogRevision);
            Assert.Equal(revision, actual.SourceSha256);
            Assert.Equal(StrictCabCatalog.Manifest(Profile, expected, Ct).Digest, actual.Manifest.Digest);
            Assert.Equal(expected.Features, actual.Manifest.Features);
            Assert.Equal(expected.Witnesses, actual.FolderWitnesses);
            Assert.Equal(expected.Header.Folders.Count, actual.FolderWitnesses!.Count);
            Assert.All(actual.FolderWitnesses, witness => Assert.InRange(witness.RunBytes, 0, bytes.Length));
            Assert.True(actual.FolderWitnesses.Sum(witness => witness.RunBytes) <= bytes.Length);
        }
    }

    [Fact]
    public async Task The_verification_worker_also_sends_the_witness_record()
    {
        byte[] bytes = CabFixtures.B1().Build();
        string revision = Hash(bytes);
        var expected = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
        ArchiveAssessmentClientTests.Child? child = null;
        var verifier = new ArchiveAssessmentClient(
            (nonce, _) => child = ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"),
            ArchiveWorkerQueue.Shared, TimeSpan.FromSeconds(30), TimeSpan.FromHours(12), verification: true);

        var observed = await verifier.AssessAsync(new(Profile, bytes.Length, revision),
            () => new MemoryStream(bytes, writable: false), Ct, password: null,
            expectedMembers: expected.Files.Count);

        Assert.True(child!.Reaped);
        Assert.True(child.Disposed);
        Assert.Equal(expected.Header.Folders.Count, observed.FolderWitnesses!.Count);
        Assert.Equal(expected.Witnesses, observed.FolderWitnesses);
    }

    [Fact]
    public async Task A_real_worker_refuses_each_catalog_fixture_with_its_wire_reason()
    {
        foreach (var test in CabRefusalWordingTests.Cases())
        {
            ArchiveAssessmentClientTests.Child? child = null;
            var client = new ArchiveAssessmentClient((nonce, _) => child = ArchiveAssessmentClientTests.Child.Start(nonce));
            var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(
                new(Profile, test.Bytes.Length, Hash(test.Bytes)),
                () => new MemoryStream(test.Bytes, writable: false), Ct));
            Assert.Equal(test.Reason, refusal.Reason);
            Assert.True(child!.Reaped);
            Assert.True(child.Disposed);
        }
    }

    [Fact]
    public async Task The_parent_refuses_self_consistent_but_invalid_CAB_worker_records_before_source_admission()
    {
        byte[] bytes = CabFixtures.B0().Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var valid = StrictCabCatalog.Manifest(Profile, catalog, Ct);
        var members = valid.Members.ToArray();
        var witnesses = catalog.Witnesses.ToArray();
        byte[] features = valid.Features.ToArray();

        byte[] wrongCount = (byte[])features.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(wrongCount.AsSpan(54), 1);
        byte[] wrongSize = (byte[])features.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongSize.AsSpan(50), 40004);
        var zero = new ArchiveManifestMember("empty/", ArchiveMemberType.Directory, 0, 0, Hash([]),
            ArchiveCabMetadata.Encode(0, 0, 0, "empty/"u8));
        var directory = members.Append(zero).ToArray();
        byte[] directoryFeatures = (byte[])features.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(directoryFeatures.AsSpan(54), 3);
        var wrongName = (ArchiveManifestMember[])members.Clone();
        wrongName[0] = new("elsewhere", ArchiveMemberType.File, 0, members[0].Length,
            members[0].Sha256, members[0].Metadata);
        var shortRun = (ArchiveCabFolderWitness[])witnesses.Clone();
        shortRun[0] = shortRun[0] with { RunBytes = 1 };
        var excessChecksums = (ArchiveCabFolderWitness[])witnesses.Clone();
        excessChecksums[0] = excessChecksums[0] with { BlocksWithoutChecksum = 3 };

        foreach (var (label, manifest, revision, observed) in new[]
        {
            ("wrong revision", valid, Hash([1]), witnesses),
            ("directory member", new ArchiveWriteManifest(Profile, directory, directoryFeatures), Hash(bytes), witnesses),
            ("folder file count", new ArchiveWriteManifest(Profile, members, wrongCount), Hash(bytes), witnesses),
            ("folder bytes", new ArchiveWriteManifest(Profile, members, wrongSize), Hash(bytes), witnesses),
            ("decoded name", new ArchiveWriteManifest(Profile, wrongName, features), Hash(bytes), witnesses),
            ("short run", valid, Hash(bytes), shortRun),
            ("checksum count", valid, Hash(bytes), excessChecksums),
        })
        {
            ArchiveAssessmentClientTests.Scripted? child = null;
            int opens = 0;
            var client = new ArchiveAssessmentClient((nonce, _) => child = new(Script(nonce, manifest, revision, bytes, observed)));
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(
                new(Profile, bytes.Length, Hash(bytes)),
                () => { opens++; return new MemoryStream(bytes, writable: false); }, Ct));
            Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
            Assert.Equal(0, opens);
            Assert.True(child!.Disposed);
            TestContext.Current.TestOutputHelper?.WriteLine($"Rejected {label} at the CAB wire boundary.");
        }
    }

    [Fact]
    public async Task Physical_admission_refuses_a_same_size_member_swap_and_false_zero_checksum_count()
    {
        byte[] bytes = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("abcd"u8.ToArray()))
            .AddFile("a", 0, 0, 2).AddFile("b", 0, 2, 2).Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hash(bytes), Ct);
        var valid = StrictCabCatalog.Manifest(Profile, catalog, Ct);
        var swapped = new ArchiveWriteManifest(Profile, valid.Members.Reverse().ToArray(), valid.Features);
        var falseZero = catalog.Witnesses.Select((item, i) => i == 0
            ? item with { BlocksWithoutChecksum = 1 } : item).ToArray();
        foreach (var (label, manifest, witnesses) in new[]
        {
            ("equal-size swap", swapped, catalog.Witnesses),
            ("false zero checksum", valid, (IReadOnlyList<ArchiveCabFolderWitness>)falseZero),
        })
        {
            ArchiveAssessmentClientTests.Scripted? child = null;
            int opens = 0;
            var client = new ArchiveAssessmentClient((nonce, _) => child = new(Script(nonce, manifest, Hash(bytes), bytes, witnesses)));
            var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(
                new(Profile, bytes.Length, Hash(bytes)),
                () => { opens++; return new MemoryStream(bytes, writable: false); }, Ct));
            Assert.Equal(ArchiveWriteReason.ProtocolViolation, error.Reason);
            Assert.Equal(1, opens);
            Assert.True(child!.Disposed);
            TestContext.Current.TestOutputHelper?.WriteLine($"Rejected {label} at physical CAB admission.");
        }
    }

    private static byte[] Script(Guid nonce, ArchiveWriteManifest manifest, string revision, byte[] bytes,
        IReadOnlyList<ArchiveCabFolderWitness> witnesses)
    {
        using var output = new MemoryStream();
        var wire = new ArchiveWorkerProtocol(nonce, 1 << 20);
        wire.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.Hello);
        var records = new ArchiveWorkerRecords(wire, output, writing: true);
        records.Write(ArchiveControlRecord.Catalog, ArchiveAssessmentWire.Catalog(new(manifest, revision, bytes.Length, Hash(bytes))));
        foreach (var member in manifest.Members)
            records.Write(ArchiveControlRecord.Member, ArchiveAssessmentWire.Member(member));
        records.Write(ArchiveControlRecord.FolderWitnesses, ArchiveAssessmentWire.FolderWitnesses(witnesses));
        wire.Write(output, ArchiveWorkerMessage.Completed, Convert.FromHexString(manifest.Digest));
        return output.ToArray();
    }

    [Fact]
    public async Task Fresh_verification_requires_every_required_witness()
    {
        byte[] original = CabFixtures.B0().Reserve(40, 2, 5).Build();
        var assessed = await Assess(original);
        var held = new Held(original);
        var proof = ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 0)]);
        var verifier = new ArchiveVerificationClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"));
        byte[] changed = (byte[])original.Clone();
        int checksumAt = CabTestParser.Parse(changed).Folders[0].Blocks[0].Start;
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(checksumAt), 0);
        var required = new[] { (Output: 0, Witness: assessed.FolderWitnesses![0].Sha256) };

        var accepted = await verifier.VerifyAsync(new("stage", original.Length, Hash(original)), assessed.Manifest,
            () => new MemoryStream(original, writable: false), Ct,
            requiredWitnesses: required, encodedFolders: [], cabProof: proof);
        Assert.Equal(assessed.Manifest.Digest, accepted.ManifestDigest);
        var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(
            new("stage", changed.Length, Hash(changed)), assessed.Manifest,
            () => new MemoryStream(changed, writable: false), Ct,
            requiredWitnesses: required, encodedFolders: [], cabProof: proof));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, refusal.Reason);
        Assert.Equal("CAB-V-01", refusal.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(CabTexts.VerificationRaw, ArchiveWriteMessages.Attached(refusal));
    }

    [Fact]
    public async Task Fresh_verification_requires_a_checksum_on_every_block_of_an_encoded_CAB_folder()
    {
        byte[] original = CabFixtures.B0().Build();
        var assessed = await Assess(original);
        byte[] changed = (byte[])original.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(CabTestParser.Parse(changed).Folders[0].Blocks[0].Start), 0);
        var verifier = new ArchiveVerificationClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify"));
        var version = new ArchiveObjectVersion("stage", changed.Length, Hash(changed));
        var encodedProof = ArchiveCabVerificationProof.ForTransform(null, []);
        var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => verifier.VerifyAsync(version, assessed.Manifest,
            () => new MemoryStream(changed, writable: false), Ct,
            requiredWitnesses: [], encodedFolders: [0], cabProof: encodedProof));
        Assert.Equal(ArchiveWriteReason.VerificationFailed, refusal.Reason);
        Assert.Equal("CAB-V-02", refusal.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(CabTexts.VerificationChecksum, ArchiveWriteMessages.Attached(refusal));

        var rawAssessed = await Assess(changed);
        var held = new Held(changed);
        var rawProof = ArchiveCabVerificationProof.ForTransform(new(held, held.Observe(Ct)), [(0, 0)]);
        var raw = await verifier.VerifyAsync(version, rawAssessed.Manifest,
            () => new MemoryStream(changed, writable: false), Ct,
            requiredWitnesses: [(0, rawAssessed.FolderWitnesses![0].Sha256)], encodedFolders: [], cabProof: rawProof);
        Assert.Equal(rawAssessed.Manifest.Digest, raw.ManifestDigest);

        byte[] computesZero = CabFixtures.ChecksumComputesZero();
        var zeroAssessed = await Assess(computesZero);
        Assert.Equal(1, zeroAssessed.FolderWitnesses![0].BlocksWithoutChecksum);
        Assert.Equal(0, zeroAssessed.FolderWitnesses[0].IncorrectZeroChecksums);
        var zero = await verifier.VerifyAsync(new("stage", computesZero.Length, Hash(computesZero)), zeroAssessed.Manifest,
            () => new MemoryStream(computesZero, writable: false), Ct,
            requiredWitnesses: [], encodedFolders: [0], cabProof: encodedProof);
        Assert.Equal(zeroAssessed.Manifest.Digest, zero.ManifestDigest);
    }

    [Fact]
    public async Task A_real_worker_assesses_a_cabinet_with_members_features_and_witnesses()
    {
        using var pins = CabFixtures.Pins();
        var pinned = pins.RootElement.GetProperty("cabinets").EnumerateArray()
            .ToDictionary(row => row.GetProperty("name").GetString()!, row => row.Clone(), StringComparer.Ordinal);
        byte[] b0 = [.. CabFixtureInputs.Lines(40000), .. "bravo"u8];
        // (fixture, bytes, content of each file for a built fixture, expected witness counts of each CAB folder)
        foreach (var (name, bytes, contents, counts) in new (string, byte[], byte[][]?, (int Without, int Incorrect)[])[]
        {
            ("B1", CabFixtures.B1().Build(), B1Contents(), [(0, 0), (0, 0), (0, 0)]),
            ("FileCat.Cab.Lzx21.cab", File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx21.cab")), null, []),
            ("FileCat.Cab.Reserve.cab", File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab")), null, [(0, 0), (0, 0)]),
            ("FileCat.Cab.EmptyFolder.cab", File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.EmptyFolder.cab")), null,
                [(0, 0), (0, 0), (0, 0)]),
            // B:zero-csum: every checksum 0, each computing to another value.
            ("B:zero-csum", CabFixtures.ZeroChecksums(), [b0[..40000], b0[40000..]], [(2, 2)]),
            // B:csum-computes-zero: the stored 0 is the computed value, so the block is without a checksum, not incorrect.
            ("B:csum-computes-zero", CabFixtures.ChecksumComputesZero(), [[4, 0, 4, 0]], [(1, 0)]),
        })
        {
            var parsed = CabTestParser.Parse(bytes);
            string revision = Hash(bytes);
            ArchiveAssessmentClientTests.Child? child = null;
            var actual = await new ArchiveAssessmentClient((nonce, _) => child = ArchiveAssessmentClientTests.Child.Start(nonce))
                .AssessAsync(new(Profile, bytes.Length, revision), () => new MemoryStream(bytes, writable: false), Ct);
            Assert.True(child!.Reaped);
            Assert.True(child.Disposed);
            Assert.Equal(Profile, actual.Manifest.Profile);
            Assert.Equal((revision, revision, (long)bytes.Length), (actual.CatalogRevision, actual.SourceSha256, actual.SourceLength));

            // Members in file-entry order: raw path, file, occurrence, length and SHA-256 (pinned for a makecab cabinet,
            // of the known content for a built one).
            pinned.TryGetValue(name, out var pin);
            string[] sha256 = pin.ValueKind == System.Text.Json.JsonValueKind.Object
                ? pin.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("sha256").GetString()!.ToUpperInvariant()).ToArray()
                : contents!.Select(Hash).ToArray();
            string[] names = parsed.Entries.Select(entry => entry.TextName.Replace('\\', '/')).ToArray();
            Assert.Equal(names, actual.Manifest.Members.Select(member => member.Name));
            Assert.Equal(names.Select((item, index) => names.Take(index).Count(earlier => earlier == item)),
                actual.Manifest.Members.Select(member => member.Occurrence));
            Assert.All(actual.Manifest.Members, member => Assert.Equal(ArchiveMemberType.File, member.Type));
            Assert.Equal(parsed.Entries.Select(entry => (long)entry.Length), actual.Manifest.Members.Select(member => member.Length));
            Assert.Equal(sha256, actual.Manifest.Members.Select(member => member.Sha256));

            // The features of plan §5.6, written here from the cabinet's own tables.
            Assert.Equal(Features(parsed), actual.Manifest.Features.ToArray());

            // One witness per CAB folder, computed here from the records; RunBytes is the pinned length of the CAB folder's
            // records, 0 for a CAB folder without data.
            var witnesses = Assert.IsAssignableFrom<IReadOnlyList<ArchiveCabFolderWitness>>(actual.FolderWitnesses);
            Assert.Equal(parsed.Folders.Select(folder => Witness(bytes, parsed, folder)), witnesses);
            if (pin.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                var folders = pin.GetProperty("folders").EnumerateArray().ToArray();
                Assert.Equal(folders.Select(folder => folder.GetProperty("dataBytes").GetInt64()), witnesses.Select(witness => witness.RunBytes));
                Assert.Equal(folders.Select(folder => folder.GetProperty("zeroChecksums").GetInt32()),
                    witnesses.Select(witness => witness.BlocksWithoutChecksum));
            }
            if (counts.Length != 0)
                Assert.Equal(counts, witnesses.Select(witness => (witness.BlocksWithoutChecksum, witness.IncorrectZeroChecksums)));
            if (name == "FileCat.Cab.EmptyFolder.cab") Assert.Equal(0, witnesses[1].RunBytes);
            Assert.All(witnesses, witness => Assert.InRange(witness.RunBytes, 0, bytes.Length));
            Assert.True(witnesses.Sum(witness => witness.RunBytes) <= bytes.Length);
        }
    }

    [Fact]
    public async Task A_real_worker_refuses_each_refusal_fixture_with_its_wire_reason()
    {
        var wrong = new List<string>();
        int fixtures = 0;
        foreach (var row in CabRefusalFixtures.All())
        {
            ArchiveAssessmentClientTests.Child? child = null;
            var client = new ArchiveAssessmentClient((nonce, _) => child = ArchiveAssessmentClientTests.Child.Start(nonce));
            var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.AssessAsync(
                new(Profile, row.Bytes.Length, Hash(row.Bytes)), () => new MemoryStream(row.Bytes, writable: false), Ct));
            if (refusal.Reason != row.Wire) wrong.Add($"{row.Name}: {refusal.Reason}, not {row.Wire}");
            Assert.True(child!.Reaped, row.Name);
            Assert.True(child.Disposed, row.Name);
            fixtures++;
        }
        Assert.Empty(wrong);
        // Every variant of every R: fixture of TESTS.md §3.2 (the table of §5.4 without the cabinets of M:SetMszip).
        Assert.Equal(72, fixtures);
    }

    /// <summary>The content of each file of <c>B1</c> (TESTS.md §3.2), in file-entry order.</summary>
    private static byte[][] B1Contents() =>
    [
        CabFixtureInputs.Lines(50000, 101), CabFixtureInputs.Lines(10, 102), CabFixtureInputs.Lines(20000, 103),
        CabFixtureInputs.Lines(70000, 104), CabFixtureInputs.Lines(5, 105),
        CabFixtureInputs.Lines(5, 106), CabFixtureInputs.Lines(40000, 107),
    ];

    /// <summary>The features record of plan §5.6 (<c>ArchiveCabFeatures</c>), written from the test parser's tables.</summary>
    private static byte[] Features(CabTestParser.Cabinet parsed)
    {
        var header = parsed.Header;
        byte[] features = new byte[46 + 10 * parsed.Folders.Length];
        features[0] = 1;
        features[1] = 0; // none of these cabinets is signed
        BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(2), header.Flags);
        BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(4), header.SetId);
        BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(6), header.Index);
        BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(8), checked((ushort)header.HeaderReserve.Length));
        features[10] = header.FolderReserve;
        features[11] = header.DataReserve;
        SHA256.HashData(header.HeaderReserve).CopyTo(features, 12);
        BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(44), checked((ushort)parsed.Folders.Length));
        for (int i = 0; i < parsed.Folders.Length; i++)
        {
            var folder = parsed.Folders[i];
            int at = 46 + 10 * i;
            BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(at), folder.Method);
            BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(at + 2), checked((ushort)folder.Blocks.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(features.AsSpan(at + 4), checked((uint)folder.Blocks.Sum(block => (long)block.Plain)));
            BinaryPrimitives.WriteUInt16LittleEndian(features.AsSpan(at + 8), checked((ushort)parsed.Entries.Count(entry => entry.Folder == i)));
        }
        return features;
    }

    /// <summary>
    /// The witness of plan §5.6 computed here: SHA-256 of <c>FCCABW1</c>, <c>typeCompress</c>, <c>cCFData</c>, the CAB
    /// folder reserve and every record; the records' length; the stored zero checksum fields and those whose record
    /// computes to another value (the builder's own checksum routine).
    /// </summary>
    private static ArchiveCabFolderWitness Witness(byte[] bytes, CabTestParser.Cabinet parsed, CabTestParser.Folder folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] identity = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.Method);
        BinaryPrimitives.WriteUInt16LittleEndian(identity.AsSpan(2), checked((ushort)folder.Blocks.Length));
        hash.AppendData("FCCABW1"u8);
        hash.AppendData(identity);
        hash.AppendData(folder.Reserve);
        long run = 0;
        int without = 0, incorrect = 0;
        foreach (var block in folder.Blocks)
        {
            hash.AppendData(bytes.AsSpan(block.Start, block.TotalBytes));
            run += block.TotalBytes;
            if (block.Checksum != 0) continue;
            without++;
            if (CabTestBuilder.Checksum(block.Payload, bytes.AsSpan(block.Start + 4, 4 + parsed.Header.DataReserve)) != 0) incorrect++;
        }
        return new(Convert.ToHexString(hash.GetHashAndReset()), run, without, incorrect);
    }

    private static Task<ArchiveAssessment> Assess(byte[] bytes) =>
        new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce))
            .AssessAsync(new(Profile, bytes.Length, Hash(bytes)), () => new MemoryStream(bytes, writable: false), Ct);

    private sealed class Held(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)),
            "parent", "cabinet.cab", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, writable: false); }
    }
}
