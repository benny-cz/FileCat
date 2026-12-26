using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;
using T = FileCat.Core.Tests.CabTestReportText;

namespace FileCat.Core.Tests;

/// <summary>TESTS.md §4.4: the executor of every provider's Test, with in-memory testers and with the archive provider.</summary>
public sealed partial class ProviderArchiveTestExecutorTests
{
    [Fact]
    public async Task Each_report_becomes_totals_items_lines_and_a_root_outcome()
    {
        using var directory = new TempDir();
        // In-memory reports with four disjoint member counts and their own lines.
        (string Name, ArchiveTestReport Report)[] sources =
        [
            ("mixed.cab", new(10, 4, 3, 2, 1, null, [Line(IssueSeverity.Info, null, "Mixed: passed."),
                Line(IssueSeverity.Warning, null, "Mixed: decoded only."), Line(IssueSeverity.Error, "bad.bin", "Mixed: damaged."),
                Line(IssueSeverity.Warning, "odd.bin", "Mixed: not checked.")])),
            ("checked.cab", new(5, 5, 0, 0, 0, null, [Line(IssueSeverity.Info, null, "Checked: passed.")])),
            ("decoded.cab", new(2, 0, 2, 0, 0, null, [Line(IssueSeverity.Warning, null, "Decoded: without a checksum.")])),
            ("damaged.cab", new(1, 0, 0, 1, 0, null, [Line(IssueSeverity.Error, "one.bin", "Damaged: one.bin.")])),
            ("unread.cab", new(1, 0, 0, 0, 1, null, [Line(IssueSeverity.Warning, "one.bin", "Unread: one.bin.")])),
            // A structural error adds no member.
            ("structural.cab", new(3, 3, 0, 0, 0, null, [Line(IssueSeverity.Info, null, "Structural: passed."),
                Line(IssueSeverity.Error, null, "Structural: data of no file is damaged.")], ArchiveError: true)),
        ];
        var provider = new TestProvider((path, _) => sources.Single(source => source.Name == Path.GetFileName(path)).Report);
        var job = await Run(directory, provider, sources.Select(source => source.Name));
        // Totals and item events: done for checked, failed for damaged, skipped for decoded only and not checked.
        Assert.Equal((22L, 12L, 3L, 7L), (job.ItemsTotal, job.ItemsDone, job.ItemsFailed, job.ItemsSkipped));
        // The lines in the order of the sources and of each report, with the source's path and the member.
        Assert.Equal(sources.SelectMany(source => source.Report.Shown().Select(line => (Path.Combine(directory.Path, source.Name), line))),
            job.Issues.Select(issue => (issue.Path, CabTestJobs.Line(issue))));
        // A damaged or unread member or an archive error fails its root; decoded-only members do not.
        Assert.Equal(new[] { 1, 2 }, job.CompletedRootIndices);
        Assert.Equal(new[] { 0, 3, 4, 5 }, job.FailedRootIndices);
        Assert.Equal(T.Summary(12, 5, 3, 2, archives: 1), job.Summary);
        Assert.Equal(JobState.CompletedWithIssues, job.State);

        // No member at all: a complete empty cabinet, zero visible entries after a truncated table, and zero known
        // unavailable files in an incomplete set. Only the complete empty cabinet earns CAB-T-08.
        using var cabinets = new CabProviderFixture(new CabTestBuilder().Build(), "empty.cab");
        string cut = cabinets.FileAt("cut.cab"), first = cabinets.FileAt("first.cab");
        File.WriteAllBytes(cut, new CabTestBuilder().AddFolder(0, Block.Stored([1, 2, 3])).Field("cFiles", 1).Build());
        File.WriteAllBytes(first, new CabTestBuilder().Set(42, 0, null, "", "second.cab", "Disk2").Build());
        var zero = await CabTestJobs.Run(cabinets, cabinets.Path, cut, first);
        ArchiveTestLine[] lines =
        [
            Line(IssueSeverity.Info, null, T.Empty("empty.cab")),
            Line(IssueSeverity.Error, null, T.TableDamage("cut.cab", T.Prose("an entry lies outside the file"))),
            Line(IssueSeverity.Info, null, T.Note(T.DamageNote)),
            Line(IssueSeverity.Error, null, T.Incomplete("first.cab", T.NotFound("second.cab"), 0)),
        ];
        Assert.Equal(lines.Select(CabTestJobs.Shown), zero.Issues.Select(CabTestJobs.Line));
        Assert.Equal((0L, 0L, 0L, 0L), (zero.ItemsTotal, zero.ItemsDone, zero.ItemsFailed, zero.ItemsSkipped));
        Assert.Equal(new[] { 0 }, zero.CompletedRootIndices);
        Assert.Equal(new[] { 1, 2 }, zero.FailedRootIndices);
        Assert.Equal(T.Summary(0, 0, 0, 0, archives: 2), zero.Summary);
        Assert.Equal(JobState.Failed, zero.State);
    }

