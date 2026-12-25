using System.Buffers.Binary;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed partial class CabTestCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_file_is_tested_and_progress_counts_decoded_bytes()
    {
        byte[] original = CabFixtures.B1().Build();
        using var cabinet = new CabProviderFixture(original);
        var progress = new RecordingProgress();
        var report = cabinet.Archives.Test(cabinet.Path, progress, Ct);
        Assert.Equal((7, 7, 0, 0, 0), Counts(report));
        Assert.Equal(180020, progress.Values[^1]);
        Assert.Equal(progress.Values.Order(), progress.Values);
        Assert.Equal(new ArchiveTestLine(IssueSeverity.Info, null, CabTexts.TestPassed("x.cab", 7, 7)), Assert.Single(report.Lines));
        Assert.Equal(original, File.ReadAllBytes(cabinet.Path));
        Assert.False(Directory.Exists(cabinet.FileAt("spool")));
    }

    [Fact]
    public void Stored_files_use_intersecting_blocks_and_MSZIP_files_use_all_required_history()
    {
        foreach (ushort method in new ushort[] { 0, 1 })
        {
            byte[] first = CabFixtureInputs.Lines(32768), second = CabFixtureInputs.Lines(32768), last = [42, 20, 18];
            Block Encode(byte[] bytes) => method == 0 ? Block.Stored(bytes) : Block.Mszip(bytes);
            byte[] original = new CabTestBuilder().AddFolder(method, Encode(first), Encode(second).Checksum(0), Encode(last))
                .AddFile("before", 0, 0, 32768).AddFile("during", 0, 32768, 32768).AddFile("after", 0, 65536, 3)
                .AddFile("empty", 0, 65539, 0).Build();
            using var cabinet = new CabProviderFixture(original);
            var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
            Assert.Equal(method == 0 ? (4, 3, 1, 0, 0) : (4, 2, 2, 0, 0), Counts(report));
            Assert.Contains(report.Lines, line => line.Severity == IssueSeverity.Warning &&
                line.Text == CabTexts.TestWithoutChecksum("x.cab", report.DecodedOnly));
        }
    }

    [Fact]
    public void A_failed_block_preserves_prior_successes_and_reports_unowned_damage()
    {
        using var cabinet = new CabProviderFixture(new CabTestBuilder()
            .AddFolder(0, Block.Stored(CabFixtureInputs.Lines(32768)), Block.Stored(CabFixtureInputs.Lines(32768)).Checksum(1),
                Block.Stored([1, 2, 3]))
            .AddFile("before", 0, 100, 7).AddFile("after", 0, 65536, 3).Build());
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((2, 1, 0, 1, 0), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Contains(report.Lines, line => line.Member == "after" && line.Severity == IssueSeverity.Error);
        Assert.Contains(report.Lines, line => line.Text.ToString().Contains("data that belongs to no file", StringComparison.Ordinal));
    }

    [Fact]
    public void A_cut_table_tests_the_earlier_members_and_a_true_empty_has_its_own_note()
    {
        using var cabinet = new CabProviderFixture(CabFixtures.TableCut());
        var cut = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((2, 2, 0, 0, 0), Counts(cut));
        Assert.True(cut.ArchiveError);
        Assert.Contains(cut.Lines, line => line.Text.ToString().StartsWith("The file list of", StringComparison.Ordinal));
        string empty = cabinet.FileAt("empty.cab");
        File.WriteAllBytes(empty, new CabTestBuilder().Build());
        var report = cabinet.Archives.Test(empty, null, Ct);
        Assert.Equal((0, 0, 0, 0, 0), Counts(report));
        Assert.False(report.ArchiveError);
        Assert.Equal(CabTexts.TestEmpty("empty.cab"), Assert.Single(report.Lines).Text);
    }

    [Fact]
    public void An_incomplete_set_counts_a_lost_continuation_as_not_checked_and_reports_it_once()
    {
        var parts = CabSetTests.SplitSet();
        using var cabinet = new CabProviderFixture(parts[0], "part1.cab");
        File.WriteAllBytes(cabinet.FileAt("part3.cab"), parts[2]);
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((2, 1, 0, 0, 1), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Equal(CabTexts.TestIncomplete("part1.cab", LocalizedText.Rendered("“part2.cab” was not found"), 1).ToString(),
            Assert.Single(report.Lines, line => line.Severity == IssueSeverity.Error).Text.ToString());
        Assert.All(report.Lines, line => Assert.Null(line.Member));
    }

    [Fact]
    public void An_oversized_fragmented_block_is_counted_once_after_reassembly()
    {
        var block = Assert.Single(Assert.Single(CabTestParser.Parse(CabFixtures.Oversized(1)).Folders).Blocks);
        Assert.Equal(32785, block.Packed);
        var parts = CabFixtures.SetOversizedMszip("oversized-fragments");
        Assert.All(parts, part => Assert.True(Assert.Single(CabTestParser.Parse(part).Folders).Blocks[0].Packed
            < CabFormat.FdiBlockLimit(1)));
        using var cabinet = new CabProviderFixture(parts[0], "oversized-fragments.1.cab");
        File.WriteAllBytes(cabinet.FileAt("oversized-fragments.2.cab"), parts[1]);
        File.WriteAllBytes(cabinet.FileAt("oversized-fragments.3.cab"), parts[2]);
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((1, 1, 0, 0, 0), Counts(report));
        Assert.Contains(report.Lines, line => line.Text == CabTexts.TestOversize("oversized-fragments.1.cab", 1));
    }

    [Theory]
    [InlineData("Stored")]
    [InlineData("Mszip")]
    [InlineData("Lzx")]
    public void A_middle_fragment_without_a_checksum_is_decoded_only(string method)
    {
        byte[][] parts = Enumerable.Range(1, 5)
            .Select(index => File.ReadAllBytes(CabFixtures.Committed(Path.Combine("CabFragments", method, $"p{index}.cab"))))
            .ToArray();
        int at = CabTestParser.Parse(parts[1]).Folders[0].Blocks[0].Start;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(parts[1].AsSpan(at), 0);
        using var cabinet = new CabProviderFixture(parts[0], "p1.cab");
        for (int index = 1; index < parts.Length; index++)
            File.WriteAllBytes(cabinet.FileAt($"p{index + 1}.cab"), parts[index]);
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((1, 0, 1, 0, 0), Counts(report));
        Assert.Equal(CabTexts.TestWithoutChecksum("p1.cab", 1),
            Assert.Single(report.Lines, line => line.Severity == IssueSeverity.Warning).Text);
    }

    [Fact]
    public void The_first_two_hundred_member_details_are_retained_and_every_member_is_counted()
    {
        var builder = new CabTestBuilder();
        for (ushort i = 0; i < 250; i++)
        {
            // Even folders are stored with a wrong checksum (damaged); odd folders use unknown method 4 with sound records,
            // which Test walks without finding damage (not checked).
            ushort method = i % 2 == 0 ? (ushort)0 : (ushort)4;
            builder.AddFolder(method, method == 0 ? Block.Stored([0x51, 0xab]).Checksum(1) : Block.Stored([0x51, 0xab]))
                .AddFile(i == 0 ? "../raw.txt" : $"file-{i:000}.bin", i, 0, 2);
        }
        using var cabinet = new CabProviderFixture(builder.Build());
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((250, 0, 0, 125, 125), Counts(report));
        Assert.False(report.ArchiveError);
        Assert.Equal(202, report.Lines.Count);
        Assert.Equal(100, report.Lines.Count(line => line.Severity == IssueSeverity.Error));
        Assert.Equal(100, report.Lines.Count(line => line.Severity == IssueSeverity.Warning));
        Assert.Equal("../raw.txt", report.Lines[0].Member);
        Assert.Equal("file-199.bin", report.Lines[^3].Member);
        Assert.Equal(CabTexts.TestRefusal(CabTexts.UnknownMethod), report.Lines[^2].Text);
        Assert.Equal(CabTexts.TestOmitted(50), report.Lines[^1].Text);
    }

    [Fact]
    public void Unowned_folder_damage_is_bounded_and_does_not_report_an_empty_cabinet()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < 250; i++) builder.AddFolder(0, Block.Stored([0x51, 0xab]).Checksum(1));
        using var cabinet = new CabProviderFixture(builder.Build());
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((0, 0, 0, 0, 0), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Equal(202, report.Lines.Count);
        Assert.All(report.Lines.Take(200), line =>
        {
            Assert.Equal(IssueSeverity.Error, line.Severity);
            Assert.Null(line.Member);
            Assert.Contains("data that belongs to no file", line.Text);
        });
        Assert.Contains("CAB folder 200", report.Lines[199].Text);
        Assert.StartsWith("Note for changes: ", report.Lines[^2].Text);
        Assert.Equal(CabTexts.TestOmitted(50), report.Lines[^1].Text);
    }

    [Fact]
    public void A_signed_cabinet_reports_its_signature_and_Test_still_checks_only_cabinet_data()
    {
        using var cabinet = new CabProviderFixture(CabFixtures.Signed());
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.Equal(new ArchiveTestLine(IssueSeverity.Info, null, CabTexts.TestSigned("x.cab")), report.Lines[^1]);
    }

    [Fact]
    public void CanTest_follows_the_name_only_and_reads_no_file()
    {
        using var cabinet = new CabProviderFixture(CabFixtures.B0().Build(), "actual.bin");
        Assert.True(cabinet.Archives.CanTest(cabinet.FileAt("nonexistent.CAB")));
        Assert.False(cabinet.Archives.CanTest(cabinet.Path));
        Assert.False(cabinet.Archives.CanTest(cabinet.FileAt("actual.zip")));
    }

    [Fact]
    public void A_cabinet_with_trailing_data_gets_the_note_for_changes()
    {
        using var cabinet = new CabProviderFixture(CabFixtures.B0().Trailing([1, 2, 3]).Build());
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        Assert.Equal((2, 2, 0, 0, 0), Counts(report));
        Assert.Contains(report.Lines, line => line.Text == CabTexts.TestRefusal(CabTexts.TrailingData));
    }

    [Fact]
    public void Cancellation_after_a_block_ends_the_test_without_a_report()
    {
        using var cabinet = new CabProviderFixture(CabFixtures.B1().Build());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new RecordingProgress(cancellation.Cancel);
        Assert.Throws<OperationCanceledException>(() => cabinet.Archives.Test(cabinet.Path, progress, cancellation.Token));
        Assert.Equal(32768L, Assert.Single(progress.Values));
    }

    [Fact]
    public void CAB_folders_without_data_are_tested_without_a_decoder_each()
    {
        // 2,000 LZX window-21 CAB folders without data records; each decoder would allocate a 2 MiB window.
        var builder = new CabTestBuilder();
        for (int i = 0; i < 2000; i++) builder.AddFolder(0x1503);
        builder.AddFile("empty.txt", 1999, 0, 0);
        using var cabinet = new CabProviderFixture(builder.Build());
        long before = GC.GetAllocatedBytesForCurrentThread();
        var report = cabinet.Archives.Test(cabinet.Path, null, Ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal((1, 1, 0, 0, 0), Counts(report));
        Assert.True(allocated < 256L << 20,
            FormattableString.Invariant($"Test allocated {allocated:N0} bytes for 2,000 CAB folders without data."));
    }

    [Fact]
    public void A_set_member_whose_file_table_is_damaged_reports_its_continuation_entries_as_damage()
    {
        // CABR-Q3 (plan §5.2.8, FORMAT.md A.8): the first cabinet of SplitSet with a file count one above its entries. Its
        // file table is damaged, so it resolves no set: no set reason, no CAB-T-07, and its continuation entry is damage
        // of the cabinet itself (CAB-T-03 with CAB-E-SET) beside the table's CAB-T-04.
        byte[] part = CabSetTests.SplitSet()[0];
        BinaryPrimitives.WriteUInt16LittleEndian(part.AsSpan(28), (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(part.AsSpan(28)) + 1));
        var report = CabTester.Run("part1.cab", new CabMemoryFiles(part), null, Ct);
        Assert.Equal((2, 1, 0, 1, 0), Counts(report));
        Assert.True(report.ArchiveError);
        Assert.Contains(report.Lines, line => line.Member == "joined" && line.Severity == IssueSeverity.Error &&
            line.Text == CabTestReportText.Failed("joined", CabUiText.Text("CAB-E-SET")));
        Assert.Contains(report.Lines, line => line.Member is null && line.Text.ToString().StartsWith("The file list of ", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Lines, line => line.Text.ToString().Contains("is not complete", StringComparison.Ordinal));
    }

    [Fact]
    public void Many_small_CAB_folders_share_one_decoder_state()
    {
        // CABR-Q4: 2,000 LZX CAB folders with a 2 MiB window, then 2,000 MSZIP CAB folders, each with one small file.
        // Test and reading every file reuse one decoder state, so the reading thread allocates what the data and its
        // blocks need, not a window, decode tables and buffers for each CAB folder (about 2.4 MB for LZX, 0.3 MB for
        // MSZIP before).
        foreach (var (method, limit) in new (ushort, long)[] { (0x1503, 32L << 20), (1, 32L << 20) })
        {
            var builder = new CabTestBuilder();
            for (ushort i = 0; i < 2000; i++)
            {
                byte[] data = CabFixtureInputs.Lines(40, i);
                builder.AddFolder(method, method == 1 ? Block.Mszip(data) : Block.LzxRaw(data)).AddFile($"f{i:D4}.txt", i, 0, (uint)data.Length);
            }
            var files = new CabMemoryFiles(builder.Build());
            long before = GC.GetAllocatedBytesForCurrentThread();
            var report = CabTester.Run("x.cab", files, null, Ct);
            long tested = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal((2000, 2000, 0, 0, 0), Counts(report));
            Assert.True(tested < limit, FormattableString.Invariant($"Test allocated {tested:N0} bytes for 2,000 CAB folders of method {method:X4}."));

            before = GC.GetAllocatedBytesForCurrentThread();
            using (var reader = CabReader.Open("x.cab", files, Ct))
            {
                var members = reader.List(_ => { }, Ct).ToArray();
                Assert.Equal(2000, members.Length);
                for (int i = 0; i < members.Length; i++)
                {
                    using var content = reader.Open(i, Ct);
                    content.CopyTo(Stream.Null);
                }
            }
            long read = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
                $"Method {method:X4}: Test allocated {tested:N0} bytes, reading {read:N0} bytes for 2,000 CAB folders."));
            Assert.True(read < limit, FormattableString.Invariant($"Reading allocated {read:N0} bytes for 2,000 CAB folders of method {method:X4}."));
        }
    }

    private static (int, int, int, int, int) Counts(ArchiveTestReport report) =>
        (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked);

    private sealed class RecordingProgress(Action? onReport = null) : IProgress<long>
    {
        internal List<long> Values { get; } = [];
        public void Report(long value)
        {
            Values.Add(value);
            onReport?.Invoke();
        }
    }
}

public sealed partial class ProviderArchiveTestExecutorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_later_cabinet_is_covered_only_by_a_completed_direct_test_of_its_set(bool laterFirst)
    {
        var parts = CabSetTests.SplitSet();
        using var fixture = new CabProviderFixture(parts[0], "part1.cab");
        string part2 = fixture.FileAt("part2.cab"), part3 = fixture.FileAt("part3.cab");
        File.WriteAllBytes(part2, parts[1]);
        File.WriteAllBytes(part3, parts[2]);
        var first = ItemRef.ForFileSystemPath(fixture.Path, EntryKind.File);
        var later = ItemRef.ForFileSystemPath(part3, EntryKind.File);
        var jobs = new JobManager(fixture.Files, fixture.Providers, fixture.FileAt("journal"));
        var covered = await Finish(jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveTest, Sources = laterFirst ? [later, first] : [first, later],
        }));
        Assert.Equal(JobState.Completed, covered.State);
        Assert.Equal("2 files passed", covered.Summary);
        Assert.Equal(new[] { 0, 1 }, covered.CompletedRootIndices);
        Assert.Contains(covered.Issues, issue => issue.Severity == IssueSeverity.Info &&
            issue.Message == ArchiveTestTexts.CoveredHere("part3.cab", "part1.cab"));
        var unconfirmed = await Finish(jobs.Submit(new JobRequest { Kind = JobKind.ArchiveTest, Sources = [later] }));
        Assert.Equal(JobState.CompletedWithIssues, unconfirmed.State);
        Assert.Equal(new[] { 0 }, unconfirmed.FailedRootIndices);
        Assert.Equal(ArchiveTestTexts.CoveredElsewhere("part3.cab", "part1.cab"), Assert.Single(unconfirmed.Issues).Message);
    }

    [Fact]
    public async Task A_named_provider_preserves_dispatch_and_a_late_source_error_controls_the_result()
    {
        using var directory = new TempDir();
        var provider = new TestProvider();
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(new PortableFileOperations(), providers, directory.Dir("journal"));
        var result = await Finish(jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveTest, ArchiveTestProviderScheme = provider.Scheme,
            Sources = [ItemRef.ForFileSystemPath(directory.File("empty.bin"), EntryKind.File),
                       ItemRef.ForFileSystemPath(Path.Combine(directory.Path, "missing.bin"), EntryKind.File)],
        }));
        Assert.Equal(JobState.Failed, result.State);
        Assert.Equal("1 archive could not be fully tested", result.Summary);
        Assert.Equal(1, result.IssueTotals.Error);
        Assert.Equal(10000, result.Issues.Count);
        Assert.Equal(new[] { 0 }, result.CompletedRootIndices);
        Assert.Equal(new[] { 1 }, result.FailedRootIndices);
    }

    [Fact]
    public async Task An_operating_system_message_in_a_source_error_is_escaped_and_capped()
    {
        using var directory = new TempDir();
        string hostile = "Could not find file '" + directory.Path + "‮gnp.cab\n" + new string('x', 400) + "'.";
        var provider = new TestProvider((_, _) => throw new FileNotFoundException(hostile));
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(new PortableFileOperations(), providers, directory.Dir("journal"));
        var result = await Finish(jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveTest, ArchiveTestProviderScheme = provider.Scheme,
            Sources = [ItemRef.ForFileSystemPath(directory.File("gone.cab"), EntryKind.File)],
        }));
        string message = Assert.Single(result.Issues).Message;
        string detail = LocalizedText.Foreign(hostile).ToString();
        Assert.Equal($"“gone.cab”: The item was not found. System message: “{detail}” (FileNotFoundException).", message);
        Assert.Equal(256, detail.Length);
        Assert.EndsWith("…", detail, StringComparison.Ordinal);
        Assert.DoesNotContain('‮', message);
        Assert.DoesNotContain('\n', message);
    }

    [Fact]
    public async Task Matching_paths_with_changed_volume_evidence_do_not_establish_coverage()
    {
        using var directory = new TempDir();
        string first = directory.File("first.cab"), later = directory.File("later.cab");
        ArchiveTestVolume[] volumes = [new(first, "first identity", "first token"), new(later, "later identity", "later token")];
        var provider = new TestProvider((path, _) => path == first
            ? new(1, 1, 0, 0, 0, null, []) { Volumes = volumes }
            : new(0, 0, 0, 0, 0, first, []) { Volumes = [volumes[0], volumes[1] with { ChangeToken = "changed" }] });
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(new PortableFileOperations(), providers, directory.Dir("journal"));
        var result = await Finish(jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveTest, ArchiveTestProviderScheme = provider.Scheme,
            Sources = [ItemRef.ForFileSystemPath(first, EntryKind.File), ItemRef.ForFileSystemPath(later, EntryKind.File)],
        }));
        Assert.Equal(JobState.CompletedWithIssues, result.State);
        Assert.Equal(new[] { 0 }, result.CompletedRootIndices);
        Assert.Equal(new[] { 1 }, result.FailedRootIndices);
        Assert.Equal("1 file passed", result.Summary);
        Assert.Equal(ArchiveTestTexts.CoveredElsewhere("later.cab", "first.cab"), Assert.Single(result.Issues).Message);
    }

    private static async Task<Job> Finish(Job job)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);
        return job;
    }

    private sealed class TestProvider(Func<string, CancellationToken, ArchiveTestReport>? test = null) : ResourceProvider, IArchiveTester
    {
        public override string Scheme => "owned-test-provider";
        public override string GetDisplayPath(Location location) => location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location parent, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.None;
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.CompletedTask;
        public bool CanTest(string path) => throw new InvalidOperationException("The explicit tester must be used without testing the suffix.");
        public ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct)
        {
            if (test is not null) return test(path, ct);
            if (Path.GetFileName(path) == "missing.bin") throw new FileNotFoundException("Owned missing source.");
            return new(0, 0, 0, 0, 0, null, Enumerable.Repeat(new ArchiveTestLine(IssueSeverity.Info, null, LocalizedText.Rendered("Owned information.")), 10000).ToArray());
        }
    }
}
