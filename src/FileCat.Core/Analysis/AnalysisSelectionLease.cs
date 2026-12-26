using System.Collections.Immutable;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>An exact observation revision and frozen membership. This is not live binding or operation approval.</summary>
public sealed class AnalysisSelectionLease : IDisposable
{
    private AnalysisSnapshotLease? _lease;
    public AnalysisSelection Selection { get; }
    public AnalysisSnapshot Snapshot => _lease?.Snapshot ?? throw new ObjectDisposedException(nameof(AnalysisSelectionLease));
    public AnalysisTaint Taint => AnalysisPrivacy.Join(Snapshot.Taint);
    public long RawLocatorBytes { get; }
    private AnalysisSelectionLease(AnalysisSnapshotLease lease, AnalysisSelection selection, long bytes)
    { _lease = lease; Selection = selection; RawLocatorBytes = bytes; }

    public static AnalysisSelectionLease Capture(AnalysisSnapshotLease published, IEnumerable<ulong> members,
        AnalysisSelectionKind kind, LocalizedText scopeSummary, LocalizedText filterSummary)
    {
        if (!Enum.IsDefined(kind) || Encoding.UTF8.GetByteCount(scopeSummary.ToString()) > AnalysisLimits.LocatorBytes ||
            Encoding.UTF8.GetByteCount(filterSummary.ToString()) > AnalysisLimits.QueryBytes) throw Fault.New<ArgumentException>(AnalysisMsg.InvalidCapturedSelectionDescriptionText);
        var lease = published.Retain();
        try
        {
            var snapshot = lease.Snapshot; var ids = new HashSet<ulong>();
            int enumerated = 0;
            foreach (ulong id in members)
            {
                if (++enumerated > AnalysisLimits.ReviewPaths) throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionEntriesText(AnalysisLimits.ReviewPaths));
                if (id == 0) throw Fault.Attach(new ArgumentException(AnalysisMsg.RealObservationIdRequired, nameof(members)), AnalysisMsg.RealObservationIdRequiredText);
                ids.Add(id);
                if (ids.Count > AnalysisLimits.ReviewPaths) throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionRealPathsText(AnalysisLimits.ReviewPaths));
            }
            var nodes = snapshot.Nodes.ToDictionary(n => n.Id); var roots = snapshot.Roots.ToDictionary(r => r.Id, StringComparer.Ordinal);
            if (ids.Any(id => !nodes.ContainsKey(id)) || kind == AnalysisSelectionKind.WholeFolder && (ids.Count != 1 || nodes[ids.Single()].Kind != AnalysisKind.Directory) ||
                kind == AnalysisSelectionKind.FilteredMembersOnly && ids.Any(id => nodes[id].Kind == AnalysisKind.Directory))
                throw Fault.Attach(new ArgumentException(AnalysisMsg.CapturedMembershipDoesNotMatchIts, nameof(members)), AnalysisMsg.CapturedMembershipDoesNotMatchItsText);
            long total = 0; var pathBytes = new Dictionary<ulong, long>();
            foreach (ulong id in ids)
            {
                var pending = new Stack<AnalysisNode>(); var current = nodes[id];
                while (!pathBytes.ContainsKey(current.Id))
                {
                    pending.Push(current);
                    if (pending.Count > AnalysisLimits.Depth + 1) throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidSelectionAncestryText);
                    if (current.ParentId == 0) break;
                    if (!nodes.TryGetValue(current.ParentId, out current!)) throw Fault.New<InvalidDataException>(AnalysisMsg.InvalidSelectionAncestryText);
                }
                while (pending.TryPop(out var node))
                {
                    var root = roots[node.RootId];
                    long length = node.ParentId == 0 ? root.NameRules == AnalysisNameRules.Windows ? checked(root.CanonicalLocator.Length * 2L) : Encoding.UTF8.GetByteCount(root.CanonicalLocator)
                        : checked(pathBytes[node.ParentId] + (root.NameRules == AnalysisNameRules.Windows ? 2 : 1) + (node.RawName.IsEmpty ? AnalysisRawNames.Encode(node.NameEncoding, node.Name).Length : node.RawName.Length));
                    if (length > AnalysisLimits.LocatorBytes) throw Fault.New<InvalidOperationException>(AnalysisMsg.CapturedLocatorExceedsItsLimitText);
                    pathBytes[node.Id] = length;
                }
                total = checked(total + pathBytes[id]);
                if (total > AnalysisLimits.ReviewLocatorBytes) throw Fault.New<InvalidOperationException>(AnalysisMsg.RefineSelectionLocatorsText(AnalysisLimits.ReviewLocatorBytes));
            }
            var ordered = ids.Order().ToImmutableArray();
            var captured = new AnalysisSelection(snapshot.Identity.SessionId, snapshot.Identity.Epoch, snapshot.Identity.Revision, ordered)
            {
                Kind = kind, ScopeSummary = scopeSummary, FilterSummary = filterSummary,
                ObjectIds = ordered.Select(id => nodes[id].ObjectId).Where(id => id is not null).Select(id => id!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray()
            };
            return new(lease, captured, total);
        }
        catch { lease.Dispose(); throw; }
    }
    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
}
