namespace FileCat.Archives.Cab;

internal sealed class HostBudget
{
    internal const long MinimumReadBytes = 64L << 20;
    internal const long MaximumReadBytes = 256L << 20;
    internal const int MaxCandidates = 4096;
    internal const long MaxChainSteps = 16_777_216;
    internal const int MaxCabinets = 64;
    internal const int NamePartChars = 64;
    internal const int MaxRetainedIndices = 4_194_304;

    private long readBytes;
    private int candidates;
    private long chainSteps;
    private int retainedIndices;

    internal HostBudget(long fileLength)
    {
        if (fileLength < 0) throw new ArgumentOutOfRangeException(nameof(fileLength));
        long doubled = fileLength > MaximumReadBytes / 2 ? MaximumReadBytes : fileLength * 2;
        MaxReadBytes = Math.Clamp(doubled, MinimumReadBytes, MaximumReadBytes);
    }

    internal long MaxReadBytes { get; }
    internal bool Exhausted { get; private set; }

    /// <summary>The chain steps used so far.</summary>
    internal long ChainSteps => chainSteps;

    internal bool TryRead(long bytes)
    {
        if (bytes < 0 || bytes > MaxReadBytes - readBytes) return Refuse();
        readBytes += bytes;
        return true;
    }

    internal bool TryCandidate()
    {
        if (candidates == MaxCandidates) return Refuse();
        candidates++;
        return true;
    }

    internal bool TryChainSteps(long steps)
    {
        if (steps < 0 || steps > MaxChainSteps - chainSteps) return Refuse();
        chainSteps += steps;
        return true;
    }

    internal bool TryRetainIndices(int count)
    {
        if (count < 0 || count > MaxRetainedIndices - retainedIndices) return Refuse();
        retainedIndices += count;
        return true;
    }

    internal void ReleaseIndices(int count)
    {
        if (count < 0 || count > retainedIndices) throw new ArgumentOutOfRangeException(nameof(count));
        retainedIndices -= count;
    }

    private bool Refuse()
    {
        Exhausted = true;
        return false;
    }
}