    [Fact]
    public async Task A_source_whose_test_throws_fails_its_root_and_the_next_source_is_tested()
    {
        string[] names = ["first.cab", "middle.cab", "last.cab"];
        foreach (var (error, shown) in new (Exception, string)[]
                 {
                     (new InvalidDataException("Owned damaged header."), "The operation failed. System message: “Owned damaged header.” (InvalidDataException)."),
                     (new IOException("Owned I/O failure."), "The operation failed. System message: “Owned I/O failure.” (IOException)."),
                     (new UnauthorizedAccessException("Owned denial."), "Access was denied. System message: “Owned denial.” (UnauthorizedAccessException)."),
                 })
        {
            using var directory = new TempDir();
            var tested = new List<string>();
            var provider = new TestProvider((path, _) =>
            {
                string name = Path.GetFileName(path);
                tested.Add(name);
                return name == "middle.cab" ? throw error
                    : new ArchiveTestReport(1, 1, 0, 0, 0, null, [Line(IssueSeverity.Info, null, name + " passed.")]);
            });
            var job = await Run(directory, provider, names);
            Assert.Equal(names, tested);
            Assert.Equal(new[] { 1 }, job.FailedRootIndices);
            Assert.Equal(new[] { 0, 2 }, job.CompletedRootIndices);
            // No fictitious member for the source that failed.
            Assert.Equal((2L, 2L, 0L, 0L), (job.ItemsTotal, job.ItemsDone, job.ItemsFailed, job.ItemsSkipped));
            var failure = Assert.Single(job.Issues, issue => issue.Severity == IssueSeverity.Error);
            Assert.Equal(new(IssueSeverity.Error, null, T.Failed("middle.cab", shown)), CabTestJobs.Line(failure));
            Assert.Equal(Path.Combine(directory.Path, "middle.cab"), failure.Path);
            Assert.Equal(T.Summary(2, 0, 0, 0, archives: 1), job.Summary);
            Assert.Equal(JobState.CompletedWithIssues, job.State);
        }

        // Cancellation propagates: the job ends as canceled, and the last source is not tested.
        using (var directory = new TempDir())
        {
            Job? running = null;
            var tested = new List<string>();
            var provider = new TestProvider((path, ct) =>
            {
                string name = Path.GetFileName(path);
                tested.Add(name);
                if (name == "middle.cab")
                {
                    running!.Cancel();
                    ct.ThrowIfCancellationRequested();
                }
                return new ArchiveTestReport(1, 1, 0, 0, 0, null, [Line(IssueSeverity.Info, null, name + " passed.")]);
            });
            var job = await Run(directory, provider, names, started => running = started);
            Assert.Equal(new[] { "first.cab", "middle.cab" }, tested);
            Assert.DoesNotContain(job.Issues, issue => issue.Severity == IssueSeverity.Error);
            Assert.Equal(JobState.Canceled, job.State);
        }
    }

