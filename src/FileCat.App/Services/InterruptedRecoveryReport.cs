using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

internal static class InterruptedRecoveryReport
{
    private const int DetailLimit = 10_000;

    internal static LocalizedText ArchiveSummary(InterruptedJob job)
    {
        var facts = job.ArchiveTransactions;
        if (facts.Problem is not null)
            return ReportTextMsg.ArchiveRecoveryRecordsIncompleteUnsupportedText;
        var exchanges = facts.ExchangeUpdates.Where(t => !t.IsResolved).ToArray();
        if (exchanges.Any(t => t.Phase == ArchiveExchangeUpdatePhase.NeedsReview))
            return ReportTextMsg.FileCatCouldNotConfirmWhichArchiveVersionText;
        if (exchanges.Any(t => t.Phase is ArchiveExchangeUpdatePhase.Reserved or ArchiveExchangeUpdatePhase.MetadataApplied or ArchiveExchangeUpdatePhase.ExchangeIntent))
            return ReportTextMsg.ArchiveUpdateInterruptedBeforeOutcomeRecordedText;
        if (exchanges.Length != 0)
            return exchanges.Any(t => t.WasPublished)
                ? ReportTextMsg.ArchiveUpdatedPreviousVersionStillKeptText
                : ReportTextMsg.ArchiveNotChangedPrivateFilesStillKeptText;
        if (ArchiveDiscardReview.CanOffer(job))
            return facts.Discards.Any(t => t.Phase == ArchiveDiscardPhase.NeedsReview)
                ? ReportTextMsg.ArchiveChangeStoppedRemovalNeedsReviewText
                : ReportTextMsg.ArchiveChangeStoppedUnfinishedFilesKeptText;
        var restorations = facts.ContentRestorations.Where(t => !facts.IsContentResolved(t.Nonce)).ToArray();
        if (restorations.Any(t => t.Phase != ArchiveContentRestorationPhase.Committed))
            return ReportTextMsg.ArchiveRestorationInterruptedKeepVersionsText;
        if (restorations.Length != 0)
            return ReportTextMsg.RetainedArchiveVersionRecordedAsRestoredText;
        if (facts.ContentUpdates.Any(t => !facts.IsContentResolved(t.Nonce) && t.Phase != ArchiveContentUpdatePhase.CommittedWithRetainedArtifacts) ||
            facts.Transactions.Any(t => !t.IsResolved && !facts.IsContentResolved(t.Nonce) && t.Phase != ArchiveTransactionPhase.CommittedWithRetainedArtifacts &&
                !facts.ContentUpdates.Any(c => c.Nonce == t.Nonce && c.Phase == ArchiveContentUpdatePhase.CommittedWithRetainedArtifacts)))
            return ReportTextMsg.ArchiveUpdatesFinalOutcomeNotConfirmedText;
        if (facts.ContentUpdates.Any(t => !facts.IsContentResolved(t.Nonce)) || facts.Transactions.Any(t => !facts.IsContentResolved(t.Nonce) && t.Phase == ArchiveTransactionPhase.CommittedWithRetainedArtifacts))
            return ReportTextMsg.ArchiveUpdateRecordedAsCommittedFilesRetainedText;
        return ReportTextMsg.NoUnresolvedArchiveTransactionRecordedText;
    }

    internal static bool HasUnreviewedRemoteUpload(InterruptedJob job)
    {
        if (job.OpenIntents.Any(intent => intent.Operation is "upload" or "upload-move" or "remote-replace-backup")) return true;
        if (job.Kind is not (nameof(JobKind.Copy) or nameof(JobKind.Move))) return false;
        var destination = Location.Deserialize(job.Destination);
        // An upload intent can be lost in an interrupted batched journal even
        // after the server received a temporary file. The recorded provider
        // still requires remote inspection before local tracking can close.
        return destination?.Scheme is Schemes.Sftp or Schemes.Ftp;
    }

    internal static LocalizedText RemoteUploadWarning => ReportTextMsg.InterruptedUploadMayHaveLeftHiddenFileText;

