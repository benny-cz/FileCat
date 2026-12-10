namespace FileCat.Core.Resources;

/// <summary>
/// Lets a provider compare a selected listing row with a fresh source observation before a reviewed transfer starts.
/// This is metadata evidence, not a stable server object identity or an atomic source handle.
/// </summary>
public interface ISelectedSourceReview
{
    bool MatchesSelectedSources(IReadOnlyList<ItemRef> items, CancellationToken ct);
}

/// <summary>A provider's transient identity for one listed object, retained only for live review and content opening.</summary>
public interface IProviderSourceIdentity
{
    string SourceIdentity { get; }
}
