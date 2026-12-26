using System.Globalization;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

/// <summary>
/// The runs of every non-resident attribute in a file's MFT record (D-56, as administrator on NTFS): where each stretch
/// of its streams, index, bitmaps, attribute list, EAs, and EFS data is on the volume, as the record says, checked
/// against the VCNs its header names and the volume's size.
/// </summary>
public sealed partial class WindowsFileRecords
{
    private sealed partial class Reader
    {
        /// <summary>The most attributes whose runs are listed; each lists at most <see cref="ExtentsShown"/> runs.</summary>
        private const int RunGroupsShown = 64;

        private InspectionSection? RunsSection(NtfsRecord record)
        {
            // An attribute split over extension records is one attribute in pieces, each with the runs of its VCNs.
            var groups = record.Attributes.Where(a => !a.Resident).GroupBy(a => (a.Type, a.Name)).ToList();
            if (groups.Count == 0) return null;
            var children = new List<InspectionSection>();
            bool damaged = false;
            foreach (var group in groups.Take(RunGroupsShown))
            {
                var pieces = group.OrderBy(a => a.StartVcn).ToList();
                var first = pieces[0];
                var runs = pieces.SelectMany(a => a.Runs).OrderBy(r => r.Vcn).ToList();
                // Lengths come from disk: summed wide, so damage cannot wrap them round.
                Int128 stored = 0, sparse = 0;
                foreach (var run in runs)
                    if (run.IsSparse) sparse += run.Length;
                    else stored += run.Length;
                var lines = new List<LocalizedText>();
                foreach (var piece in pieces)
                {
                    Int128 covered = 0;
                    foreach (var run in piece.Runs) covered += run.Length;
                    Int128 expected = (Int128)piece.LastVcn - piece.StartVcn + 1;
                    if (covered == expected) continue;
                    damaged = true;
                    lines.AddRange(Wrap(WindowsMsg.RunsCoverOtherClustersText(piece.StartVcn, Within(covered), piece.LastVcn, Within(expected)), "⚠ "));
                }
                int outside = runs.Count(r => !OnVolume(r));
                if (outside > 0)
                {
                    damaged = true;
                    lines.AddRange(Wrap(_volumeClusters > 0 ? WindowsMsg.RunsPastVolumeOfClustersText(outside, _volumeClusters) : WindowsMsg.RunsPastVolumeText(outside), "⚠ "));
                }
                if (first.CompressionUnit is > 0 and < 31)
                    lines.AddRange(Wrap(WindowsMsg.RunsCompressedInUnitsText(1L << first.CompressionUnit)));
                string name = first.TypeName + (first.Name.Length > 0 ? ":" + first.Name : "");
                var count = WindowsMsg.RunCountText(runs.Count);
                var title = WindowsMsg.RunsTitleText(name, Fmt.Clauses(
                    sparse > 0 ? WindowsMsg.RunsStoredAndSparseText(count, Within(stored), Within(sparse)) : WindowsMsg.RunsStoredText(count, Within(stored)),
                    pieces.Count > 1 ? WindowsMsg.RunsInPiecesText(pieces.Count) : null));
                var rows = runs.Take(ExtentsShown).Select(r => new[]
                {
                    ReportValues.Count(r.Vcn), r.IsSparse ? NotThere : ReportValues.Count(r.Lcn), ReportValues.Count(r.Length), Where(r, first.IsCompressed),
                });
                children.Add(new InspectionSection(title, [])
                {
                    Table = new InspectionTable([ReportValues.Code("VCN"), ReportValues.Code("LCN"), WindowsMsg.ColumnClustersText, WindowsMsg.ColumnWhereText], [.. rows])
                        { More = runs.Count > ExtentsShown ? WindowsMsg.MoreRunsNotListedText(runs.Count - ExtentsShown) : null },
                    Lines = lines,
                });
            }
            if (damaged) _warnings.Add(WindowsMsg.RunsDoNotFitText);
            var notes = Wrap(WindowsMsg.RunsNoteText);
            if (groups.Count > RunGroupsShown) notes.AddRange(Wrap(WindowsMsg.MoreAttributesNotListedText(groups.Count - RunGroupsShown)));
            return new InspectionSection(WindowsMsg.SectionRunsText, []) { Lines = notes, Children = children };
        }

        private LocalizedText Where(NtfsRun run, bool compressed)
        {
            if (run.IsSparse) return compressed ? WindowsMsg.NotStoredCompressedText : WindowsMsg.SparseNothingStoredText;
            if (!OnVolume(run)) return WindowsMsg.PastVolumeEndText;
            return _clusterSize > 0 ? WindowsMsg.AtByteText(run.Lcn * _clusterSize) : LocalizedText.Empty;
        }

        /// <summary>A number of clusters as far as a message can show it; only a damaged record has a sum beyond that.</summary>
        private static long Within(Int128 clusters) => (long)Int128.Clamp(clusters, long.MinValue, long.MaxValue);
    }
}
