using FileCat.Core.FileSystem;

namespace FileCat.Core.Jobs;

/// <summary>How far a storage job's advisory scope count has got.</summary>
public enum StorageCountState
{
    /// <summary>No count runs: this adapter does not count, so no time is claimed.</summary>
    None,
    /// <summary>The scope is still being counted: no denominator yet.</summary>
    Counting,
    /// <summary>Every root was counted: the totals are known.</summary>
    Counted,
    /// <summary>The count stopped early (an unreadable root, or the job ended): no time is claimed.</summary>
    Abandoned,
}

/// <summary>A storage job's progress at one moment (<see cref="StorageProgress"/>).</summary>
/// <param name="ItemsDone">Items whose outcome is settled, whatever it is.</param>
/// <param name="BytesDone">File bytes the job's admitted native calls rewrote.</param>
/// <param name="ItemsTotal">Items the scope count has found.</param>
/// <param name="BytesTotal">File bytes the count expects rewritten, less those of items settled without a call.</param>
/// <param name="Count">How far the count has got; only a finished count makes the totals final.</param>
public readonly record struct StorageProgressSnapshot(long ItemsDone, long BytesDone, long ItemsTotal, long BytesTotal, StorageCountState Count)
{
    public bool TotalsFinal => Count == StorageCountState.Counted;
}

/// <summary>
/// What a storage job's time estimate rests on (plan §6.4.1, amended 2026-12-08): the items the engine settled and the
/// file bytes its native calls rewrote, against an advisory count of the approved scope that the adapter runs beside the
/// held walk. The estimate weighs time per item and per byte, because a native call rewrites a whole file. The count
/// decides nothing: <see cref="StorageResultSnapshot"/> alone states outcomes. Until the count has ended there is no
/// denominator, and none is claimed.
/// </summary>
public sealed class StorageProgress(Action<CancellationToken>? waitWhilePaused = null) : IStorageScopeCountSink
{
    private long _itemsDone, _bytesDone, _bytesDropped, _itemsCounted, _bytesCounted;
    private int _count = (int)StorageCountState.None;

    public StorageProgressSnapshot Snapshot()
    {
        var count = (StorageCountState)Volatile.Read(ref _count);
        long counted = Interlocked.Read(ref _bytesCounted), dropped = Interlocked.Read(ref _bytesDropped);
        return new(Interlocked.Read(ref _itemsDone), Interlocked.Read(ref _bytesDone), Interlocked.Read(ref _itemsCounted),
            Math.Max(0, counted - dropped), count);
    }

    /// <summary>The executor is about to start the adapter's count; a count that already ended stays ended.</summary>
    internal void BeginCount() => Interlocked.CompareExchange(ref _count, (int)StorageCountState.Counting, (int)StorageCountState.None);

    /// <summary>The adapter started no count after all.</summary>
    internal void NoCount() => Interlocked.CompareExchange(ref _count, (int)StorageCountState.None, (int)StorageCountState.Counting);

    /// <summary>The engine's settled items, the bytes its calls rewrote, and the counted bytes no call will rewrite.</summary>
    internal void Settled(long items, long bytesDone, long bytesDropped)
    {
        Interlocked.Exchange(ref _itemsDone, items);
        Interlocked.Exchange(ref _bytesDone, bytesDone);
        Interlocked.Exchange(ref _bytesDropped, bytesDropped);
    }

    void IStorageScopeCountSink.Add(long items, long rewrittenBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(items);
        ArgumentOutOfRangeException.ThrowIfNegative(rewrittenBytes);
        Interlocked.Add(ref _itemsCounted, items);
        Interlocked.Add(ref _bytesCounted, rewrittenBytes);
    }

    void IStorageScopeCountSink.End(bool complete)
    {
        // A count can end before its executor marked it begun; either way the first ending stands.
        int ended = (int)(complete ? StorageCountState.Counted : StorageCountState.Abandoned);
        if (Interlocked.CompareExchange(ref _count, ended, (int)StorageCountState.Counting) != (int)StorageCountState.Counting)
            Interlocked.CompareExchange(ref _count, ended, (int)StorageCountState.None);
    }

    void IStorageScopeCountSink.WaitWhilePaused(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        waitWhilePaused?.Invoke(ct);
    }
}
