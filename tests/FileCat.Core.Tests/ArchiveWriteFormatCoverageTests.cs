using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Tests;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;

namespace FileCat.Core.Tests;

[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed class ArchiveWriteFormatCoverageTests
{
    private static readonly string EmptyHash = Convert.ToHexString(SHA256.HashData([]));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_format_has_an_explicit_arm()
    {
        string[] names = ["ZIP", "TAR", "TAR", "TAR", "TAR", "7z archive", "compressed file", "compressed file",
            "compressed file", "RAR archive", CabUiText.Text("CAB-D-23")];
        int[] minima = [22, 1024, 20, 14, 9, 32, 20, 14, 9, 24, 36];
        Type[] planners = [typeof(ArchiveZipTransformPlan), typeof(ArchiveTarTransformPlan), typeof(ArchiveTarTransformPlan),
            typeof(ArchiveTarTransformPlan), typeof(ArchiveTarTransformPlan), typeof(ArchiveSevenZipTransformPlan),
            typeof(ArchiveStandaloneTransformPlan), typeof(ArchiveStandaloneTransformPlan), typeof(ArchiveStandaloneTransformPlan),
            typeof(ArchiveRar5TransformPlan), typeof(ArchiveCabTransformPlan)];
        var unsupported = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "x");
        Assert.StartsWith("This archive ", ArchiveWriteMessages.ForUser(unsupported, null, ArchiveJobPhase.ReadingArchive));

        foreach (ArchiveWriteFormat format in Enum.GetValues<ArchiveWriteFormat>().Append((ArchiveWriteFormat)999))
        {
            bool defined = Enum.IsDefined(format);
            if (defined)
                Assert.StartsWith($"This {names[(int)format]} ", ArchiveWriteMessages.ForUser(unsupported, format, ArchiveJobPhase.ReadingArchive));
            else
                Assert.Throws<ArgumentOutOfRangeException>("format", () => ArchiveWriteMessages.ForUser(unsupported, format, ArchiveJobPhase.ReadingArchive));

            InvalidRequest(() => new ArchiveWriteProfile(format, version: 2));
            if (format is ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.Cab || !defined)
                InvalidRequest(() => new ArchiveWriteProfile(format));
            else
                Assert.Equal(16, ArchiveWriteProfileEncoding.Length(new(format)));

            if (!defined)
            {
                Assert.Equal(ArchiveWriteReason.ProtocolViolation,
                    Assert.Throws<ArchiveWriteException>(() => ArchiveTransformWire.MinimumOutputLength(format)).Reason);
                continue;
            }

            Assert.Equal(minima[(int)format], ArchiveTransformWire.MinimumOutputLength(format));
            var profile = format switch
            {
                ArchiveWriteFormat.Rar5 => ArchiveWriteProfile.ForRar5(),
                ArchiveWriteFormat.SevenZip => ArchiveWriteProfile.ForSevenZip(),
                ArchiveWriteFormat.Cab => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
                _ => new ArchiveWriteProfile(format),
            };
            Assert.IsType(planners[(int)format], ArchiveCapturedInputsTests.CoverageWorkflowCreationPlan(profile));
            await VerifyRefusesInvalidFeatures(profile);
            await WorkersRefuseEmptySource(profile);
        }
    }

    [Fact]
    public void The_wire_numbers_are_fixed_and_Cab_is_10()
    {
        string[] names = ["Zip", "Tar", "TarGzip", "TarBzip2", "TarZstd", "SevenZip", "Gzip", "Bzip2", "Zstd", "Rar5", "Cab"];
        Assert.Equal(names, Enum.GetNames<ArchiveWriteFormat>());
        Assert.Equal(Enumerable.Range(0, names.Length), Enum.GetValues<ArchiveWriteFormat>().Select(format => (int)format));
    }

    [Fact]
    public void Cab_has_no_version_1_profile()
    {
        for (int level = 0; level <= 3; level++)
            InvalidRequest(() => new ArchiveWriteProfile(ArchiveWriteFormat.Cab, compressionLevel: level));
        InvalidRequest(() => ArchiveWriteProfileEncoding.Decode([10, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 0]));
    }

    private static void InvalidRequest(Func<ArchiveWriteProfile> action) => Assert.Equal(ArchiveWriteReason.InvalidRequest,
        Assert.Throws<ArchiveWriteException>(() => action()).Reason);

    private static async Task VerifyRefusesInvalidFeatures(ArchiveWriteProfile profile)
    {
        var expected = new ArchiveWriteManifest(profile, [], []);
        var client = new ArchiveVerificationClient((_, _) => throw new InvalidOperationException("The feature check must precede launch."));
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => client.VerifyAsync(new("seal", 0, EmptyHash), expected,
            () => throw new InvalidOperationException("The feature check must precede input access."), Ct));
        Assert.DoesNotContain("has not been implemented.", error.Message, StringComparison.Ordinal);
    }

    private static async Task WorkersRefuseEmptySource(ArchiveWriteProfile profile)
    {
        var original = new ArchiveAssessmentRequest(profile, 0, EmptyHash);
        var assess = new ArchiveAssessmentClient((nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            protocolVersion: ArchiveWorkerProtocol.SecretVersion);
        var assessment = await Assert.ThrowsAsync<ArchiveWriteException>(() => assess.AssessAsync(original, EmptyStream, Ct));
        Assert.Equal(ArchiveWriteReason.InvalidArchive, assessment.Reason);

        var input = new ArchiveTransformInput(1, 0, EmptyHash, new ArchiveTimestamp(1700000000, 0));
        var request = new ArchiveTransformRequest(original, new() { [1] = input }, [],
            [new(ArchiveStandalone.IsStandalone(profile.Format) ? ArchiveStandalone.MemberName : "entry", ArchiveMemberType.File, 1)], 4096);
        var invocation = new ArchiveTransformInvocation(request, new(profile, [], []), new() { [1] = 1 });
        using var stage = new MemoryStream();
        var transform = new ArchiveTransformClient((nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            protocolVersion: ArchiveWorkerProtocol.SecretVersion);
        var refusal = await Assert.ThrowsAsync<ArchiveWriteException>(() => transform.RebuildAsync(invocation, stage, EmptyStream, _ => EmptyStream(), Ct));
        Assert.Equal(ArchiveWriteReason.InvalidArchive, refusal.Reason);
        Assert.Equal(0, stage.Length);
    }

    private static Stream EmptyStream() => new MemoryStream([], writable: false);
}

public sealed partial class ArchiveCapturedInputsTests
{
    internal static ArchiveContainerTransformPlan CoverageWorkflowCreationPlan(ArchiveWriteProfile profile)
    {
        using var captured = new ArchiveCapturedInputs();
        captured.Capture(7, new Source(7) { Bytes = [9], Modified = new(10, 100) }.Open, Ct);
        captured.Seal(Ct);
        return WorkflowCreationPlan(profile, captured);
    }
}