    internal static LocalizedText LegacyZipReviewWarning => ReportTextMsg.ZipUpdateNeedsManualReviewText;

    // The remote uploader names its stage from the journal's eight-digit job ID.
    // This is a search hint, never proof that a server item still belongs to us.
    internal static string? ExpectedRemoteStagePrefix(InterruptedJob job)
    {
        if (!HasUnreviewedRemoteUpload(job)) return null;
        string stem = Path.GetFileNameWithoutExtension(job.JournalPath);
        if (stem.Length != 27 || !stem.StartsWith("job-", StringComparison.Ordinal) || stem[18] != '-' ||
            !stem.AsSpan(4, 14).ToArray().All(char.IsAsciiDigit) ||
            !stem.AsSpan(19, 8).ToArray().All(char.IsAsciiHexDigit)) return null;
        return JournalRecovery.StagedPrefix + stem[19..] + "-";
    }

    internal static LocalizedText RemoteUploadReviewWarning(InterruptedJob job) => Fmt.Sentences(RemoteUploadWarning,
        job.OpenIntents.Any(i => i.Operation == "remote-replace-backup") ? ReportTextMsg.HiddenNameMayHoldPreviousDestinationVersionText : null,
        ExpectedRemoteStagePrefix(job) is { } prefix ? ReportTextMsg.CandidateTemporaryNamesBeginText(prefix) : null);

