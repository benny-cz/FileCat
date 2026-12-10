using FileCat.Core.Jobs;
using FileCat.Core.Archives.Cab;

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
        => throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, "The native published archive cannot be pinned for source removal.");
    ArchiveJobPublication CleanupPublication(JobJournal journal, ArchiveJobPublication published, CancellationToken ct) => published;
    /// <summary>
    /// After a failure or cancellation before publication (the original is untouched): exactly discard this transaction's
    /// own recorded objects through the scope's held folders. Kept is true when objects remain for review, with a location
    /// to show when one is known and the reason when the discard itself stopped. A backend without exact discard keeps everything.
    /// </summary>
    (bool Kept, string? Location, string? Reason) DiscardUnpublished(JobJournal journal, CancellationToken ct) =>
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
            throw new ArgumentException("A shared container profile is required.");
        Format = format; this.availability = availability ?? throw new ArgumentNullException(nameof(availability));
        this.open = open ?? throw new ArgumentNullException(nameof(open)); this.assessor = assessor ?? throw new ArgumentNullException(nameof(assessor));
        this.transform = transform ?? throw new ArgumentNullException(nameof(transform)); this.verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        this.supportsSourceRemoval = supportsSourceRemoval;
        TargetReviewer = openReview is null ? null : new(openReview, assessor);
    }
    public ArchiveJobAvailability Availability(ArchivePlan plan)
    {
        if (plan.Profile?.Format != Format) return ArchiveJobAvailability.Unqualified;
        if (plan.MoveSources && !supportsSourceRemoval) return new(false, "Native source removal after archive publication has not been qualified for this backend.");
        if ((plan.Baseline is null) != (plan.NativeBaseline is null)) return new(false,
            "Review the archive's current native identity and metadata before queuing this update.");
        if (plan.Baseline is null && plan.ReviewedManifestDigest is not null) return ArchiveJobAvailability.Unqualified;
        return availability(plan);
    }
    public void Execute(ArchiveJobExecution execution)
    {
        try { ExecuteCore(execution); }
        catch (ArchiveWriteException error) when (!error.Data.Contains(ArchiveWriteMessages.UserMessageKey) ||
            Phase(execution, error) is ArchiveJobPhase.Saving or ArchiveJobPhase.FinishingSafely)
        {
            // The phase is known only here: never say "not saved" once publication may have begun (plan §11.7), even when a
            // lower layer attached its own text.
            error.Data[ArchiveWriteMessages.UserMessageKey] = ArchiveWriteMessages.ForUser(error, execution.Plan.Profile?.Format, Phase(execution, error));
            throw;
        }
        catch (IOException error) when (error is not ArchiveWriteException && !error.Data.Contains(ArchiveWriteMessages.UserMessageKey) &&
            ArchiveWriteMessages.ForUser(error, Phase(execution, error)) is not null)
        {
            error.Data[ArchiveWriteMessages.UserMessageKey] = ArchiveWriteMessages.ForUser(error, Phase(execution, error));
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
            job.SetSummary(ArchiveWriteMessages.NothingAdded(Format == ArchiveWriteFormat.Cab, native.Original is not null, skipped, excluded));
            if (warn) job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath, job.Summary, StepOutcome.Skipped));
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
                        "A selected local source changed since archive review. Refresh it and review the addition again.");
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
            throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, "The selected sources do not support reviewed native removal.");
        if (native.Original is { } target && captured.Bindings.Values.Any(input => input.Reviewed.Version.Identity == target.Reviewed.Version.Identity))
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The archive itself cannot be selected as a source.");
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
            string leaf = CabTexts.ShortName(Path.GetFileName(request.ArchivePath));
            var answer = job.Ask(new ConfirmRequest("Remove the digital signature?",
                $"The cabinet “{leaf}” is digitally signed. Changing it removes the signature: the rebuilt cabinet is unsigned, and FileCat does not sign cabinets. Programs that require the signature, Windows among them, will then reject the file; an installer that checks this cabinet will fail. The signed original stays untouched until the rebuilt cabinet has been checked; then it is replaced, and FileCat cannot bring it back. To keep it, cancel and copy the cabinet first.",
                request.ArchivePath, "archive-cab-signature-" + source!.CatalogRevision,
                [DecisionAction.CancelJob, DecisionAction.Proceed])
            { InitialAction = DecisionAction.CancelJob, ProceedLabel = "Remove signature", OffersApplyToAll = false });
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
        string action = native.Original is null ? "Archive created" : "Archive updated";
        // Plan §11.3: planned, skipped, verified and committed counts, in one summary.
        int verified = plan.Expected.Members.Count, requested = request.Changes.Count;
        string entries = verified == 1 ? "1 entry" : $"{verified:N0} entries";
        string counted = native.Original is null ? $"{action}: {entries} verified and saved"
            : $"{action}: {(requested == 1 ? "1 requested change" : $"{requested:N0} requested changes")}; {entries} verified and saved";
        job.SetSummary(counted + (review.ExcludedCount switch { 0 => ".", 1 => "; 1 unsupported source item excluded.",
            _ => $"; {review.ExcludedCount:N0} unsupported source items excluded." }) +
            (skippedNames == 0 ? "" : $" {ArchiveWriteMessages.SkippedEntries(skippedNames)}; existing members kept."));
        if (request.MoveSources)
        {
            IReadOnlySet<int>? committed = selected?.CommittedInputs;
            if (plan is ArchiveCabTransformPlan cabPlan && committed is null)
                committed = plan.Inputs.Keys.Concat(plan.Directories.Keys)
                    .Except(cabPlan.OmittedDirectoryIds).ToHashSet();
            ArchiveNativeMoveSources.Remove(job, execution.Journal, request, selection!, (full, token) => native.ReviewPublication(published, full, token),
                committed, (plan as ArchiveCabTransformPlan)?.OmittedDirectoryIds);
        }
        if (plan is ArchiveCabTransformPlan savedCab)
        {
            if (CabSummary(savedCab.Facts) is { } cost) job.SetSummary(job.Summary + " " + cost); // CAB-RV-13
            if (!request.MoveSources && savedCab.Facts.OmittedDirectories > 0)
                job.SetSummary(job.Summary + " " + (savedCab.Facts.OmittedDirectories == 1 // CAB-RV-14
                    ? "1 folder that holds no file was not stored."
                    : Invariant($"{savedCab.Facts.OmittedDirectories:N0} folders that hold no file were not stored.")));
        }
        published = native.CleanupPublication(execution.Journal, published, ct);
        if (published.RetainedArtifacts.Count is int retained and > 0)
        {
            // Plan §11.7: a definite commit with retained files says so, and shows where (issue details offer "Reveal locally").
            string first = published.RetainedArtifacts[0];
            job.AddIssue(new(IssueSeverity.Warning, first,
                (native.Original is null ? "The archive was created. " : "The archive was updated. ") +
                (retained == 1 ? "A transaction file could not be safely removed and was kept here for review."
                    : $"{retained:N0} transaction files could not be safely removed and were kept for review; the first is here."), StepOutcome.Committed)
            {
                TargetPath = first, TargetIsLocal = true, CommittedEffect = action + ".",
                Certainty = "The archive is saved. Only the kept transaction files remain; recovery offers their reviewed cleanup.",
            });
        }
        else if (published.CleanupNeedsReview)
            job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath,
                action + ". Cleanup outcomes are recorded, but the final archive review is incomplete. Recovery remains open.", StepOutcome.Committed));
        if (ct.IsCancellationRequested)
            job.AddIssue(new(IssueSeverity.Warning, request.ArchivePath, action + " before cancellation was observed.", StepOutcome.Committed));
        job.SetCurrent(null);

        static void DiscardUnpublished(IArchiveJobNativeScope<T> native, ArchiveJobExecution execution)
        {
            (bool kept, string? location, string? reason) = (true, null, null);
            // The job's own failure is what the user must see; an unexpected discard error only keeps the files.
            try { (kept, location, reason) = native.DiscardUnpublished(execution.Journal, CancellationToken.None); }
            catch (Exception error) when (error is not OutOfMemoryException) { reason = error.Message; }
            if (!kept) return;
            // For example a completely full copy-on-write volume (APFS) can refuse even the removal; recovery retries it later.
            execution.Job.AddIssue(new(IssueSeverity.Warning, location ?? execution.Plan.ArchivePath,
                "The archive was not changed. FileCat could not safely remove its unfinished temporary files and kept them for review; " +
                "Interrupted operations offers their reviewed removal.", StepOutcome.CanceledBeforeChange)
            { TargetPath = location, TargetIsLocal = location is null ? null : true, Details = reason });
        }
        static string ReplaceLabel(long count) => count == 1 ? "Replace 1 existing member" : $"Replace {count:N0} existing members";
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
            var skipped = new List<string>();
            if (review.DuplicateReplacementNames > 0)
                skipped.Add(review.DuplicateReplacementNames == 1 ? "1 duplicated name" : $"{review.DuplicateReplacementNames:N0} duplicated names");
            if (review.MandatorySkippedNames > 0)
                skipped.Add(review.MandatorySkippedNames == 1 ? "1 file/folder conflict" : $"{review.MandatorySkippedNames:N0} file/folder conflicts");
            string replaceText = replaceable == 0 ? "" : replaceable == 1 ? "1 incoming name can replace an existing file. "
                : $"{replaceable:N0} incoming names can replace one existing file each. ";
            string skipText = skipped.Count == 0 ? "" :
                $"{string.Join(" and ", skipped)} will be skipped either way; skipped originals stay where they are. ";
            var answer = job.Ask(new ConfirmRequest("Names already in the archive",
                replaceText + skipText + "Choose Skip to keep all existing members.\n" +
                ArchiveJobReviewText.Samples(review.ReplacementSamples.Concat(review.MandatorySkipSamples)), request.ArchivePath,
                "archive-add-conflicts-" + (source?.CatalogRevision ?? job.Id.ToString("N")), actions)
            { InitialAction = DecisionAction.Skip, ProceedLabel = ReplaceLabel(replaceable), OffersApplyToAll = false });
            if (answer.Action == DecisionAction.Skip) return false;
            if (answer.Action == DecisionAction.Proceed && replaceable != 0) return true;
            job.Cancel(); job.Checkpoint(); return false;
        }

        void ConfirmTogether(bool includeReplacements, ArchiveCabReviewFacts? cab)
        {
            var parts = new List<(string Title, string Text, string Kind, string Label)>(); var samples = new List<string>();
            if (includeReplacements && review.ReplacementNames > 0)
            {
                parts.Add(("Replace archive members?",
                    $"Replace {(review.ReplacedOccurrences == 1 ? "1 existing entry" : $"{review.ReplacedOccurrences:N0} existing entries")} under " +
                    $"{(review.ReplacementNames == 1 ? "1 name" : $"{review.ReplacementNames:N0} names")}.",
                    "archive-replace", ReplaceLabel(review.ReplacedOccurrences)));
                samples.AddRange(review.ReplacementSamples);
            }
            if (review.ExcludedCount > 0)
            {
                parts.Add(("Leave unsupported source items out?",
                    $"{review.ExcludedCount:N0} links, special files or unrepresentable names will be left out of the archive. Their originals stay where they are.",
                    "archive-exclusions", "Continue with listed exclusions"));
                samples.AddRange(selection?.ExclusionSamples.Select(sample => sample.MemberName) ?? []);
            }
            if (review.InputTimePrecisionChanges > 0)
                parts.Add(("Use 7z timestamp precision?",
                    $"{review.InputTimePrecisionChanges:N0} added timestamps have finer precision than 7z's 100 ns units. Each is stored at the earlier 100 ns instant. The input files retain their exact timestamps.",
                    "archive-7z-precision", "Use 100 ns precision"));
            if (cab is { OmittedDirectories: > 0 })
            {
                bool one = cab.OmittedDirectories == 1;
                string note = !request.MoveSources ? "" : one ? "; it and the folders above it stay where they are"
                    : "; they and the folders above them stay where they are";
                parts.Add(("Leave out folders without files?", // CAB-RV-02, CAB-RV-02m
                    "A cabinet stores files only. " + (one ? "1 folder" : Invariant($"{cab.OmittedDirectories:N0} folders")) +
                    " would hold no file in it and will not be added" + note + ". Everything else is " +
                    (request.MoveSources ? "moved" : "added") + " as planned.",
                    "archive-cab-directories", "Continue without them"));
                samples.AddRange(cab.OmittedDirectorySamples);
            }
            if (cab is { AdjustedTimes: > 0 })
                parts.Add(("Store adjusted times?", "A cabinet stores times from 1980 to 2107. " + (cab.AdjustedTimes == 1 // CAB-RV-05
                    ? "1 of the files has a time outside that range; it will be stored with the nearest time a cabinet can hold."
                    : Invariant($"{cab.AdjustedTimes:N0} of the files have a time outside that range; each will be stored with the nearest time a cabinet can hold.")),
                    "archive-cab-times", "Store adjusted times"));
            if (cab is not null && (cab.ReencodesBlocksWithoutChecksum || cab.ExtraCpu.TotalSeconds >= ArchiveCabReviewFacts.CpuNoticeSeconds ||
                                    cab.VanishedDirectories > 0 || cab.ReencodedNames > 0))
            {
                var lines = new List<string>();
                if (CabCost(cab) is { } cost) lines.Add(cost); // CAB-RV-03
                if (cab.ReencodesBlocksWithoutChecksum) // CAB-RV-04
                    lines.Add((cab.BlocksWithoutChecksum == 1 ? "1 of " : Invariant($"{cab.BlocksWithoutChecksum:N0} of ")) +
                        (cab.Blocks == 1 ? "1 data block" : Invariant($"{cab.Blocks:N0} data blocks")) +
                        (cab.BlocksWithoutChecksum == 1 ? " has no checksum. Files that depend on it" : " have no checksum. Files that depend on these blocks") +
                        " could already be damaged. FileCat will calculate new checksums when it recompresses the data.");
                if (cab.ExtraCpu.TotalSeconds >= ArchiveCabReviewFacts.CpuNoticeSeconds) // CAB-RV-06
                {
                    double minutes = Math.Ceiling(cab.ExtraCpu.TotalMinutes);
                    lines.Add($"Compressing {CabTexts.Size(cab.LzxEncodedBytes)} with LZX can take up to " +
                        (minutes == 1 ? "1 minute" : Invariant($"{minutes:N0} minutes")) + " of processing time.");
                }
                if (cab.VanishedDirectories > 0) // CAB-RV-07
                    lines.Add(cab.VanishedDirectories == 1 ? "1 folder will no longer exist in the cabinet, because no file remains in it."
                        : Invariant($"{cab.VanishedDirectories:N0} folders will no longer exist in the cabinet, because no file remains in them."));
                if (cab.ReencodedNames > 0) // CAB-RV-10
                    lines.Add((cab.ReencodedNames == 1 ? "1 file name that is stored without a UTF-8 mark"
                        : Invariant($"{cab.ReencodedNames:N0} file names that are stored without a UTF-8 mark")) +
                        " will be stored as UTF-8, with the characters FileCat shows. Windows' extrac32 does not read UTF-8 names.");
                parts.Add(("Review this cabinet change", string.Join("\n", lines), "archive-cab-change", "Continue"));
                samples.AddRange(cab.VanishedDirectorySamples);
            }
            if (parts.Count == 0) return;
            job.Checkpoint();
            bool single = parts.Count == 1; bool replacing = includeReplacements && review.ReplacementNames > 0;
            string title = single ? parts[0].Title : "Review this archive change";
            string text = (single ? parts[0].Text : string.Join("\n", parts.Select(part => "• " + part.Text))) +
                (samples.Count == 0 ? "" : "\n" + ArchiveJobReviewText.Samples(samples));
            string kind = (single ? parts[0].Kind : "archive-review") + "-" + (source?.CatalogRevision ?? job.Id.ToString("N"));
            string label = single ? parts[0].Label : replacing ? ReplaceLabel(review.ReplacedOccurrences) + " and continue" : "Continue with these changes";
            var answer = job.Ask(new ConfirmRequest(title, text, request.ArchivePath, kind, [DecisionAction.CancelJob, DecisionAction.Proceed])
            { InitialAction = DecisionAction.CancelJob, ProceedLabel = label, OffersApplyToAll = false });
            if (answer.Action != DecisionAction.Proceed) { job.Cancel(); job.Checkpoint(); }
        }
        // CAB-RV-03 before the job and CAB-RV-13 after it: a portion whose number is zero is left out, and so is the
        // new CAB folder when no file with data is added; the noun goes with the first portion shown. Null when no
        // portion applies.
        static string? CabCost(ArchiveCabReviewFacts facts) =>
            CabPortions(facts, review: true) is { } text ? text + " A CAB folder is a group of files compressed together." : null;
        static string? CabSummary(ArchiveCabReviewFacts facts) => CabPortions(facts, review: false);
        static string? CabPortions(ArchiveCabReviewFacts facts, bool review)
        {
            var parts = new List<string>();
            void Add(int count, string? size, string verb)
            {
                string number = count == 1 ? "1" : Invariant($"{count:N0}");
                string noun = parts.Count != 0 ? "" : count == 1 ? " CAB folder" : " CAB folders";
                string be = !review ? "" : count == 1 ? " is" : " are";
                parts.Add(number + noun + (size is null ? "" : " (" + size + ")") + be + " " + verb);
            }
            if (facts.RawFolders > 0) Add(facts.RawFolders, null, "copied unchanged");
            if (facts.ReencodedFolders > 0) Add(facts.ReencodedFolders, CabTexts.Size(facts.ReencodedBytes), "compressed again");
            if (facts.RemovedFolders > 0) Add(facts.RemovedFolders, null, "removed");
            if (facts.NewFolderBytes >= 0)
                parts.Add((parts.Count == 0 ? "a new CAB folder" : "a new one") + (review ? " is added (" : " added (") +
                    CabTexts.Size(facts.NewFolderBytes) + ", " + CabTexts.Method(facts.NewFolderType) + ")");
            return parts.Count == 0 ? null : "Cabinet: " + string.Join(", ", parts) + ".";
        }
        static string Invariant(FormattableString text) => FormattableString.Invariant(text);
    }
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
    private static ArchiveWriteException Changed() => new(ArchiveWriteReason.SourceChanged,
        "The archive's native identity, content, timestamp or security metadata changed after the queued review.");
}
