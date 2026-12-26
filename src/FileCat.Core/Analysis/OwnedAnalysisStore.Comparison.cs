using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>One-use review of an exact comparison bundle in the current owned private directory.</summary>
public sealed class OwnedAnalysisComparisonDeleteReview
{
    internal readonly OwnedAnalysisStore Owner;
    internal readonly string NativeIdentity, Sha256;
    private int _used;
    internal OwnedAnalysisComparisonDeleteReview(OwnedAnalysisStore owner, string name, string nativeIdentity,
        AnalysisComparisonFormat.ContainerInspection inspected)
    {
        Owner = owner; Name = name; NativeIdentity = nativeIdentity; Sha256 = inspected.Sha256;
        ComparisonId = inspected.Id; Bytes = inspected.Bytes; SavedUtc = inspected.SavedUtc; Taint = inspected.Taint;
    }
    public string Name { get; }
    public Guid ComparisonId { get; }
    public long Bytes { get; }
    public DateTimeOffset SavedUtc { get; }
    public AnalysisTaint Taint { get; }
    internal void Consume(OwnedAnalysisStore owner)
    {
        if (!ReferenceEquals(owner, Owner)) throw Fault.New<ArgumentException>(Analysis2Msg.ThisComparisonReviewBelongsToAnotherText);
        if (Interlocked.Exchange(ref _used, 1) != 0) throw Fault.New<InvalidOperationException>(Analysis2Msg.ThisComparisonReviewAlreadyUsedObtainText);
    }
}

public sealed record OwnedAnalysisComparisonDeletionOutcome(OwnedAnalysisDeletionState State, Guid ComparisonId,
    string Name, bool RemovalConfirmed, LocalizedText Detail);
public sealed class OwnedAnalysisComparisonDeletionException : IOException
{
    public OwnedAnalysisComparisonDeletionException(OwnedAnalysisComparisonDeletionOutcome outcome, Exception inner) : base(outcome.Detail.ToString(), inner)
    {
        Outcome = outcome;
        Fault.Attach(this, outcome.Detail);
    }
    public OwnedAnalysisComparisonDeletionOutcome Outcome { get; }
}

public sealed partial class OwnedAnalysisStore
{
    private static void RequireComparison(Contents data, string name, CancellationToken cancellation)
    {
        RequireProfile(data, cancellation);
        if (!data.Store!.ComparisonNames(cancellation).Contains(name, StringComparer.Ordinal))
            throw Fault.New<FileNotFoundException>(Analysis2Msg.SelectedComparisonAbsentFromThisPrivateText);
    }
    private static AnalysisPrivateFile OpenComparison(Contents data, string name, bool maintenance)
    {
        using var directory = data.Store!.BorrowDirectory();
        return maintenance ? directory.OpenMaintenance(name) : directory.OpenRead(name);
    }

    public Task<OwnedAnalysisComparisonDeleteReview> PrepareComparisonDeleteAsync(string name, CancellationToken cancellation = default)
    {
        AnalysisPrivateInventoryStore.ValidateComparisonName(name);
        return _owned.UseAsync<OwnedAnalysisComparisonDeleteReview>(async data =>
        {
            var work = new DeletionWork();
            try
            {
                var basis = await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireComparison(data, name, token); work.Payload = OpenComparison(data, name, maintenance: false);
                    if (work.Payload.Stream.Length is < 1 or > AnalysisLimits.InventoryBytes) throw Fault.New<InvalidDataException>(Analysis2Msg.SavedComparisonExceedsItsSizeLimitText);
                    return (Identity: work.Payload.Identity, Bytes: work.Payload.Stream.Length);
                }, cancellation).ConfigureAwait(false);
                var inspected = await AnalysisComparisonFormat.InspectContainerAsync(work.Payload!.Stream, work.Payload.Verify, _io, _device, cancellation).ConfigureAwait(false);
                if (inspected.Bytes != basis.Bytes) throw Fault.New<InvalidDataException>(Analysis2Msg.SavedComparisonSizeChangedDuringReviewText);
                await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireComparison(data, name, token); work.Payload!.Verify(); work.ClosePayload();
                    work.Payload = OpenComparison(data, name, maintenance: true);
                    if (work.Payload.Identity != basis.Identity || work.Payload.Stream.Length != basis.Bytes)
                        throw Fault.New<InvalidDataException>(Analysis2Msg.SelectedComparisonObjectChangedObtainFreshText);
                    work.ClosePayload(); return true;
                }, cancellation).ConfigureAwait(false);
                return new(this, name, basis.Identity, inspected);
            }
            finally { await AnalysisIo.ReleaseScratchAsync(_io, _device, work).ConfigureAwait(false); }
        });
    }

    public Task<OwnedAnalysisComparisonDeletionOutcome> DeleteComparisonAsync(OwnedAnalysisComparisonDeleteReview review, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(review); review.Consume(this);
        return _owned.UseAsync<OwnedAnalysisComparisonDeletionOutcome>(async data =>
        {
            var work = new DeletionWork(); Exception? failure = null; bool attempted = false, removed = false;
            try
            {
                await AnalysisIo.Run(_io, _device, token =>
                {
                    work.Writer = data.Store!.OpenCatalogLock(token); RequireComparison(data, review.Name, token);
                    work.Payload = OpenComparison(data, review.Name, maintenance: true);
                    if (work.Payload.Identity != review.NativeIdentity || work.Payload.Stream.Length != review.Bytes)
                        throw Fault.New<InvalidDataException>(Analysis2Msg.ReviewedComparisonObjectChangedObtainFreshText);
                    return true;
                }, cancellation).ConfigureAwait(false);
                var inspected = await AnalysisComparisonFormat.InspectContainerAsync(work.Payload!.Stream, work.Payload.Verify, _io, _device, cancellation).ConfigureAwait(false);
                if (inspected.Id != review.ComparisonId || inspected.Bytes != review.Bytes || inspected.Sha256 != review.Sha256)
                    throw Fault.New<InvalidDataException>(Analysis2Msg.ReviewedComparisonBytesChangedObtainFreshText);
                await AnalysisIo.Run(_io, _device, token =>
                {
                    RequireProfile(data, token); work.Writer!.Verify(); work.Payload!.Verify(); token.ThrowIfCancellationRequested();
                    attempted = true; work.Payload.RemoveOwned(); work.ClosePayload(); removed = true; return true;
                }, cancellation).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
                if (work.Payload is { RemovalRequested: false }) attempted = false;
            }
            finally
            {
                try { await AnalysisIo.ReleaseScratchAsync(_io, _device, work).ConfigureAwait(false); }
                catch (Exception close) { failure = failure is null ? close : new AggregateException(failure, close); }
            }
            if (failure is null) return new(OwnedAnalysisDeletionState.Deleted, review.ComparisonId, review.Name, true,
                Analysis2Msg.SavedComparisonDeletedText);
            bool uncertain = attempted && !removed || AnalysisCloseUnconfirmedException.IsPresent(failure);
            if (!uncertain && failure is OperationCanceledException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            var detail = uncertain ? AnalysisMsg.ComparisonRemovalUnconfirmedText
                : Fmt.Sentences(AnalysisMsg.SavedComparisonKeptText, ErrorText.ForPeople(failure));
            throw new OwnedAnalysisComparisonDeletionException(new(uncertain ? OwnedAnalysisDeletionState.Uncertain : OwnedAnalysisDeletionState.Kept,
                review.ComparisonId, review.Name, removed, detail), failure);
        });
    }
}
