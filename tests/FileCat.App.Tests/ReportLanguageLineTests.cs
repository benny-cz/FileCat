using System.Text.RegularExpressions;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Verification;

namespace FileCat.App.Tests;

/// <summary>
/// A report that a person asks for says in which language it is, on the line after its title (rule R5 of the plan's §4.12.2),
/// and the same report kept as evidence is English and has no such line (rule R2). Every part that converts a builder of such
/// a report adds it to <see cref="Asked"/>, and one whose English copy is kept to <see cref="Kept"/>.
/// </summary>
public sealed class ReportLanguageLineTests
{
    private const string Pseudo = "qps-ploc";
    private const string Line = "Language: ";

    private static readonly LocalizedText Outcome = LocalizedText.Rendered("Marked reviewed; no files changed by this action");

    private static readonly string Digest = new('A', 64);
    private static readonly Guid Review = Guid.NewGuid();
    private static readonly StorageJournalPrefix Prefix = new(Guid.NewGuid(), 2, 2000, Digest);
    private static readonly StorageObjectIdentity Identity = new(1, new string('A', 32)) { VolumeBinding = Guid.NewGuid().ToString() };
    private static readonly StorageObservation Before = new(StorageObservationState.Disabled, StorageObservationState.Disabled, Identity, false, null);
    private static readonly StorageEfsConsent Consent = new(Guid.NewGuid(), Review, StorageAction.EncryptEfs, StorageScope.ExistingDescendants,
        [Identity], new(true, true));
    private static readonly StorageHistoryCall Call = new(1, 0, @"C:\scope\file", Identity, Before, StorageObservationState.Enabled, null, null, null)
        { EfsConsentId = Consent.ConsentId };

    private static readonly StorageEvidenceVersion Evidence = new("file", 2000, Digest);
    private static readonly StorageReviewedJournal Reviewed = new(Prefix.JobId, "directory", "history.fcj", Evidence,
        new StorageHistorySnapshot(Prefix, [new(0, 0, Call.Path, Before)], StorageAction.EncryptEfs, StorageScope.ExistingDescendants,
            Review, true, true, false, false, false, null, Call) { EfsConsent = Consent });

