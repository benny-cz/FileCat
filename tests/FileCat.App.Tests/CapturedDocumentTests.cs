using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// A report that FileCat keeps as evidence is recorded in English, whatever language the window has, and is shown later under
/// one line that says so (rules R2 and R2a of the plan's §4.12.2).
/// </summary>
public sealed class CapturedDocumentTests : IDisposable
{
    private const string Pseudo = "qps-ploc", Mirrored = "qps-plocm";

    private readonly IDisposable _ordinary = ProcessAuthorityScopes.Ordinary();

    static CapturedDocumentTests() => Loc.AddCatalogsForTest(ProcessCatalogs.All);

    public void Dispose() => _ordinary.Dispose();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    /// <summary>The journal of a compression that ended without a word while it changed its one file.</summary>
    private static MemoryStorageEvidence Evidence()
    {
        var before = new StorageObservation(StorageObservationState.Disabled, StorageObservationState.Disabled, new(8, "reviewed-object"), false, null);
        var header = new StorageJournalHeader(Guid.NewGuid(), DateTime.UnixEpoch, StorageAction.Compress, StorageScope.SelectedItems,
            Guid.NewGuid(), [new(0, 0, @"C:\source\file", before)]);
        using var data = new MemoryStream();
        using (var writer = new StorageTransformJournalWriter(data, () => { }, header)) writer.FlushIntent(0, @"C:\source\file", before);
        return new(data.ToArray(), StorageJournalPolicy.FileName(DateTime.UnixEpoch, header.JobId));
    }

    /// <summary>What the window does with a review: it shows one report and keeps the same one in English.</summary>
    private static (string Shown, string Recorded) Reports(StorageReviewStatus status) =>
        (StorageHistoryReport.Format(status), RecoveryReviewRecord.Capture(() => StorageHistoryReport.Format(status)));

    private static StorageReviewStatus Acknowledge(MemoryStorageEvidence evidence, StorageReviewStatus status, string recorded) =>
        JournalRecovery.AcknowledgeStorageReview(evidence, status.Current, recorded, StorageReviewChoice.AcknowledgeReviewedHistory, Stop);

    /// <summary>The text of the one report that is retained beside the journal.</summary>
    private static string Retained(MemoryStorageEvidence evidence)
    {
        var report = Assert.Single(evidence.Files, file => file.Key.Contains("report", StringComparison.Ordinal)).Value;
        var json = JsonNode.Parse(report.Bytes.ToArray())!.AsObject();
        return (string)Assert.Single(json, field => field.Key.Equals("ReviewText", StringComparison.OrdinalIgnoreCase)).Value!;
    }

    /// <summary>The evidence as the window reads it, with a problem that was worded then.</summary>
    private static StorageReviewStatus Read(MemoryStorageEvidence evidence) =>
        JournalRecovery.ReadStorageReviewStatus(evidence, Stop) with { Issues = [JobsMsg.ExactRetainedStorageRecordExceedsItsText] };

    [Fact]
    public void Retained_review_is_English_under_a_pseudo_language()
    {
        using var evidence = Evidence();
        string english;
        using (Loc.UseForTest("en")) english = StorageHistoryReport.Format(Read(evidence));

        using var scope = Loc.UseForTest(Pseudo, isolation: true);
        var status = Read(evidence);
        var (shown, recorded) = Reports(status);
        Assert.NotEqual(english, shown);
        Assert.False(Acknowledge(evidence, status, recorded).ReviewPending);

        string retained = Retained(evidence);
        Assert.Equal(english, retained);
        Assert.DoesNotContain(retained, letter => letter is >= (char)0x2066 and <= (char)0x2069);
        Assert.True(retained.All(char.IsAscii), retained);
    }