    internal static IReadOnlyList<string> RemoteUploadTargets(InterruptedJob job)
    {
        var targets = job.OpenIntents.Where(i => i.Operation is "upload" or "upload-move" or "remote-replace-backup")
            .Select(i => i.Operation == "remote-replace-backup" ? i.Path : i.Target)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!).Distinct(StringComparer.Ordinal).Take(4).ToArray();
        if (targets.Length > 0) return targets;
        return Location.Deserialize(job.Destination) is { } recorded ? [recorded.Path] : [];
    }

    internal static string Format(InterruptedJob job, LocalizedText action,
        IReadOnlyList<string> reviewedStaged, IReadOnlyList<string> unreviewedStaged, CopyReview copies,
        bool stagedLimit, IReadOnlyList<string>? deleted = null, IReadOnlyList<string>? kept = null,
        IReadOnlyList<LocalizedText>? renameEffects = null, IReadOnlyList<string>? allSources = null)
    {
        var text = new StringBuilder();
        var sources = allSources ?? job.Sources;
        int shown = 0;
        long known = 0;
        void Line(string value = "")
        {
            text.AppendLine(value);
            if (text.Length > RecoveryReviewStore.MaxReportCharacters)
                throw Fault.New<InvalidDataException>(ReportTextMsg.RecoveryReportExceedsDetailBudgetText);
        }
        void Detail(LocalizedText label, string path, string? target = null) =>
            Fact(label, target is null ? ReportQuotes.Path(path) : Fmt.Route(ReportQuotes.Path(path), ReportQuotes.Path(target)));
        void Fact(LocalizedText label, LocalizedText value, bool indented = false)
        {
            known++;
            if (shown >= DetailLimit) return;
            string line = Fmt.LabelValue(label, value);
            Line(indented ? "  " + line : line);
            shown++;
        }

        Line(ReportTextMsg.FileCatInterruptedOperationReview);
        if (Fmt.LanguageLine() is { } language) Line(language);
        Line(ReportTextMsg.TitleLine(ReportQuotes.Text(job.TitleText)));
        Line(ReportTextMsg.KindLine(KindOf(job)));
        Line(ReportTextMsg.ActionLine(action));
        Line(ReportTextMsg.CapturedUtc(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)));
        Line(ReportTextMsg.JournalPath(PathValue.Local(job.JournalPath)));
        if (job.ContinuationParentId is { } parentId)
            Line(ReportTextMsg.ContinuationPredecessorId(ReportQuotes.Code(parentId)));
        if (job.ContinuationReserved)
            Line(job.ContinuationChildId is { } childId ? ReportTextMsg.ContinuationChildId(ReportQuotes.Code(childId)) : ReportTextMsg.ContinuationChildIdUncertain);
        if (job.JournalDamaged)
            Line(ReportTextMsg.JournalEvidenceDamagedOrUncertain);
        Line(job.Destination is null ? ReportTextMsg.DestinationNotRecorded : ReportTextMsg.DestinationLine(PathValue.Local(job.Destination)));
        Line(ReportTextMsg.CompletedJournalSteps(job.CompletedSteps, job.OpenIntents.Count));
        if (job.IsReviewedAnalysisCopy)
        {
            Line(ReportTextMsg.InspectRecordedDestinationToConfirmPublication);
            foreach (var receipt in job.ReviewedCopyReceipts)
                Detail(OutcomeOf(receipt), receipt.Source, receipt.Destination);
        }
        if (job.IsReviewedLocalCopy)
        {
            Line(ReportTextMsg.ReviewRecordedCopyIdentitiesAnyArtifacts);
            foreach (var receipt in job.CopyArtifacts)
            {
                Detail(ReportTextMsg.CreatedCopyArtifactText(receipt.Identity), receipt.Artifact, receipt.Destination);
                if (receipt.ExpectedLength is { } expectedLength)
                    Line(ReportTextMsg.RecordedSourceLength(expectedLength, receipt.BirthStamp ?? ""));
                else Line(ReportTextMsg.LegacyDirectCopyReceipt);
                Line(ReportTextMsg.CurrentPathOfCopy(CopyArtifactObservation.Observe(receipt)));
                Detail(ReportTextMsg.ReviewedSourceText, receipt.Source);
            }
            if (job.CopyArtifactsCut) Line(ReportTextMsg.AdditionalNamedCopyArtifactsRecordedInJournal);
            foreach (var receipt in job.AnonymousCopies)
            {
                Detail(ReportTextMsg.UnnamedCopyClosedWithItsJobText(receipt.Identity), receipt.Destination);
                Detail(ReportTextMsg.ReviewedSourceText, receipt.Source);
            }
            if (job.AnonymousCopiesCut) Line(ReportTextMsg.AdditionalUnnamedCopiesRecordedInJournal);
            foreach (var directory in job.CopyDirectories)
            {
                Detail(ReportTextMsg.CreatedDestinationFolderText(directory.Identity), directory.Path);
                Line(ReportTextMsg.CurrentFolder(CopyDirectoryObservation.Observe(directory)));
            }
            if (job.CopyDirectoriesCut) Line(ReportTextMsg.AdditionalCreatedDestinationFoldersRecorded);
            foreach (var pending in job.CopyCleanupPending)
                Detail(ReportTextMsg.InterruptedCleanupQuarantineText(pending.Identity), pending.Quarantine, pending.Artifact);
            if (job.CopyCleanupPendingCut) Line(ReportTextMsg.AdditionalCleanupQuarantinePathsRecorded);
            if (job.CopyReceiptsInvalid) Line(ReportTextMsg.JournalRecordDamagedOrUnsupportedCopyReceipt);
        }
        Line(job.SourceCount < 0 ? ReportTextMsg.RecordedSourceRootsOfUnknownTotal(sources.Count)
            : job.SourceCount == sources.Count ? ReportTextMsg.RecordedSourceRootsAllRepresented(sources.Count, job.SourceCount)
            : ReportTextMsg.RecordedSourceRootsMoreMayExist(sources.Count, job.SourceCount));
        Line(ReportTextMsg.QuotedPathsUseJsonEscaping);
        Line(ReportTextMsg.ReviewTimeSnapshot);
        if (HasUnreviewedRemoteUpload(job))
            Line(ReportTextMsg.RemoteUploadStillRequiresReview(RemoteUploadReviewWarning(job)));
        if (job.HasLegacyZipRecovery) Line(LegacyZipReviewWarning);
        if (job.ArchiveTransactions.HasRecords)
        {
            Line();
            Line(ReportTextMsg.ArchiveRecoveryFactsReadOnly);
            Line(ArchiveSummary(job));
            Line(ReportTextMsg.TheseRecordedPathsAndObjectVersions);
            Line(ReportTextMsg.GenericCleanupTransferRetryUnavailable);
            if (job.ArchiveTransactions.Problem is { } problem) Line(ReportTextMsg.JournalReviewWarning(ReportQuotes.Text(problem)));
            foreach (var transaction in job.ArchiveTransactions.Transactions)
            {
                Line(ReportTextMsg.ArchiveTransactionLine(transaction.Nonce.ToString("N"), transaction.RecordVersion, transaction.Sequence,
                    transaction.Profile.Format.ToString(), transaction.Profile.Version, transaction.Phase.DisplayName()));
                Detail(ReportTextMsg.ArchivePathNotInspectedText, transaction.ArchivePath);
                Detail(ReportTextMsg.RebuiltArchiveStageNotInspectedText, transaction.StagePath);
                if (transaction.RetainedPath is { } retained) Detail(ReportTextMsg.ReservedRetainedOriginalPathNotInspectedText, retained);
                if (transaction.ManifestPath is { } manifest) Detail(ReportTextMsg.VerificationManifestNotInspectedText, manifest);
                if (transaction.OriginEvidencePath is { } originEvidence) Detail(ReportTextMsg.CapturedProvenanceEvidenceNotInspectedText, originEvidence);
                foreach (string artifact in transaction.UnresolvedArtifacts) Detail(ReportTextMsg.RecordedRetainedArtifactNotInspectedText, artifact);
                void Version(LocalizedText label, ArchiveObjectVersion? version)
                {
                    if (version is not null)
                        Line(Fmt.LabelValue(label, ReportTextMsg.ObjectVersionFactsText(ReportQuotes.Code(version.Identity), version.Length, version.Sha256)));
                }
                Line(ReportTextMsg.RecordedParentIdentity(ReportQuotes.Code(transaction.ParentIdentity)));
                Line(transaction.StageIdentity is { } stageIdentity ? ReportTextMsg.RecordedStageIdentity(ReportQuotes.Code(stageIdentity)) :
                    ReportTextMsg.StageCreationIdentityNotRecorded);
                if (transaction.RecordVersion >= 3) Line(ReportTextMsg.ReservedStageByteLimit(transaction.StageMaximumLength));
                if (transaction.OriginEvidenceIdentity is { } originIdentity) Line(ReportTextMsg.RecordedProvenanceEvidenceIdentity(ReportQuotes.Code(originIdentity)));
                if (transaction.OriginEvidenceSources is { } originSources) Line(ReportTextMsg.DeclaredCapturedOriginSources(originSources));
                Version(ReportTextMsg.OriginalObjectText, transaction.Original);
                Version(ReportTextMsg.VerifiedStageObjectText, transaction.VerifiedStage);
                Version(ReportTextMsg.FinalizedStageObjectText, transaction.FinalizedStage);
                Version(ReportTextMsg.ManifestObjectText, transaction.Manifest);
                Version(ReportTextMsg.FinalizedProvenanceEvidenceText, transaction.OriginEvidence);
                foreach (var sidecar in transaction.Sidecars)
                {
                    Detail(ReportTextMsg.ReservedSidecarNotInspectedText(sidecar.Role), sidecar.Path);
                    Line(ReportTextMsg.SidecarByteLimit(sidecar.MaximumLength));
                    Line(sidecar.Identity is { } sidecarIdentity ? ReportTextMsg.RecordedSidecarIdentity(ReportQuotes.Code(sidecarIdentity)) :
                        ReportTextMsg.SidecarCreationIdentityNotRecorded);
                    Version(ReportTextMsg.SealedSidecarText(sidecar.Role), sidecar.Version);
                }
                Version(ReportTextMsg.ObservedPublicationObjectText, transaction.Published);
                Version(ReportTextMsg.ObservedRetiredObjectText, transaction.Retired);
                if (transaction.SecuritySnapshotSha256 is { } digest) Line(ReportTextMsg.SecurityProvenanceSnapshotSha256(digest));
            }
        }
        foreach (var content in job.ArchiveTransactions.ContentUpdates)
        {
            Line(ReportTextMsg.SameObjectArchiveUpdate(content.Nonce.ToString("N"), ArchiveContentUpdateFacts.SchemaVersion, content.Sequence, content.Phase.DisplayName()));
            Detail(ReportTextMsg.RetainedOriginalByteSnapshotNotInspectedText, content.SnapshotPath);
            Line(ReportTextMsg.RecipeUpdatesExistingFilesData);
            Line(ReportTextMsg.SnapshotByteLimit(content.SnapshotMaximumLength));
            if (content.SnapshotIdentity is { } identity) Line(ReportTextMsg.RecordedSnapshotIdentity(ReportQuotes.Code(identity)));
            if (content.Snapshot is { } snapshot) Line(ReportTextMsg.RetainedOriginalSha256(snapshot.Sha256));
            if (content.NativeTransactionId is { } transactionId) Line(ReportTextMsg.RecordedNativeTransaction(transactionId.ToString("D")));
            if (content.Published is { } published) Line(ReportTextMsg.RecordedCommittedObject(ReportQuotes.Code(published.Identity), published.Sha256));
        }
        foreach (var cleanup in job.ArchiveTransactions.ContentCleanups)
        {
            Line(ReportTextMsg.PrivateArchiveArtifactCleanup(cleanup.Nonce.ToString("N"), cleanup.Sequence, cleanup.Phase.DisplayName(), cleanup.DeletedCount, cleanup.Artifacts.Count));
            for (int i = 0; i < cleanup.Artifacts.Count; i++)
            {
                var artifact = cleanup.Artifacts[i];
                Detail(i < cleanup.DeletedCount ? ReportTextMsg.RecordedDeletedArtifactNotInspectedText : ReportTextMsg.RecordedRemainingArtifactNotInspectedText, artifact.Path);
                Line(ReportTextMsg.RecordedArtifactIdentity(ReportQuotes.Code(artifact.Version.Identity), artifact.Version.Sha256));
                Line(ReportTextMsg.SealedArtifactMetadataSha256(artifact.MetadataSha256));
            }
        }
        foreach (var recovery in job.ArchiveTransactions.ContentRecoveries)
        {
            Line(ReportTextMsg.ArchiveRecoveryLine(recovery.Nonce.ToString("N"), recovery.Sequence, recovery.Phase.DisplayName(), recovery.TargetState.DisplayName()));
            Line(ReportTextMsg.ReviewedArchiveIdentity(ReportQuotes.Code(recovery.Target.Identity), recovery.Target.Sha256));
            var catalog = job.ArchiveTransactions.ContentCleanups.SingleOrDefault(c => c.Nonce == recovery.Nonce);
            if (catalog is not null)
                for (int i = recovery.InitialCount; i < recovery.ReviewedCount; i++)
                    Detail((recovery.AbsentMask & (1u << i)) != 0 ? ReportTextMsg.ArtifactRecordedAbsentDuringRecoveryText :
                        ReportTextMsg.ArtifactRecordedDeletedDuringRecoveryText, catalog.Artifacts[i].Path);
        }
        foreach (var restoration in job.ArchiveTransactions.ContentRestorations)
        {
            Line(ReportTextMsg.ArchiveRestorationLine(restoration.Nonce.ToString("N"), ArchiveContentRestorationFacts.SchemaVersion, restoration.Sequence,
                restoration.Attempt, restoration.Phase.DisplayName()));
            Detail(ReportTextMsg.LinkedFreshRestoreJournalNotInspectedText, restoration.RestoreJournalPath);
            Line(ReportTextMsg.FreshRestoreTransaction(restoration.RestoreNonce.ToString("N"), restoration.NativeTransactionId.ToString("D")));
            Line(ReportTextMsg.ArchiveBeforeRestoration(ReportQuotes.Code(restoration.Before.Identity), restoration.Before.Sha256));
            Line(ReportTextMsg.ExpectedRestoredArchive(ReportQuotes.Code(restoration.Restored.Identity), restoration.Restored.Sha256));
            Line(ReportTextMsg.RestoredOriginEvidenceSha256(restoration.RestoredOriginSha256));
            Line(ReportTextMsg.FreshRestoreJobHasOwnRollbackSnapshot);
        }
        Line();
        if (deleted is not null)
            foreach (string path in deleted) Detail(ReportTextMsg.DeletedByCleanupText, path);
        if (kept is not null)
            foreach (string path in kept) Detail(ReportTextMsg.KeptAfterCleanupText, path);
        if (renameEffects is not null)
            foreach (var effect in renameEffects) Fact(ReportTextMsg.RenameReviewOutcomeText, ReportQuotes.Text(effect));
        foreach (string path in reviewedStaged)
            Detail(deleted?.Contains(path, PathUtil.SafetyComparer) == true
                ? ReportTextMsg.ReviewedStagedFileDeletedByCleanupText : ReportTextMsg.ReviewedStagedFileKeptText, path);
        foreach (string path in unreviewedStaged) Detail(ReportTextMsg.StagedFileNotCompletelyReviewedText, path);
        foreach (var copy in copies.Incomplete) Detail(deleted?.Contains(copy.Path, PathUtil.SafetyComparer) == true
            ? ReportTextMsg.IncompleteCopyDeletedByCleanupText : ReportTextMsg.IncompleteCopyKeptText, copy.Path, copy.Source);
        foreach (string path in copies.Differing) Detail(ReportTextMsg.DifferingCopyKeptText, path);
        foreach (var intent in job.OpenIntents)
        {
            if (job.IsReviewedAnalysisCopy && job.ReviewedCopyReceipts.Any(receipt => receipt.Step == intent.Step)) continue;
            Detail(ReportTextMsg.OpenStepSourceText(intent.Step, intent.Operation), intent.Path, intent.Target);
            if (intent.Staged is { } staged) Fact(ReportTextMsg.StagedPathText, ReportQuotes.Path(staged), indented: true);
            if (intent.Via is { } via) Fact(ReportTextMsg.TemporaryRenamePathText, ReportQuotes.Path(via), indented: true);
            if (intent.RecoveryPath is { } recovery)
                Fact(ReportTextMsg.RetainedReplacedDestinationText, ReportQuotes.Path(recovery), indented: true);
        }
        foreach (string path in job.StagingDirectories) Detail(ReportTextMsg.StagingDirectoryText, path);
        foreach (string path in sources) Detail(ReportTextMsg.RecordedSourceText, path);
        foreach (var fill in job.FillDirectories) Detail(ReportTextMsg.DirectCopyMappingText, fill.Source, fill.Destination);
        Line();
        Line(ReportTextMsg.KnownDetailRows(known, shown, known - shown));
        if (job.SourceCount > sources.Count)
            Line(ReportTextMsg.SourceRootsNotRetainedInReport(job.SourceCount - sources.Count));
        else if (job.SourceCount < 0)
            Line(ReportTextMsg.CompleteSourceRootCountNotReconstructed);
        if (stagedLimit || copies.LimitReached || job.FillDirectoriesCut)
            Line(ReportTextMsg.FurtherFilesMayExistBeyondReviewLimits);
        return text.ToString();
    }

    /// <summary>The kind in words. A later FileCat may have recorded one that this one does not know.</summary>
    private static LocalizedText KindOf(InterruptedJob job) => Enum.TryParse(job.Kind, out JobKind kind) && Enum.IsDefined(kind) && kind.ToString() == job.Kind
        ? kind.DisplayName() : LocalizedText.Of(MessageArg.Code(job.Kind));

    /// <summary>What became of a copy. An outcome that the journal lacks, or that this FileCat does not know, confirms nothing.</summary>
    private static LocalizedText OutcomeOf(ReviewedAnalysisCopyReceipt receipt) => ReportTextMsg.CopyReceiptOutcomeText(
        receipt.Outcome is { } outcome && Enum.IsDefined(outcome) ? outcome : StepOutcome.Uncertain);
}