    /// <summary>The reports that are copied, saved or shown, and never kept as evidence.</summary>
    private static readonly Dictionary<string, Func<string>> Asked = new()
    {
        ["operation"] = () => OperationReport.ForClipboard(OperationReport.Capture(
            new Job(new JobRequest { Kind = JobKind.Move, Destination = Location.FileSystem("/תיקייה/דוח.txt") }, LocalizedText.Rendered("Move"), "local", [], [])))!,
        ["storage operation"] = () => OperationReport.ForClipboard(OperationReport.Capture(
            new Job(new JobRequest { Kind = JobKind.StorageTransform, StorageTransform = new(StorageAction.Compress, StorageScope.SelectedItems, Review) },
                LocalizedText.Rendered("Compress"), "local", [], [])))!,
        ["permission operation"] = () =>
        {
            var lines = new List<string>();
            PermissionOperationReport.Write(JobState.Completed, PermissionScope.ReviewedTree, 5, [], lines.Add, new PermissionTreeSummary(1, 2, 3, 4));
            return string.Join('\n', lines);
        },
        ["permission operation through the clipboard"] = () => OperationReport.ForClipboard(OperationReport.Capture(
            new Job(new JobRequest { Kind = JobKind.Permissions }, LocalizedText.Rendered("Permissions"), "local", [], [])))!,
        ["interrupted permissions"] = () => PermissionOperationReport.Interrupted(new InterruptedJob("journal", nameof(JobKind.Permissions), "Permissions",
            DateTime.UnixEpoch, ["folder"], null, [], [], 0, 5)
            { PermissionReview = new([], new Dictionary<int, PermissionVerdict>(), false) { Scope = PermissionScope.ReviewedTree, Tree = new(1, 2, 3, 4) } }),
        ["recorded storage calls"] = () => StorageCallEvidenceText.Format(new StorageCallEvidencePage(Prefix, [Call], false, 0, 1, 2000)
            { Action = StorageAction.EncryptEfs, Scope = StorageScope.ExistingDescendants, ReviewRevision = Review, EfsConsent = Consent }, true),
        // What is known today is in the window's language; the kept review below it is English and has no language line.
        ["retained storage review"] = () => MainViewModel.RetainedReviewReport(new("ack.json", Evidence,
            new StorageReviewAcknowledgment(1, Guid.NewGuid(), Review, StorageReviewChoice.AcknowledgeReviewedHistory, StorageReviewBinding.From(Reviewed),
                "report.json", Evidence, DateTime.UnixEpoch),
            new StorageRetainedReviewReport(1, Review, Reviewed, DateTime.UnixEpoch, "Storage history"), JournalPresent: true)),
        ["checksum results"] = () => VerificationResultsDialog.ReportText(new VerificationReport("תיקייה"), LocalizedText.Rendered("Verify"),
            Outcome, Outcome, []),
        ["file-system details"] = () => ReportWindow.DetailsText(
            new(new FileDetailsSnapshot("/תיקייה/דוח.txt", DateTimeOffset.UnixEpoch, Review), null), FileDetailsTier.Summary, null),
        ["file-system record"] = () => ReportWindow.RecordText(new InspectionReport(LocalizedText.Rendered("File"), [], [Outcome])).Text,
        ["About FileCat"] = () => AboutDialog.DetailsText("1.2.3",
            [new AboutFact(AboutFactKey.System, LocalizedText.Rendered("System"), LocalizedText.Rendered("Windows"))]),
    };

    /// <summary>The reports of a review that FileCat keeps as evidence as well.</summary>
    private static readonly Dictionary<string, Func<string>> Kept = new()
    {
        ["interrupted operation"] = () => InterruptedRecoveryReport.Format(
            new InterruptedJob("/state/job-20261223200000-1a2b3c4d.fcj", nameof(JobKind.Copy), "Copy", DateTime.UnixEpoch, ["/source"], "/target", [], [], 0, 1),
            Outcome, [], [], new CopyReview([], [], false), stagedLimit: false),
        ["storage history"] = () => StorageHistoryReport.Format(new(Reviewed, null, true, [])),
        // The four archive reviews need the journal and the files of an archive change, which their own tests have
        // (ArchiveRetainedCleanupUiTests and ArchiveCreationCleanupUiTests compare whole reports). They share this beginning.
        ["archive review: update"] = () => ArchiveReviewReport.Open(ServicesMsg.ArchiveRetainedFileCleanupReview, Outcome).ToString(),
        ["archive review: creation"] = () => ArchiveReviewReport.Open(ServicesMsg.ArchiveCreationRetainedFileCleanupReview, Outcome).ToString(),
        ["archive review: discard"] = () => ArchiveReviewReport.Open(ServicesMsg.UnfinishedArchiveChangeCleanupReview, Outcome).ToString(),
        ["archive review: exchange"] = () => ArchiveReviewReport.Open(ServicesMsg.ArchiveUpdateCleanupReviewUnix, Outcome).ToString(),
    };

    public static TheoryData<string> Builders => [.. Asked.Keys, .. Kept.Keys];
    public static TheoryData<string> EnglishDocuments => [.. Kept.Keys];

    internal static string Report(string builder) => (Asked.GetValueOrDefault(builder) ?? Kept[builder])();

    private static string[] Lines(string report) => report.ReplaceLineEndings("\n").Split('\n');

