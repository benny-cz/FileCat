using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>One fresh runtime review over an existing complete unpublished-in-catalog history object.</summary>
internal sealed class AnalysisRollingRecoveryReview
{
    internal readonly OwnedAnalysisStore Owner;
    internal readonly Guid? CatalogId;
    internal readonly string NativeIdentity;
    internal readonly AnalysisInventoryFormat.ContainerInspection Inspection;
    private int _used;
    internal string Name { get; }
    internal Guid InventoryId => Inspection.Id;
    internal long Bytes => Inspection.Bytes;
    internal string Sha256 => Inspection.Sha256;
    internal AnalysisRollingRecoveryReview(OwnedAnalysisStore owner, Guid? catalog, string name, string identity,
        AnalysisInventoryFormat.ContainerInspection inspection)
    { Owner = owner; CatalogId = catalog; Name = name; NativeIdentity = identity; Inspection = inspection; }
    internal void Consume(OwnedAnalysisStore owner)
    {
        if (!ReferenceEquals(Owner, owner) || Interlocked.Exchange(ref _used, 1) != 0)
            throw Fault.New<InvalidOperationException>(Analysis2Msg.ObtainFreshReviewThisHistoryCopyText);
    }
}

public sealed partial class OwnedAnalysisStore
{
    internal Task<AnalysisRollingRecoveryReview> PrepareRollingRecoveryAsync(string name, CancellationToken cancellation) =>
        _owned.UseAsync(async data =>
        {
            if (!data.Rolling || !TryRollingName(name, out Guid id)) throw Fault.New<InvalidOperationException>(Analysis2Msg.GeneratedHistoryCopyRequiredText);
            AnalysisPrivateInventoryStore.DatasetRead? input = null;
            try
            {
                var catalogId = await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token);
                    using var catalog = new AnalysisSavedCatalog(data.Store!).Read(token);
                    RequireUnindexed(data, catalog, name, token);
                    input = AnalysisPrivateInventoryStore.BeginDatasetRead(data.Store!.BorrowDirectory(), name, token);
                    return catalog.CatalogId;
                }, cancellation).ConfigureAwait(false);
                var inspection = await AnalysisInventoryFormat.InspectContainerAsync(input!, _io, _device, cancellation).ConfigureAwait(false);
                if (inspection.Id != id) throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryFilenameCompleteInventoryIdentityDisagreeText);
                return await AnalysisIo.Run(_io, _device, token =>
                {
                    input!.Verify(); RequireProfile(data, token);
                    using var catalog = new AnalysisSavedCatalog(data.Store!).Read(token);
                    RequireUnindexed(data, catalog, name, token);
                    if (catalog.CatalogId != catalogId) throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryChangedDuringInspectionInspectItText);
                    return new AnalysisRollingRecoveryReview(this, catalogId, name, input.Identity, inspection);
                }, cancellation).ConfigureAwait(false);
            }
            finally { if (input is not null) await AnalysisIo.ReleaseScratchAsync(_io, _device, input).ConfigureAwait(false); }
        });

    internal async Task<AnalysisRollingCaptureOutcome> RecoverRollingAsync(AnalysisRollingRecoveryReview review, AnalysisIndexedInventory validated, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(review); ArgumentNullException.ThrowIfNull(validated);
        if (validated.InventoryId != review.InventoryId || validated.SourceBytes != review.Bytes || validated.SourceSha256 != review.Sha256)
            throw Fault.New<InvalidDataException>(Analysis2Msg.RecoveryRequiresGraphValidationExactReviewedText);
        var retained = await validated.AcquireAsync(cancellation).ConfigureAwait(false);
        return await FinishRollingAsync(() =>
        {
            review.Consume(this);
            return _owned.UseAsync(async data =>
        {
            var work = new RollingWork(); bool cataloged = false; Exception? failure = null;
            var receipt = new AnalysisInventoryReceipt(review.InventoryId, review.Name, review.Bytes);
            try
            {
                await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token); work.Writer = data.Store!.OpenCatalogLock(token);
                    using var catalog = new AnalysisSavedCatalog(data.Store).Read(token);
                    RequireUnindexed(data, catalog, review.Name, token);
                    if (catalog.CatalogId != review.CatalogId) throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryChangedAfterRecoveryReviewText);
                    UInt128 bytes = catalog.Entries.Concat(catalog.PendingDeletions.Where(pending => pending.PayloadPresent).Select(pending => pending.Entry))
                        .Aggregate((UInt128)review.Bytes, (sum, entry) => sum + (UInt128)entry.Bytes);
                    if (bytes > (UInt128)AnalysisRollingHistoryPolicy.ByteHardLimit) throw Fault.New<InvalidDataException>(Analysis2Msg.RecoveringThisEntryWouldExceedAbsoluteText);
                    work.Incoming = AnalysisPrivateInventoryStore.BeginDatasetRead(data.Store.BorrowDirectory(), review.Name, token);
                    if (work.Incoming.Identity != review.NativeIdentity) throw Fault.New<InvalidDataException>(Analysis2Msg.ReviewedHistoryObjectChangedText);
                    return true;
                }, cancellation).ConfigureAwait(false);
                var inspected = await AnalysisInventoryFormat.InspectContainerAsync(work.Incoming!, _io, _device, cancellation).ConfigureAwait(false);
                if (inspected != review.Inspection) throw Fault.New<InvalidDataException>(Analysis2Msg.CompleteHistoryBytesChangedAfterReviewText);
                await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token); work.Writer!.Verify(); work.Incoming!.Verify();
                    using (var current = new AnalysisSavedCatalog(data.Store!).Read(token))
                    {
                        RequireUnindexed(data, current, review.Name, token);
                        if (current.CatalogId != review.CatalogId) throw Fault.New<InvalidDataException>(Analysis2Msg.HistoryChangedDuringRecoveryText);
                    }
                    using var writing = new AnalysisSavedCatalog(data.Store!).BeginPublishedWriteUnderLock(work.Writer, receipt,
                        inspected.Coverage, inspected.Taint, AnalysisSavedView.Default, token);
                    writing.Complete(receipt, token); cataloged = true; return true;
                }, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try { await AnalysisIo.ReleaseScratchAsync(_io, _device, work).ConfigureAwait(false); }
                catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            var outcome = new AnalysisRollingCaptureOutcome(failure is null ? AnalysisRollingCaptureState.Saved : AnalysisCloseUnconfirmedException.IsPresent(failure)
                ? AnalysisRollingCaptureState.Uncertain : AnalysisRollingCaptureState.RecoveryRequired,
                review.Name, receipt, cataloged, [], failure is null
                    ? Analysis2Msg.CopyAddedToHistoryText
                    : Analysis2Msg.HistoryRecoveryUnconfirmedText);
            if (failure is not null) throw new AnalysisRollingCaptureException(outcome, failure);
            return outcome;
            });
        }, retained).ConfigureAwait(false);
    }

    private static void RequireUnindexed(Contents data, AnalysisCatalogSnapshot catalog, string name, CancellationToken cancellation)
    {
        if (!data.Rolling) throw Fault.New<InvalidOperationException>(Analysis2Msg.IsolatedHistoryOwnerRequiredText);
        ValidateRollingShape(data.Store!, catalog, null, cancellation, reviewUnindexed: true);
        if (!catalog.UnindexedNames.Contains(name, StringComparer.Ordinal)) throw Fault.New<InvalidDataException>(Analysis2Msg.ThatCopyNoLongerUnindexedRefreshText);
    }
}
