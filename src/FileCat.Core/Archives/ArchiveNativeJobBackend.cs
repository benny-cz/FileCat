using FileCat.Core.Jobs;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

internal sealed record ArchiveJobPublication(ArchiveFileObservation Published, IReadOnlyList<string> RetainedArtifacts)
{
    internal bool CleanupNeedsReview { get; init; }
}

/// <summary>Native authority acquired at execution time; implementations never borrow paths from a worker.</summary>
internal interface IArchiveJobNativeScope<T> : IDisposable where T : class, IArchiveRetainedStage
{
    ArchiveRetainedBinding? Original { get; }
    IArchiveSelectionTree OpenInputTree(string directory);
    ArchiveArtifactReservation Reserve(Guid nonce, ArchiveArtifactKind kind, long maximum);
    T Create(ArchiveArtifactReservation reservation);
    ArchiveJobPublication Publish(JobJournal journal, ArchivePreparedContainer<T> prepared,
        IReadOnlyDictionary<int, ArchiveRetainedBinding> inputs, CancellationToken ct);
    // A moving backend must retain a native publication pin for this entire scope. Verify bytes before
    // the first removal; later checks may use that pin plus complete current namespace/metadata evidence.
    void ReviewPublication(ArchiveJobPublication published, bool verifyBytes, CancellationToken ct)
        => throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, ArchivesMsg.NativePublishedArchiveCannotPinnedSourceText);
    ArchiveJobPublication CleanupPublication(JobJournal journal, ArchiveJobPublication published, CancellationToken ct) => published;
    /// <summary>
    /// After a failure or cancellation before publication (the original is untouched): exactly discard this transaction's
    /// own recorded objects through the scope's held folders. Kept is true when objects remain for review, with a location
    /// to show when one is known and the reason when the discard itself stopped. A backend without exact discard keeps everything.
    /// </summary>
    (bool Kept, string? Location, LocalizedText? Reason) DiscardUnpublished(JobJournal journal, CancellationToken ct) =>
        (journal.NeedsRecovery, journal.DiscardableArchiveTransaction()?.StagePath, null);
}

/// <summary>Shared real job execution. Application registration still requires all platform/profile gates.</summary>
internal sealed class ArchiveNativeJobBackend<T> : IArchiveJobBackend where T : class, IArchiveRetainedStage
{
    public ArchiveWriteFormat Format { get; }
    public ArchiveTargetReviewer? TargetReviewer { get; }
    private readonly Func<ArchivePlan, ArchiveJobAvailability> availability;
    private readonly Func<ArchivePlan, CancellationToken, IArchiveJobNativeScope<T>> open;
    private readonly ArchiveAssessmentClient assessor;
    private readonly ArchiveTransformClient transform;
    private readonly ArchiveVerificationClient verifier;
    private readonly bool supportsSourceRemoval;

    internal ArchiveNativeJobBackend(ArchiveWriteFormat format, Func<ArchivePlan, ArchiveJobAvailability> availability,
        Func<ArchivePlan, CancellationToken, IArchiveJobNativeScope<T>> open, ArchiveAssessmentClient assessor,
        ArchiveTransformClient transform, ArchiveVerificationClient verifier, bool supportsSourceRemoval = false,
        Func<string, CancellationToken, IArchiveTargetReadLease>? openReview = null)
    {
        if (format is not (ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.TarBzip2 or
            ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.SevenZip or ArchiveWriteFormat.Zip or ArchiveWriteFormat.Cab) && !ArchiveStandalone.IsStandalone(format))
            throw Fault.New<ArgumentException>(ArchivesMsg.SharedContainerProfileRequiredText);
        Format = format; this.availability = availability ?? throw new ArgumentNullException(nameof(availability));
        this.open = open ?? throw new ArgumentNullException(nameof(open)); this.assessor = assessor ?? throw new ArgumentNullException(nameof(assessor));
        this.transform = transform ?? throw new ArgumentNullException(nameof(transform)); this.verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        this.supportsSourceRemoval = supportsSourceRemoval;
        TargetReviewer = openReview is null ? null : new(openReview, assessor);
    }
    public ArchiveJobAvailability Availability(ArchivePlan plan)
    {
        if (plan.Profile?.Format != Format) return ArchiveJobAvailability.Unqualified;
        if (plan.MoveSources && !supportsSourceRemoval) return new(false, ArchivesMsg.NativeSourceRemovalAfterArchivePublicationText);
        if ((plan.Baseline is null) != (plan.NativeBaseline is null)) return new(false,
            ArchivesMsg.ReviewArchivesCurrentNativeIdentityMetadataText);
        if (plan.Baseline is null && plan.ReviewedManifestDigest is not null) return ArchiveJobAvailability.Unqualified;
        return availability(plan);
    }
    public void Execute(ArchiveJobExecution execution)
    {
        try { ExecuteCore(execution); }
        catch (ArchiveWriteException error) when (ArchiveWriteMessages.Attached(error) is null ||
            Phase(execution, error) is ArchiveJobPhase.Saving or ArchiveJobPhase.FinishingSafely)
        {
            // The phase is known only here: never say "not saved" once publication may have begun (plan §11.7), even when a
            // lower layer attached its own text.
            ArchiveWriteMessages.Word(error, ArchiveWriteMessages.ForUser(error, execution.Plan.Profile?.Format, Phase(execution, error)));
            throw;
        }
        catch (IOException error) when (error is not ArchiveWriteException && ArchiveWriteMessages.Attached(error) is null &&
            ArchiveWriteMessages.ForUser(error, Phase(execution, error)) is not null)
        {
            ArchiveWriteMessages.Word(error, ArchiveWriteMessages.ForUser(error, Phase(execution, error))!);
            throw;
        }
        finally { execution.Job.DeferCancellation(false); execution.Job.SetArchivePhase(null); }
    }

