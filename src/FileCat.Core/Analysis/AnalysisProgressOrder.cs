namespace FileCat.Core.Analysis;

/// <summary>
/// Delivers progress snapshots in the order they were taken. A snapshot is numbered under the session lock when it is
/// built, but delivered outside it, so two threads (the walker and a Pause, Stop or storage report) could deliver an
/// older snapshot after a newer one: an observer would then keep a stale phase, such as Scanning after Pausing, with no
/// later report to correct it. Delivery here skips any snapshot older than one already delivered.
/// </summary>
internal sealed class AnalysisProgressOrder
{
    private readonly object _gate = new();
    private long _delivered;

    /// <summary>Delivers the snapshot numbered <paramref name="sequence"/> unless a newer one was delivered; true if it was.</summary>
    internal bool Deliver(long sequence, Action deliver)
    {
        lock (_gate)
        {
            if (sequence <= _delivered) return false;
            _delivered = sequence;
            deliver();
            return true;
        }
    }
}
