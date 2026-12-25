using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Operations;

namespace FileCat.Core.Verification;

/// <summary>
/// Checks the chosen files against the checksum files and signatures beside them (D-57), however large: a read-only,
/// cancellable job with byte progress. Each result is kept, so the files' rows show it. A mismatch or a bad signature is
/// an error, a result that vouches for nothing (an unknown key, no gpg) a warning, and a file nothing covers is skipped
/// with a note saying so. The checksum lines it compared are noted in its report: chosen checksum files, checked after it,
/// leave them out.
/// </summary>
internal sealed class VerifyBesideExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    [Technical]
    public const string FailedCause = "verification-failed";

    public override void Execute()
    {
        var service = VerificationService.Current ?? throw Fault.New<NotSupportedException>(VerificationMsg.CheckingFilesAgainstChecksumsBesideThemText);
        int good = 0, bad = 0, unsure = 0, uncovered = 0, unreadable = 0, missing = 0;
        var files = new List<(string Path, long Size)>();
        string folder = Job.Request.Sources.Select(s => s.FileSystemPath).OfType<string>().Select(Path.GetDirectoryName).FirstOrDefault() ?? "";
        var report = Job.VerificationReport = new VerificationReport(folder);
        // Each folder's checksum files and signatures are read once for the whole job, each list's signature checked once.
        var scope = new VerificationService.RequestScope();
        // Named as in the folder the check started from; a file elsewhere (a list of found files) by its whole path.
        string NameOf(string path) => string.Equals(Path.GetDirectoryName(path), folder, PathUtil.SafetyComparison) ? Path.GetFileName(path) : path;
        void Gone(string path, string name, LocalizedText why)
        {
            missing++;
            Job.ItemFailed();
            Issue(IssueSeverity.Error, path, why, StepOutcome.Failed);
            report.Add(new VerifiedFile(path, name, VerifiedOutcome.Missing, VerificationMsg.NotThereAnyMoreText)
            {
                FindingKind = VerificationFindingKind.NotThereAnyMore,
                Notes = [why],
            });
        }
        foreach (var source in Job.Request.Sources)
        {
            if (source.FileSystemPath is { } path && VerificationService.Stamp(path) is { } stamp)
            {
                files.Add((path, stamp.Size));
                continue;
            }
            Gone(source.FileSystemPath ?? source.Name, source.FileSystemPath is { } gone ? NameOf(gone) : source.Name,
                VerificationMsg.ItNotThereAnyMoreItText);
        }
        int goneBefore = missing;
        // Folder by folder (files from a list of found files may come from many): each folder's sidecars are read once.
        files = [.. files.OrderBy(f => Path.GetDirectoryName(f.Path), StringComparer.Ordinal)];
        Job.AddTotals(files.Count + missing, files.Sum(f => f.Size));
        bool completed = false;
        try
        {
            foreach (var (path, size) in files)
            {
                Job.Checkpoint();
                Job.SetCurrent(path);
                // A signature reads the file a second time: the bar counts each file once, what was read counts it all.
                long counted = 0;
                void Progress(long n)
                {
                    Job.AddDataProcessed(n);
                    long add = Math.Min(n, size - counted);
                    if (add <= 0) return;
                    counted += add;
                    Job.AddBytes(add);
                }
                VerificationResult? result;
                try { result = service.OnRequest(path, Job.Token, Progress, scope); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (VerificationService.Stamp(path) is null)
                    {
                        Gone(path, NameOf(path), VerificationMsg.ItNotThereAnyMoreItMovedText);
                        continue;
                    }
                    unreadable++;
                    Job.ItemFailed();
                    var why = VerificationMsg.ItCouldNotCheckedErrorText(ErrorText.Describe(ex));
                    Issue(IssueSeverity.Error, path, why, StepOutcome.Failed);
                    report.Add(new VerifiedFile(path, NameOf(path), VerifiedOutcome.Unreadable, VerificationMsg.CouldNotReadText) { FindingKind = VerificationFindingKind.OutcomeOnly, Notes = [why] });
                    continue;
                }
                finally
                {
                    if (size > counted) Job.AddBytes(size - counted); // known already, or cut short
                }
                // A file that went while it waited, or while it was read, is missing, not "unreadable" or covered by nothing.
                if (result is null or { State: VerificationState.Unreadable } && VerificationService.Stamp(path) is null)
                {
                    Gone(path, NameOf(path), VerificationMsg.ItNotThereAnyMoreItMovedText);
                    continue;
                }
                if (result is null or { State: VerificationState.Sidecar })
                {
                    uncovered++;
                    Job.ItemSkipped();
                    string name = Path.GetFileName(path);
                    var (text, why) = result is not null
                        ? (result.Text, VerificationMsg.ItChecksumFileSignatureResultItsText(result.Text))
                        : SidecarNames.IsSignatureFile(name)
                            ? (VerificationMsg.SignsFileThatNotHereText, VerificationMsg.ItSignatureButFileItSignsText(SidecarNames.Signed(name) ?? ""))
                            : (VerificationMsg.NothingToCheckAgainstText, VerificationMsg.NothingBesideItSaysWhatItText);
                    Issue(IssueSeverity.Info, path, why, StepOutcome.Skipped);
                    report.Add(new VerifiedFile(path, NameOf(path), VerifiedOutcome.NotChecked, text) { Notes = [why] });
                    continue;
                }
                // The job's counts and the results shown when it ends come from the same outcome.
                var entry = VerificationReport.Entry(path, NameOf(path), result);
                report.Add(entry);
                report.Compared(path, result.Checksums);
                var details = Fmt.Sentences([.. result.Details]);
                switch (entry.Outcome)
                {
                    case VerifiedOutcome.Good:
                        good++;
                        Job.ItemDone();
                        break;
                    case VerifiedOutcome.Failed:
                        bad++;
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, path, Fmt.Sentences(VerificationMsg.ResultSentenceText(result.Text), details), StepOutcome.Failed, FailedCause);
                        break;
                    case VerifiedOutcome.Unreadable:
                        unreadable++;
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, path, details, StepOutcome.Failed);
                        break;
                    case VerifiedOutcome.Unsure:
                        unsure++;
                        Job.ItemDone();
                        Issue(IssueSeverity.Warning, path, Fmt.Sentences(VerificationMsg.ResultSentenceText(result.Text), details), StepOutcome.Committed);
                        break;
                    default:
                        uncovered++;
                        Job.ItemSkipped();
                        Issue(IssueSeverity.Info, path, details.IsEmpty ? VerificationMsg.NothingComparedText : details, StepOutcome.Skipped);
                        break;
                }
            }
            completed = true;
            report.IsComplete = true;
        }
        finally
        {
            var parts = new List<LocalizedText>();
            int reached = good + bad + unsure + uncovered + unreadable + missing - goneBefore;
            bool ended = completed && !Job.IsCancellationRequested;
            // Never "all good" about a check that did not reach every file.
            if (!ended)
                parts.Add(Job.IsCancellationRequested
                    ? VerificationMsg.CanceledAfterDoneTotalFilesText(reached, files.Count)
                    : VerificationMsg.StoppedByErrorAfterDoneTotalText(reached, files.Count));
            bool clean = ended && bad + unsure + unreadable + missing + uncovered == 0;
            if (good > 0 || clean) parts.Add(clean ? VerificationMsg.CountVerifiedAllGoodText(good) : VerificationMsg.CountVerifiedText(good));
            if (bad > 0) parts.Add(VerificationMsg.CountFailedText(bad));
            if (unsure > 0) parts.Add(VerificationMsg.CountUnsureText(unsure));
            if (missing > 0) parts.Add(VerificationMsg.CountMissingText(missing));
            if (unreadable > 0) parts.Add(VerificationMsg.CountNotReadText(unreadable));
            if (uncovered > 0) parts.Add(VerificationMsg.CountWithNothingToCheckAgainstText(uncovered));
            Job.SetSummary(Fmt.List(parts, ListKind.Plain));
        }
    }
}