    [Fact]
    public async Task Final_state_counts_an_archive_error_after_the_issue_retention_limit()
    {
        foreach (bool earlierChecked in new[] { false, true })
        {
            using var directory = new TempDir();
            // 10,000 complete empty sources, each with one Info line (one checked member in the first, on the second
            // round), then a source whose open fails.
            var provider = new TestProvider((path, _) => Path.GetFileName(path) switch
            {
                "missing.cab" => throw new FileNotFoundException("Owned missing source."),
                "empty-00000.cab" when earlierChecked => new ArchiveTestReport(1, 1, 0, 0, 0, null, [Line(IssueSeverity.Info, null, "Passed.")]),
                _ => new ArchiveTestReport(0, 0, 0, 0, 0, null, [Line(IssueSeverity.Info, null, "Contains no files.")]),
            });
            string[] names = [.. Enumerable.Range(0, 10000).Select(i => $"empty-{i:D5}.cab"), "missing.cab"];
            var job = await Run(directory, provider, names);
            Assert.Equal(10000, job.Issues.Count);
            Assert.All(job.Issues, issue => Assert.Equal(IssueSeverity.Info, issue.Severity));
            Assert.Equal((10001L, 10000L, 0L, 1L), (job.IssueTotals.Total, job.IssueTotals.Info, job.IssueTotals.Warning, job.IssueTotals.Error));
            Assert.Equal(0L, job.ItemsFailed);
            Assert.Equal(new[] { 10000 }, job.FailedRootIndices);
            Assert.Equal(10000, job.CompletedRootCount);
            Assert.Equal(T.Summary(earlierChecked ? 1 : 0, 0, 0, 0, archives: 1), job.Summary);
            Assert.Equal(earlierChecked ? JobState.CompletedWithIssues : JobState.Failed, job.State);
        }

        // ZIP Test jobs below the retention limit end as they did before.
        using (var directory = new TempDir())
        {
            string intact = Zip(directory, "intact.zip", ("a.txt", "a"), ("b.txt", "b"));
            string mixed = Damage(Zip(directory, "mixed.zip", ("good.txt", "good"), ("bad.txt", new string('x', 4000))), "bad.txt");
            string damaged = Damage(Zip(directory, "damaged.zip", ("bad.txt", new string('x', 4000))), "bad.txt");
            string unreadable = directory.File("unreadable.zip", "This is not a ZIP archive.");
            (string Path, string Summary, JobState State)[] cases =
            [
                (intact, "all 2 members intact", JobState.Completed),
                (mixed, "1 member intact, 1 damaged", JobState.CompletedWithIssues),
                (damaged, "0 members intact, 1 damaged", JobState.Failed),
                (unreadable, "0 members intact, 1 archive not readable", JobState.Failed),
            ];
            foreach (var (path, summary, state) in cases)
            {
                var job = await CabTestJobs.Run(new PortableFileOperations(), new ProviderRegistry(), directory.Dir("journal"), null, [path]);
                Assert.Equal(summary, job.Summary);
                Assert.Equal(state, job.State);
            }
        }
    }

    [Fact]
    public async Task The_summary_is_CAB_T_20_over_all_reports_or_CAB_T_21()
    {
        static ArchiveTestReport Report(int passed, int decoded, int damaged, int unread, bool error = false) =>
            new(passed + decoded + damaged + unread, passed, decoded, damaged, unread, null, [], error);
        (ArchiveTestReport[] Reports, string Summary)[] cases =
        [
            // CAB-T-20 sums the known member counters of every report, its zero portions left out but the first.
            ([Report(1, 1, 1, 0), Report(0, 0, 1, 3)], T.Summary(1, 1, 2, 3)),
            ([Report(1234, 0, 0, 0), Report(0, 1000, 0, 0)], T.Summary(1234, 1000, 0, 0)),
            ([Report(0, 0, 0, 2)], T.Summary(0, 0, 0, 2)),
            // An archive-only error gives CAB-T-22, which is appended when members were tested too.
            ([Report(0, 0, 0, 0, error: true)], T.Summary(0, 0, 0, 0, archives: 1)),
            ([Report(0, 0, 0, 0, error: true), Report(0, 0, 0, 0, error: true)], T.Summary(0, 0, 0, 0, archives: 2)),
            ([Report(2, 0, 0, 0), Report(0, 0, 0, 0, error: true)], T.Summary(2, 0, 0, 0, archives: 1)),
            // No member outcome and no archive error: CAB-T-21, also for a proven empty cabinet.
            ([Report(0, 0, 0, 0)], CabUiText.Text("CAB-T-21")),
        ];
        foreach (var (reports, summary) in cases)
        {
            using var directory = new TempDir();
            var provider = new TestProvider((path, _) =>
                reports[int.Parse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture)]);
            var job = await Run(directory, provider, Enumerable.Range(0, reports.Length).Select(i => $"{i}.cab"));
            Assert.Equal(summary, job.Summary);
        }
        Assert.Equal("1,234 files passed, 1,000 decoded but without a checksum", T.Summary(1234, 1000, 0, 0));
        Assert.Equal("2 files passed. 1 archive could not be fully tested", T.Summary(2, 0, 0, 0, archives: 1));

