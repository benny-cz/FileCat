using System.Formats.Tar;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;

namespace FileCat.Core.Tests;

/// <summary>The shared DOS input field cannot change the output of an existing writer.</summary>
public sealed class ArchiveInputAttributesRegressionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static readonly ArchiveTimestamp Modified = new(1_700_000_000, 0);
    private static readonly byte[][] Payloads = [[1, 2, 3, 4, 5], [.. Enumerable.Range(0, 113).Select(i => (byte)(i * 31))], []];

    public static TheoryData<string> Formats() => new()
    {
        "zip-store", "zip-deflate", "tar", "tar-gzip", "tar-bzip2", "tar-zstd", "7z-copy", "7z-lzma2",
        "rar5-store", "rar5-normal", "gzip", "bzip2", "zstd",
    };

    [Theory, MemberData(nameof(Formats))]
    public void Each_engine_of_the_ten_formats_ignores_DosAttributes(string format)
    {
        var baseline = Rebuild(format, null);
        var attributed = Rebuild(format, 0x27);
        Assert.Equal(baseline.Bytes, attributed.Bytes);
        Assert.Equal(baseline.Manifest.Digest, attributed.Manifest.Digest);
        Assert.Equal(baseline.Manifest.ContentDigest, attributed.Manifest.ContentDigest);
        Assert.Equal(baseline.Manifest.MetadataDigest, attributed.Manifest.MetadataDigest);
        Assert.Equal(baseline.Receipt, attributed.Receipt);
        Assert.Equal(baseline.ReceiptBytes, attributed.ReceiptBytes);
    }

    [Fact]
    public void The_five_planners_give_the_same_plan_with_and_without_them()
    {
        foreach (string format in new[] { "zip-store", "tar", "7z-copy", "rar5-store", "gzip" })
        {
            var ordinary = Plan(format, null);
            var attributed = Plan(format, 0x27);
            Assert.Equal(ordinary.Expected.Digest, attributed.Expected.Digest);
            Assert.Equal(ArchiveTransformWire.OutputBound(ordinary, Ct), ArchiveTransformWire.OutputBound(attributed, Ct));
        }
    }

    [Theory]
    [InlineData("zip-store", "836FEBF996F103AB2694FC822278FA9D947B2C77D51CF01483FC47E81422C221")]
    [InlineData("tar", "756AA4D2AA223B68D3A7CA5468B0AA263A91EEA31B9C4EC9B81B73B35DE83D78")]
    [InlineData("7z-copy", "A8D6EB54C3C731715FD99F3BC696FA5958FF976BB8D21BF3E223DE82595B5115")]
    [InlineData("rar5-store", "9E87788F1ACF27FEA159104D2DE11716BE9C8842898E23BCEF87B22BDB54AF09")]
    public void Deterministic_outputs_equal_the_bytes_of_the_baseline(string format, string expectedSha256)
    {
        Assert.Equal(expectedSha256, Hash(format == "tar" ? UstarRewrite() : Rebuild(format, null).Bytes));
    }

    private static byte[] UstarRewrite()
    {
        using var original = new MemoryStream();
        using (var writer = new TarWriter(original, TarEntryFormat.Ustar, leaveOpen: true))
        {
            var entry = new UstarTarEntry(TarEntryType.RegularFile, "source.bin")
            {
                DataStream = new MemoryStream([9, 8, 7], writable: false),
                ModificationTime = DateTimeOffset.FromUnixTimeSeconds(Modified.Seconds),
                Mode = (UnixFileMode)0x1a4,
            };
            writer.WriteEntry(entry);
        }
        var inputs = Payloads.Select((payload, index) => new TarInputDescriptor(index + 1, payload.Length,
            Hash(payload), Modified)).ToDictionary(input => input.Id);
        var additions = inputs.Keys.Select(id => new TarWriteAddition($"item-{id}.bin", ArchiveMemberType.File, id)).ToArray();
        using var stage = new MemoryStream();
        TarRewriteEngine.Rebuild(original, Hash(original.ToArray()), stage, [], additions, inputs,
            id => new MemoryStream(Payloads[id - 1], writable: false), Ct);
        return stage.ToArray();
    }

    [Fact]
    public void A_request_prepared_from_a_capture_carries_the_captured_value_to_the_worker()
    {
        var original = new ArchiveFileObservation(new("identity", 1, Hash([1])), "parent", "input", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.LinuxOriginUrl), Modified, 0x1a4);
        var captured = original with { DosAttributes = 0x27 };
        Assert.True(original.Matches(captured));
        Assert.Equal(0x27, captured.Input(13).DosAttributes);
        var plan = ArchiveTarTransformPlan.Create(null, [captured.Input(13)], [],
            [new("a.txt", ArchiveMemberType.File, 13), new("b.txt", ArchiveMemberType.File, 13)], Ct);
        var prepared = ArchiveTransformWire.Prepare(plan, Ct);
        Assert.Equal(new[] { 13, 13 }, prepared.CapturedInputIds.Values);
        Assert.All(prepared.Request.Inputs.Values, input => Assert.Equal(0x27, input.DosAttributes));
        using var bytes = new MemoryStream();
        var nonce = Guid.NewGuid();
        var protocol = new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes);
        ArchiveTransformWire.WriteRequest(new(protocol, bytes, writing: true), prepared.Request, Ct);
        bytes.Position = 0;
        var received = ArchiveTransformWire.ReadRequest(new(new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes), bytes, writing: false), Ct);
        Assert.All(received.Inputs.Values, input => Assert.Equal(0x27, input.DosAttributes));
    }

    private static ArchiveContainerTransformPlan Plan(string format, int? attributes)
    {
        bool standalone = format is "gzip" or "bzip2" or "zstd";
        var inputs = Payloads.Take(standalone ? 1 : 3).Select((payload, index) =>
            new ArchiveTransformInput(index + 1, payload.Length, Hash(payload), Modified,
                localOffsetMinutes: 0, dosAttributes: attributes)).ToArray();
        var additions = inputs.Select(input => new ArchiveTransformAddition(standalone ? ArchiveStandalone.MemberName : $"item-{input.Id}.bin",
            ArchiveMemberType.File, input.Id)).ToArray();
        ArchiveWriteProfile profile = Profile(format);
        return format switch
        {
            "zip-store" or "zip-deflate" => ArchiveZipTransformPlan.Create(profile, null, inputs, [], additions, Ct),
            "tar" or "tar-gzip" or "tar-bzip2" or "tar-zstd" => ArchiveTarTransformPlan.Create(profile, null, inputs, [], additions, Ct),
            "7z-copy" or "7z-lzma2" => ArchiveSevenZipTransformPlan.Create(profile, null, inputs, [], additions, Ct),
            "rar5-store" or "rar5-normal" => ArchiveRar5TransformPlan.Create(profile, null, inputs, [], additions, Ct),
            _ => ArchiveStandaloneTransformPlan.Create(profile, null, inputs, [], additions, Ct),
        };
    }

    private static ArchiveWriteProfile Profile(string format) => format switch
    {
        "zip-store" => new(ArchiveWriteFormat.Zip, compressionLevel: 3),
        "zip-deflate" => new(ArchiveWriteFormat.Zip),
        "tar" => new(ArchiveWriteFormat.Tar),
        "tar-gzip" => new(ArchiveWriteFormat.TarGzip),
        "tar-bzip2" => new(ArchiveWriteFormat.TarBzip2),
        "tar-zstd" => new(ArchiveWriteFormat.TarZstd),
        "7z-copy" => ArchiveWriteProfile.ForSevenZip(new(ArchiveSevenZipCodec.Copy), 0, 8 << 20),
        "7z-lzma2" => ArchiveWriteProfile.ForSevenZip(new(ArchiveSevenZipCodec.Lzma2), 1, 1 << 20),
        "rar5-store" => ArchiveWriteProfile.ForRar5(ArchiveRar5Compression.Store),
        "rar5-normal" => ArchiveWriteProfile.ForRar5(),
        "gzip" => new(ArchiveWriteFormat.Gzip),
        "bzip2" => new(ArchiveWriteFormat.Bzip2),
        _ => new(ArchiveWriteFormat.Zstd),
    };

    private static (byte[] Bytes, ArchiveWriteManifest Manifest, ArchiveTransformReceipt Receipt, byte[] ReceiptBytes) Rebuild(string format, int? attributes)
    {
        var plan = Plan(format, attributes);
        var inputs = plan.Inputs.Values.OrderBy(input => input.Id).ToArray();
        var tarInputs = inputs.ToDictionary(input => input.Id, input =>
            new TarInputDescriptor(input.Id, input.Length, input.Sha256, input.ModifiedTimestamp, input.Mode));
        var tarAdditions = plan.Additions.Select(addition =>
            new TarWriteAddition(addition.Name, addition.Type, addition.InputId, addition.DirectoryMetadata)).ToArray();
        Stream Open(int id) => new MemoryStream(Payloads[id - 1], writable: false);
        using var stage = new MemoryStream();
        ArchiveWriteManifest manifest;
        switch (format)
        {
            case "zip-store": case "zip-deflate":
                manifest = ZipRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], plan.Additions, inputs, Open, Ct);
                break;
            case "tar":
                var tar = TarRewriteEngine.Rebuild(null, null, stage, [], tarAdditions, tarInputs, Open, Ct);
                manifest = ArchiveAssessmentWorker.Manifest(plan.Expected.Profile, tar.Format, tar.Members, Ct);
                break;
            case "tar-gzip":
                var gz = GzipTarRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], tarAdditions, tarInputs, Open, Ct);
                manifest = ArchiveAssessmentWorker.Manifest(plan.Expected.Profile, gz.Tar.Format, gz.Tar.Members, Ct,
                    gz.OperatingSystem, gz.ExtraFlags);
                break;
            case "tar-bzip2":
                var bz = Bzip2TarRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], tarAdditions, tarInputs, Open, Ct);
                manifest = ArchiveAssessmentWorker.Manifest(plan.Expected.Profile, bz.Tar.Format, bz.Tar.Members, Ct,
                    bzip2BlockSize: bz.BlockSize);
                break;
            case "tar-zstd":
                var zst = ZstdTarRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], tarAdditions, tarInputs, Open, Ct);
                manifest = ArchiveAssessmentWorker.Manifest(plan.Expected.Profile, zst.Format, zst.Members, Ct);
                break;
            case "7z-copy": case "7z-lzma2":
                manifest = SevenZipRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], plan.Additions, inputs, Open, Ct).Manifest;
                break;
            case "rar5-store": case "rar5-normal":
                manifest = Rar5RewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], plan.Additions, inputs, Open, Ct).Manifest;
                break;
            default:
                manifest = StandaloneRewriteEngine.Rebuild(null, null, plan.Expected.Profile, stage, [], plan.Additions, inputs, Open, Ct);
                break;
        }
        var receipt = new ArchiveTransformReceipt(stage.Length, manifest.Digest, manifest.ContentDigest, manifest.MetadataDigest);
        return (stage.ToArray(), manifest, receipt, ArchiveTransformWire.Receipt(receipt));
    }
}
