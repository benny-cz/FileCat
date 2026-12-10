using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Core.Archives;

internal sealed class ProviderArchiveTestExecutor(Job job, IFileSystemOperations files, JobJournal journal, IArchiveTester tester)
    : ExecutorBase(job, files, journal)
{
    private sealed record Covered(int Index, string Path, ArchiveTestReport Report);

    internal static IJobExecutor Select(Job job, IFileSystemOperations files, JobJournal journal, ProviderRegistry providers)
    {
        var request = job.Request;
        const string unsupported = "These sources cannot be tested as archives in this location.";
        if (request.Sources.Count == 0 || request.Sources.Any(source => source.Kind != EntryKind.File || source.FileSystemPath is null))
            return new RefusedExecutor(job, files, journal, unsupported);
        if (request.ArchiveTestProviderScheme is { } scheme)
            return providers.TryGet(scheme, out var named) && named is IArchiveTester chosen
                ? new ProviderArchiveTestExecutor(job, files, journal, chosen)
                : new RefusedExecutor(job, files, journal, unsupported);
        if (providers.TryGet(Schemes.Archive, out var provider) && provider is IArchiveTester tester)
        {
            bool claimed = false, unclaimed = false;
            foreach (var source in request.Sources)
            {
                if (tester.CanTest(source.FileSystemPath!)) claimed = true;
                else unclaimed = true;
            }
            if (claimed)
                return unclaimed ? new RefusedExecutor(job, files, journal, unsupported)
                    : new ProviderArchiveTestExecutor(job, files, journal, tester);
        }
        return new ZipTestExecutor(job, files, journal);
    }

    public override void Execute()
    {
        var direct = new Dictionary<string, List<ArchiveTestReport>>(PathUtil.SafetyComparer);
        var covered = new List<Covered>();
        long passed = 0, decodedOnly = 0, damaged = 0, notChecked = 0, archiveErrors = 0;
        var progress = new TestProgress(Job);
        for (int i = 0; i < Job.Request.Sources.Count; i++)
        {
            Job.Checkpoint();
            string path = Job.Request.Sources[i].FileSystemPath!;
            Job.SetCurrent(path);
            progress.Reset();
            ArchiveTestReport report;
            try { report = tester.Test(path, progress, Job.Token); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // A reader's own damage text is already composed for display; an OS message is untrusted text.
                string detail = error is InvalidDataException ? error.Message : ArchiveTestTexts.Detail(error.Message);
                Issue(IssueSeverity.Error, path, ArchiveTestTexts.SourceFailed(Path.GetFileName(path), detail), StepOutcome.Failed);
                archiveErrors = checked(archiveErrors + 1);
                Job.RootFailed(i);
                continue;
            }
            Job.Checkpoint();
            if (report.CoveredBy is not null)
            {
                covered.Add(new(i, path, report));
                continue;
            }
            checked
            {
                passed += report.Checked;
                decodedOnly += report.DecodedOnly;
                damaged += report.Damaged;
                notChecked += report.NotChecked;
                if (report.ArchiveError) archiveErrors++;
            }
            Job.AddTotals(report.Files, 0);
            for (int count = 0; count < report.Checked; count++) Job.ItemDone();
            for (int count = 0; count < report.Damaged; count++) Job.ItemFailed();
            for (int count = 0; count < report.DecodedOnly + report.NotChecked; count++) Job.ItemSkipped();
            foreach (var line in report.Lines)
            {
                var outcome = line.Severity switch
                {
                    IssueSeverity.Error => StepOutcome.Failed,
                    IssueSeverity.Warning => StepOutcome.Skipped,
                    _ => StepOutcome.Committed,
                };
                Job.AddIssue(new JobIssue(line.Severity, path, line.Text, outcome) { ArchiveMemberPath = line.Member });
            }
            if (report.ArchiveError || report.Damaged != 0 || report.NotChecked != 0)
                Job.RootFailed(i);
            else
            {
                Job.RootCompleted(i);
                if (!direct.TryGetValue(path, out var reports)) direct.Add(path, reports = []);
                reports.Add(report);
            }
        }

        foreach (var part in covered)
        {
            Job.Checkpoint();
            string first = part.Report.CoveredBy!;
            string name = Path.GetFileName(part.Path), covering = Path.GetFileName(first);
            if (direct.TryGetValue(first, out var candidates) && candidates.Any(candidate => Covers(candidate, part.Report, first, part.Path)))
            {
                Job.RootCompleted(part.Index);
                Issue(IssueSeverity.Info, part.Path, ArchiveTestTexts.CoveredHere(name, covering), StepOutcome.Committed);
            }
            else
            {
                Job.RootFailed(part.Index);
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, part.Path, ArchiveTestTexts.CoveredElsewhere(name, covering), StepOutcome.Skipped);
            }
        }
        Job.SetSummary(ArchiveTestTexts.Summary(passed, decodedOnly, damaged, notChecked, archiveErrors));
    }

    private static bool Covers(ArchiveTestReport direct, ArchiveTestReport later, string first, string requested)
    {
        var comparer = PathUtil.SafetyComparer;
        if (direct.Volumes.Count == 0 || later.Volumes.Count < 2 || later.Volumes.Count > direct.Volumes.Count ||
            !comparer.Equals(later.Volumes[0].Path, first) || !comparer.Equals(later.Volumes[^1].Path, requested))
            return false;
        for (int i = 0; i < later.Volumes.Count; i++)
        {
            var actual = later.Volumes[i];
            var expected = direct.Volumes[i];
            if (!comparer.Equals(expected.Path, actual.Path) || expected.Identity is null || expected.Identity != actual.Identity ||
                expected.ChangeToken is null || expected.ChangeToken != actual.ChangeToken) return false;
        }
        return true;
    }

    private sealed class TestProgress(Job job) : IProgress<long>
    {
        private long last;
        public void Report(long value)
        {
            job.Checkpoint();
            if (value > last) job.AddBytes(value - last);
            last = Math.Max(value, last);
        }
        internal void Reset() => last = 0;
    }
}
