using FileCat.App.Messages;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal sealed class ArchiveCreationCleanupReview : IArchiveRetainedCleanupReview
{
    private readonly IArchiveCreationCleanupLease lease;
    private readonly ArchiveCreationCleanup cleanup;
    public string ArchivePath { get; }
    public IReadOnlyList<string> FilesToRemove { get; }
    public IReadOnlyList<string> ObservedAbsent { get; }
    public bool RemovesBackup => false;
    public LocalizedText TargetDescription => ServicesMsg.VerifiedCreationCheckedAgainText;
    internal static bool CanOffer(InterruptedJob job) =>
        ArchiveRetainedRecoveryPolicy.Classify(job) == ArchiveRetainedRecoveryKind.CreationCleanup;
    internal ArchiveCreationCleanupReview(IArchiveCreationCleanupLease lease, string archivePath)
    {
        this.lease = lease; ArchivePath = archivePath;
        try
        {
            cleanup = new(lease); var present = new List<string>(); var absent = new List<string>();
            for (int i = cleanup.Facts.ReviewedCount; i < cleanup.Facts.Artifacts.Count; i++)
                (lease.HasArtifact(i) ? present : absent).Add(cleanup.Facts.Artifacts[i].Path);
            if (lease.FolderToRemove is { } folder) present.Add(folder + Path.DirectorySeparatorChar); // Removed once empty.
            FilesToRemove = present.AsReadOnly(); ObservedAbsent = absent.AsReadOnly();
        }
        catch { lease.Dispose(); throw; }
    }
    public void Execute(CancellationToken ct) => cleanup.Execute(ct);
    public void Finish() => cleanup.Finish(ServicesMsg.UserApprovedReconcilingSidecarsText);
    public string Report(LocalizedText outcome)
    {
        var facts = cleanup.Facts; var text = ArchiveReviewReport.Open(ServicesMsg.ArchiveCreationRetainedFileCleanupReview, outcome);
        text.AppendLine(ServicesMsg.ReviewedArchive(PathValue.Local(ArchivePath)));
        text.AppendLine(ServicesMsg.ReviewedArchiveSha256(facts.Target.Sha256));
        for (int i = 0; i < facts.Artifacts.Count; i++)
        {
            uint bit = 1u << i;
            LocalizedText state = (facts.DeletedMask & bit) != 0 ? ServicesMsg.RecordedDeletionText
                : (facts.AbsentMask & bit) != 0 ? ServicesMsg.RecordedAbsenceText : ServicesMsg.UnresolvedFreshReviewRequiredText;
            text.AppendLine(Fmt.LabelValue(state, ReportQuotes.Path(facts.Artifacts[i].Path)));
        }
        text.AppendLine(facts.IsResolved ? ServicesMsg.AllRetainedFileOutcomesRecorded : ServicesMsg.RecoveryTrackingRemainsOpen); return text.ToString();
    }
    public void Dispose() => cleanup.Dispose();
}