    /// <summary>The status was read, and its problems were worded, before the report was captured (rule R2a).</summary>
    [Fact]
    public void Review_issues_worded_before_the_capture_are_English_too()
    {
        using var evidence = Evidence();
        using var scope = Loc.UseForTest(Pseudo);
        var status = Read(evidence);
        var issue = Assert.Single(status.Issues);

        var (shown, recorded) = Reports(status);
        // The report writes a problem as a JSON text.
        Assert.Contains(JsonSerializer.Serialize(issue.ToString()), shown, StringComparison.Ordinal);
        Assert.Contains(JsonSerializer.Serialize(issue.ToEnglish()), recorded, StringComparison.Ordinal);
        Assert.True(recorded.All(char.IsAscii), recorded);
    }

    /// <summary>
    /// Two windows may show one review, or the first acknowledgment may have ended before the window heard of it. The reports are
    /// compared by their text, so a window in another language must not make another report of the same review.
    /// </summary>
    [Fact]
    public void Repeated_acknowledgment_in_another_language_is_idempotent()
    {
        using var evidence = Evidence();
        (StorageReviewStatus Status, string Recorded) Reviewed(string language)
        {
            using var scope = Loc.UseForTest(language);
            var status = Read(evidence);
            return (status, Reports(status).Recorded);
        }
        StorageReviewStatus Acknowledged(string language, (StorageReviewStatus Status, string Recorded) review)
        {
            using var scope = Loc.UseForTest(language);
            return Acknowledge(evidence, review.Status, review.Recorded);
        }
        var one = Reviewed(Pseudo);
        var other = Reviewed(Mirrored);

        var first = Acknowledged(Pseudo, one);
        Assert.Equal(2, evidence.Files.Count);
        var second = Acknowledged(Mirrored, other);
        Assert.Equal(2, evidence.Files.Count);
        Assert.NotNull(first.Acknowledgment);
        Assert.Equal(first.Acknowledgment.AcknowledgmentId, second.Acknowledgment?.AcknowledgmentId);
    }

    [Fact]
    public void Recorded_document_is_shown_under_the_heading_line()
    {
        const string Document = "FileCat interrupted-operation review\nKind: Copy";
        var recorded = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc);

        using (Loc.UseForTest("en")) Assert.Equal(Document, ReportWindow.Recorded(Document, recorded));
        using (Loc.UseForTest(Pseudo))
        {
            string shown = ReportWindow.Recorded(Document, recorded);
            Assert.Equal(ReportsMsg.RecordedInEnglish(recorded.ToLocalTime()) + "\n\n" + Document, shown);
            Assert.StartsWith("[", shown, StringComparison.Ordinal);
        }
    }

    /// <summary>The report of an interrupted operation is kept in English as well, with the title and the effects that the window showed in its own language.</summary>
    [Fact]
    public void Recovery_report_is_recorded_in_English()
    {
        var job = new InterruptedJob("/state/job-20261223200000-1a2b3c4d.fcj", nameof(JobKind.Copy), "", DateTime.UtcNow, ["/source"], "/target", [], [], 0, 1)
            .Titled(JobTitlesMsg.UndoOperationText(JobState.Stopping.Describe()));
        string Report() => InterruptedRecoveryReport.Format(job, RecoveryActionPhrase, [], [], new CopyReview([], [], false), stagedLimit: false,
            renameEffects: [JobsMsg.ExactRetainedStorageRecordExceedsItsText]);
        string english;
        using (Loc.UseForTest("en")) english = Report();

        using var scope = Loc.UseForTest(Pseudo, isolation: true);
        Assert.NotEqual(english, Report());
        string recorded = RecoveryReviewRecord.Capture(Report);
        Assert.Equal(WithoutTimes(english), WithoutTimes(recorded));
        Assert.Contains("Undo: Stopping", recorded, StringComparison.Ordinal);
        Assert.True(recorded.All(char.IsAscii), recorded);
    }

    private static LocalizedText RecoveryActionPhrase => LocalizedText.Rendered("Marked reviewed; no files changed by this action");

    /// <summary>The report says when it was made.</summary>
    private static string WithoutTimes(string report) =>
        System.Text.RegularExpressions.Regex.Replace(report, @"\d{4}-\d\d-\d\dT[\d:.]+Z", "<time>");
}
