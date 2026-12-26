using FileCat.App.Messages;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// Review and approval of an interrupted Unix exchange update. The inspection observes both names and the remaining private
/// objects; on approval the recovery re-checks everything, records the observed outcome, removes the exact private objects
/// and folder, and closes tracking. The public archive is kept as it is; nothing is swapped back.
/// </summary>
internal sealed class ArchiveExchangeCleanupReview : IArchiveRetainedCleanupReview
{
    private readonly UnixArchiveExchangeRecovery recovery;
    private readonly UnixArchiveExchangeRecovery.Inspection inspection;
    private ArchiveExchangeUpdateFacts? outcome;
    public string ArchivePath => recovery.Facts.ArchivePath;
    public IReadOnlyList<string> FilesToRemove { get; }
    public IReadOnlyList<string> ObservedAbsent => inspection.Absent;
    public bool RemovesBackup => inspection.Published && inspection.Present.Contains(recovery.Facts.StagePath, StringComparer.Ordinal);
    public LocalizedText TargetDescription => inspection.Published
        ? RemovesBackup ? ServicesMsg.UpdatePublicPreviousVersionRetainedText : ServicesMsg.UpdatePublicPreviousVersionAbsentText
        : inspection.Present.Contains(recovery.Facts.StagePath, StringComparer.Ordinal)
            ? ServicesMsg.OriginalPublicUnpublishedUpdateRetainedText : ServicesMsg.OriginalPublicUnpublishedStageAbsentText;

    internal static bool CanOffer(InterruptedJob job) =>
        ArchiveRetainedRecoveryPolicy.Classify(job) == ArchiveRetainedRecoveryKind.ExchangeCleanup;

    internal ArchiveExchangeCleanupReview(UnixArchiveExchangeRecovery recovery, CancellationToken ct)
    {
        this.recovery = recovery;
        try
        {
            inspection = recovery.Inspect(ct);
            FilesToRemove = inspection.PrivateDirectoryPresent
                ? inspection.Present.Append(inspection.PrivateDirectory + Path.DirectorySeparatorChar).ToArray()
                : inspection.Present.ToArray();
        }
        catch { recovery.Dispose(); throw; }
    }

    public void Execute(CancellationToken ct) => outcome = recovery.Resume(ct);
    public void Finish() => recovery.Finish(ServicesMsg.UserApprovedRemovingPrivateFilesText);

    public string Report(LocalizedText result)
    {
        var facts = outcome ?? recovery.Facts;
        var text = ArchiveReviewReport.Open(ServicesMsg.ArchiveUpdateCleanupReviewUnix, result);
        text.AppendLine(ServicesMsg.ReviewedArchive(PathValue.Local(ArchivePath)));
        text.AppendLine(ServicesMsg.AtReview(TargetDescription));
        text.AppendLine(facts.WasPublished ? ServicesMsg.RecordedStateUpdatePublished(facts.Phase.DisplayName())
            : ServicesMsg.RecordedStateUpdateNotPublished(facts.Phase.DisplayName()));
        text.AppendLine(facts.Published is { } published ? ServicesMsg.PublishedArchiveSha256(published.Sha256) : ServicesMsg.PublishedArchiveSha256None);
        text.AppendLine(ServicesMsg.PreviousArchiveSha256(facts.Original.Sha256));
        text.AppendLine(ServicesMsg.PrivateFolder(PathValue.Local(facts.PrivateDirectoryPath)));
        for (int i = 0; i < facts.CleanupCount; i++)
        {
            string path = i < facts.Sidecars.Count ? facts.Sidecars[i].Path : facts.StagePath;
            text.AppendLine(Fmt.LabelValue(i < facts.CleanedCount ? ServicesMsg.RemovedExactlyText : ServicesMsg.RetainedText, ReportQuotes.Path(path)));
        }
        text.AppendLine().AppendLine(facts.IsResolved ? ServicesMsg.AllPrivateFilesOfUpdateRemoved : ServicesMsg.RecoveryTrackingRemainsOpen);
        return text.ToString();
    }

    public void Dispose() => recovery.Dispose();
}
