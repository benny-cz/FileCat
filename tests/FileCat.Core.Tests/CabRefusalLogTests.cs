using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Tests;
using static FileCat.Tests.ProcessAuthorityScopes;

namespace FileCat.Core.Tests;

/// <summary>The log destination is process-wide; these checks share the isolated diagnostics collection.</summary>
[Collection(nameof(RootDiagnosticsCollection))]
public sealed class CabRefusalLogTests : IDisposable
{
    private readonly TempDir directory = new();

    public void Dispose()
    {
        using (ElevatedOrRoot(assumed: true)) AppLog.Initialize(directory.Path);
        directory.Dispose();
    }

    [Fact]
    public void A_refusal_logs_one_rule_and_table_place_without_a_path_or_member_name()
    {
        using (Ordinary()) AppLog.Initialize(directory.Path);
        byte[] normal = CabFixtures.B0().Build();
        (byte[] Bytes, ArchiveWriteReason Reason, string Expected)[] cases =
        [
            (CabFixtures.B0().AddFile("private-member-name", 0, 40005, 0, 0x0120).Build(),
                ArchiveWriteReason.UnsupportedFeature, "CAB refusal: UnknownAttributes at file 2"),
            (CabFixtures.B0().Field("typeCompress[0]", 4).Build(),
                ArchiveWriteReason.UnsupportedFeature, "CAB refusal: UnknownCompressionMethod at folder 0"),
            (CabFixtures.B0().Trailing([1]).Build(),
                ArchiveWriteReason.UnsupportedFeature, "CAB refusal: TrailingData at header"),
            (normal, ArchiveWriteReason.UnsupportedFeature, "CAB refusal: UnusedBlockBytes at data"),
            (normal, ArchiveWriteReason.InvalidArchive, "CAB refusal: InvalidArchive at data"),
        ];
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        foreach (var item in cases)
        {
            var error = new ArchiveWriteException(item.Reason, "Worker refused.");
            ArchiveWriteMessages.ExplainCabRefusal(error, profile,
                () => new MemoryStream(item.Bytes, false), TestContext.Current.CancellationToken);
            Assert.NotNull(ArchiveWriteMessages.Attached(error));
        }
        string[] lines = File.ReadAllLines(AppLog.CurrentLogFile);
        Assert.Equal(cases.Length, lines.Length);
        for (int i = 0; i < cases.Length; i++) Assert.Contains(cases[i].Expected, lines[i], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Contains("private-member-name", StringComparison.Ordinal) ||
            line.Contains(directory.Path, StringComparison.Ordinal));
    }

    [Fact]
    public void A_skipped_or_failed_explanation_reads_nothing_and_logs_nothing()
    {
        using (Ordinary()) AppLog.Initialize(directory.Path);
        void Skipped(ArchiveWriteProfile profile, ArchiveWriteReason reason, bool attached)
        {
            var error = new ArchiveWriteException(reason, "Worker refused.");
            if (attached) ArchiveWriteMessages.Word(error, LocalizedText.Rendered("Already worded"));
            ArchiveWriteMessages.ExplainCabRefusal(error, profile,
                () => throw new InvalidOperationException("The source should not be opened."), TestContext.Current.CancellationToken);
        }

        Skipped(new ArchiveWriteProfile(ArchiveWriteFormat.Zip), ArchiveWriteReason.UnsupportedFeature, false);
        Skipped(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), ArchiveWriteReason.BudgetExceeded, false);
        Skipped(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), ArchiveWriteReason.UnsupportedFeature, true);
        foreach (Func<Stream> open in new Func<Stream>[]
                 { () => throw new IOException("Read failed."), () => throw new UnauthorizedAccessException("Read denied.") })
        {
            var error = new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, "Worker refused.");
            ArchiveWriteMessages.ExplainCabRefusal(error, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
                open, TestContext.Current.CancellationToken);
            Assert.Null(ArchiveWriteMessages.Attached(error));
        }
        Assert.False(File.Exists(AppLog.CurrentLogFile));
    }

    [Fact]
    public void A_directory_only_operation_attaches_its_text_and_logs_its_ID_once()
    {
        using (Ordinary()) AppLog.Initialize(directory.Path);
        using var captured = new ArchiveCapturedInputs();
        captured.Seal(TestContext.Current.CancellationToken);
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveWorkflowReview.Prepare(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null, captured, [], [],
            [new ArchiveTransformAddition("empty/", ArchiveMemberType.Directory)], 0,
            TestContext.Current.CancellationToken));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal(CabTexts.OnlyFolders, ArchiveWriteMessages.Attached(error));
        Assert.Equal("CAB-OP-09", error.Data[CabTexts.RefusalIdKey]);
        string line = Assert.Single(File.ReadAllLines(AppLog.CurrentLogFile));
        Assert.Contains("CAB operation refused: CAB-OP-09", line, StringComparison.Ordinal);
        Assert.DoesNotContain("empty", line, StringComparison.Ordinal);
    }
}
