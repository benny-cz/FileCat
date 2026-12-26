using FileCat.App.Messages;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// Reviewed removal of the unfinished files of an archive change that never reached publication (stopped, refused or
/// interrupted before saving). Opening only observes; the discard record is written after approval. Paths shown here are
/// observations; the native lease binds every object by its recorded identity.
/// </summary>
internal sealed class ArchiveDiscardReview : IArchiveRetainedCleanupReview
{
    private readonly ArchiveTransactionDiscard discard;
    private readonly bool creation;
    public string ArchivePath { get; }
    public IReadOnlyList<string> FilesToRemove { get; }
    public IReadOnlyList<string> ObservedAbsent { get; }
    public bool RemovesBackup => false;
    public LocalizedText TargetDescription => creation ? ServicesMsg.NewArchiveNeverSavedText : ServicesMsg.ArchiveChangeNeverSavedText;
    public LocalizedText Title => ServicesMsg.ReviewUnfinishedArchiveFilesText;
    public LocalizedText ArchiveLine => creation ? ServicesMsg.ArchiveNotCreatedText(PathValue.Local(ArchivePath))
        : ServicesMsg.KeepThisArchiveUnchangedText(PathValue.Local(ArchivePath));
    public LocalizedText KeepSummary => creation ? ServicesMsg.NoArchiveWasCreatedText : ServicesMsg.KeepCurrentArchiveUnchangedText;
    public LocalizedText ActionLabel => ServicesMsg.RemoveUnfinishedFilesText;
    public LocalizedText CompletedText => ServicesMsg.RemovedUnfinishedFilesText;

    internal static bool CanOffer(InterruptedJob job) =>
        ArchiveRetainedRecoveryPolicy.Classify(job) == ArchiveRetainedRecoveryKind.DiscardUnpublished;

    internal ArchiveDiscardReview(IArchiveDiscardLease lease)
    {
        try
        {
            ArchivePath = lease.Preparation.ArchivePath; creation = lease.Preparation.Original is null;
            discard = new(lease);
        }
        catch { lease.Dispose(); throw; }
        try { (FilesToRemove, ObservedAbsent) = discard.Observe(); }
        catch { discard.Dispose(); throw; }
    }
    public void Execute(CancellationToken ct) => discard.Execute(ct);
    public void Finish() => discard.Finish(ServicesMsg.UserApprovedRemovingUnfinishedFilesText);
    public string Report(LocalizedText outcome)
    {
        var facts = discard.Facts; var text = ArchiveReviewReport.Open(ServicesMsg.UnfinishedArchiveChangeCleanupReview, outcome);
        text.AppendLine(creation ? ServicesMsg.ReportArchiveNotCreated(PathValue.Local(ArchivePath)) : ServicesMsg.ReportArchiveKeptUnchanged(PathValue.Local(ArchivePath)));
        for (int i = 0; i < facts.Artifacts.Count; i++)
        {
            uint bit = 1u << i;
            LocalizedText state = (facts.DeletedMask & bit) != 0 ? ServicesMsg.RecordedRemovalText
                : (facts.AbsentMask & bit) != 0 ? ServicesMsg.RecordedAbsenceText : ServicesMsg.UnresolvedFreshReviewRequiredText;
            text.AppendLine(Fmt.LabelValue(state, ReportQuotes.Path(facts.Artifacts[i].Path)));
        }
        foreach (string path in facts.Unrecorded) text.AppendLine(ServicesMsg.ReservedNameNeverRecorded(PathValue.Local(path)));
        text.AppendLine(facts.IsResolved ? ServicesMsg.AllUnfinishedFileOutcomesRecorded : ServicesMsg.RecoveryTrackingRemainsOpen); return text.ToString();
    }
    public void Dispose() => discard.Dispose();
}
