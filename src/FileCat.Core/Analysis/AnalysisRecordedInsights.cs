using System.Diagnostics;
using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>Which allocation of a file the system reported.</summary>
internal enum AnalysisReportedAllocation { Primary, TotalFile, File }

internal sealed partial class AnalysisRecipePreviews
{
    private static readonly AnalysisMeasurement Unmeasured = AnalysisMeasurement.Missing(MeasurementState.Unsupported);
    internal const ulong SmallFileBytes = 64 * 1024;
    private const ulong SmallFileFolderMinimum = 32;
    private ulong _unlocatedIssues;
    private LocalizedText? _coverageNote;

    internal void AddDifference(AnalysisNode node, AnalysisObject? obj, StorageFact? fact)
    {
        if (!node.IncludedByPolicy || node.MetadataState == MeasurementState.Excluded || node.Cloud == true)
        { _excluded++; return; }
        if (node.MetadataState != MeasurementState.Known ||
            obj?.LogicalLength.Value is not { } logical || fact?.Measurement.Value is not { } assigned)
        { _unknown++; return; }
        if (logical == assigned) return;
        var delta = logical > assigned ? logical - assigned : assigned - logical;
        var priority = (true, delta, ulong.MaxValue - node.Id);
        if (!AdmitRow(priority)) return;
        var allocation = fact.BasisId switch
        {
            AnalysisComponents.WindowsPrimaryAllocationBasis => AnalysisReportedAllocation.Primary,
            AnalysisComponents.DarwinTotalAllocationBasis => AnalysisReportedAllocation.TotalFile,
            _ => AnalysisReportedAllocation.File
        };
        string basis = AnalysisNames.Display(fact.BasisId, 80);
        var finding = new AnalysisRecipeFinding(AnalysisRecipeMatch.Candidate, logical > assigned
            ? AnalysisMsg.LogicalSizeLargerText(allocation, Bytes(logical), Bytes(assigned), basis)
            : AnalysisMsg.ReportedAllocationLargerText(allocation, Bytes(logical), Bytes(assigned), basis));
        Enqueue(new(node.Id, node.RootId, AnalysisNames.Value(AnalysisNames.DisplayName(node, 256)), AnalysisMeasurement.Known(delta), finding), priority);

        // An imported analysis may record more bytes than a size can hold.
        static LocalizedText Bytes(UInt128 amount) => amount <= long.MaxValue
            ? LocalizedText.Of(MessageArg.Size((long)amount, SizeStyle.Exact))
            : AnalysisMsg.BytesBeyondCountText(amount.ToString("N0", CultureInfo.InvariantCulture));
    }

    internal static StorageFact? ReportedFileAllocation(List<StorageFact> facts)
    {
        StorageFact? primary = null;
        foreach (var fact in facts)
        {
            if (fact.ComponentId != "reported-data") continue;
            bool qualifiedInclusion = fact.BasisId == AnalysisComponents.DarwinTotalAllocationBasis &&
                fact.Includes.Length == 1 && fact.Includes[0] == AnalysisComponents.ResourceForkComponent;
            if (!fact.Includes.IsEmpty && !qualifiedInclusion || primary is not null &&
                (primary.BasisId != fact.BasisId || primary.Measurement != fact.Measurement || primary.Method != fact.Method ||
                    !primary.Includes.SequenceEqual(fact.Includes)))
                return null;
            primary = fact;
        }
        return primary;
    }

    internal static bool CountsSmallPaths(AnalysisNode path) => path is
        { Kind: AnalysisKind.File, Cloud: not true, IncludedByPolicy: true, MetadataState: not MeasurementState.Excluded };

    internal static bool SmallSize(AnalysisNode path, AnalysisObject? obj) =>
        path.MetadataState == MeasurementState.Known && obj?.LogicalLength.Value is { } size && size <= SmallFileBytes;

    internal static bool SingleLink(AnalysisObject? obj) => obj is { VerifiedIdentity.Length: > 0 } && obj.LinkCount.Value == UInt128.One;

    internal struct SmallFolder
    {
        private ulong _known, _unknownSize, _knownAllocation;
        private UInt128 _allocation;
        private string? _basis;
        private bool _incompatible;

        internal void Add(AnalysisNode path, AnalysisObject? obj, StorageFact? fact)
        {
            if (path.MetadataState != MeasurementState.Known || obj?.LogicalLength.Value is null)
            { _unknownSize++; return; }
            if (!SmallSize(path, obj)) return;
            _known++;
            if (!SingleLink(obj) || fact?.Measurement.Value is not { } amount) return;
            _knownAllocation++;
            if (_basis is not null && _basis != fact.BasisId || amount > UInt128.MaxValue - _allocation)
            { _incompatible = true; return; }
            _basis = fact.BasisId;
            _allocation += amount;
        }

