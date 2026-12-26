using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class StrictCabCatalogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_makecab_single_cabinet_is_admitted_with_its_members_features_and_witnesses()
    {
        string fixtures = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        using var pins = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtures, "FileCat.Cab.json")));
        const string suppliedRevision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        foreach (var cabinet in pins.RootElement.GetProperty("cabinets").EnumerateArray())
        {
            string name = cabinet.GetProperty("name").GetString()!;
            if (name.StartsWith("FileCat.CabSet.", StringComparison.Ordinal)) continue;
            byte[] bytes = File.ReadAllBytes(Path.Combine(fixtures, name));
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), suppliedRevision, Ct);
            Assert.Equal(suppliedRevision, catalog.Revision);
            Assert.Equal(bytes.Length, catalog.Length);
            var expectedFiles = cabinet.GetProperty("files").EnumerateArray().ToArray();
            var expectedFolders = cabinet.GetProperty("folders").EnumerateArray().ToArray();
            Assert.Equal(expectedFiles.Length, catalog.Files.Count);
            Assert.Equal(expectedFolders.Length, catalog.Witnesses.Count);
            ArchiveCabFeatures.Validate(catalog.Features, expectedFiles.Length);
            for (int i = 0; i < expectedFiles.Length; i++)
            {
                var expected = expectedFiles[i];
                byte[] rawName = Convert.FromHexString(expected.GetProperty("nameBytes").GetString()!);
                ushort attributes = expected.GetProperty("attributes").GetUInt16();
                Assert.Equal(CabNames.Decode(rawName, attributes, out _, out _), catalog.Files[i].Name);
                Assert.Equal(expected.GetProperty("length").GetInt64(), catalog.Files[i].Length);
                Assert.Equal(expected.GetProperty("sha256").GetString()!.ToUpperInvariant(), catalog.Files[i].Sha256);
                Assert.Equal(ArchiveCabMetadata.Encode(attributes, expected.GetProperty("date").GetUInt16(),
                    expected.GetProperty("time").GetUInt16(), rawName), catalog.Files[i].Metadata);
            }
            for (int i = 0; i < expectedFolders.Length; i++)
            {
                var expected = expectedFolders[i];
                Assert.Equal(expected.GetProperty("dataBytes").GetInt64(), catalog.Witnesses[i].RunBytes);
                Assert.Equal(expected.GetProperty("zeroChecksums").GetInt32(), catalog.Witnesses[i].BlocksWithoutChecksum);
                Assert.Equal(0, catalog.Witnesses[i].IncorrectZeroChecksums);
            }
        }
    }

    [Fact]
    public void Stored_cabinet_carries_exact_file_digests_and_physical_witness()
    {
        byte[] bytes = CabFixtures.B0().Build();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hex(bytes), Ct);
        var manifest = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), catalog, Ct);
        Assert.Equal(2, manifest.Members.Count);
        Assert.Equal(Hex(CabFixtureInputs.Lines(40000)), manifest.Members[0].Sha256);
        Assert.Equal(Hex("bravo"u8.ToArray()), manifest.Members[1].Sha256);
        Assert.Equal(40005, manifest.LogicalBytes);
        Assert.Single(catalog.Witnesses);
        Assert.Equal(2, catalog.Header.Folders[0].CCFData);
        Assert.Equal(0, catalog.Witnesses[0].IncorrectZeroChecksums);
        ArchiveCabFeatures.Validate(manifest.Features, manifest.Members.Count);
    }

    [Fact]
    public void Mixed_methods_and_signed_cabinet_are_strictly_decoded()
    {
        byte[][] examples = [CabFixtures.B1().Build(), CabFixtures.Signed()];
        for (int i = 0; i < examples.Length; i++)
        {
            byte[] bytes = examples[i];
            var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hex(bytes), Ct);
            var manifest = StrictCabCatalog.Manifest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), catalog, Ct);
            Assert.Equal(catalog.Header.Files.Count, manifest.Members.Count);
            Assert.Equal(catalog.Header.Folders.Count, catalog.Witnesses.Count);
            Assert.All(catalog.Witnesses, witness => Assert.Equal(0, witness.IncorrectZeroChecksums));
            Assert.All(manifest.Members, member => Assert.Equal(ArchiveMemberType.File, member.Type));
            Assert.Equal(i == 1, ArchiveCabFeatures.CarriesSignature(manifest.Features));
        }
    }

    [Fact]
    public void Structural_and_checksum_damage_is_refused()
    {
        byte[] cut = CabFixtures.TableCut();
        Assert.Equal(ArchiveWriteReason.InvalidArchive,
            Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(new MemoryStream(cut, false), Hex(cut), Ct)).Reason);
        byte[] bad = CabFixtures.DamagedBlocks(0);
        Assert.Equal(ArchiveWriteReason.InvalidArchive,
            Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(new MemoryStream(bad, false), Hex(bad), Ct)).Reason);
    }

    [Fact]
    public void The_strict_catalog_admits_only_a_cabinet_that_is_the_whole_file()
    {
        byte[] plain = CabFixtures.B0().Build();
        byte[] embedded = new byte[512 + plain.Length];
        embedded[0] = (byte)'M'; embedded[1] = (byte)'Z';
        plain.CopyTo(embedded, 512);
        byte[] trailing = [.. plain, .. new byte[8]];
        byte[] signed = CabFixtures.Signed();
        Assert.Equal(ArchiveWriteReason.InvalidArchive,
            Assert.Throws<ArchiveWriteException>(() => Catalog(embedded)).Reason);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(trailing)).Reason);
        Assert.NotEmpty(Catalog(signed).Files);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog([.. signed, .. new byte[8]])).Reason);
        Assert.Equal(2, Catalog(plain).Files.Count);
    }

    [Fact]
    public void Every_cabinet_of_a_set_is_refused()
    {
        string fixtures = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        foreach (string path in Directory.GetFiles(fixtures, "FileCat.CabSet.*.cab"))
        {
            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
                Assert.Throws<ArchiveWriteException>(() => Catalog(bytes)).Reason);
            using var neighbourAware = File.OpenRead(path);
            Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
                Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(neighbourAware, Hex(bytes), Ct)).Reason);
        }
    }

    [Fact]
    public void An_admitted_cabinet_accounts_for_every_byte_of_its_file()
    {
        string fixtures = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        var examples = Directory.GetFiles(fixtures, "FileCat.Cab.*.cab")
            .Select(File.ReadAllBytes).Concat(new[] { CabFixtures.B0().Build(), CabFixtures.B1().Build(),
                CabFixtures.ZeroChecksums(), CabFixtures.ChecksumComputesZero(), CabFixtures.Signed() });
        foreach (byte[] bytes in examples)
        {
            var catalog = Catalog(bytes);
            var parsed = CabTestParser.Parse(bytes);
            Assert.Equal(catalog.Header.CbCabinet,
                catalog.Header.FileTableEnd + catalog.Witnesses.Sum(witness => witness.RunBytes));
            for (int i = 0; i < parsed.Folders.Length; i++)
                Assert.Equal((uint)parsed.Folders[i].Blocks.Sum(block => block.Plain),
                    BinaryPrimitives.ReadUInt32LittleEndian(catalog.Features.AsSpan(46 + 10 * i + 4)));
            var signature = CabSignatureLocator.Find(catalog.Header, bytes.Length, out bool broken);
            Assert.False(broken);
            Assert.Equal(bytes.Length, signature is null ? catalog.Header.CbCabinet : signature.Offset + signature.Length);
        }
    }

    [Fact]
    public void A_signed_cabinet_is_admitted_with_the_signature_bit()
    {
        byte[] signed = Catalog(CabFixtures.Signed()).Features;
        byte[] unsigned = Catalog(CabFixtures.B0().Build()).Features;
        Assert.Equal(1, signed[1]);
        Assert.True(ArchiveCabFeatures.CarriesSignature(signed));
        Assert.Equal(0, unsigned[1]);
        Assert.False(ArchiveCabFeatures.CarriesSignature(unsigned));
    }

    [Fact]
    public void A_stored_zero_counts_as_unsupplied_even_when_it_is_the_correct_field()
    {
        var witness = Assert.Single(Catalog(CabFixtures.ChecksumComputesZero()).Witnesses);
        Assert.Equal(1, witness.BlocksWithoutChecksum);
        Assert.Equal(0, witness.IncorrectZeroChecksums);
    }

    [Fact]
    public void Blocks_without_checksums_unflagged_high_bytes_and_invalid_dates_are_admitted_and_kept()
    {
        Assert.Equal(2, Assert.Single(Catalog(CabFixtures.ZeroChecksums()).Witnesses).BlocksWithoutChecksum);
        Assert.Equal(1, Assert.Single(Catalog(CabFixtures.ZeroChecksums(secondOnly: true)).Witnesses).BlocksWithoutChecksum);

        string namesPath = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData",
            "Archives", "FileCat.Cab.Names1252.cab");
        byte[] names = File.ReadAllBytes(namesPath);
        var parsed = CabTestParser.Parse(names);
        var named = Catalog(names);
        for (int i = 0; i < parsed.Entries.Length; i++)
        {
            var entry = parsed.Entries[i];
            var metadata = ArchiveCabMetadata.Decode(named.Files[i].Metadata, named.Files[i].Name);
            Assert.Equal(entry.Name, metadata.NameBytes);
            Assert.Equal(entry.Date, metadata.Date);
            Assert.Equal(entry.Time, metadata.Time);
        }

        byte[] invalidDate = CabFixtures.B0().Build();
        int at = CabTestParser.Parse(invalidDate).Entries[0].Start;
        BinaryPrimitives.WriteUInt16LittleEndian(invalidDate.AsSpan(at + 10), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(invalidDate.AsSpan(at + 12), ushort.MaxValue);
        var kept = ArchiveCabMetadata.Decode(Catalog(invalidDate).Files[0].Metadata, "a.txt");
        Assert.Equal(0, kept.Date);
        Assert.Equal(ushort.MaxValue, kept.Time);
    }

    [Fact]
    public void The_witness_is_the_hash_the_run_length_and_the_count_of_blocks_without_a_checksum()
    {
        string fixtures = Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives");
        foreach (var (name, bytes) in new (string Name, byte[] Bytes)[]
        {
            ("Reserve", File.ReadAllBytes(Path.Combine(fixtures, "FileCat.Cab.Reserve.cab"))),
            ("EmptyFolder", File.ReadAllBytes(Path.Combine(fixtures, "FileCat.Cab.EmptyFolder.cab"))),
            ("B1", CabFixtures.B1().Build()), ("zero-csum", CabFixtures.ZeroChecksums()),
        })
        {
            var catalog = Catalog(bytes);
            var parsed = CabTestParser.Parse(bytes);
            Assert.Equal(parsed.Folders.Length, catalog.Witnesses.Count);
            for (int i = 0; i < parsed.Folders.Length; i++)
            {
                var folder = parsed.Folders[i];
                Assert.Equal(folder.Method, catalog.Header.Folders[i].TypeCompress);
                Assert.Equal(folder.Blocks.Length, catalog.Header.Folders[i].CCFData);
                Assert.Equal(folder.Reserve, catalog.Header.Folders[i].Reserve.ToArray());
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData("FCCABW1"u8);
                byte[] identity = new byte[4];
                BinaryPrimitives.WriteUInt16LittleEndian(identity, folder.Method);
                BinaryPrimitives.WriteUInt16LittleEndian(identity.AsSpan(2), (ushort)folder.Blocks.Length);
                hash.AppendData(identity);
                hash.AppendData(folder.Reserve);
                foreach (var block in folder.Blocks)
                    hash.AppendData(bytes.AsSpan(block.Start, block.TotalBytes));
                var expected = catalog.Witnesses[i];
                string digest = Convert.ToHexString(hash.GetHashAndReset());
                Assert.True(digest == expected.Sha256, $"{name} folder {i}: expected {digest}, actual {expected.Sha256}");
                Assert.Equal(folder.Blocks.Sum(block => block.TotalBytes), expected.RunBytes);
                Assert.Equal(folder.Blocks.Count(block => block.Checksum == 0), expected.BlocksWithoutChecksum);
                Assert.Equal(folder.Blocks.Count(block => block.Checksum == 0 &&
                    CabTestBuilder.Checksum(block.Payload, bytes.AsSpan(block.Start + 4, 4 + block.Reserve.Length)) != 0),
                    expected.IncorrectZeroChecksums);
            }
        }
    }

    [Fact]
    public void The_catalog_reports_the_requested_profile()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests",
            "TestData", "Archives", "FileCat.Cab.Lzx21.cab"));
        var catalog = Catalog(bytes);
        foreach (var profile in new[]
        {
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, windowExponent: 21, level: 2),
        })
            Assert.Equal(profile, StrictCabCatalog.Manifest(profile, catalog, Ct).Profile);
    }

    [Fact]
    public void The_levels_are_decided_in_the_order_H_B_D()
    {
        byte[] headerAndBlock = CabFixtures.B0().AddFile("unknown-attributes", 0, 40005, 0, 0x0120).Build();
        int firstBlock = CabTestParser.Parse(headerAndBlock).Folders[0].Blocks[0].Start;
        BinaryPrimitives.WriteUInt16LittleEndian(headerAndBlock.AsSpan(firstBlock + 6), 0);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(headerAndBlock)).Reason);

        byte[] blockAndDigest = new CabTestBuilder()
            .AddFolder(0x0f03, Block.LzxRaw(new byte[32768]).Checksum(1), Block.Raw(new byte[38913], 1))
            .AddFile("data.bin", 0, 0, 32769).Build();
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(blockAndDigest)).Reason);
    }

    [Fact]
    public void A_parser_failure_and_file_table_damage_are_InvalidArchive_and_other_exceptions_pass_unchanged()
    {
        byte[] intact = CabFixtures.B0().Build();
        byte[][] malformed =
        [
            CabFixtures.B0().Field("coffFiles", checked((uint)intact.Length + 1)).Build(),
            CabFixtures.B0().Set(13, 0, null, "", new string('n', 256), "disk").Build(),
            CabFixtures.TableCut(),
        ];
        foreach (byte[] bytes in malformed)
            Assert.Equal(ArchiveWriteReason.InvalidArchive,
                Assert.Throws<ArchiveWriteException>(() => Catalog(bytes)).Reason);

        byte[] multi = CabFixtures.B1().Build();
        using var source = new ThrowOnThirdReadStream(multi);
        var failure = Assert.Throws<IOException>(() => StrictCabCatalog.Read(source, Hex(multi), Ct));
        Assert.Equal("Synthetic read failure.", failure.Message);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            StrictCabCatalog.Read(new MemoryStream(multi, writable: false), Hex(multi), canceled.Token));
    }

    [Fact]
    public void Read_takes_at_most_two_passes_through_reads_of_65524_bytes_and_an_assessment_at_most_three()
    {
        foreach (string fixture in new[] { "Stored", "Lzx21" })
        {
            byte[] bytes = File.ReadAllBytes(CabFixtures.Committed($"FileCat.Cab.{fixture}.cab"));
            using var source = new CountingReadStream(bytes);
            _ = StrictCabCatalog.Read(source, Hex(bytes), Ct);
            Assert.InRange(source.BytesRead, 1, 2L * bytes.Length);
            Assert.InRange(source.MaximumRequest, 1, ArchiveIoAuthority.MaximumReadBytes);
            Assert.InRange(source.Calls, 1, 2 * (bytes.Length / ArchiveIoAuthority.MaximumReadBytes) + 16);

            using var assessed = new CountingReadStream(bytes);
            Assert.Equal(Hex(bytes), ArchiveAssessmentWorker.PhysicalDigest(assessed, Ct));
            assessed.Position = 0;
            _ = StrictCabCatalog.Read(assessed, Hex(bytes), Ct);
            Assert.InRange(assessed.BytesRead, 1, 3L * bytes.Length);
            Assert.InRange(assessed.MaximumRequest, 1, ArchiveIoAuthority.MaximumReadBytes);
        }
    }

    [Fact]
    public void The_limits_of_a_cabinet_FileCat_changes_are_the_constants()
    {
        byte[] Folders(int count)
        {
            var builder = new CabTestBuilder();
            for (ushort i = 0; i < count; i++)
                builder.AddFolder(0, Block.Stored([(byte)i])).AddFile($"f{i:D4}.bin", i, 0, 1);
            return builder.Build();
        }
        Assert.Equal(1024, Catalog(Folders(1024)).Witnesses.Count);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(Folders(1025))).Reason);

        byte[] stored = new CabTestBuilder().AddFolder(0, Block.Stored(new byte[32768]))
            .AddFile("data", 0, 0, 32768).Build();
        Assert.Single(Catalog(stored).Files);
        byte[] tooLargeStored = new CabTestBuilder().AddFolder(0, Block.Stored(new byte[32769]))
            .AddFile("data", 0, 0, 32769).Build();
        Assert.Equal(ArchiveWriteReason.InvalidArchive,
            Assert.Throws<ArchiveWriteException>(() => Catalog(tooLargeStored)).Reason);

        byte[] payload = MszipLimitPayload();
        Assert.Equal(CabFormat.MaxMszipBlock, payload.Length);
        byte[] mszip = new CabTestBuilder().AddFolder(1, Block.Raw(payload, 32768))
            .AddFile("data", 0, 0, 32768).Build();
        Assert.Single(Catalog(mszip).Files);
        byte[] tooLargeMszip = new CabTestBuilder().AddFolder(1, Block.Raw([.. payload, 0], 32768))
            .AddFile("data", 0, 0, 32768).Build();
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(tooLargeMszip)).Reason);

        var lzxFrame = LzxTestStream.LongCodeLimitFrame();
        byte[] lzx = new CabTestBuilder().AddFolder(0x0f03, Block.Raw(lzxFrame.Payload, lzxFrame.PlainLength))
            .AddFile("data", 0, 0, (uint)lzxFrame.PlainLength).Build();
        Assert.Single(Catalog(lzx).Files);
        byte[] tooLargeLzx = new CabTestBuilder()
            .AddFolder(0x0f03, Block.Raw([.. lzxFrame.Payload, 0], lzxFrame.PlainLength))
            .AddFile("data", 0, 0, (uint)lzxFrame.PlainLength).Build();
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(tooLargeLzx)).Reason);

        foreach (int size in new[] { CabFormat.MaxQuantumBlock, CabFormat.MaxQuantumBlock + 1 })
        {
            byte[] bytes = new CabTestBuilder().AddFolder(0x0a72, Block.Raw(new byte[size], 1))
                .AddFile("data", 0, 0, 1).Build();
            var source = new CabTestSource(bytes);
            var header = CabTestSource.Header(bytes, Ct);
            Assert.Equal(size == CabFormat.MaxQuantumBlock ? null : new CabFinding(CabRefusal.OversizedBlock, 0, -1),
                CabRules.ClassifyBlocks(source, header, Ct, out _));
        }
    }

    [Fact]
    public void Unused_payload_bytes_are_refused_for_every_method_and_the_padding_byte_is_not()
    {
        byte[] vectorTwo = CabLzxDecoderTests.VectorTwo();
        byte[] Lzx(byte[] payload, int plain) => new CabTestBuilder()
            .AddFolder(0x0f03, Block.Raw(payload, plain)).AddFile("abc.txt", 0, 0, (uint)plain).Build();
        Assert.Single(Catalog(Lzx(vectorTwo, 3)).Files);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(Lzx([.. vectorTwo, 0, 0], 3))).Reason);

        byte[] vectorOne = CabLzxDecoderTests.VectorOne();
        Assert.Equal(66, vectorOne.Length);
        Assert.Single(Catalog(Lzx(vectorOne, 45)).Files);
        Assert.Single(Catalog(Lzx(vectorOne[..65], 45)).Files);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(Lzx([.. vectorOne, 0], 45))).Reason);

        Block first = Block.LzxRaw(new byte[32768]);
        Block second = Block.LzxRaw([1], firstFrame: false);
        byte[] betweenFrames = new CabTestBuilder()
            .AddFolder(0x0f03, first with { Payload = [.. first.Payload, 0] }, second)
            .AddFile("a.bin", 0, 0, 32768).AddFile("b.bin", 0, 32768, 1).Build();
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(betweenFrames)).Reason);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(CabFixtures.MszipTrailing())).Reason);
        Assert.NotEmpty(Catalog(CabFixtures.LzxOddFrame("sound")).Files);
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature,
            Assert.Throws<ArchiveWriteException>(() => Catalog(CabFixtures.LzxOddFrame("early"))).Reason);
    }

    [Fact]
    public void The_expansion_rule_is_BudgetExceeded_in_the_strict_catalog()
    {
        byte[] Cabinet(int frames) => new CabTestBuilder()
            .AddFolder(0x0f03, Block.Lzx(CabFixtures.HighExpansionLzx(frames)))
            .AddFile("expanded.bin", 0, 0, checked((uint)(frames * CabFormat.FrameBytes))).Build();

        byte[] atLimit = Cabinet(2048);
        Assert.Equal(64L << 20, Assert.Single(Catalog(atLimit).Files).Length);
        byte[] above = Cabinet(2100);
        Assert.Equal(ArchiveWriteReason.BudgetExceeded,
            Assert.Throws<ArchiveWriteException>(() => Catalog(above)).Reason);
    }

    [Fact]
    public void Logical_size_is_charged_before_anything_is_decoded()
    {
        var builder = new CabTestBuilder();
        Block frame = Block.Raw([0], CabFormat.FrameBytes);
        for (ushort folder = 0; folder < 33; folder++)
            builder.AddFolder(1, Enumerable.Repeat(frame, ushort.MaxValue).ToArray())
                .AddFile($"f{folder:D2}.bin", folder, 0, CabFormat.MaxFolderBytes);
        byte[] bytes = builder.Build();
        using var source = new CountingReadStream(bytes);
        var clock = Stopwatch.StartNew();
        var failure = Assert.Throws<ArchiveWriteException>(() => StrictCabCatalog.Read(source, Hex(bytes), Ct));
        clock.Stop();
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, failure.Reason);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Logical budget took {clock.Elapsed}.");
        Assert.True(source.BytesRead < 3L * bytes.Length / 2, $"Read {source.BytesRead} of {bytes.Length} bytes.");
    }

    [Fact]
    public void Cancellation_is_seen_between_blocks()
    {
        byte[] bytes = new CabTestBuilder()
            .AddFolder(0x0f03, Block.LzxRaw(new byte[32768]), Block.LzxRaw(new byte[32768], firstFrame: false),
                Block.LzxRaw(new byte[32768], firstFrame: false))
            .AddFile("data.bin", 0, 0, 3 * 32768).Build();
        int third = CabTestParser.Parse(bytes).Folders[0].Blocks[2].Start;
        bytes[third + 8] ^= 1; // If decoded, this would produce InvalidArchive instead of cancellation.
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var source = new CancelAfterTwoDataReadsStream(bytes, canceled);
        Assert.ThrowsAny<OperationCanceledException>(() => StrictCabCatalog.Read(source, Hex(bytes), canceled.Token));
        Assert.Equal(2, source.DataReads);
    }

    private sealed class CancelAfterTwoDataReadsStream(byte[] bytes, CancellationTokenSource cancel)
        : MemoryStream(bytes, writable: false)
    {
        private bool dataPhase;
        internal int DataReads { get; private set; }
        public override long Position
        {
            get => base.Position;
            set
            {
                if (!dataPhase && value > 0 && value < base.Position) dataPhase = true;
                base.Position = value;
            }
        }
        public override int Read(Span<byte> buffer)
        {
            int count = base.Read(buffer);
            if (dataPhase && ++DataReads == 2) cancel.Cancel();
            return count;
        }
    }

    private static byte[] MszipLimitPayload()
    {
        using var payload = new MemoryStream();
        payload.Write("CK"u8);
        Span<byte> lengths = stackalloc byte[4];
        foreach (int length in new[] { 1024, 31744 })
        {
            payload.WriteByte(length == 31744 ? (byte)1 : (byte)0);
            BinaryPrimitives.WriteUInt16LittleEndian(lengths, (ushort)length);
            BinaryPrimitives.WriteUInt16LittleEndian(lengths[2..], unchecked((ushort)~length));
            payload.Write(lengths);
            payload.Write(new byte[length]);
        }
        return payload.ToArray();
    }

    private sealed class CountingReadStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private bool delegatedRead;
        internal long BytesRead { get; private set; }
        internal int Calls { get; private set; }
        internal int MaximumRequest { get; private set; }
        public override int Read(Span<byte> buffer)
        {
            if (delegatedRead) return base.Read(buffer);
            delegatedRead = true;
            try
            {
                Calls++;
                MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
                int count = base.Read(buffer);
                BytesRead += count;
                return count;
            }
            finally { delegatedRead = false; }
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (delegatedRead) return base.Read(buffer, offset, count);
            delegatedRead = true;
            try
            {
                Calls++;
                MaximumRequest = Math.Max(MaximumRequest, count);
                int read = base.Read(buffer, offset, count);
                BytesRead += read;
                return read;
            }
            finally { delegatedRead = false; }
        }
    }

    private sealed class ThrowOnThirdReadStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private int reads;
        public override int Read(Span<byte> buffer)
        {
            if (++reads == 3) throw new IOException("Synthetic read failure.");
            return base.Read(buffer);
        }
    }

    [Fact]
    public async Task Assessment_worker_sends_the_folder_witness_after_members()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var request = new ArchiveAssessmentRequest(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            bytes.Length, Hex(bytes));
        var result = await new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce))
            .AssessAsync(request, () => new MemoryStream(bytes, writable: false), Ct);
        Assert.Equal(7, result.Manifest.Members.Count);
        Assert.Equal(3, result.FolderWitnesses!.Count);
        Assert.All(result.FolderWitnesses, witness => Assert.True(witness.RunBytes > 0));
        Assert.Equal(request.SourceSha256, result.CatalogRevision);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static CabWriteCatalog Catalog(byte[] bytes) =>
        StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), Hex(bytes), Ct);
}
