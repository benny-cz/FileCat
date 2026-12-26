using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The Test command as the user starts it (TESTS.md §4.4): a Test job through the real <see cref="JobManager"/> and the
/// provider executor, whose lines, counters, roots, summary and state a test compares with the report of the same source.
/// </summary>
internal static class CabTestJobs
{
    /// <summary>Tests the sources in one job, named for <see cref="Schemes.Archive"/> as the App submits cabinets.</summary>
    internal static Task<Job> Run(CabProviderFixture fixture, params string[] sources) =>
        Run(fixture.Files, fixture.Providers, fixture.FileAt("journal"), Schemes.Archive, sources);

    /// <summary>Tests the sources in one job of a new manager; <paramref name="register"/> sees the job before it starts.</summary>
    internal static Task<Job> Run(IFileSystemOperations files, ProviderRegistry providers, string journal, string? scheme,
        IReadOnlyList<string> sources, Action<Job>? register = null)
    {
        var request = Request(scheme, sources);
        var jobs = new JobManager(files, providers, journal);
        return Finish(register is null ? jobs.Submit(request) : jobs.SubmitWithRegistration(request, register));
    }

    internal static JobRequest Request(string? scheme, IEnumerable<string> sources) => new()
    {
        Kind = JobKind.ArchiveTest, ArchiveTestProviderScheme = scheme,
        Sources = sources.Select(source => ItemRef.ForFileSystemPath(source, EntryKind.File)).ToArray(),
    };

    internal static async Task<Job> Finish(Job job)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);
        return job;
    }

    /// <summary>A job issue as the report line it came from: severity, member and text.</summary>
    internal static ShownTestLine Line(JobIssue issue) => new(issue.Severity, issue.ArchiveMemberPath, issue.Message);

    /// <summary>A line of a report with its text as a person reads it.</summary>
    internal static ShownTestLine Shown(ArchiveTestLine line) => new(line.Severity, line.Member, line.Text);

    internal static IReadOnlyList<ShownTestLine> Shown(this ArchiveTestReport report) => [.. report.Lines.Select(Shown)];

    /// <summary>
    /// A job that tested one source directly states that source's report: one item per known file (done when checked,
    /// failed when damaged, skipped when decoded only or not checked); the report's lines in their order as issues, each
    /// with the source's path and the line's member (plan §5.2.8); and a root that fails exactly when the report has an
    /// archive error, a damaged file or a file that was not checked.
    /// </summary>
    internal static void States(Job job, ArchiveTestReport report, string path)
    {
        Assert.Null(report.CoveredBy);
        Assert.Equal(report.Files, report.Checked + report.DecodedOnly + report.Damaged + report.NotChecked);
        Assert.Equal((report.Files, report.Checked, report.Damaged, report.DecodedOnly + report.NotChecked),
            ((int)job.ItemsTotal, (int)job.ItemsDone, (int)job.ItemsFailed, (int)job.ItemsSkipped));
        Assert.Equal(report.Shown(), job.Issues.Select(Line));
        Assert.All(job.Issues, issue => Assert.Equal(path, issue.Path));
        Assert.Equal((long)report.Lines.Count, job.IssueTotals.Total);
        bool fails = report.ArchiveError || report.Damaged != 0 || report.NotChecked != 0;
        Assert.Equal(fails ? [] : new[] { 0 }, job.CompletedRootIndices);
        Assert.Equal(fails ? new[] { 0 } : [], job.FailedRootIndices);
    }
}

/// <summary>A line of a test report or an issue of its job: severity, member and the text a person reads.</summary>
internal sealed record ShownTestLine(IssueSeverity Severity, string? Member, string Text);

/// <summary>
/// The texts of the Test report and job as UI_TEXT.md §8.2 and §8.3 write them, filled through <see cref="CabUiText"/>,
/// independently of the product's builders. The names given are plain, so escaping and shortening do not change them.
/// </summary>
internal static class CabTestReportText
{
    private static readonly Lazy<string> Document = new(() => Regex.Replace(
        File.ReadAllText(Path.Combine(CabUiText.RepositoryRoot, "docs", "design", "cab", "UI_TEXT.md")), @"\s+", " "));

    /// <summary>A text that UI_TEXT.md gives in its prose (a reason, a detail, a fixed sentence), checked to be there.</summary>
    internal static string Prose(string text)
    {
        Assert.Contains(text, Document.Value);
        return text;
    }

    /// <summary>The {text} of CAB-T-11 for InvalidHeader and InvalidArchive (UI_TEXT.md §8.3).</summary>
    internal static string DamageNote => Prose("FileCat does not change this cabinet, because of the damage reported above.");

    /// <summary>A reason of CAB-N-02 and CAB-T-07 (UI_TEXT.md §8.1): “{name}” was not found.</summary>
    internal static string NotFound(string name) => Prose("“{name}” was not found").Replace("{name}", name, StringComparison.Ordinal);

