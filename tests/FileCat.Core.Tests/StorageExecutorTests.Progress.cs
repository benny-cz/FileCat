using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

/// <summary>
/// A storage job's estimate inputs (plan §6.4.1, amended 2026-12-08): settled items and rewritten bytes against the
/// adapter's advisory scope count, which never changes the job or its outcome.
/// </summary>
public sealed partial class StorageExecutorTests
{
    private sealed class CountOwner : IDisposable
    {
        internal int Disposals;
        public void Dispose() => Disposals++;
    }

    [Fact]
    public void Progress_moves_each_expected_rewrite_to_done_or_out_of_the_total_and_settles_every_item()
    {
        var changed = new Node("changed") { Bytes = 100 };
        var satisfied = new Node("satisfied") { Bytes = 50, Compression = StorageObservationState.Enabled };
        var refused = new Node("refused") { Bytes = 30, Ineligible = new(StorageReasonKind.FileCatBoundary, "fixture-refusal", LocalizedText.Rendered("Refused fixture."), false) };
        var root = new Node("root", true).Add(changed).Add(satisfied).Add(refused);
        using var h = new Harness([root]);
        var owner = new CountOwner();
        IReadOnlyList<IStorageReviewLease>? counted = null;
        h.Adapter.Count = (roots, action, scope, sink) =>
        {
            counted = roots;
            Assert.Equal(StorageAction.Compress, action); Assert.Equal(StorageScope.ExistingDescendants, scope);
            sink.Add(4, 180); sink.End(true);
            return owner;
        };
        var result = h.Run();
        Assert.Equal(2, result.Counts.Changed); Assert.Equal(1, result.Counts.AlreadySatisfied); Assert.Equal(1, result.Counts.Skipped);
        Assert.Equal(h.Owner.Leases.ToArray(), counted!.ToArray());
        Assert.Equal(1, owner.Disposals);
        // 100 bytes rewritten by a call; 50 already compressed and 30 refused leave the total: nothing is left to do.
        Assert.Equal(new StorageProgressSnapshot(4, 100, 4, 100, StorageCountState.Counted), h.Job.StorageProgress!.Snapshot());
    }

    [Fact]
    public void A_count_that_cannot_start_changes_neither_the_job_nor_its_outcome()
    {
        var file = new Node("file") { Bytes = 10 }; var root = new Node("root", true).Add(file);
        using var h = new Harness([root]);
        h.Adapter.Count = (_, _, _, _) => throw new IOException("Count fixture failure.");
        var result = h.Run();
        Assert.Equal(2, result.Counts.Changed); Assert.Empty(result.Reasons); Assert.Equal(JobState.Completed, result.FinalState());
        Assert.Equal(new StorageProgressSnapshot(2, 10, 0, 0, StorageCountState.Abandoned), h.Job.StorageProgress!.Snapshot());
    }

    [Fact]
    public void Without_an_adapter_count_the_progress_claims_no_totals()
    {
        var file = new Node("file") { Bytes = 10 }; var root = new Node("root", true).Add(file);
        using var h = new Harness([root]);
        h.Run();
        var progress = h.Job.StorageProgress!.Snapshot();
        Assert.Equal(StorageCountState.None, progress.Count); Assert.False(progress.TotalsFinal);
        Assert.Equal(2, progress.ItemsDone); Assert.Equal(10, progress.BytesDone);
    }

    [Fact]
    public void A_paused_job_holds_its_count_between_listings_without_changing_its_state()
    {
        using var h = new Harness([new Node("root", true)]);
        var sink = (IStorageScopeCountSink)h.Job.StorageProgress!;
        h.Job.Pause();
        Assert.Equal(JobState.Pausing, h.Job.State);
        using var released = new ManualResetEventSlim();
        var waiter = new Thread(() => { sink.WaitWhilePaused(Stop); released.Set(); }) { IsBackground = true };
        waiter.Start();
        Assert.False(released.Wait(200, Stop));
        // Only the worker reaching a safe point makes the job Paused; the count's wait changes nothing.
        Assert.Equal(JobState.Pausing, h.Job.State);
        h.Job.Resume();
        Assert.True(released.Wait(TimeSpan.FromSeconds(10), Stop));
        h.Job.Pause();
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.Throws<OperationCanceledException>(() => sink.WaitWhilePaused(stopped.Token));
    }

    [Fact]
    public void Count_states_keep_their_first_ending_and_the_byte_total_never_goes_negative()
    {
        // A count may end before its executor marks it begun; NoCount then changes nothing.
        var early = new StorageProgress();
        ((IStorageScopeCountSink)early).Add(3, 300); ((IStorageScopeCountSink)early).End(true);
        early.BeginCount(); early.NoCount();
        Assert.Equal(new StorageProgressSnapshot(0, 0, 3, 300, StorageCountState.Counted), early.Snapshot());

        var progress = new StorageProgress();
        var sink = (IStorageScopeCountSink)progress;
        progress.BeginCount(); sink.Add(2, 100); progress.Settled(2, 40, 90);
        Assert.Equal(new StorageProgressSnapshot(2, 40, 2, 10, StorageCountState.Counting), progress.Snapshot());
        progress.Settled(2, 40, 150);
        Assert.Equal(0, progress.Snapshot().BytesTotal);
        Assert.Throws<ArgumentOutOfRangeException>(() => sink.Add(-1, 0));
        sink.End(false); sink.End(true);
        Assert.Equal(StorageCountState.Abandoned, progress.Snapshot().Count);

        var none = new StorageProgress();
        none.BeginCount(); none.NoCount();
        Assert.Equal(StorageCountState.None, none.Snapshot().Count);
    }
}
