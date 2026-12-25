using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Jobs;

internal sealed record StorageObjectCallResult(StorageMutationResult Result, bool Canceled = false,
    bool PersistenceFault = false, bool LimitReached = false, StorageProblem? PersistenceProblem = null)
{
    internal bool MustStop => Canceled || PersistenceFault || LimitReached || Result.Effect == StorageEffect.Uncertain;
}

/// <summary>One held object's preparation, durable intent, atomic admission and durable postcondition.
/// The caller retains the traversal/object and all native capacity until this method actually returns.</summary>
internal static class StorageObjectCallRunner
{
    internal static StorageObjectCallResult Run(Job job, StorageTransformJournalWriter writer, int sourceIndex, IStorageObjectLease held)
    {
        var request = job.Request.StorageTransform ?? throw Fault.New<InvalidOperationException>(JobsMsg.MissingStorageRequestText);
        bool efs = StorageJournalPolicy.IsEfs(request.Action);
        if (!Enum.IsDefined(request.Action) || efs != (held is IStorageEfsObjectLease) ||
            writer.Header.JobId != job.Id || writer.Header.Action != request.Action || writer.Header.Scope != request.Scope ||
            writer.Header.ReviewRevision != request.ReviewRevision || writer.Header.EfsConsent != request.EfsConsent ||
            writer.Header.RequiresEfsRecoveryEvidence != (request.Action == StorageAction.EncryptEfs) ||
            sourceIndex < 0 || sourceIndex >= writer.Header.Roots.Length)
            throw Fault.New<InvalidOperationException>(JobsMsg.HeldCallDoesNotBelongToText);
        StorageObjectIdentity identity = held.Identity;
        while (true)
        {
            job.Checkpoint();
            var before = held.Observe(job.Token);
            if (before.Identity != identity) return Refused(before, "held-identity-changed", JobsMsg.HeldObjectIdentityChangedThisObservationText);
            if (NoCall(before, request.Action) is { } noCall) return new(noCall);
            try { before = StorageExecutionRetry.Run(job, held.Path, () => held.PrepareMutation(request.Action, job.Token)); }
            catch (StorageInspectionException error)
            { return new(new(before, null, error.Problem.Code is StorageExecutionRetry.SharingSkipped or StorageExecutionRetry.KeySkipped
                ? StorageEffect.Skipped : StorageEffect.Failed, error.Problem)); }
            catch (IOException error)
            { return new(new(before, null, StorageEffect.Failed, Problem("preparation-failed", JobsMsg.HeldMutationHandleCouldNotPreparedText(ErrorText.ForPeople(error))))); }
            if (before.Identity != identity) return Refused(before, "prepared-identity-changed", JobsMsg.PreparationReturnedDifferentPhysicalObjectNoText);
            if (NoCall(before, request.Action) is { } preparedNoCall) return new(preparedNoCall);

            StorageJournalCall call;
            try { call = writer.FlushIntent(sourceIndex, held.Path, before, (held as IStorageEfsObjectLease)?.RecoveryApproval); }
            catch (StorageJournalLimitException)
            {
                return new(new(before, before, StorageEffect.NotProcessed, Problem("record-limit", JobsMsg.StorageRecoveryRecordLimitReachedSelectText)), LimitReached: true);
            }
            catch (IOException error)
            { return Persistence(new(before, before, StorageEffect.NotProcessed, null), error); }

            var admitted = job.TryAdmitStorageCall(call);
            if (admitted != StorageCallAdmission.Admitted)
            {
                try { writer.FlushNotAttempted(call, admitted == StorageCallAdmission.Canceled ? StorageNoCallReason.Canceled :
                    admitted == StorageCallAdmission.Paused ? StorageNoCallReason.Paused : StorageNoCallReason.StateChanged); }
                catch (IOException error)
                { return Persistence(new(before, before, StorageEffect.NotProcessed, null), error); }
                if (admitted == StorageCallAdmission.Paused) continue; // checkpoint waits; both observations and intent are fresh after Resume
                return new(new(before, before, StorageEffect.NotProcessed,
                    Problem(admitted == StorageCallAdmission.Canceled ? "stopped-before-call" : "call-not-admitted",
                        admitted == StorageCallAdmission.Canceled ? JobsMsg.StoppedBeforeNativeCallThisItemText : JobsMsg.ThisNativeCallNotAdmittedText)),
                    Canceled: admitted == StorageCallAdmission.Canceled);
            }

            StorageMutationResult result;
            // The token no longer controls this admitted call. Stop cannot bypass the held postcondition or its flush.
            try { result = held.ApplyAdmitted(request.Action); }
            catch (Exception error)
            { result = new(before, null, StorageEffect.Uncertain, Problem("admitted-call-threw", JobsMsg.AdmittedCallDidNotReturnTrustworthyText(ErrorText.ForPeople(error)))) { NativeCallAttempted = true }; }
            if (result is null || result.Before is null || result.Before.Identity != identity || result.After is { } after && after.Identity != identity)
                result = new(before, null, StorageEffect.Uncertain, Problem("admitted-identity-invalid", JobsMsg.AdmittedCallReturnedInvalidObjectIdentityText)) { NativeCallAttempted = true };
            try { writer.FlushResult(call, result); }
            catch (IOException error) { return Persistence(result, error); }
            return new(result, Canceled: job.IsCancellationRequested);
        }
    }

    private static StorageObjectCallResult Refused(StorageObservation before, string code, LocalizedText text) =>
        new(new(before, null, StorageEffect.NotProcessed, new(StorageReasonKind.IdentityChanged, code, text, true)));
    private static StorageObjectCallResult Persistence(StorageMutationResult result, IOException error) =>
        new(result, PersistenceFault: true, PersistenceProblem: Problem("storage-evidence-failed", JobsMsg.StorageResultCouldNotSavedDurablyText(ErrorText.ForPeople(error))));
    private static StorageProblem Problem(string code, LocalizedText text) => new(StorageReasonKind.TransientFailure, code, text, true);
    private static StorageMutationResult? NoCall(StorageObservation before, StorageAction action)
    {
        if (before.Ineligible is { } problem) return new(before, before, StorageEffect.Skipped, problem);
        var state = StorageJournalPolicy.State(action, before);
        if (state is not (StorageObservationState.Enabled or StorageObservationState.Disabled))
            return new(before, before, StorageEffect.NotProcessed, StorageJournalPolicy.IsEfs(action)
                ? Problem("efs-unknown", JobsMsg.HeldEfsStateCouldNotEstablishedText)
                : Problem("compression-unknown", JobsMsg.HeldCompressionStateCouldNotEstablishedText));
        return state == StorageJournalPolicy.Desired(action) ? new(before, before, StorageEffect.AlreadySatisfied, null) : null;
    }
}
