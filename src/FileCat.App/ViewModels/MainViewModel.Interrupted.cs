using System.Collections.Concurrent;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.App.Views;
using FileCat.App.Services;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly HashSet<string> _interruptedActions = new(PathUtil.SafetyComparer);
    private readonly Dictionary<string, RecoveryActionScope> _recoveryReviews = new(PathUtil.SafetyComparer);
    private sealed class RecoveryActionScope(MainViewModel owner, InterruptedJob job) : IDisposable
    {
        public readonly CancellationTokenSource StopSource = new();
        public readonly ConcurrentQueue<string> DeletedPaths = new();
        public readonly ConcurrentQueue<LocalizedText> RenameEffects = new();
        public RecoveryActionPhase Phase { get; private set; } = RecoveryActionPhase.Reviewing;
        public string JournalPath => job.JournalPath;
        public bool IsStorage => job.IsStorageTransform;
        public bool Stopped => StopSource.IsCancellationRequested;
        private Action? _authorityCheck;
        public void BindAuthority(Action check) => _authorityCheck = check;
        public void Check()
        {
            owner.CheckSessionAction();
            _authorityCheck?.Invoke();
            StopSource.Token.ThrowIfCancellationRequested();
        }
        public void SetPhase(RecoveryActionPhase phase, string status)
        {
            Phase = phase;
            owner.Operations.AnnounceRecovery(status);
            owner.Operations.Interrupted.FirstOrDefault(row => PathUtil.SafetyComparer.Equals(row.Job.JournalPath, job.JournalPath))
                ?.SetActionPhase(phase, status);
        }
        public void Stop()
        {
            if (Phase is RecoveryActionPhase.Idle or RecoveryActionPhase.Submitted or RecoveryActionPhase.Completed) return;
            StopSource.Cancel();
            SetPhase(Phase, Phase == RecoveryActionPhase.Applying
                ? InterruptedMsg.StoppingAfterCurrentSafeStepCompleted
                : InterruptedMsg.StoppingReviewNoChangesHaveApproved);
        }
        public void Dispose() => StopSource.Dispose();
    }

    private async Task PreserveStoppedRecoveryAsync(InterruptedJob job, RecoveryActionScope scope, InterruptedReview? review)
    {
        if (!EditSessionsActive || review is null || scope.Phase != RecoveryActionPhase.Applying) return;
        try
        {
            bool changed = !scope.DeletedPaths.IsEmpty || !scope.RenameEffects.IsEmpty;
            string report = await Task.Run(() => RecoveryReviewRecord.Capture(() => InterruptedRecoveryReport.Format(job,
                changed ? InterruptedMsg.StoppedAfterCleanupText : InterruptedMsg.StoppedBeforeChangesText,
                review.Staged.Select(s => s.Path).ToArray(), review.Unreviewed, review.Copies, review.Limited,
                deleted: scope.DeletedPaths.ToArray(), renameEffects: scope.RenameEffects.ToArray())));
            var record = RecoveryReviewRecord.Of(job,
                changed ? RecoveryReviewAction.StoppedCleanupEffectsRetained : RecoveryReviewAction.StoppedBeforeChanges, report);
            using var recovery = Services.Jobs.BeginRecovery(job);
            await MutationIoAsync(job.JournalPath, () =>
            { recovery.Verify(); RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, CheckSessionAction);
            Operations.AddReviewedRecovery(record);
            Notify(changed
                ? InterruptedMsg.RecoveryCleanupStoppedAfterSafeStepText
                : InterruptedMsg.RecoveryReviewStoppedBeforeChangesJournalText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            if (EditSessionsActive)
                Notify(InterruptedMsg.RecoveryStoppedJournalRemainsOpenReviewText(ErrorText.ForPeople(ex)), true);
        }
    }

    private bool TryBeginRecoveryAction(InterruptedJob job, out RecoveryActionScope scope)
    {
        scope = null!;
        if (!EditSessionsActive || !_interruptedActions.Add(job.JournalPath)) return false;
        scope = new RecoveryActionScope(this, job);
        _recoveryReviews.Add(job.JournalPath, scope);
        scope.SetPhase(RecoveryActionPhase.Reviewing, InterruptedMsg.ReviewingRecoverySources);
        return true;
    }

    private void EndRecoveryAction(RecoveryActionScope scope)
    {
        _recoveryReviews.Remove(scope.JournalPath);
        _interruptedActions.Remove(scope.JournalPath);
        scope.SetPhase(RecoveryActionPhase.Idle, scope.Phase == RecoveryActionPhase.Completed
            ? scope.IsStorage ? InterruptedMsg.StorageReviewFinishedDurableEvidenceRetained : InterruptedMsg.RecoveryCleanupFinishedReportRetained
            : scope.IsStorage ? scope.Stopped ? InterruptedMsg.StorageReviewStoppedRetainedEvidenceRemains : InterruptedMsg.StorageReviewClosedNoAcknowledgmentImplied
            : scope.Phase == RecoveryActionPhase.Submitted
            ? InterruptedMsg.RecoveryActionSubmittedCheckItsOperation
            : scope.Stopped ? InterruptedMsg.ReviewStoppedAnyCompletedCleanupKept
            : scope.Phase == RecoveryActionPhase.Applying
                ? InterruptedMsg.ReviewedCleanupEndedAnyCompletedChanges
                : InterruptedMsg.ReviewClosedWithoutApprovalRecoveryJournal);
        scope.Dispose();
    }

    internal void StopInterruptedReview(InterruptedJob job)
    {
        if (_recoveryReviews.TryGetValue(job.JournalPath, out var scope)) scope.Stop();
    }
    private sealed record InterruptedReview(IReadOnlyList<JournalRecovery.StagedFileReview> Staged, IReadOnlyList<string> Unreviewed, CopyReview Copies, bool Limited);
    private sealed record PartialCleanupResult(int Deleted, IReadOnlyList<string> DeletedPaths, IReadOnlyList<string> Kept);

    private async Task<InterruptedJob> RefreshArchiveRecoveryAsync(InterruptedJob job, RecoveryActionScope scope) =>
        job with { ArchiveTransactions = await MutationIoAsync(job.JournalPath,
            () => JournalRecovery.ReadArchiveTransactions(job.JournalPath), scope.Check) };

    private async Task<InterruptedReview> ReviewInterruptedAsync(InterruptedJob job, RecoveryActionScope scope)
    {
        // Archive and reviewed-copy destinations are evidence only for the generic recovery route.
        if (job.ArchiveTransactions.HasRecords || job.HasLegacyZipRecovery || job.IsReviewedAnalysisCopy || job.IsReviewedLocalCopy)
            return new([], [], new([], [], false), false);
        var paths = new HashSet<string>(PathUtil.SafetyComparer); bool limited = false;
        foreach (var dir in job.StagingDirectories.Distinct(PathUtil.SafetyComparer))
        {
            var found = await MutationIoAsync(dir, () => JournalRecovery.FindStagedLeftovers(job with { StagingDirectories = [dir], OpenIntents = [] }, 1000, scope.Check), scope.Check);
            foreach (var path in found) { if (paths.Count == 1000) { limited = true; break; } paths.Add(path); }
            if (found.Count == 1000) limited = true;
            if (limited) break;
        }
        foreach (var intent in job.OpenIntents)
        {
            scope.Check(); if (intent.Staged is not { } path) continue;
            if (paths.Count == 1000) { limited = true; break; }
            if (await MutationIoAsync(path, () => File.Exists(path), scope.Check)) paths.Add(path);
        }
        var staged = new List<JournalRecovery.StagedFileReview>(); var unreviewed = new List<string>();
        long remaining = JournalRecovery.StagedReviewByteLimit;
        foreach (var path in paths)
        {
            var version = await MutationIoAsync(path, () => JournalRecovery.ReviewStagedFile(path, Services.Providers.For(Location.FileSystem(path)), scope.Check, remaining), scope.Check);
            if (version is null) unreviewed.Add(path); else { staged.Add(version); remaining -= version.Length; }
        }
        var incomplete = new List<IncompleteCopy>(); var differing = new List<string>(); bool copiesLimited = job.FillDirectoriesCut;
        // Each destination has its own admission. Cross-device source/destination atomicity remains a separate concern.
        foreach (var group in job.FillDirectories.GroupBy(f => f.Destination, PathUtil.SafetyComparer))
        {
            if (incomplete.Count + differing.Count >= 1000) { copiesLimited = true; break; }
            var copies = await MutationIoAsync(group.Key, () => JournalRecovery.ReviewCopies(job with { FillDirectories = group.ToList() }, 1000 - incomplete.Count - differing.Count, scope.Check), scope.Check);
            incomplete.AddRange(copies.Incomplete); differing.AddRange(copies.Differing); copiesLimited |= copies.LimitReached;
        }
        return new(staged, unreviewed, new CopyReview(incomplete, differing, copiesLimited), limited);
    }

    private static LocalizedText StagedReviewNotes(InterruptedReview review) => DialogText.Paragraphs(
        review.Unreviewed.Count > 0 ? Fmt.Lines(InterruptedMsg.StagedFilesNotReviewedText, InterruptedJobText.Bullets(review.Unreviewed)) : null,
        review.Limited ? InterruptedMsg.StagedReviewReachedLimitText : null);

    private async Task<PartialCleanupResult> DeleteInterruptedPartialsAsync(InterruptedReview review, RecoveryActionScope scope)
    {
        int deleted = 0; var deletedPaths = new List<string>(); var kept = new List<string>(review.Unreviewed);
        foreach (var version in review.Staged)
        {
            var result = await MutationIoAsync(version.Path, () =>
            {
                bool removed = JournalRecovery.DeleteReviewedStagedFile(version, Services.Providers.For(Location.FileSystem(version.Path)), scope.Check);
                if (removed) scope.DeletedPaths.Enqueue(version.Path);
                return (Removed: removed, Exists: !removed && File.Exists(version.Path));
            }, scope.Check);
            if (result.Removed) { deleted++; deletedPaths.Add(version.Path); }
            else if (result.Exists) kept.Add(version.Path);
        }
        foreach (var copy in review.Copies.Incomplete)
        {
            var result = await MutationIoAsync(copy.Path, () =>
            {
                int count = JournalRecovery.DeleteIncompleteCopies([copy], out var files, scope.Check);
                if (count > 0) scope.DeletedPaths.Enqueue(copy.Path);
                return (Count: count, Kept: files);
            }, scope.Check);
            deleted += result.Count;
            if (result.Count > 0) deletedPaths.Add(copy.Path);
            kept.AddRange(result.Kept);
        }
        return new(deleted, deletedPaths.Distinct(PathUtil.SafetyComparer).ToList(), kept.Distinct(PathUtil.SafetyComparer).ToList());
    }

    public Task<bool> ReviewNewInterruptedTransferAsync(InterruptedJob job) => RunInterruptedOwnedAsync(job, newTransfer: true);

    private async Task<bool> RunInterruptedOwnedAsync(InterruptedJob job, bool newTransfer = false)
    {
        if (job.ContinuationReserved || job.JournalDamaged)
        { Notify(InterruptedMsg.OldJournalHasContinuationReservationDamagedText, true); return false; }
        if (job.IsReviewedLocalCopy) { Notify(InterruptedMsg.StartFreshCopyFromPanelsToText); return false; }
        if (!TryBeginRecoveryAction(job, out var scope)) return false;
        bool submitted = false;
        InterruptedReview? reviewed = null;
        try
        {
            scope.Check();
            if (!await MutationIoAsync(job.JournalPath, () => Services.Jobs.IsInterrupted(job, scope.StopSource.Token), scope.Check)) return false;
            job = await RefreshArchiveRecoveryAsync(job, scope);
            if (job.ArchiveTransactions.HasRecords) { Notify(InterruptedMsg.ArchiveReviewRequiredText, true); return false; }
            if (job.Kind is not (nameof(JobKind.Copy) or nameof(JobKind.Move))) return false;
            if (!newTransfer && !job.CanContinueTransfer)
            { Notify(job.TransferIntentProblem ?? InterruptedMsg.OptionsIncompleteReviewNewTransferText, true); return false; }
            var kind = job.Kind == nameof(JobKind.Move) ? JobKind.Move : JobKind.Copy;
            if (RecoverableTransferIntent.LocalDestination(job.Destination) is not { } destination)
            { Notify(InterruptedMsg.LocalDestinationThisOperationNotRecordedText); return false; }
            if (job.SourceCount is <= 0 or > RecoverableTransferIntent.RootLimit)
            { Notify(InterruptedMsg.SourceSelectionExceedsCompleteRecoveryReviewText, true); return false; }
            var paths = await MutationIoAsync(job.JournalPath, () => JournalRecovery.LoadSources(job), scope.Check);
            if (paths is null) { Notify(InterruptedMsg.NotAllSourceItemsThisOperationText); return false; }
            if (paths.Any(path => !RecoverableTransferIntent.ValidPath(path)))
            { Notify(InterruptedMsg.RecordedSourcePathInvalidSelectSourcesText, true); return false; }
            var intent = newTransfer ? null : job.TransferIntent;
            if (intent is not null && !intent.MatchesSources(paths))
            { Notify(InterruptedMsg.SourceManifestNoLongerMatchesRecordedText, true); return false; }
            var sources = new List<ItemRef>(); var sourceReviews = new Dictionary<ItemRef, SourcePathReview>();
            var sourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>();
            long sourceBytes = JournalRecovery.StagedReviewByteLimit; int sourceItems = 1000;
            for (int index = 0; index < paths.Count; index++)
            {
                string path = paths[index];
                var version = await MutationIoAsync(path, () => SourcePathReview.Capture(path, Services.Jobs.FileOperations, scope.Check), scope.Check);
                if (version is not null)
                {
                    var local = ItemRef.ForFileSystemPath(path, version.Info.IsDirectory ? EntryKind.Directory : EntryKind.File);
                    var item = new ItemRef(local.Parent, local.Name, local.Kind) { RelativeFolder = intent?.Roots[index].RelativeFolder };
                    var provider = Services.Providers.For(Location.FileSystem(path));
                    var tree = await MutationIoAsync(path, () => FileTreeReview.Capture(path, Services.Jobs.FileOperations, provider, scope.Check, sourceBytes, sourceItems, allowLinks: true), scope.Check);
                    if (tree is null || !tree.Items.First(i => i.Path == path).Version.Equals(version))
                    { Notify(InterruptedMsg.SourceCouldNotCompletelyReviewedOldText, true); return false; }
                    sourceTrees[item] = new(tree, provider); sourceBytes -= tree.Bytes; sourceItems -= tree.Items.Count;
                    sources.Add(item); sourceReviews[item] = version;
                }
            }
            if (sources.Count == 0) { Notify(InterruptedMsg.NoSourceItemsFoundText(kind)); return false; }
            string? newName = intent?.NewName;
            var options = intent?.RecoveryOptions() ?? new TransferOptions { Conflicts = ConflictPolicy.Skip };
            var mode = intent?.Mode ?? QueueMode.Start;
            if (newTransfer)
            {
                scope.SetPhase(RecoveryActionPhase.AwaitingApproval, InterruptedMsg.ChooseReviewNewTransfer);
                string initialDestination = job.SourceCount == 1 && job.NewName is { Length: > 0 } oldName && PathUtil.ValidateNewName(oldName) is null
                    ? Path.Combine(destination.Path, oldName) : AppendSeparator(destination.Path);
                var draft = await OperationDialogs.ShowTransferAsync(this, new TransferDialogInput(kind, sources, SizeSummary(sources), initialDestination,
                    InterruptedMsg.RecordedDestinationText, 0, false)
                {
                    BaseLocation = destination,
                    InitialLocation = destination,
                    RecoveryReviewNotice = Fmt.Sentences(job.TransferIntentProblem ?? InterruptedMsg.OriginalOptionsIncompleteText, InterruptedMsg.NewTransferNoticeText),
                }, scope.StopSource.Token);
                scope.Check();
                if (draft is null) return false;
                if (draft.ResolvedDestination is not { IsFileSystem: true } newDestination)
                { Notify(InterruptedMsg.ChooseLocalDestinationThisReviewedTransferText, true); return false; }
                destination = newDestination;
                newName = draft.NewName;
                options = draft.Options;
                mode = draft.Queue ? QueueMode.Queue : QueueMode.Start;
            }
            scope.SetPhase(RecoveryActionPhase.Reviewing, InterruptedMsg.ReviewingStagedFilesSourceChanges);
            var review = reviewed = await ReviewInterruptedAsync(job, scope);
            var partial = review.Staged.Select(s => s.Path).Concat(review.Copies.Incomplete.Select(i => i.Path)).ToList();
            var message = DialogText.Paragraphs(
                Fmt.Sentences(InterruptedMsg.RecordedRootsForReviewText(job.TitleText, sources.Count, job.SourceCount),
                    newTransfer ? InterruptedMsg.NewTransferMappingText : InterruptedMsg.RecordedMappingPreservedText),
                InterruptedJobText.TransferReview(kind, destination, sources, newName, options, mode, continuing: !newTransfer),
                partial.Count > 0 ? Fmt.Lines(InterruptedMsg.PartialFilesDeletedFirstText(partial.Count), InterruptedJobText.Bullets(partial)) : null,
                InterruptedJobText.CopyNotes(review.Copies), StagedReviewNotes(review));
            string action = newTransfer ? InterruptedMsg.StartNewTransfer(kind) : InterruptedMsg.ContinueTransfer(kind);
            bool consequential = newTransfer || kind == JobKind.Move || partial.Count > 0 || options.Conflicts is
                ConflictPolicy.Replace or ConflictPolicy.ReplaceIfNewer or ConflictPolicy.KeepBothRenameExisting;
            var highlights = InterruptedJobText.ApprovalHighlights(kind, destination, sources,
                job.SourceCount, newName, options, mode, newTransfer);
            var warnings = InterruptedJobText.ApprovalWarnings(kind, sources.Count, job.SourceCount,
                options, newTransfer, partial.Count,
                review.Unreviewed.Count, review.Copies.Differing.Count,
                review.Limited || review.Copies.LimitReached);
            scope.SetPhase(RecoveryActionPhase.AwaitingApproval, InterruptedMsg.AwaitingApprovalReviewedRecoveryPlan);
            bool approved = Dialogs is OverlayDialogService overlay
                ? await overlay.ConfirmWithCancellationAsync(action, message, action, consequential,
                    scope.StopSource.Token, highlights, collapseDetails: true, warnings: warnings)
                : await Dialogs.ConfirmAsync(action, message, action, danger: consequential);
            scope.Check();
            if (!approved) return false;
            if (!await InterruptedSourcesStillReviewedAsync(sourceReviews, sourceTrees, scope)) return false;
            var childRequest = new JobRequest { Kind = kind, Sources = sources, Destination = destination, NewName = newName,
                ExpectedSources = sourceReviews, ExpectedSourceTrees = sourceTrees, Options = options, Mode = mode };
            using var continuation = Services.Jobs.BeginContinuation(job, childRequest);
            scope.BindAuthority(continuation.Verify);
            scope.SetPhase(RecoveryActionPhase.Applying, InterruptedMsg.ApplyingReviewedCleanupCompletedChangesKept);
            scope.Check(); var result = await DeleteInterruptedPartialsAsync(review, scope);
            if (result.Kept.Count > 0)
                await Dialogs.AlertAsync(action, Fmt.Lines(InterruptedMsg.KeptFilesUsePolicyText, InterruptedJobText.Bullets(result.Kept)));
            scope.Check();
            continuation.Verify();
            if (!await InterruptedSourcesStillReviewedAsync(sourceReviews, sourceTrees, scope)) return false;
            string report = await Task.Run(() => RecoveryReviewRecord.Capture(() => InterruptedRecoveryReport.Format(job,
                newTransfer ? InterruptedMsg.NewTransferApprovedText : InterruptedMsg.ContinuationApprovedText,
                review.Staged.Select(s => s.Path).ToArray(), review.Unreviewed, review.Copies, review.Limited,
                result.DeletedPaths, result.Kept, allSources: paths)));
            string recordedReview = "\n\n" + RecoveryReviewRecord.Capture(() =>
                InterruptedJobText.TransferReview(kind, destination, sources, newName, options, mode, continuing: !newTransfer));
            if ((long)report.Length + recordedReview.Length > RecoveryReviewStore.MaxReportCharacters)
                throw Fault.New<InvalidDataException>(InterruptedMsg.ReviewedTransferReportExceedsRetentionBudgetText);
            report += "\n" + RecoveryReviewRecord.Capture(() => InterruptedMsg.ReviewedTransferChoices) + recordedReview;
            var record = RecoveryReviewRecord.Of(job,
                newTransfer ? RecoveryReviewAction.ReviewedNewTransfer : RecoveryReviewAction.ContinuedRecordedTransfer, report);
            await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, scope.Check);
            Operations.AddReviewedRecovery(record);
            // The assigned child has a durable begin and lineage before its worker can mutate anything.
            // The predecessor is disposed while its exclusive claim and mutation owner are still held.
            scope.Check();
            Services.Jobs.SubmitContinuation(continuation);
            submitted = true;
            scope.SetPhase(RecoveryActionPhase.Submitted, InterruptedMsg.NewOperationSubmittedUseItsOwn);
            record = record with { ClosureConfirmed = true };
            try
            {
                await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, CheckSessionAction);
                Operations.AddReviewedRecovery(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { Notify(InterruptedMsg.OldJournalClosedButSavedReportText(ErrorText.ForPeople(ex)), true); }
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!submitted) await PreserveStoppedRecoveryAsync(job, scope, reviewed);
            return submitted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        { if (EditSessionsActive) Notify(InterruptedMsg.CannotContinueThisOperationDetailOldText(ErrorText.ForPeople(ex)), true); return submitted; }
        finally { EndRecoveryAction(scope); }
    }

    private async Task<bool> InterruptedSourcesStillReviewedAsync(IReadOnlyDictionary<ItemRef, SourcePathReview> reviews, IReadOnlyDictionary<ItemRef, ReviewedSourceTree> trees, RecoveryActionScope scope)
    {
        foreach (var (item, reviewed) in reviews)
        {
            var path = item.FileSystemPath!;
            var tree = trees[item];
            if (await MutationIoAsync(path, () => reviewed.Matches(path, Services.Jobs.FileOperations, scope.Check) &&
                tree.Tree.Matches(Services.Jobs.FileOperations, tree.Provider, scope.Check), scope.Check)) continue;
            Notify(InterruptedMsg.SourceChangedCouldNotCheckedWhileText, true);
            return false;
        }
        return true;
    }

    internal async Task<bool> CleanupInterruptedAsync(InterruptedJob job)
    {
        if (job.ContinuationReserved || job.JournalDamaged)
        { Notify(InterruptedMsg.OldJournalReservedInspectBeforeCleanupText, true); return false; }
        if (job.IsReviewedAnalysisCopy || job.IsReviewedLocalCopy) { Notify(InterruptedMsg.UseReviewReportToInspectCopyText); return false; }
        if (job.IsPermissions) { Notify(InterruptedMsg.OpenPermissionChangesReportThenInspectText); return false; }
        if (job.IsStorageTransform) { Notify(InterruptedMsg.UseReviewStorageChangesStorageHistoryText); return false; }
        if (!TryBeginRecoveryAction(job, out var scope)) return false;
        InterruptedReview? reviewed = null;
        try
        {
            if (!await MutationIoAsync(job.JournalPath, () => Services.Jobs.IsInterrupted(job, scope.StopSource.Token), scope.Check)) return false;
            job = await RefreshArchiveRecoveryAsync(job, scope);
            if (job.ArchiveTransactions.HasRecords) return await CleanupArchiveRetainedAsync(job, scope);
            if (job.HasLegacyZipRecovery)
            {
                Notify(InterruptedRecoveryReport.LegacyZipReviewWarning, true);
                return false;
            }
            using var recovery = Services.Jobs.BeginRecovery(job);
            scope.BindAuthority(recovery.Verify);
            var review = reviewed = await ReviewInterruptedAsync(job, scope);
            var renames = new List<JournalRecovery.RenameReview>(); var unreviewedRenames = new List<string>(); bool renameLimited = false;
            long renameBytes = JournalRecovery.StagedReviewByteLimit; int renameItems = 1000;
            foreach (var intent in job.OpenIntents.Where(i => i.Operation == JobJournal.RenameViaOp && i.Via is not null))
            {
                if (renames.Count + unreviewedRenames.Count == 1000) { renameLimited = true; break; }
                var version = await MutationIoAsync(intent.Via!, () => JournalRecovery.ReviewRename(intent, Services.Jobs.FileOperations, Services.Providers.For(Location.FileSystem(intent.Via!)), scope.Check, renameBytes, renameItems), scope.Check);
                if (version is null) unreviewedRenames.Add(intent.Via!);
                else { renames.Add(version); renameBytes -= version.Bytes; renameItems -= version.Items.Count; }
            }
            var partial = review.Staged.Select(s => s.Path).Concat(review.Copies.Incomplete.Select(c => c.Path)).ToList();
            bool unresolvedRemoteUpload = InterruptedRecoveryReport.HasUnreviewedRemoteUpload(job);
            var replacementRecovery = job.OpenIntents.Where(i => i.RecoveryPath is not null)
                .Select(i => i.RecoveryPath!).Distinct(PathUtil.SafetyComparer).Take(10).ToArray();
            var intents = job.OpenIntents.Where(i => i.Operation != JobJournal.RenameViaOp).Take(10).Select(i => i.Target is null
                ? InterruptedMsg.StepAtPathText(i.Operation, PathValue.Local(i.Path))
                : InterruptedMsg.StepFromToText(i.Operation, PathValue.Local(i.Path), PathValue.Local(i.Target)));
            var message = DialogText.Paragraphs(
                partial.Count > 0 ? Fmt.Lines(InterruptedMsg.PartialFilesWillBeDeletedText, InterruptedJobText.Bullets(partial)) : InterruptedMsg.NoPartialFilesRemainText,
                InterruptedJobText.CopyNotes(review.Copies), StagedReviewNotes(review),
                unresolvedRemoteUpload ? InterruptedRecoveryReport.RemoteUploadReviewWarning(job) : null,
                renames.Count > 0 ? Fmt.Lines(InterruptedMsg.RenamesWillBeFinishedText, InterruptedJobText.Bullets([.. renames.Select(r =>
                    Fmt.Route(DialogText.WholePath(r.Intent.Path), DialogText.WholePath(r.Intent.Target!)))])) : null,
                unreviewedRenames.Count > 0 ? Fmt.Lines(InterruptedMsg.RenamePathsNotVerifiedText, InterruptedJobText.Bullets(unreviewedRenames)) : null,
                renameLimited ? InterruptedMsg.RenameReviewReachedLimitText : null,
                replacementRecovery.Length > 0 ? Fmt.Lines(InterruptedMsg.ReplacedOriginalsMayRemainText, InterruptedJobText.Bullets(replacementRecovery)) : null,
                Fmt.Lines(InterruptedMsg.StepsInProgressText, Fmt.Bullets(intents)));
            var action = (renames.Count > 0, partial.Count > 0) switch
            {
                (true, true) => InterruptedMsg.FinishRenamesAndDeleteText,
                (true, false) => InterruptedMsg.FinishRenamesText,
                (false, true) => InterruptedMsg.DeletePartialFilesText,
                _ => unresolvedRemoteUpload ? InterruptedMsg.KeepRemoteUploadText : DialogContractsMsg.OkText,
            };
            var highlights = new List<OverlayLine>
            {
                Fmt.LabelValue(InterruptedMsg.ActionText, action),
                InterruptedMsg.PartialFilesToDeleteText(partial.Count),
                InterruptedMsg.RenamesToFinishText(renames.Count),
                renameLimited ? InterruptedMsg.RenamePathsNeedReviewLimitedText(unreviewedRenames.Count) : InterruptedMsg.RenamePathsNeedReviewText(unreviewedRenames.Count),
            };
            if (unresolvedRemoteUpload)
            {
                highlights.Add(InterruptedMsg.RemoteUploadNotDeletedText);
                AddRemoteUpload(highlights, job);
            }
            scope.SetPhase(RecoveryActionPhase.AwaitingApproval, InterruptedMsg.AwaitingApprovalReviewedCleanup);
            bool approved = Dialogs is OverlayDialogService overlay
                ? await overlay.ConfirmWithCancellationAsync(InterruptedMsg.InterruptedOperation, message, action,
                    partial.Count > 0 || renames.Count > 0 || unresolvedRemoteUpload, scope.StopSource.Token, highlights)
                : await Dialogs.ConfirmAsync(InterruptedMsg.InterruptedOperation, message, action, danger: partial.Count > 0 || renames.Count > 0 || unresolvedRemoteUpload);
            scope.Check();
            if (!approved) return false;
            scope.SetPhase(RecoveryActionPhase.Applying, InterruptedMsg.ApplyingReviewedCleanupCompletedChangesKept);
            scope.Check(); var result = await DeleteInterruptedPartialsAsync(review, scope);
            int renamed = 0; var notRenamed = new List<LocalizedText>(); var renameEffects = new List<LocalizedText>();
            bool unresolvedRenames = renameLimited || unreviewedRenames.Count > 0;
            foreach (var rename in renames)
            {
                var outcome = await MutationIoAsync(rename.Intent.Via!, () =>
                {
                    var result = JournalRecovery.FinishReviewedRename(rename, Services.Jobs.FileOperations,
                        Services.Providers.For(Location.FileSystem(rename.Intent.Via!)), scope.Check);
                    if (result.Resolved)
                        scope.RenameEffects.Enqueue(RenameEffect(rename, result.Finished > 0));
                    return result;
                }, scope.Check);
                renamed += outcome.Finished; notRenamed.AddRange(outcome.Report); unresolvedRenames |= !outcome.Resolved;
                if (outcome.Resolved)
                    renameEffects.Add(RenameEffect(rename, outcome.Finished > 0));
                else renameEffects.AddRange(outcome.Report);
            }
            renameEffects.AddRange(unreviewedRenames.Select(path => InterruptedMsg.TemporaryRenamePathNotVerifiedText(PathValue.Local(path))));
            if (result.Kept.Count > 0) await Dialogs.AlertAsync(InterruptedMsg.InterruptedOperation, Fmt.Lines(InterruptedMsg.KeptFilesText, InterruptedJobText.Bullets(result.Kept)));
            scope.Check();
            if (notRenamed.Count > 0) await Dialogs.AlertAsync(InterruptedMsg.InterruptedRename, Fmt.Lines([.. notRenamed.Take(20)]));
            scope.Check();
            var recordedSources = await MutationIoAsync(job.JournalPath, () => JournalRecovery.LoadSources(job), scope.Check);
            string report = await Task.Run(() => RecoveryReviewRecord.Capture(() => InterruptedRecoveryReport.Format(job,
                unresolvedRenames ? InterruptedMsg.CleanupLeftRenameText
                    : unresolvedRemoteUpload ? InterruptedMsg.CleanupLeftRemoteUploadText
                    : InterruptedMsg.CleanupReviewedText,
                review.Staged.Select(s => s.Path).ToArray(), review.Unreviewed, review.Copies, review.Limited || renameLimited,
                result.DeletedPaths, result.Kept, renameEffects, recordedSources)));
            var record = RecoveryReviewRecord.Of(job, unresolvedRenames || unresolvedRemoteUpload
                ? RecoveryReviewAction.CleanupAttemptedRecoveryOpen : RecoveryReviewAction.ReviewedCleanup, report);
            await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, scope.Check);
            Operations.AddReviewedRecovery(record);
            if (unresolvedRenames || unresolvedRemoteUpload)
            {
                Notify(unresolvedRenames
                    ? InterruptedMsg.RecordedRenamePathsRemainUnresolvedOldText
                    : InterruptedMsg.RemoteUploadStillNeedsInspectionLocalText, true);
                if (renames.Count > 0) RefreshAll();
                return false;
            }
            scope.Check();
            scope.SetPhase(RecoveryActionPhase.Submitted, InterruptedMsg.FinalizingRecoveryTrackingCompletedCleanupKept);
            bool closed = await MutationIoAsync(job.JournalPath, () => recovery.TryClose(
                InterruptedMsg.ReviewedCleanupResolutionText(Fmt.List(
                    [InterruptedMsg.PartialFilesDeletedText(result.Deleted), InterruptedMsg.RenamesFinishedText(renamed)], ListKind.Plain))), CheckSessionAction);
            if (closed)
            {
                record = record with { ClosureConfirmed = true };
                try
                {
                    await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, CheckSessionAction);
                    Operations.AddReviewedRecovery(record);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { Notify(InterruptedMsg.CleanupClosedTrackingButSavedReportText(ErrorText.ForPeople(ex)), true); }
            }
            Notify(closed ? Fmt.Clauses(InterruptedMsg.RemovedPartialFilesText(result.Deleted), InterruptedMsg.FinishedRenamesText(renamed)) : InterruptedMsg.OldJournalNotClosedText, !closed);
            if (renames.Count > 0) RefreshAll();
            return closed;
        }
        catch (OperationCanceledException)
        {
            await PreserveStoppedRecoveryAsync(job, scope, reviewed);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        { if (EditSessionsActive) Notify(InterruptedMsg.CleanupCouldNotFinishDetailSomeText(ErrorText.ForPeople(ex)), true); return false; }
        finally { EndRecoveryAction(scope); }
    }

    /// <summary>What a reviewed rename did: the item has its new name now, or its original one.</summary>
    private static LocalizedText RenameEffect(JournalRecovery.RenameReview rename, bool finished) => finished
        ? InterruptedMsg.MovedTemporaryToTargetText(PathValue.Local(rename.Intent.Via), PathValue.Local(rename.Intent.Target))
        : InterruptedMsg.RestoredTemporaryToOriginalText(PathValue.Local(rename.Intent.Via), PathValue.Local(rename.Intent.Path));

    /// <summary>What an interrupted upload may have left on the server: how its temporary names begin, and up to three targets.</summary>
    private static void AddRemoteUpload(List<OverlayLine> highlights, InterruptedJob job)
    {
        if (InterruptedRecoveryReport.ExpectedRemoteStagePrefix(job) is { } prefix)
            highlights.Add(InterruptedMsg.CandidateTemporaryNamesText(prefix));
        var targets = InterruptedRecoveryReport.RemoteUploadTargets(job);
        foreach (string target in targets.Take(3)) highlights.Add(InterruptedMsg.RemoteTargetText(new PathValue(target, PathSyntax.Slash)));
        if (targets.Count == 4) highlights.Add(InterruptedMsg.MoreRemoteTargetsText);
    }

    internal async Task<ReportWindow?> ShowInterruptedReportAsync(InterruptedJob job)
    {
        if (job.IsStorageTransform) return await ShowStorageHistoryReportAsync(job);
        if (job.IsPermissions)
        {
            if (PermissionChangeRefusal() is not null) return null;
            var window = new ReportWindow(InterruptedMsg.InterruptedPermissionsText, InterruptedMsg.PermissionsOwnership,
                _ => Task.FromResult(PermissionOperationReport.Interrupted(job)), Services.Jobs);
            if (job.PermissionReview is { ServerPath: false } evidence)
            {
                var targets = evidence.Calls.GroupBy(call => call.Target)
                    .Where(group => group.Key >= 0 && group.Key < job.Sources.Count && group.Select(call => call.IdentityDigest).Distinct().Count() == 1)
                    .Select(group => (group.Key, Path.GetFileName(Path.TrimEndingDirectorySeparator(job.Sources[group.Key])))).ToArray();
                window.AddPermissionReviewTargets(targets, (index, ct) => InspectRecoveredPermissionsAsync(
                    job.Sources[index], evidence.Calls.First(call => call.Target == index).IdentityDigest, ct));
            }
            window.Show();
            return window;
        }
        if (!TryBeginRecoveryAction(job, out var scope)) return null;
        try
        {
            if (!await MutationIoAsync(job.JournalPath, () => Services.Jobs.IsInterrupted(job, scope.StopSource.Token), scope.Check))
            { Notify(InterruptedMsg.ThisRecoveryJournalNoLongerAvailableText, true); return null; }
            job = await RefreshArchiveRecoveryAsync(job, scope);
            var review = await ReviewInterruptedAsync(job, scope);
            var recordedSources = await MutationIoAsync(job.JournalPath, () => JournalRecovery.LoadSources(job), scope.Check);
            string report = await Task.Run(() => InterruptedRecoveryReport.Format(job, InterruptedMsg.InspectionOnlyText,
                review.Staged.Select(s => s.Path).ToArray(), review.Unreviewed, review.Copies, review.Limited,
                allSources: recordedSources));
            scope.Check();
            var window = new ReportWindow(InterruptedMsg.InterruptedRecoveryReportText, job.TitleText,
                _ => Task.FromResult(report), Services.Jobs);
            window.Show();
            return window;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        { if (EditSessionsActive) Notify(InterruptedMsg.RecoveryReportCouldNotOpenedDetailText(ErrorText.ForPeople(ex)), true); return null; }
        finally { EndRecoveryAction(scope); }
    }

    internal async Task<bool> MarkInterruptedReviewedAsync(InterruptedJob job)
    {
        if (job.ContinuationReserved || job.JournalDamaged)
        { Notify(InterruptedMsg.InspectContinuationChildRetainedJournalBeforeText, true); return false; }
        if (job.IsReviewedLocalCopy) { Notify(InterruptedMsg.CopyJournalRemainsAvailableReviewReportText); return false; }
        if (job.IsStorageTransform) { Notify(InterruptedMsg.UseReviewStorageChangesToInspectText); return false; }
        if (job.IsPermissions) { Notify(InterruptedMsg.UseReviewPermissionChangesToInspectText); return false; }
        if (Dialogs.IsOpen)
        {
            Notify(InterruptedMsg.FinishCancelOpenDialogBeforeMarkingText);
            return false;
        }
        if (!TryBeginRecoveryAction(job, out var scope)) return false;
        try
        {
            if (!await MutationIoAsync(job.JournalPath, () => Services.Jobs.IsInterrupted(job, scope.StopSource.Token), scope.Check)) return false;
            job = await RefreshArchiveRecoveryAsync(job, scope);
            if (job.ArchiveTransactions.RequiresReview) { Notify(InterruptedMsg.ArchiveReviewRequiredText, true); return false; }
            var review = await ReviewInterruptedAsync(job, scope);
            var recordedSources = await MutationIoAsync(job.JournalPath, () => JournalRecovery.LoadSources(job), scope.Check);
            string report = await Task.Run(() => RecoveryReviewRecord.Capture(() => InterruptedRecoveryReport.Format(job,
                InterruptedMsg.MarkedReviewedNoChangesText,
                review.Staged.Select(s => s.Path).ToArray(), review.Unreviewed, review.Copies, review.Limited,
                allSources: recordedSources)));
            int renames = job.OpenIntents.Count(i => i.Operation == JobJournal.RenameViaOp);
            int replacements = job.OpenIntents.Count(i => i.RecoveryPath is not null);
            bool unresolvedRemoteUpload = InterruptedRecoveryReport.HasUnreviewedRemoteUpload(job);
            var message = DialogText.Paragraphs(
                Fmt.Sentences(InterruptedMsg.StopRemindersQuestionText(job.TitleText), InterruptedMsg.StopRemindersEffectText),
                renames > 0 ? InterruptedMsg.RenamesHaveTemporaryNamesText(renames) : null,
                replacements > 0 ? InterruptedMsg.ReplacementsHaveRecoveryNamesText(replacements) : null,
                job.HasLegacyZipRecovery ? InterruptedRecoveryReport.LegacyZipReviewWarning : null,
                unresolvedRemoteUpload ? InterruptedRecoveryReport.RemoteUploadReviewWarning(job) : null,
                review.Limited || review.Copies.LimitReached || job.FillDirectoriesCut ? InterruptedMsg.OtherFilesMayExistText : null,
                InterruptedMsg.UseReviewReportFirstText);
            scope.SetPhase(RecoveryActionPhase.AwaitingApproval, InterruptedMsg.AwaitingApprovalToStopRecoveryReminders);
            var highlights = new List<OverlayLine>
            {
                InterruptedMsg.ActionStopRemindersText,
                InterruptedMsg.FileChangesNoneText,
                InterruptedMsg.ReportRemainsText,
            };
            if (renames > 0) highlights.Add(InterruptedMsg.RenameIntentsToInspectText(renames));
            if (replacements > 0) highlights.Add(InterruptedMsg.RecoveryNamesToInspectText(replacements));
            if (unresolvedRemoteUpload)
            {
                highlights.Add(InterruptedMsg.RemoteUploadInspectFirstText);
                AddRemoteUpload(highlights, job);
            }
            if (review.Limited || review.Copies.LimitReached || job.FillDirectoriesCut)
                highlights.Add(InterruptedJobTextMsg.WarnReviewLimitReachedText);
            bool approved = Dialogs is OverlayDialogService overlay
                ? await overlay.ConfirmWithCancellationAsync(InterruptedMsg.StopInterruptedRecoveryReminders, message,
                    InterruptedMsg.MarkReviewedStopReminders, renames > 0 || job.OpenIntents.Count > 0 || review.Limited || review.Copies.LimitReached,
                    scope.StopSource.Token, highlights, InterruptedMsg.KeyPoints, InterruptedMsg.FullDetails)
                : await Dialogs.ConfirmAsync(InterruptedMsg.StopInterruptedRecoveryReminders, message,
                    InterruptedMsg.MarkReviewedStopReminders, danger: renames > 0 || job.OpenIntents.Count > 0 || review.Limited || review.Copies.LimitReached);
            scope.Check();
            if (!approved) return false;
            using var recovery = Services.Jobs.BeginRecovery(job);
            scope.BindAuthority(recovery.Verify);
            scope.SetPhase(RecoveryActionPhase.Applying, InterruptedMsg.SavingReviewedReportClosingRecoveryTracking);
            scope.Check();
            var record = RecoveryReviewRecord.Of(job, RecoveryReviewAction.MarkedReviewedNoChanges, report);
            await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, scope.Check);
            Operations.AddReviewedRecovery(record);
            scope.Check();
            scope.SetPhase(RecoveryActionPhase.Submitted, InterruptedMsg.FinalizingReviewedRecoveryJournal);
            bool closed = await MutationIoAsync(job.JournalPath,
                () => recovery.TryClose(InterruptedMsg.MarkedReviewedByUserText), CheckSessionAction);
            if (!closed)
            {
                Notify(InterruptedMsg.ReportSavedButRecoveryTrackingCouldText, true);
                return false;
            }
            record = record with { ClosureConfirmed = true };
            try
            {
                await MutationIoAsync(job.JournalPath, () => { RecoveryReviewStore.Save(Services.Paths.JournalDirectory, record); return true; }, CheckSessionAction);
                Operations.AddReviewedRecovery(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { Notify(InterruptedMsg.RecoveryTrackingClosedButSavedReportText(ErrorText.ForPeople(ex)), true); }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        { if (EditSessionsActive) Notify(InterruptedMsg.RecoveryTrackingKeptOpenDetailText(ErrorText.ForPeople(ex)), true); return false; }
        finally { EndRecoveryAction(scope); }
    }
}
