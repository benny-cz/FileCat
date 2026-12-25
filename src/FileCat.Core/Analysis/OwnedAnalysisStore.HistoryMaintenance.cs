using System.Collections.Immutable;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public sealed partial class OwnedAnalysisStore
{
    // A fresh policy proposal over the isolated store. No new acquisition is necessary.
    // Prepare every exact-object review before removing anything, then reuse the same
    // native deletion transaction used by capture and explicit history maintenance.
    internal Task<AnalysisRollingCaptureOutcome> PruneRollingAsync(AnalysisRollingHistoryPolicy policy,
        IReadOnlySet<Guid>? protectedInventories, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(policy); policy.Validate();
        return FinishRollingAsync(() => _owned.UseAsync<AnalysisRollingCaptureOutcome>(async data =>
        {
            if (!data.Rolling) throw Fault.New<InvalidOperationException>(Analysis2Msg.IsolatedHistoryOwnerRequiredText);
            if (!policy.Enabled) return new(AnalysisRollingCaptureState.Disabled, null, null, false, [], Analysis2Msg.HistoryOffText);
            var work = new RollingWork(); var removed = ImmutableArray.CreateBuilder<Guid>();
            Exception? failure = null; bool mutationStarted = false;
            AnalysisRollingCaptureOutcome? result = null;
            try
            {
                var entries = await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token); work.Writer = data.Store!.OpenCatalogLock(token);
                    return RollingEntries(data, null, token);
                }, cancellation).ConfigureAwait(false);
                var plan = AnalysisRollingHistoryPlanner.Plan(policy,
                    entries.Select(entry => new AnalysisRollingHistoryEntry(entry.InventoryId, entry.Bytes, entry.SavedUtc)).ToArray(),
                    DateTimeOffset.UtcNow, protectedInventories: protectedInventories, cancellation: cancellation);
                if (plan.State != AnalysisHistoryPlanState.Ready)
                    result = new(AnalysisRollingCaptureState.Deferred, null, null, false, [],
                        Analysis2Msg.HistoryMaintenanceDeferredForLimitsText);
                else
                {
                    var reviews = new List<OwnedAnalysisDeleteReview>(plan.ProposedEvictions.Length);
                    foreach (var eviction in plan.ProposedEvictions)
                        reviews.Add(await PrepareDeleteAsync(eviction.InventoryId, cancellation).ConfigureAwait(false));
                    await AnalysisIo.Run(_io, _device, token =>
                    {
                        work.Writer!.Verify();
                        if (!RollingEntries(data, null, token).SequenceEqual(entries))
                            throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryChangedWhileRetentionPreparedExistingText);
                        return true;
                    }, cancellation).ConfigureAwait(false);
                    foreach (var review in reviews)
                    {
                        await AnalysisIo.Run(_io, _device, token => { work.Writer!.Verify(); _ = RollingEntries(data, null, token); return true; }, cancellation).ConfigureAwait(false);
                        mutationStarted = true;
                        try
                        {
                            var outcome = await DeleteUnderHistoryLockAsync(review, work.Writer!, cancellation).ConfigureAwait(false);
                            if (outcome.State != OwnedAnalysisDeletionState.Deleted) throw Fault.New<IOException>(Analysis2Msg.HistoryRemovalNotConfirmedText);
                            removed.Add(review.Entry.InventoryId);
                        }
                        catch (OwnedAnalysisDeletionException error)
                        { if (error.Outcome.PayloadAbsentConfirmed) removed.Add(review.Entry.InventoryId); throw; }
                    }
                    await AnalysisIo.Run(_io, _device, token =>
                    {
                        work.Writer!.Verify(); var final = RollingEntries(data, null, token);
                        if (!final.Select(entry => entry.InventoryId).Order().SequenceEqual(plan.RetainedInventories.Order()) ||
                            final.Aggregate((UInt128)0, (sum, entry) => sum + (UInt128)entry.Bytes) != plan.RetainedBytes)
                            throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryCatalogNoLongerMatchesRetentionText);
                        return true;
                    }, cancellation).ConfigureAwait(false);
                    result = new(AnalysisRollingCaptureState.Maintained, null, null, false, removed.ToImmutable(),
                        removed.Count == 0 ? Analysis2Msg.HistoryWithinLimitsText
                            : AnalysisMsg.RemovedPrivateHistoryCopiesText(removed.Count));
                }
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try { await AnalysisIo.ReleaseScratchAsync(_io, _device, work).ConfigureAwait(false); }
                catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            if (failure is null) return result!;
            var state = AnalysisCloseUnconfirmedException.IsPresent(failure) || ContainsUncertainDeletion(failure) ? AnalysisRollingCaptureState.Uncertain
                : mutationStarted ? AnalysisRollingCaptureState.RecoveryRequired : AnalysisRollingCaptureState.Deferred;
            var detail = mutationStarted ? AnalysisMsg.HistoryMaintenanceUnconfirmedText
                : Fmt.Sentences(AnalysisMsg.HistoryMaintenanceDeferredText, ErrorText.ForPeople(failure));
            throw new AnalysisRollingCaptureException(new(state, null, null, false, removed.ToImmutable(), detail), failure);
        }));
    }
}