        internal void Offer(AnalysisRecipePreviews preview, AnalysisNode directory)
        {
            if (_known < SmallFileFolderMinimum)
            {
                if (_known + _unknownSize >= SmallFileFolderMinimum) preview._unknown++;
                return;
            }
            bool combined = !_incompatible && _knownAllocation != 0;
            var paths = Fmt.Parts(AnalysisMsg.CountSmallFilePathsText((long)_known), AnalysisMsg.CountDirectFilePathsUnknownSizeText((long)_unknownSize));
            var allocation = combined ? AnalysisMsg.KnownAllocationMeasuredForFilesText((long)_knownAllocation)
                : _incompatible ? AnalysisMsg.RecordedAllocationCannotBeCombinedText : AnalysisMsg.KnownSingleLinkAllocationUnavailableText;
            preview.AddPathRow(directory, combined ? AnalysisMeasurement.Known(_allocation) : Unmeasured,
                new(AnalysisRecipeMatch.Candidate, Fmt.Sentences(paths, allocation)), true, _known);
        }
    }

    internal static bool QualifyingIssue(AnalysisIssue issue) => issue.State is MeasurementState.Failed or
        MeasurementState.Changed or MeasurementState.Unsupported or MeasurementState.Pending;

    internal void AddIssue(AnalysisIssue issue, AnalysisNode? path, ulong row)
    {
        if (!QualifyingIssue(issue)) return;
        if (issue.NodeId.HasValue && path is null || path is not null && issue.RootId is { } owner && path.RootId != owner)
        { _unlocatedIssues++; return; }
        string? root = path?.RootId ?? issue.RootId;
        if (root is null) { _unlocatedIssues++; return; }
        if (!IncludesRoot(root)) return;
        UInt128 order = issue.State switch { MeasurementState.Failed => 4, MeasurementState.Changed => 3, MeasurementState.Unsupported => 2, _ => 1 };
        var priority = (true, order, ulong.MaxValue - row);
        if (!AdmitRow(priority)) return;
        // I-01: the reason in words first; the recorded code and state stay for anyone who wants them, the state in words
        // (L-03, review round 1, #16), as Coverage details shows them.
        var (reason, advice) = AnalysisReadFailure.Describe(issue.Code);
        var evidence = new AnalysisRecipeFinding(AnalysisRecipeMatch.Candidate,
            AnalysisMsg.ReasonAdviceRecordedText(reason, advice, AnalysisReadFailure.Recorded(issue, 160)));
        var name = path is null ? AnalysisMsg.LocationObservationText : AnalysisNames.Value(AnalysisNames.DisplayName(path, 256));
        Enqueue(new(path?.Id ?? 0, root, name, Unmeasured, evidence), priority);
    }

    internal void CompleteIssues(ulong samples, ulong totalIssues)
    {
        if (totalIssues > samples) _coverageNote = AnalysisMsg.CaptureRetainsSampleOfIssuesText;
        if (_unlocatedIssues != 0) _coverageNote = Fmt.Sentences(_coverageNote, AnalysisMsg.IssueRecordsWithoutLocationText((long)_unlocatedIssues));
    }

    private ulong _measuredStreamFiles, _measuredForkFiles;

    internal void AddExtraData(AnalysisNode node, List<StorageFact>? facts)
    {
        if (!node.IncludedByPolicy || node.MetadataState == MeasurementState.Excluded || node.Cloud == true)
        { _excluded++; return; }
        StorageFact? fact = null;
        if (node.MetadataState == MeasurementState.Known && facts is not null)
            foreach (var observation in facts)
            {
                if (!AnalysisComponents.IsExtraAllocation(observation)) continue;
                if (fact is not null && (fact.ComponentId != observation.ComponentId || fact.Measurement != observation.Measurement))
                { _unknown++; return; }
                fact = observation;
            }
        if (fact?.Measurement.Value is not { } amount)
        { _unknown++; return; }
        bool fork = fact.ComponentId == AnalysisComponents.ResourceForkComponent;
        if (fork) _measuredForkFiles++; else _measuredStreamFiles++;
        if (amount != 0)
            AddPathRow(node, fact.Measurement, new(AnalysisRecipeMatch.Candidate,
                fork ? AnalysisMsg.ResourceForkAllocationText : AnalysisMsg.NamedStreamAllocationText), true, amount);
    }

