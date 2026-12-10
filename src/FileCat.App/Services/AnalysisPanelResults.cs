using System.Collections.Immutable;
using System.Text;
using FileCat.Core.Analysis;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

internal sealed record AnalysisPanelFolder(string DisplayPath, ImmutableArray<EntryData> Entries, AnalysisTaint Taint = AnalysisTaint.OrdinarySensitive)
{
    internal const int MaximumEntries = 4096;
    internal const int MaximumNameBytes = 2 * 1024 * 1024;
}

internal static class AnalysisPanelResults
{
    internal const string LimitMessage = "Select up to 4,096 observed entries and 2 MiB of displayed paths to open them in the workspace.";

    internal static async Task<AnalysisPanelFolder> ReadAsync(IReadOnlySet<ulong> selected, string label, IReadOnlyList<RootBinding> roots, AnalysisTaint taint,
        Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read, CancellationToken cancellation,
        Func<AnalysisPathMetadata, CancellationToken, Task<AnalysisIndexedAcquisition.PanelTarget?>>? captureTarget = null)
    {
        if (AnalysisAdmission.Refusal() is { } refusal) throw new InvalidOperationException(refusal);
        if (selected.Count == 0) throw new InvalidOperationException("Mark entries or focus one observed path first.");
        if (selected.Count > AnalysisPanelFolder.MaximumEntries) throw new NotSupportedException(LimitMessage);

        var lineage = new AnalysisReportLineage(roots, read);
        var rows = ImmutableArray.CreateBuilder<EntryData>(selected.Count);
        int nameBytes = 0;
        foreach (ulong id in selected.Order())
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = await read(id, cancellation).ConfigureAwait(false);
            if (entry.Id != id) throw new InvalidDataException("A selected path is absent from this analysis revision.");
            string path = await lineage.ResolveAsync(entry, cancellation).ConfigureAwait(false);
            nameBytes = checked(nameBytes + Encoding.UTF8.GetByteCount(path));
            if (path.Length == 0) throw new NotSupportedException("A selected entry has no recorded location.");
            if (path == AnalysisReportLineage.TooLong || nameBytes > AnalysisPanelFolder.MaximumNameBytes)
                throw new NotSupportedException(LimitMessage);

            AnalysisIndexedAcquisition.PanelTarget? target = null;
            if (taint == AnalysisTaint.OrdinarySensitive && captureTarget is not null &&
                entry is { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true } &&
                entry is { Kind: AnalysisKind.Directory } or { Kind: AnalysisKind.File, ParentId: > 0 })
                target = await captureTarget(entry, cancellation).ConfigureAwait(false);

            var flags = EntryFlags.ReadOnly | EntryFlags.Unavailable;
            if (entry.Kind == AnalysisKind.Link) flags |= EntryFlags.Link;
            if (entry.Cloud == true) flags |= EntryFlags.Offline;
            var times = entry.Times;
            if (times is not null) flags |= EntryTimes.FlagFor(TimeSpan.FromTicks((long)Math.Min(times.ModifiedPrecisionTicks, (ulong)long.MaxValue)));
            rows.Add(new(path, entry.Kind == AnalysisKind.Directory ? EntryKind.Directory : EntryKind.File,
                size: -1, modified: times?.ModifiedUtc?.UtcTicks ?? 0)
            {
                Created = times?.CreatedUtc?.UtcTicks ?? 0,
                Flags = flags,
                Tag = target
            });
        }
        return new($"{label} · {rows.Count:N0} observed paths", rows.MoveToImmutable(), taint);
    }
}
