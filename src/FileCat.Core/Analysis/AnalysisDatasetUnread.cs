using System.Collections.Immutable;
using System.Diagnostics;

namespace FileCat.Core.Analysis;

/// <summary>An entry a recorded scan could not read or measure: the entry, its recorded ancestors (nearest first) and its first such issue.</summary>
public sealed record AnalysisDatasetUnreadItem(AnalysisNode Node, ImmutableArray<AnalysisNode> Ancestors, AnalysisIssue Issue);

/// <summary>The unread entries listed (at most the requested number, folders first) and how many there are in all.</summary>
public sealed record AnalysisDatasetUnreadItems(ImmutableArray<AnalysisDatasetUnreadItem> Items, int Total, bool SampledIssues);

public sealed partial class AnalysisDatasetLease
{
    /// <summary>
    /// M-05 (private-index view): the files and folders this capture could not read or measure. They are the qualifying
    /// issues of the recipe "Unmeasured and unreadable locations" that name an entry, without scan boundaries; one per
    /// entry (its first issue), folders before files, in recorded order. Each comes with its recorded ancestors, so a
    /// caller can name its path. Read-only, bounded and in batches like the recipe.
    /// </summary>
    public Task<AnalysisDatasetUnreadItems> ReadUnreadItemsAsync(int maximum, CancellationToken cancellation = default)
    {
        if (maximum is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(maximum));
        return _owned.UseAsync(async reader =>
        {
            var seen = new HashSet<ulong>();
            var folders = new List<(AnalysisNode Node, AnalysisIssue Issue)>(); var files = new List<(AnalysisNode Node, AnalysisIssue Issue)>();
            int total = 0; ulong next = 1;
            while (next <= Descriptor.SampledIssues)
                await AnalysisIo.Run(_io, _device, token =>
                {
                    var clock = Stopwatch.StartNew(); int records = 0;
                    while (next <= Descriptor.SampledIssues && records++ < AnalysisLimits.BatchRecords && clock.ElapsedMilliseconds < 20)
                    {
                        token.ThrowIfCancellationRequested();
                        var issue = reader.ReadIssue(next++, token);
                        if (!AnalysisRecipePreviews.QualifyingIssue(issue) || issue.NodeId is not { } id || AnalysisCoverage.BoundaryKind(issue.Code) is not null ||
                            !seen.Add(id)) continue;
                        var node = reader.ReadPath(id, token);
                        if (node.Kind is not (AnalysisKind.Directory or AnalysisKind.File)) continue;
                        total++;
                        var list = node.Kind == AnalysisKind.Directory ? folders : files;
                        if (folders.Count + files.Count < maximum || node.Kind == AnalysisKind.Directory && folders.Count < maximum) list.Add((node, issue));
                    }
                    return true;
                }, cancellation).ConfigureAwait(false);
            var chosen = folders.Concat(files).Take(maximum).ToArray();
            var items = ImmutableArray.CreateBuilder<AnalysisDatasetUnreadItem>(chosen.Length);
            int at = 0;
            while (at < chosen.Length)
                await AnalysisIo.Run(_io, _device, token =>
                {
                    var clock = Stopwatch.StartNew();
                    while (at < chosen.Length && clock.ElapsedMilliseconds < 20)
                    {
                        var (node, issue) = chosen[at++];
                        var ancestors = ImmutableArray.CreateBuilder<AnalysisNode>();
                        ulong parent = node.ParentId;
                        for (int depth = 0; parent != 0 && depth <= AnalysisLimits.Depth; depth++)
                        {
                            token.ThrowIfCancellationRequested();
                            var ancestor = reader.ReadPath(parent, token); ancestors.Add(ancestor); parent = ancestor.ParentId;
                        }
                        items.Add(new(node, ancestors.ToImmutable(), issue));
                    }
                    return true;
                }, cancellation).ConfigureAwait(false);
            return new AnalysisDatasetUnreadItems(items.MoveToImmutable(), total, Descriptor.Issues > Descriptor.SampledIssues);
        });
    }
}