        // Later volumes alone: CAB-T-21.
        using (var directory = new TempDir())
        {
            string first = Path.Combine(directory.Path, "first.cab");
            var provider = new TestProvider((_, _) => new ArchiveTestReport(0, 0, 0, 0, 0, first, []));
            var job = await Run(directory, provider, ["second.cab", "third.cab"]);
            Assert.Equal(CabUiText.Text("CAB-T-21"), job.Summary);
            Assert.Equal(2L, job.ItemsSkipped);
        }
    }

    [Fact]
    public async Task A_covered_report_depends_on_the_job_s_sources()
    {
        using var directory = new TempDir();
        string first = Path.Combine(directory.Path, "first.cab"), middle = Path.Combine(directory.Path, "middle.cab");
        string later = Path.Combine(directory.Path, "later.cab"), alias = Path.Combine(directory.Path, "FIRST.CAB");
        // The opened witnesses (path, identity, change token) of a set of three cabinets, as both reports carry them.
        ArchiveTestVolume[] Witnesses(string? identity = "identity", string? token = "token") =>
            [new(first, identity, token), new(middle, identity is null ? null : identity + " 2", token), new(later, identity is null ? null : identity + " 3", token)];
        ArchiveTestReport Direct(ArchiveTestVolume[] volumes, int decoded = 0, int damaged = 0, int unread = 0, bool error = false) =>
            new(1 + decoded + damaged + unread, 1, decoded, damaged, unread, null,
                decoded == 0 ? [] : [Line(IssueSeverity.Warning, null, "Decoded without a checksum.")], error) { Volumes = volumes };
        var redirected = new ArchiveTestReport(0, 0, 0, 0, 0, first, []) { Volumes = Witnesses() };
        var covered = Line(IssueSeverity.Info, null, T.CoveredHere("later.cab", "first.cab"));
        var unconfirmed = Line(IssueSeverity.Warning, null, T.CoveredElsewhere("later.cab", "first.cab"));

        async Task Outcome(string[] names, Func<string, ArchiveTestReport> test, ArchiveTestLine expected)
        {
            var tested = new List<string>();
            var job = await Run(directory, new TestProvider((path, _) =>
            {
                tested.Add(path);
                return test(path);
            }), names);
            int index = Array.IndexOf(names, "later.cab");
            var issue = Assert.Single(job.Issues, issue => issue.Path == later);
            Assert.Equal(CabTestJobs.Shown(expected), CabTestJobs.Line(issue));
            Assert.Contains(index, expected == covered ? job.CompletedRootIndices : job.FailedRootIndices);
            // Covered: one direct test of the first cabinet, and both roots completed.
            if (expected == covered)
            {
                Assert.Single(tested, path => path != later);
                Assert.Equal(new[] { 0, 1 }, job.CompletedRootIndices);
            }
        }

        ArchiveTestReport Sound(string path) => path == later ? redirected : Direct(Witnesses());
        // Both orders with unchanged witnesses: one direct test and CAB-T-12.
        await Outcome(["first.cab", "later.cab"], Sound, covered);
        await Outcome(["later.cab", "first.cab"], Sound, covered);
        // A completed direct root with only decoded-only warnings establishes coverage too.
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected : Direct(Witnesses(), decoded: 2), covered);
        // The first cabinet not in the job, or its test failed: CAB-T-12w and a failed redirected root.
        await Outcome(["later.cab"], Sound, unconfirmed);
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected : throw new IOException("Owned open failure."), unconfirmed);
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected : Direct(Witnesses(), error: true), unconfirmed);
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected : Direct(Witnesses(), damaged: 1), unconfirmed);
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected : Direct(Witnesses(), unread: 1), unconfirmed);
        // The same path replaced by another file; a name that differs only in case and names another file.
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected
            : Direct([new(first, "replacement", "token"), .. Witnesses()[1..]]), unconfirmed);
        await Outcome(["FIRST.CAB", "later.cab"], path => path == later ? redirected
            : Direct([new(alias, "other file", "token"), .. Witnesses()[1..]]), unconfirmed);
        // An identity or change token that could not be observed.
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected with { Volumes = Witnesses(identity: null) }
            : Direct(Witnesses(identity: null)), unconfirmed);
        await Outcome(["first.cab", "later.cab"], path => path == later ? redirected with { Volumes = Witnesses(token: null) }
            : Direct(Witnesses(token: null)), unconfirmed);
        // The warning claims nothing about bytes tested elsewhere: it is the complete CAB-T-12w.
        Assert.Equal("FileCat could not confirm that “later.cab” was tested. Test the set through “first.cab”.", unconfirmed.Text);
    }

    [Fact]
    public void The_executor_holds_no_ZIP_code_and_no_CAB_code()
    {
        string source = File.ReadAllText(Path.Combine(CabUiText.RepositoryRoot, "src", "FileCat.Core", "Archives", "ProviderArchiveTestExecutor.cs"));
        // The code without its comments and string literals.
        string code = Regex.Replace(source, @"//[^\n]*|/\*.*?\*/|""(?:[^""\\\n]|\\.)*""", " ", RegexOptions.Singleline);
        var names = Regex.Matches(code, "[A-Za-z_][A-Za-z0-9_]*").Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("IArchiveTester", names);
        // No ZIP code: the executor opens no ZIP archive, it only hands legacy ZIP requests to ZipTestExecutor.
        Assert.DoesNotContain("ZipArchive", names);
        Assert.DoesNotContain("System.IO.Compression", code, StringComparison.Ordinal);
        // No CAB code: no type of FileCat.Core.Archives.Cab by name, and no import or qualification of that namespace.
        var cab = typeof(CabTexts).Assembly.GetTypes()
            .Where(type => type.Namespace == "FileCat.Core.Archives.Cab" && !type.IsNested)
            .Select(type => type.Name.Split('`')[0])
            .Where(name => Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("CabTexts", cab);
        Assert.Contains("CabFormat", cab);
        Assert.Empty(cab.Intersect(names));
        Assert.DoesNotContain("Archives.Cab", code, StringComparison.Ordinal);
    }

    private static ArchiveTestLine Line(IssueSeverity severity, string? member, string text) => new(severity, member, LocalizedText.Rendered(text));

    private static Task<Job> Run(TempDir directory, ResourceProvider provider, IEnumerable<string> names, Action<Job>? register = null)
    {
        var providers = new ProviderRegistry();
        providers.Register(provider);
        return CabTestJobs.Run(new PortableFileOperations(), providers, directory.Dir("journal"), provider.Scheme,
            names.Select(name => Path.Combine(directory.Path, name)).ToArray(), register);
    }

    private static string Zip(TempDir directory, string name, params (string Name, string Text)[] entries)
    {
        string path = Path.Combine(directory.Path, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    /// <summary>Changes two bytes of a member's compressed data, after its local header's name.</summary>
    private static string Damage(string path, string member)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int local = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(member));
        bytes[local + member.Length + 5] ^= 0x55;
        bytes[local + member.Length + 6] ^= 0x55;
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
