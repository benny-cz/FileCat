using System.Collections.Immutable;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public sealed partial class AnalysisSavedCatalog
{
    private ImmutableArray<AnalysisPendingReplacement>.Builder ReadReplacements(string[] names, HashSet<string> present,
        Guid? catalog, ref int bytes, CancellationToken cancellation)
    {
        var result = ImmutableArray.CreateBuilder<AnalysisPendingReplacement>();
        var identities = new HashSet<Guid>(); var operations = new HashSet<Guid>(); var logicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!AnalysisPrivateNames.TryPendingReplacement(name, out var owner, out var previous, out var incoming, out var operation)) continue;
            if (catalog != owner) throw Invalid(AnalysisMsg.ReplacementRecordHasNoMatchingSupportedText);
            if (result.Count >= EntryLimit) throw Invalid(AnalysisMsg.SavedReplacementRecordLimitReachedText);
            byte[] data = store.ReadMetadata(name, cancellation, EntryBytes); bytes = checked(bytes + data.Length);
            if (bytes > TotalBytes) throw Invalid(AnalysisMsg.SavedAnalysisCatalogExceedsItsMetadataText);
            var entry = DecodeEntry(data, owner);
            if (entry.InventoryId != previous || !identities.Add(previous) || !identities.Add(incoming) || !operations.Add(operation) || !logicalNames.Add(entry.Name))
                throw Invalid(AnalysisMsg.SavedReplacementRecordsHaveConflictingGeneratedText);
            result.Add(new(operation, incoming, entry, null, present.Contains(entry.Name),
                present.Contains(AnalysisPrivateNames.ReplacementIncoming(incoming, operation)),
                present.Contains(AnalysisPrivateNames.ReplacementPrevious(previous, operation))));
        }
        return result;
    }

    private static void CompleteReplacements(ImmutableArray<AnalysisPendingReplacement>.Builder replacements,
        ImmutableArray<AnalysisSavedEntry>.Builder entries, ImmutableArray<AnalysisPendingDeletion>.Builder deletions,
        HashSet<Guid> ids, HashSet<string> indexed)
    {
        int slots = entries.Count + deletions.Count;
        for (int index = 0; index < replacements.Count; index++)
        {
            var replacement = replacements[index]; var previous = replacement.Previous;
            if (!ids.Add(previous.InventoryId)) throw Invalid(AnalysisMsg.PreviousReplacementIdentityAlsoCatalogedText);
            var current = entries.SingleOrDefault(entry => entry.InventoryId == replacement.IncomingId);
            if (current is null)
            {
                if (!ids.Add(replacement.IncomingId) || !indexed.Add(previous.Name)) throw Invalid(AnalysisMsg.PendingReplacementConflictsWithAnotherSavedText);
                slots++;
            }
            else
            {
                if (current.Name != previous.Name || deletions.Any(deletion => deletion.Entry.InventoryId == replacement.IncomingId))
                    throw Invalid(AnalysisMsg.CurrentReplacementRecordDoesNotMatchText);
                replacements[index] = replacement with { Current = current };
            }
        }
        if (slots > EntryLimit) throw Invalid(AnalysisMsg.SavedAnalysisCatalogEntryLimitReachedText);
    }
}
