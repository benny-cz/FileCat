namespace FileCat.Core.Archives;

/// <summary>Parent-held source authority and frozen raw CAB folder map for fresh stage verification.</summary>
public sealed class ArchiveCabVerificationProof
{
    internal ArchiveRetainedBinding? Original { get; }
    internal IReadOnlyList<(int Output, int Source)> RawMap { get; }
    internal bool Snapshot { get; }

    private ArchiveCabVerificationProof(ArchiveRetainedBinding? original,
        IReadOnlyList<(int Output, int Source)> rawMap, bool snapshot)
    {
        Original = original;
        RawMap = Array.AsReadOnly(rawMap.ToArray());
        Snapshot = snapshot;
    }

    internal static ArchiveCabVerificationProof ForTransform(ArchiveRetainedBinding? original,
        IReadOnlyList<(int Output, int Source)> rawMap)
    {
        ArgumentNullException.ThrowIfNull(rawMap);
        return new(original, rawMap, snapshot: false);
    }

    internal static ArchiveCabVerificationProof ForSnapshot(ArchiveRetainedBinding snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new(snapshot, [], snapshot: true);
    }
}