    private static ArchiveJobPhase? Phase(ArchiveJobExecution execution, Exception error) =>
        ArchiveWriteMessages.WordingPhase(execution.Job.ArchivePhase, error);

    private void ExecuteCore(ArchiveJobExecution execution)
    {
        var job = execution.Job; var request = execution.Plan; var ct = job.Token;
        job.SetArchivePhase(ArchiveJobPhase.Preparing);
        job.Checkpoint(); ArchiveJobPassword.Require(request.Profile!, execution.Password);
        var planning = new ArchiveJobPlanning(request, ct);
        using var native = open(request, ct);
        // A job that adds nothing ends before any question, stage, publication or source removal (plan §5.8.1): it
        // reports the skipped and excluded counts and whether an archive was kept or none was created, and keeps every
        // original. Formats other than CAB also add the summary as a warning, as they did.
        void NothingAdded(int skipped, int excluded, bool warn)
        {
            job.AddTotals(checked(skipped + excluded), 0);
            for (int i = 0; i < skipped + excluded; i++) job.ItemSkipped();
            if (request.MoveSources)
                for (int i = 0; i < request.Changes.Count; i++) job.RootFailed(i);
            var result = ArchiveWriteMessages.NothingAdded(Format == ArchiveWriteFormat.Cab, native.Original is not null, skipped, excluded);
            job.SetSummary(result);
            if (warn) job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath, result, StepOutcome.Skipped));
            job.SetCurrent(null);
        }
        RequireOriginal(request, native.Original);
        ArchiveAssessment? source = null;
        if (native.Original is { } original)
        {
            job.SetArchivePhase(ArchiveJobPhase.ReadingArchive);
            job.SetCurrent(request.ArchivePath);
            try
            {
                source = assessor.AssessAsync(new(request.Profile!, original.Reviewed.Version.Length, original.Reviewed.Version.Sha256),
                    () => original.File.OpenReadView(original.Reviewed, ct), ct, execution.Password?.CreateGrant()).GetAwaiter().GetResult();
            }
            catch (ArchiveWriteException error)
            {
                ArchiveWriteMessages.ExplainCabRefusal(error, request.Profile!,
                    () => original.File.OpenReadView(original.Reviewed, ct), ct);
                throw;
            }
        }
        if (request.ReviewedManifestDigest is { } catalog && source?.Manifest.Digest != catalog) throw Changed();
        job.SetArchivePhase(ArchiveJobPhase.Preparing);
        job.Checkpoint();
        if (request.ExpectedSourceRoots is { } expected)
            foreach (var root in planning.Sources)
            {
                job.Checkpoint();
                if (!expected[root.Path].Matches(root.Path, execution.Files, job.Checkpoint))
                    throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged,
                        ArchivesMsg.SelectedLocalSourceChangedSinceArchiveText);
            }
        // Reading or packing many files can take minutes (AT18): the operation center names the file being read, at most
        // four times a second, so long Preparing and Rebuilding phases visibly advance. The name is display only.
        long nextShown = 0;
        void Reading(string name)
        {
            long now = Environment.TickCount64;
            if (now < Interlocked.Read(ref nextShown)) return;
            Interlocked.Exchange(ref nextShown, now + 250); job.SetCurrent(name);
        }
        ArchiveCapturedSelection? captureResult;
        try { captureResult = planning.CaptureInputs(native.OpenInputTree, ct, Reading); }
        catch (ArchiveWriteException error) when (ArchiveCapturedSelection.EmptySelection(error) is int excludedOnly)
        {
            // Nothing in the selection can be added: the job ends before any question, stage, publication or removal.
            NothingAdded(skipped: 0, excludedOnly, warn: Format != ArchiveWriteFormat.Cab);
            return;
        }
        using var selection = captureResult;
        job.SetCurrent(request.ArchivePath); // Between the phases the archive itself is what is being worked on.
        using var empty = selection is null ? new ArchiveCapturedInputs() : null;
        if (empty is not null) { empty.RetainSelection(planning.RetainedNameChars, planning.RetainedHeapBytes); empty.Seal(ct); }
        var captured = selection?.Inputs ?? empty!;
        if (request.MoveSources && selection?.CanRemoveSources != true)
            throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, ArchivesMsg.SelectedSourcesDoNotSupportReviewedText);
        if (native.Original is { } target && captured.Bindings.Values.Any(input => input.Reviewed.Version.Identity == target.Reviewed.Version.Identity))
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, ArchivesMsg.ArchiveItselfCannotSelectedAsSourceText);
        var review = planning.Review(source, selection, captured, ct);
        // Plan §11.1/§11.3: one combined review of replacements, exclusions and format precision, not a question each.
        bool replace = request.AddConflictPolicy is not null ? ReviewAdditionConflicts() : true;
        var cabFacts = Format == ArchiveWriteFormat.Cab
            ? review.CabFacts(request.AddConflictPolicy is not null, replace, ct) : null;
        if (Format == ArchiveWriteFormat.Cab && cabFacts is null)
        {
            NothingAdded(review.MandatorySkippedNames + (replace ? review.DuplicateReplacementNames : review.ReplacementNames),
                review.ExcludedCount, warn: false);
            return;
        }
        ArchiveCabSignatureGrant? signatureGrant = null;
        if (cabFacts is { RemovesSignature: true })
        {
            var answer = job.Ask(new ConfirmRequest(CabMsg.RemoveDigitalSignature, CabMsg.SignatureRemoval(Path.GetFileName(request.ArchivePath)), // CAB-RV-01
                request.ArchivePath, "archive-cab-signature-" + source!.CatalogRevision,
                [DecisionAction.CancelJob, DecisionAction.Proceed])
            { InitialAction = DecisionAction.CancelJob, ProceedLabel = CabMsg.RemoveSignature, OffersApplyToAll = false });
            if (answer.Action != DecisionAction.Proceed) { job.Cancel(); job.Checkpoint(); }
            signatureGrant = new(native.Original!.Reviewed, source.CatalogRevision);
        }
        ConfirmTogether(includeReplacements: request.AddConflictPolicy is null, cabFacts);
        const bool exclude = true, precision = true; // Proceeding accepted every listed item; otherwise the job was canceled.
        job.Checkpoint();
        var cabConsents = Format == ArchiveWriteFormat.Cab ? new ArchiveCabConsents(true, true) : null;
        using var selected = request.AddConflictPolicy is null ? null : review.CreateSelectedPlan(replace, exclude, ct, precision, cabConsents);
        var plan = selected?.Plan ?? review.CreatePlan(replace, exclude, ct, precision, cabConsents);
        var activeInputs = selected?.Inputs ?? captured;
        int skippedNames = selected?.SkippedNames ?? 0;
        if (source is not null && selected is { HasChanges: false })
        {
            NothingAdded(skippedNames, review.ExcludedCount, warn: true);
            return;
        }
        ArchivePreparedContainer<T>? preparation = null;
        try
        {
            preparation = ArchiveJournaledContainerPreparation.PrepareAsync(execution.Journal, request.ArchivePath, plan,
                native.Original, activeInputs.Bindings, native.Reserve, native.Create, transform, verifier, ct, password: execution.Password,
                phase: value =>
                {
                    // Checking reads the new archive, so it is again the current item; Rebuilding names each file it packs.
                    if (value != ArchiveJobPhase.Rebuilding) job.SetCurrent(request.ArchivePath);
                    job.SetArchivePhase(value);
                }, reading: Reading, signatureGrant: signatureGrant).GetAwaiter().GetResult();
            job.Checkpoint();
        }
        catch
        {
            // Nothing was published and the original is untouched: close every object, then discard exactly what this
            // transaction created (plan §7.1 "safe owned cleanup"). Whatever cannot be proven is kept and reported.
            preparation?.Dispose();
            DiscardUnpublished(native, execution);
            throw;
        }
        using var prepared = preparation;
        // The short publication boundary: the interface offers no Cancel here (plan §11.5).
        job.DeferCancellation(true); job.SetArchivePhase(ArchiveJobPhase.Saving);
        ArchiveJobPublication published;
        try { published = native.Publish(execution.Journal, prepared, activeInputs.Bindings, ct); }
        catch (Exception error)
        {
            // Durable facts decide: only a transaction that provably never started publishing (no Publishing record, no
            // claim, no exchange or content recipe) is discarded; anything else stays recorded for review.
            if (execution.Journal.DiscardableArchiveTransaction() is not null)
            {
                error.Data[ArchiveWriteMessages.NothingPublishedKey] = true;
                prepared.Dispose(); DiscardUnpublished(native, execution);
            }
            throw;
        }
        job.SetArchivePhase(ArchiveJobPhase.FinishingSafely);
        job.RecordArchiveEditPublication(new(request.ArchivePath, request.Profile!, published.Published, plan.Expected.Digest));
        if (activeInputs.Bindings.Values.Any(input => input.Reviewed.HasSparseMainStream && input.Reviewed.Version.Length > 0))
            ArchiveWriteMessages.ReportSparseInputs(job, request.ArchivePath);
        // Publication may have committed immediately before cancellation. Always record the visible result first.
        job.AddTotals(checked(1L + review.ExcludedCount + skippedNames), 0); job.ItemDone();
        for (int i = 0; i < review.ExcludedCount; i++) job.ItemSkipped();
        for (int i = 0; i < skippedNames; i++) job.ItemSkipped();
        bool created = native.Original is null;
        // Plan §11.3: planned, skipped, verified and committed counts, in one summary.
        var results = Fmt.Clauses(created ? null : ArchivesMsg.RequestedChangesText(request.Changes.Count),
            ArchivesMsg.EntriesSavedText(plan.Expected.Members.Count),
            review.ExcludedCount == 0 ? null : ArchivesMsg.ExcludedSourceItemsText(review.ExcludedCount));
        var summary = Fmt.Sentences(created ? ArchivesMsg.ArchiveCreatedWithText(results) : ArchivesMsg.ArchiveUpdatedWithText(results),
            skippedNames == 0 ? null : ArchivesMsg.SkippedEntriesKeptMembersText(skippedNames));
        job.SetSummary(summary);
        if (request.MoveSources)
        {
            IReadOnlySet<int>? committed = selected?.CommittedInputs;
            if (plan is ArchiveCabTransformPlan cabPlan && committed is null)
                committed = plan.Inputs.Keys.Concat(plan.Directories.Keys)
                    .Except(cabPlan.OmittedDirectoryIds).ToHashSet();
            summary = ArchiveNativeMoveSources.Remove(job, execution.Journal, request, selection!, (full, token) => native.ReviewPublication(published, full, token),
                committed, (plan as ArchiveCabTransformPlan)?.OmittedDirectoryIds);
        }
        if (plan is ArchiveCabTransformPlan savedCab)
        {
            job.SetSummary(Fmt.Sentences(summary, CabSummary(savedCab.Facts), // CAB-RV-13, CAB-RV-14
                request.MoveSources || savedCab.Facts.OmittedDirectories == 0 ? null : CabMsg.FoldersNotStoredText(savedCab.Facts.OmittedDirectories)));
        }
        published = native.CleanupPublication(execution.Journal, published, ct);
        if (published.RetainedArtifacts.Count is int retained and > 0)
        {
            // Plan §11.7: a definite commit with retained files says so, and shows where (issue details offer "Reveal locally").
            string first = published.RetainedArtifacts[0];
            job.AddIssue(new(IssueSeverity.Warning, first,
                Fmt.Sentences(created ? ArchivesMsg.ArchiveWasCreatedText : ArchivesMsg.ArchiveWasUpdatedText,
                    retained == 1 ? ArchivesMsg.TransactionFileKeptText : ArchivesMsg.TransactionFilesKeptText(retained)), StepOutcome.Committed)
            {
                TargetPath = first, TargetIsLocal = true, CommittedEffect = created ? ArchivesMsg.ArchiveCreatedText : ArchivesMsg.ArchiveUpdatedText,
                Certainty = ArchivesMsg.OnlyTransactionFilesRemainText,
            });
        }
        else if (published.CleanupNeedsReview)
            job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath,
                Fmt.Sentences(created ? ArchivesMsg.ArchiveCreatedText : ArchivesMsg.ArchiveUpdatedText, ArchivesMsg.CleanupOutcomesRecordedText), StepOutcome.Committed));
        if (ct.IsCancellationRequested)
            job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath,
                created ? ArchivesMsg.ArchiveCreatedBeforeCancellationText : ArchivesMsg.ArchiveUpdatedBeforeCancellationText, StepOutcome.Committed));
        job.SetCurrent(null);

        static void DiscardUnpublished(IArchiveJobNativeScope<T> native, ArchiveJobExecution execution)
        {
            (bool kept, string? location, LocalizedText? reason) = (true, null, null);
            // The job's own failure is what the user must see; an unexpected discard error only keeps the files.
            try { (kept, location, reason) = native.DiscardUnpublished(execution.Journal, CancellationToken.None); }
            catch (Exception error) when (error is not OutOfMemoryException) { reason = ErrorText.ForPeople(error); }
            if (!kept) return;
            // For example a completely full copy-on-write volume (APFS) can refuse even the removal; recovery retries it later.
            execution.Job.AddIssue(new(IssueSeverity.Warning, location ?? execution.Plan.ArchivePath,
                ArchivesMsg.UnfinishedTemporaryFilesKeptText, StepOutcome.CanceledBeforeChange)
            { TargetPath = location, TargetIsLocal = location is null ? null : true, Details = reason });
        }
        bool ReviewAdditionConflicts()
        {
            if (request.AddConflictPolicy == ArchiveAddConflictPolicy.Skip || review.ReplacementNames + review.MandatorySkippedNames == 0) return false;
            int replaceable = review.ReplacementNames - review.DuplicateReplacementNames;
            // REPLACE was chosen for this job: it replaces what can be replaced without asking again, and what must be
            // skipped either way is skipped (M-54). It used to ask as ASK does.
            if (request.AddConflictPolicy == ArchiveAddConflictPolicy.Replace) return replaceable != 0;
            job.Checkpoint();
            var actions = replaceable == 0 ? new[] { DecisionAction.CancelJob, DecisionAction.Skip }
                : new[] { DecisionAction.CancelJob, DecisionAction.Skip, DecisionAction.Proceed };
            var skipped = new List<LocalizedText>();
            if (review.DuplicateReplacementNames > 0) skipped.Add(ArchivesMsg.DuplicatedNamesText(review.DuplicateReplacementNames));
            if (review.MandatorySkippedNames > 0) skipped.Add(ArchivesMsg.FileFolderConflictsText(review.MandatorySkippedNames));
            var question = Fmt.Sentences(replaceable == 0 ? null : ArchivesMsg.IncomingNamesCanReplaceText(replaceable),
                skipped.Count == 0 ? null : ArchivesMsg.SkippedEitherWayText(Fmt.List(skipped, ListKind.And)), ArchivesMsg.ChooseSkipToKeepMembersText);
            var names = review.ReplacementSamples.Concat(review.MandatorySkipSamples);
            var answer = job.Ask(new ConfirmRequest(ArchivesMsg.NamesAlreadyInArchive,
                Fmt.Lines(question, LocalizedText.Rendered(ArchiveJobReviewText.Samples(names))), request.ArchivePath,
                "archive-add-conflicts-" + (source?.CatalogRevision ?? job.Id.ToString("N")), actions)
            {
                InitialAction = DecisionAction.Skip, ProceedLabel = ArchivesMsg.ReplaceExistingMembers(replaceable), OffersApplyToAll = false,
                Spoken = Fmt.Sentences(question, ArchiveJobReviewText.Example(names)),
            });
            if (answer.Action == DecisionAction.Skip) return false;
            if (answer.Action == DecisionAction.Proceed && replaceable != 0) return true;
            job.Cancel(); job.Checkpoint(); return false;
        }

        void ConfirmTogether(bool includeReplacements, ArchiveCabReviewFacts? cab)
        {
            var parts = new List<ReviewPart>(); var samples = new List<string>();
            if (includeReplacements && review.ReplacementNames > 0)
            {
                parts.Add(new("archive-replace", ArchivesMsg.ReplaceArchiveMembers,
                    ArchivesMsg.ReplaceEntriesUnderNamesText(Count.OneOrMany(review.ReplacementNames), review.ReplacedOccurrences, review.ReplacementNames),
                    ArchivesMsg.ReplaceExistingMembers(review.ReplacedOccurrences)));
                samples.AddRange(review.ReplacementSamples);
            }
            if (review.ExcludedCount > 0)
            {
                parts.Add(new("archive-exclusions", ArchivesMsg.LeaveUnsupportedItemsOut, ArchivesMsg.UnsupportedItemsLeftOutText(review.ExcludedCount),
                    ArchivesMsg.ContinueWithListedExclusions));
                samples.AddRange(selection?.ExclusionSamples.Select(sample => sample.MemberName) ?? []);
            }
            if (review.InputTimePrecisionChanges > 0)
                parts.Add(new("archive-7z-precision", ArchivesMsg.UseSevenZipTimestampPrecision,
                    ArchivesMsg.TimestampsFinerThanSevenZipText(review.InputTimePrecisionChanges), ArchivesMsg.UseHundredNanosecondPrecision));
            if (cab is { OmittedDirectories: > 0 })
            {
                parts.Add(new("archive-cab-directories", CabMsg.LeaveOutFoldersWithoutFiles, // CAB-RV-02, CAB-RV-02m
                    request.MoveSources ? CabMsg.FoldersNotMovedText(cab.OmittedDirectories) : CabMsg.FoldersNotAddedText(cab.OmittedDirectories),
                    CabMsg.ContinueWithoutThem));
                samples.AddRange(cab.OmittedDirectorySamples);
            }
            if (cab is { AdjustedTimes: > 0 }) // CAB-RV-05
                parts.Add(new("archive-cab-times", CabMsg.StoreAdjustedTimesTitle, CabMsg.AdjustedTimesText(cab.AdjustedTimes), CabMsg.StoreAdjustedTimes));
            if (cab is not null && (cab.ReencodesBlocksWithoutChecksum || cab.ExtraCpu.TotalSeconds >= ArchiveCabReviewFacts.CpuNoticeSeconds ||
                                    cab.VanishedDirectories > 0 || cab.ReencodedNames > 0))
            {
                var lines = Fmt.Lines(CabCost(cab), // CAB-RV-03, CAB-RV-04, CAB-RV-06, CAB-RV-07, CAB-RV-10
                    !cab.ReencodesBlocksWithoutChecksum ? null
                        : CabMsg.BlocksWithoutChecksumText(Count.OneOrMany(cab.Blocks), cab.BlocksWithoutChecksum, cab.Blocks),
                    cab.ExtraCpu.TotalSeconds < ArchiveCabReviewFacts.CpuNoticeSeconds ? null
                        : CabMsg.CompressionTimeText(cab.LzxEncodedBytes, (long)Math.Ceiling(cab.ExtraCpu.TotalMinutes)),
                    cab.VanishedDirectories == 0 ? null : CabMsg.VanishedFoldersText(cab.VanishedDirectories),
                    cab.ReencodedNames == 0 ? null : CabMsg.NamesStoredAsUtf8Text(cab.ReencodedNames));
                parts.Add(new("archive-cab-change", CabMsg.ReviewCabinetChange, lines, CabMsg.ContinueCabinetChange)); // CAB-RV-11
                samples.AddRange(cab.VanishedDirectorySamples);
            }
            if (parts.Count == 0) return;
            job.Checkpoint();
            bool single = parts.Count == 1; bool replacing = includeReplacements && review.ReplacementNames > 0;
            string title = single ? parts[0].Title : ArchivesMsg.ReviewArchiveChange;
            var text = Fmt.Lines(single ? parts[0].Text : Fmt.Bullets(parts.Select(part => part.Text)),
                samples.Count == 0 ? null : LocalizedText.Rendered(ArchiveJobReviewText.Samples(samples)));
            string revision = "-" + (source?.CatalogRevision ?? job.Id.ToString("N"));
            string label = single ? parts[0].Label : replacing ? ArchivesMsg.ReplaceExistingMembersAndContinue(review.ReplacedOccurrences)
                : ArchivesMsg.ContinueWithTheseChanges;
            var answer = job.Ask(new ConfirmRequest(title, text, request.ArchivePath, single ? parts[0].Class + revision : "archive-review" + revision,
                [DecisionAction.CancelJob, DecisionAction.Proceed])
            {
                InitialAction = DecisionAction.CancelJob, ProceedLabel = label, OffersApplyToAll = false,
                Spoken = Fmt.Sentences([.. parts.Select(part => part.Text), ArchiveJobReviewText.Example(samples)]),
            });
            if (answer.Action != DecisionAction.Proceed) { job.Cancel(); job.Checkpoint(); }
        }
        // CAB-RV-03 before the job and CAB-RV-13 after it: a portion whose number is zero is left out, and so is the
        // new CAB folder when no file with data is added; the noun goes with the first portion shown. Null when no
        // portion applies.
        static LocalizedText? CabCost(ArchiveCabReviewFacts facts)
        {
            var portions = new List<LocalizedText>();
            if (facts.RawFolders > 0) portions.Add(CabMsg.FoldersCopiedText(facts.RawFolders));
            if (facts.ReencodedFolders > 0) portions.Add(CabMsg.FoldersCompressedAgainText(Place(portions), facts.ReencodedFolders, facts.ReencodedBytes));
            if (facts.RemovedFolders > 0) portions.Add(CabMsg.FoldersRemovedText(Place(portions), facts.RemovedFolders));
            if (facts.NewFolderBytes >= 0)
                portions.Add(CabMsg.FolderAddedText(Place(portions), facts.NewFolderBytes, CabTexts.Method(facts.NewFolderType)));
            return portions.Count == 0 ? null : CabMsg.CabinetChangeText(Fmt.List(portions, ListKind.Plain));
        }
        static LocalizedText? CabSummary(ArchiveCabReviewFacts facts)
        {
            var portions = new List<LocalizedText>();
            if (facts.RawFolders > 0) portions.Add(CabMsg.CopiedFoldersText(facts.RawFolders));
            if (facts.ReencodedFolders > 0) portions.Add(CabMsg.RecompressedFoldersText(Place(portions), facts.ReencodedFolders, facts.ReencodedBytes));
            if (facts.RemovedFolders > 0) portions.Add(CabMsg.RemovedFoldersText(Place(portions), facts.RemovedFolders));
            if (facts.NewFolderBytes >= 0)
                portions.Add(CabMsg.AddedFolderText(Place(portions), facts.NewFolderBytes, CabTexts.Method(facts.NewFolderType)));
            return portions.Count == 0 ? null : CabMsg.CabinetChangedText(Fmt.List(portions, ListKind.Plain));
        }
        static PortionPlace Place(List<LocalizedText> portions) => portions.Count == 0 ? PortionPlace.First : PortionPlace.Later;
    }
    /// <summary>One thing that a review asks about: alone it is the whole question, with others one of its points.</summary>
    private sealed record ReviewPart([Technical] string Class, string Title, LocalizedText Text, string Label);
    private static void RequireOriginal(ArchivePlan plan, ArchiveRetainedBinding? original)
    {
        if (plan.Baseline is null)
        {
            if (original is not null || plan.NativeBaseline is not null) throw Changed();
            return;
        }
        if (original is null || plan.NativeBaseline is null || !original.Reviewed.Matches(plan.NativeBaseline) ||
            original.Reviewed.Version.Length != plan.Baseline.Length || original.Reviewed.Version.Sha256 != plan.Baseline.Sha256Hex ||
            original.Reviewed.MemberModified is not { } modified ||
            DateTimeOffset.FromUnixTimeSeconds(modified.Seconds).AddTicks(modified.Nanoseconds / 100).UtcTicks != plan.Baseline.LastWriteUtcTicks)
            throw Changed();
    }
    private static ArchiveWriteException Changed() => new ArchiveWriteException(ArchiveWriteReason.SourceChanged,
        ArchivesMsg.ArchivesNativeIdentityContentTimestampSecurityText);
}