    internal void CompleteExtraData()
    {
        if (_measuredStreamFiles == 0 && _measuredForkFiles == 0)
        {
            _coverageNote = AnalysisMsg.NoStreamOrForkAllocationText;
            return;
        }
        _coverageNote = Fmt.Sentences(
            _measuredStreamFiles == 0 ? null : AnalysisMsg.NamedStreamAllocationMeasuredText((long)_measuredStreamFiles),
            _measuredForkFiles == 0 ? null : AnalysisMsg.ResourceForkAllocationMeasuredText((long)_measuredForkFiles),
            AnalysisMsg.ExtendedAttributeAllocationUnavailableText);
    }
}

public sealed partial class AnalysisDatasetLease
{
    private async Task ReadRecordedInsightAsync(AnalysisIndexedGraphReader reader, AnalysisRecipePreviews preview, CancellationToken cancel)
    {
        if (preview.Recipe == AnalysisMetadataRecipe.UnmeasuredLocations)
        {
            ulong next = 1;
            while (next <= Descriptor.SampledIssues)
                await AnalysisIo.Run(_io, _device, token =>
                {
                    var clock = Stopwatch.StartNew();
                    int records = 0;
                    long bytes = 0;
                    while (next <= Descriptor.SampledIssues && records++ < AnalysisLimits.BatchRecords &&
                        bytes < AnalysisLimits.BatchBytes && clock.ElapsedMilliseconds < 20)
                    {
                        token.ThrowIfCancellationRequested();
                        ulong row = next++;
                        var issue = reader.ReadIssue(row, token);
                        bytes += IssueBytes(issue);
                        if (!AnalysisRecipePreviews.QualifyingIssue(issue)) continue;
                        var path = issue.NodeId is { } id ? reader.ReadPath(id, token) : null;
                        if (path is not null) bytes += AnalysisIndexedFilter.Cost(path);
                        preview.AddIssue(issue, path, row);
                    }
                    return true;
                }, cancel).ConfigureAwait(false);
            preview.CompleteIssues(Descriptor.SampledIssues, Descriptor.Issues);
            return;
        }

        ulong pathAt = 1, childAt = 0, childCount = 0;
        AnalysisNode? directory = null;
        AnalysisRecipePreviews.SmallFolder small = default;
        while (pathAt <= Descriptor.Paths || directory is not null)
            await AnalysisIo.Run(_io, _device, token =>
            {
                var clock = Stopwatch.StartNew();
                int records = 0;
                long bytes = 0;
                while (records++ < AnalysisLimits.BatchRecords && bytes < AnalysisLimits.BatchBytes && clock.ElapsedMilliseconds < 20)
                {
                    token.ThrowIfCancellationRequested();
                    if (directory is not null && childCount == 0)
                    {
                        small.Offer(preview, directory);
                        directory = null;
                    }
                    if (directory is null)
                    {
                        if (pathAt > Descriptor.Paths) break;
                        var path = reader.ReadPathRowRecord(pathAt++, token);
                        bytes += AnalysisIndexedFilter.Cost(path.Node);
                        if (path.Node is not { Kind: AnalysisKind.Directory, IncludedByPolicy: true, Cloud: not true, MetadataState: MeasurementState.Known } ||
                            !preview.IncludesRoot(path.Node.RootId)) continue;
                        var range = reader.Children(path.RootIndex, path.Node.Id, token);
                        (childAt, childCount) = (range.First, range.Count);
                        directory = path.Node;
                        small = default;
                        continue;
                    }
                    var child = reader.ReadPathRow(reader.ReadIndex(AnalysisIndexedGraphRevision.Children, childAt++, token).Value, token);
                    childCount--;
                    bytes += AnalysisIndexedFilter.Cost(child);
                    if (!AnalysisRecipePreviews.CountsSmallPaths(child)) continue;
                    var obj = child.ObjectId is { } id && child.MetadataState == MeasurementState.Known
                        ? ReadRequiredObservedObject(reader, id, token) : null;
                    if (obj is not null) bytes += 1024L + (obj.VerifiedIdentity?.Length ?? 0) * 2L + (obj.VersionEvidence?.Length ?? 0) * 2L;
                    var facts = AnalysisRecipePreviews.SmallSize(child, obj) && AnalysisRecipePreviews.SingleLink(obj)
                        ? ReadRecipeComponents(reader, obj!.Id, ref bytes, token) : null;
                    small.Add(child, obj, facts is null ? null : AnalysisRecipePreviews.ReportedFileAllocation(facts));
                }
                return true;
            }, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
    }
}
