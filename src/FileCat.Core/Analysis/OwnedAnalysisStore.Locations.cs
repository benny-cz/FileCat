using System.Collections.Immutable;

namespace FileCat.Core.Analysis;

public sealed partial class OwnedAnalysisStore
{
    /// <summary>The largest manifest read for a list's location names; a larger one leaves that entry unnamed.</summary>
    internal const int LocationManifestBytes = 256 * 1024;

    /// <summary>
    /// The locations each listed inventory recorded (each root's name and the path it was scanned as), read from the
    /// inventory's manifest, its first record, alone. It lets a history list say what was scanned. The text is for display:
    /// only the manifest's own schema is checked, nothing grants access to a recorded path, and opening the inventory
    /// still validates the whole file. An entry whose file or manifest cannot be read is left out.
    /// </summary>
    internal Task<IReadOnlyDictionary<Guid, ImmutableArray<(string Name, string Locator)>>> ReadRecordedLocationsAsync(
        IReadOnlyCollection<AnalysisSavedEntry> entries, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > AnalysisSavedCatalog.EntryLimit * 2) throw new ArgumentOutOfRangeException(nameof(entries));
        return _owned.RunAsync<IReadOnlyDictionary<Guid, ImmutableArray<(string Name, string Locator)>>>((data, token) =>
        {
            RequireProfile(data, token);
            var found = new Dictionary<Guid, ImmutableArray<(string Name, string Locator)>>();
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var input = AnalysisPrivateInventoryStore.BeginDatasetRead(data.Store!.BorrowDirectory(), entry.Name, token);
                    if (input.Stream.Length != entry.Bytes) continue;
                    if (AnalysisInventoryFormat.ReadManifestOnly(input.Stream, LocationManifestBytes, token) is { } manifest && manifest.Id == entry.InventoryId)
                        found[entry.InventoryId] = manifest.Roots.Select(root => (root.Label, root.DisplayLocator)).ToImmutableArray();
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
            return found;
        }, cancellation);
    }
}