    [Theory]
    [MemberData(nameof(Builders))]
    public void Every_report_builder_writes_the_language_line(string builder)
    {
        using var language = Loc.UseForTest(Pseudo);
        Assert.Single(Lines(Report(builder)), line => line == Expected());
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public void Line_follows_the_title_or_is_first(string builder)
    {
        using var language = Loc.UseForTest(Pseudo);
        // Every report of the desktop program has a title of one line.
        Assert.Equal(1, Array.IndexOf(Lines(Report(builder)), Expected()));
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public void English_report_has_no_language_line(string builder)
    {
        Assert.True(Loc.Current.IsEnglish);
        Assert.Null(Fmt.LanguageLine());
        Assert.DoesNotContain(Line, Report(builder), StringComparison.Ordinal);
    }

    /// <summary>The line is no part of the record, so the words for a screen reader stay with their lines.</summary>
    [Fact]
    public void Spoken_forms_of_a_record_stay_with_their_lines()
    {
        var record = new InspectionReport(LocalizedText.Rendered("File"),
            [new InspectionSection(LocalizedText.Rendered("Times"), [new(LocalizedText.Rendered("Modified"), LocalizedText.Rendered("today"))])], [Outcome]);
        var english = ReportWindow.RecordText(record);
        using var language = Loc.UseForTest(Pseudo);
        var (text, spoken) = ReportWindow.RecordText(record);
        Assert.Equal(Lines(text).Length, spoken!.Length + 1);
        Assert.Equal(english.Spoken!.Length + 1, spoken.Length);
        Assert.Null(spoken[1]);
        Assert.Equal(Array.FindIndex(Lines(text), line => line.Contains("today", StringComparison.Ordinal)),
            Array.FindIndex(spoken, line => line?.Contains("today", StringComparison.Ordinal) == true));
    }

    /// <summary>The list of the removals that wait for a decision has no title line, so its language stands first.</summary>
    [Fact]
    public void List_of_pending_removals_begins_with_its_language()
    {
        string root = Directory.CreateTempSubdirectory("filecat-report-language-").FullName;
        try
        {
            string extra = Path.Join(root, "extra.txt");
            var group = new SyncGroup(new JobManager(new PortableFileOperations(), new ProviderRegistry(), root), "/source", "/target",
                LocalizedText.Rendered("remove 1"),
                [new Job(new JobRequest { Kind = JobKind.Delete, Sources = [ItemRef.ForFileSystemPath(extra, EntryKind.File)] },
                    LocalizedText.Rendered("Delete"), "local", [], [])]);
            string english = OperationsView.PendingRemovalsText(group, CancellationToken.None);
            Assert.Equal("Reviewed plan: remove 1", Lines(english)[0]);
            Assert.DoesNotContain(Line, english, StringComparison.Ordinal);

            using var language = Loc.UseForTest(Pseudo);
            string[] lines = Lines(OperationsView.PendingRemovalsText(group, CancellationToken.None));
            Assert.Equal(0, Array.IndexOf(lines, Expected()));
            Assert.Equal(Lines(english).Length + 1, lines.Length);
            Assert.Equal(extra, lines[^2]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [MemberData(nameof(EnglishDocuments))]
    public void Captured_English_documents_have_no_language_line(string builder) => KeptInEnglish(() => Report(builder));

    /// <summary>Whatever language the window has, the kept report is the English one, and only the one on the screen names a language.</summary>
    internal static void KeptInEnglish(Func<string> report)
    {
        string english = WithoutTimes(report());
        using var language = Loc.UseForTest(Pseudo);
        Assert.Equal(1, Array.IndexOf(Lines(report()), Expected()));
        string kept = RecoveryReviewRecord.Capture(report);
        Assert.Equal(english, WithoutTimes(kept));
        Assert.DoesNotContain(Line, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(Expected(), kept, StringComparison.Ordinal);
    }

    private static string Expected() => Fmt.LanguageLine()!.ToString();

    /// <summary>A report says when it was made.</summary>
    private static string WithoutTimes(string report) => Regex.Replace(report, @"\d{4}-\d\d-\d\dT[\d:.]+Z", "<time>");
}
