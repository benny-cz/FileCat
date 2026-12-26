using System.Text;
using FileCat.App.Messages;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal interface IArchiveRetainedCleanupReview : IDisposable
{
    string ArchivePath { get; }
    IReadOnlyList<string> FilesToRemove { get; }
    IReadOnlyList<string> ObservedAbsent { get; }
    bool RemovesBackup { get; }
    LocalizedText TargetDescription { get; }
    void Execute(CancellationToken ct);
    void Finish();
    string Report(LocalizedText outcome);
    // Dialog wording; a discard of a never-saved change keeps nothing new and may concern an archive that never existed.
    LocalizedText Title => ServicesMsg.ReviewArchiveCleanupText;
    /// <summary>What happens to the archive, with its path: "Keep this archive: …".</summary>
    LocalizedText ArchiveLine => ServicesMsg.KeepThisArchiveText(PathValue.Local(ArchivePath));
    LocalizedText KeepSummary => ServicesMsg.KeepCurrentArchiveText;
    LocalizedText ActionLabel => ServicesMsg.KeepArchiveAndCleanUpText;
    LocalizedText CompletedText => ServicesMsg.KeptReviewedArchiveFinishedCleanupText;
}

/// <summary>Owns one native review through approval and exact cleanup. Displayed paths confer no authority.</summary>
internal sealed class ArchiveCleanupReview : IArchiveRetainedCleanupReview
{
    private readonly IArchiveContentCleanupRecoveryLease lease;
    private readonly ArchiveContentCleanupRecovery recovery;
    private readonly int previouslyReviewed;
    private readonly string[] linkedRestorations;
    public string ArchivePath => lease.Catalog.ArchivePath;
    public IReadOnlyList<string> FilesToRemove { get; }
    public IReadOnlyList<string> ObservedAbsent { get; }
    public bool RemovesBackup => FilesToRemove.Contains(lease.Catalog.Artifacts[^1].Path, StringComparer.Ordinal);
    public LocalizedText TargetDescription => lease.Candidate.TargetState switch
    {
        ArchiveContentRecoveryTarget.OriginalIntact => ServicesMsg.CurrentArchiveMatchesOriginalText,
        ArchiveContentRecoveryTarget.PublishedIntact => ServicesMsg.CurrentArchiveMatchesPreparedUpdateText,
        ArchiveContentRecoveryTarget.RestoredIntact => ServicesMsg.CurrentArchiveMatchesRetainedOriginalText,
        _ => throw Fault.New<InvalidOperationException>(ServicesMsg.UnknownArchiveReviewStateText),
    };

    internal static bool CanOffer(InterruptedJob job) =>
        ArchiveRetainedRecoveryPolicy.Classify(job) == ArchiveRetainedRecoveryKind.ContentCleanup;

    internal ArchiveCleanupReview(IArchiveContentCleanupRecoveryLease lease)
    {
        this.lease = lease;
        try
        {
            recovery = new(lease);
            linkedRestorations = lease.Journal.RetainedArchiveRecovery().ContentRestorations.Select(f => f.RestoreJournalPath).ToArray();
            previouslyReviewed = recovery.Facts?.ReviewedCount ?? lease.Catalog.DeletedCount;
            var present = new List<string>(); var absent = new List<string>();
            for (int i = previouslyReviewed; i < lease.Catalog.Artifacts.Count; i++)
                (lease.HasArtifact(i) ? present : absent).Add(lease.Catalog.Artifacts[i].Path);
            FilesToRemove = present.AsReadOnly(); ObservedAbsent = absent.AsReadOnly();
        }
        catch { lease.Dispose(); throw; }
    }
    internal ArchiveContentRecoveryFacts Execute(CancellationToken ct) => recovery.ResumeCleanup(ct);
    void IArchiveRetainedCleanupReview.Execute(CancellationToken ct) => Execute(ct);
    public void Finish() => recovery.Finish(ServicesMsg.UserApprovedReconcilingRetainedFilesText);
    public string Report(LocalizedText outcome)
    {
        var facts = recovery.Facts;
        var text = ArchiveReviewReport.Open(ServicesMsg.ArchiveRetainedFileCleanupReview, outcome);
        text.AppendLine(ServicesMsg.ReviewedArchive(PathValue.Local(ArchivePath)));
        text.AppendLine(ServicesMsg.AtReview(TargetDescription));
        text.AppendLine(ServicesMsg.ReviewedArchiveSha256(lease.Candidate.Target.Sha256));
        text.AppendLine(ServicesMsg.PreviouslyReconciledFiles(previouslyReviewed));
        text.AppendLine(ServicesMsg.FilesPresentAtReview(FilesToRemove.Count));
        text.AppendLine(ServicesMsg.FilesObservedAbsentAtReview(ObservedAbsent.Count)).AppendLine();
        foreach (string linked in linkedRestorations) text.AppendLine(ServicesMsg.RelatedRestorationRecord(PathValue.Local(linked)));
        for (int i = 0; i < lease.Catalog.Artifacts.Count; i++)
        {
            uint bit = 1u << i;
            LocalizedText state = facts is not null && (facts.DeletedMask & bit) != 0 ? ServicesMsg.RecordedDeletionText
                : facts is not null && (facts.AbsentMask & bit) != 0 ? ServicesMsg.RecordedAbsenceText
                : i < previouslyReviewed ? ServicesMsg.PreviouslyReconciledText
                : ServicesMsg.UnresolvedFreshReviewRequiredText;
            text.AppendLine(Fmt.LabelValue(state, ReportQuotes.Path(lease.Catalog.Artifacts[i].Path)));
        }
        text.AppendLine().AppendLine(facts?.IsResolved == true ? ServicesMsg.AllRetainedFileOutcomesRecorded : ServicesMsg.RecoveryTrackingRemainsOpen);
        return text.ToString();
    }
    public void Dispose() => recovery.Dispose();
}

/// <summary>How the report of every archive review begins: its title, the language where that is not English, and what came of the review.</summary>
internal static class ArchiveReviewReport
{
    internal static StringBuilder Open([DisplayText] string title, LocalizedText outcome)
    {
        var text = new StringBuilder(title).Append('\n');
        if (Fmt.LanguageLine() is { } language) text.Append(language.ToString()).Append('\n');
        return text.Append('\n').AppendLine(outcome.ToString()).AppendLine();
    }
}