    /// <summary>CAB-T-01. UI_TEXT.md §1: of its two numbers each sentence follows its own.</summary>
    internal static string Passed(string archive, long passed, long total) =>
        CabUiText.Fill("CAB-T-01", [new("archive", archive), new("passed", passed), new("total", total)], count: total, choice: passed == 1 ? "one" : "many");

    internal static string WithoutChecksum(string archive, long count) => Fill("CAB-T-02", count, ("archive", archive), ("count", count));
    internal static string Failed(string name, string detail) => Fill("CAB-T-03", null, ("name", name), ("detail", detail));
    internal static string TableDamage(string archive, string detail) => Fill("CAB-T-04", null, ("archive", archive), ("detail", detail));
    internal static string Unsupported(string name, string method) => Fill("CAB-T-05", null, ("name", name), ("method", method));
    internal static string Oversize(string archive, long count) => Fill("CAB-T-06", count, ("count", count), ("archive", archive));
    internal static string Incomplete(string archive, string reason, long count) =>
        Fill("CAB-T-07", count, ("archive", archive), ("reason", reason), ("count", count));
    internal static string Empty(string archive) => Fill("CAB-T-08", null, ("archive", archive));

    internal static string Omitted(long count) => Fill("CAB-T-09", count, ("count", count));
    internal static string Note(string text) => Fill("CAB-T-11", null, ("text", text));
    internal static string CoveredHere(string archive, string name) => Fill("CAB-T-12", null, ("archive", archive), ("name", name));
    internal static string CoveredElsewhere(string archive, string name) => Fill("CAB-T-12w", null, ("archive", archive), ("name", name));
    internal static string Signed(string archive) => Fill("CAB-T-13", null, ("archive", archive));
    internal static string FolderDamage(string archive, long folder, string detail) =>
        Fill("CAB-T-15", null, ("archive", archive), ("folder", folder), ("detail", detail));

    /// <summary>
    /// The job's summary (UI_TEXT.md §8.3): CAB-T-20 over the member counts, its zero portions left out except the first;
    /// CAB-T-22 appended once with the archives that could not be fully tested, or alone without member outcomes;
    /// CAB-T-21 with neither. UI_TEXT.md does not say how CAB-T-22 is appended; the summary ends the first sentence
    /// with a period and a space.
    /// </summary>
    internal static string Summary(long passed, long decodedOnly, long damaged, long notChecked, long archives = 0)
    {
        string errors = Fill("CAB-T-22", archives, ("count", archives));
        long[] counts = [passed, decodedOnly, damaged, notChecked];
        if (counts.All(count => count == 0)) return archives == 0 ? CabUiText.Text("CAB-T-21") : errors;
        string[] portions = CabUiText.Text("CAB-T-20").Split(", ");
        Assert.Equal(4, portions.Length);
        var kept = new List<string>();
        for (int i = 0; i < portions.Length; i++)
        {
            if (i > 0 && counts[i] == 0) continue;
            string portion = Regex.Replace(portions[i], @"\{[a-z]+\}", CabUiText.Number(counts[i]));
            kept.Add(i == 0 && counts[0] == 1 ? Singular(portion, "1 files", "1 file") : portion);
        }
        string members = string.Join(", ", kept);
        return archives == 0 ? members : members + ". " + errors;
    }

    // Reading errors of UI_TEXT.md §8.2, the {detail} of CAB-T-03 and CAB-T-15.
    internal static string DataError(long block, long folder) => Fill("CAB-E-DATA", null, ("block", block), ("folder", folder));
    internal static string BlockError(long block, long folder) => Fill("CAB-E-BLOCK", null, ("block", block), ("folder", folder));
    internal static string NotCabinet(string detail) => Fill("CAB-E-NOTCAB", null, ("detail", Prose(detail)));
    internal static string Version(int major, int minor) => Fill("CAB-E-VERSION", null, ("major", major), ("minor", minor));
    internal static string Run => CabUiText.Text("CAB-E-RUN");
    internal static string Range => CabUiText.Text("CAB-E-RANGE");
    internal static string SetError => CabUiText.Text("CAB-E-SET");
    internal static string Reserve => CabUiText.Text("CAB-E-RESERVE");
    internal static string MszipData => CabUiText.Text("CAB-E-MSZIP-DATA");
    internal static string InstallShield => CabUiText.Text("CAB-E-ISCAB");

    private static string Fill(string id, long? count, params (string Key, object Value)[] values) =>
        CabUiText.Fill(id, values.Select(value => new KeyValuePair<string, object>(value.Key, value.Value)), count);

    private static string Singular(string text, string plural, string singular)
    {
        Assert.Single(Regex.Matches(text, Regex.Escape(plural)));
        return text.Replace(plural, singular, StringComparison.Ordinal);
    }
}
