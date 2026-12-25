using System.Buffers.Binary;
using System.ComponentModel;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>
/// $Extend's view indexes in a file's record (D-56, as administrator on NTFS): the item's entries in $ObjId's $O (object
/// IDs) and $Reparse's $R (reparse points), found through $Extend's own $I30 index and read from the volume, compared
/// with what Windows reports for the item; and the entries for its record left behind in the indexes' unused space.
/// </summary>
public sealed unsafe partial class WindowsFileRecords
{
    private const int ErrorFileNotFound = 2, ErrorObjectIdNotFound = 4312;

    /// <summary>How much of a view index's blocks is read at most: a larger index is scanned this far, and says so.</summary>
    internal int ViewIndexReadLimit { get; init; } = 64 << 20;

    /// <summary>One view index as read: where it is, how much of its blocks was read, and what it holds about the item.</summary>
    private sealed class ViewIndexRead([Technical] string file, [Technical] string name, LocalizedText section)
    {
        public string File => file;
        public string Name => name;
        /// <summary>The report section that shows it (named in warnings).</summary>
        public LocalizedText Section => section;
        public long Record = -1;
        /// <summary>Its $INDEX_ALLOCATION's size, and how much of it was read.</summary>
        public long Size, Read;
        public NtfsViewIndex? Index;
        /// <summary>Why it was not read at all, or null.</summary>
        public LocalizedText? Failed;
        public readonly List<LocalizedText> Problems = [];
        /// <summary>Whether the read limit stopped the scan before the index's end.</summary>
        public bool Truncated;
    }

    private sealed partial class Reader
    {
        /// <summary>The volume's clusters (NTFS_VOLUME_DATA_BUFFER's TotalClusters), or 0 when not known.</summary>
        private long _volumeClusters;
        private ViewIndexRead? _objectIds, _reparsePoints;

        /// <summary>See <see cref="WindowsFileRecords.ViewIndexReadLimit"/>.</summary>
        internal int ViewIndexLimit { get; init; } = 64 << 20;

        private static long VolumeClusters(SafeFileHandle volume)
        {
            var data = new byte[128];
            return Ioctl(volume, FsctlGetNtfsVolumeData, [], data, out int got) == 0 && got >= 24 ? Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(16))) : 0;
        }

        /// <summary>
        /// Whether a run read from disk lies on the volume: within its clusters when their count is known, else at a byte
        /// offset a read can ask for. A run that does not is damage, and is not read.
        /// </summary>
        private bool OnVolume(NtfsRun run)
        {
            if (run.IsSparse) return true;
            if (_volumeClusters > 0) return run.Lcn < _volumeClusters && run.Length <= _volumeClusters - run.Lcn;
            return run.Lcn <= long.MaxValue / Math.Max(1, _clusterSize) - run.Length;
        }

        /// <summary>$ObjId and $Reparse, found by name in the $I30 index of $Extend (record 11), and their indexes read for this item's entries.</summary>
        private void ReadViewIndexes(SafeFileHandle volume)
        {
            if (_record is null || _clusterSize <= 0) return;
            _objectIds = new ViewIndexRead("$ObjId", "$O", WindowsMsg.NameObjectIdIndexText);
            _reparsePoints = new ViewIndexRead("$Reparse", "$R", WindowsMsg.NameReparseIndexText);
            long mine = _record.Number;
            Guid? objectId = ReportedObjectId().Ids?.ObjectId;
            List<IndexName> names;
            try
            {
                var extend = MftRecord(volume, 11);
                if (extend is null)
                {
                    _objectIds.Failed = _reparsePoints.Failed = WindowsMsg.NtfsFileNumberedRecordNotReadText("$Extend", 11);
                    return;
                }
                names = ReadIndex(volume, extend).Names;
            }
            catch (IOException ex)
            {
                _objectIds.Failed = _reparsePoints.Failed = WindowsMsg.NtfsFileNotReadText("$Extend", ErrorText.ForPeople(ex));
                return;
            }
            // Its own entries, and in $O also any entry for its object ID (which link tracking moves between records).
            Find(_objectIds, ViewIndexKind.ObjectIds, e => e.Record == mine || objectId is { } id && e.ObjectId == id);
            Find(_reparsePoints, ViewIndexKind.ReparsePoints, e => e.Record == mine);

            void Find(ViewIndexRead read, ViewIndexKind kind, Func<ViewIndexEntry, bool> keep)
            {
                var entry = names.FirstOrDefault(n => !n.InSlack && string.Equals(n.Name.Name, read.File, StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                {
                    read.Failed = WindowsMsg.ExtendLacksFileText(names.Count(n => !n.InSlack), read.File, read.Name);
                    return;
                }
                try { ReadViewIndex(volume, read, entry, kind, keep); }
                catch (IOException ex) { read.Failed = WindowsMsg.NtfsFileNotReadText(read.File, ErrorText.ForPeople(ex)); }
            }
        }

        /// <summary>
        /// A view index: its root, then its blocks, 1 MiB at a time and at most <see cref="ViewIndexLimit"/> bytes, each
        /// with what the index's bitmap says of it.
        /// </summary>
        private void ReadViewIndex(SafeFileHandle volume, ViewIndexRead read, IndexName entry, ViewIndexKind kind, Func<ViewIndexEntry, bool> keep)
        {
            read.Record = entry.Record;
            var record = MftRecord(volume, entry.Record);
            if (record is null)
            {
                read.Failed = WindowsMsg.NtfsFileNumberedRecordNotReadText(read.File, entry.Record);
                return;
            }
            if (record.Sequence != entry.Sequence)
                read.Problems.Add(WindowsMsg.ViewIndexOtherSequenceText(record.Sequence, entry.Sequence));
            foreach (var problem in record.Problems) read.Problems.Add(WindowsMsg.ViewIndexRecordProblemText(problem));
            var root = record.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.IndexRoot && a.Name == read.Name);
            if (root?.Value is not { } rootValue)
            {
                read.Failed = WindowsMsg.ViewIndexHasNoRootText(read.File, entry.Record, read.Name);
                return;
            }
            var index = new NtfsViewIndex(kind, keep);
            read.Index = index;
            index.ReadRoot(rootValue);
            var pieces = record.Attributes.Where(a => a.Type == NtfsAttributeTypes.IndexAllocation && a.Name == read.Name && !a.Resident).ToList();
            if (pieces.Count == 0) return;
            read.Size = Math.Max(0, pieces.Max(a => a.Size));
            int blockSize = index.BlockSize;
            if (blockSize == 0) return;
            if (read.Size % blockSize != 0)
                read.Problems.Add(WindowsMsg.ViewIndexBlocksUnevenText(read.Size, blockSize, read.Size % blockSize));
            read.Truncated = read.Size / blockSize * blockSize > ViewIndexLimit / blockSize * blockSize;
            var runs = pieces.SelectMany(a => a.Runs).OrderBy(r => r.Vcn).ToList();
            var outside = runs.Where(r => !OnVolume(r)).ToList();
            if (outside.Count > 0)
                read.Problems.Add(WindowsMsg.ViewIndexRunsOutsideText(outside.Count, outside[0].Lcn));
            runs = runs.Where(OnVolume).ToList();
            byte[]? bitmap = IndexBitmap(volume, record, read);
            long limit = Math.Min(read.Size, ViewIndexLimit) / blockSize * blockSize;
            int block = 0;
            for (long offset = 0; offset < limit;)
            {
                ct.ThrowIfCancellationRequested();
                int length = (int)Math.Min(1 << 20, limit - offset);
                byte[]? chunk;
                LocalizedText? why = null;
                try { chunk = ReadRange(volume, runs, offset, length); }
                catch (IOException ex)
                {
                    chunk = null;
                    why = ErrorText.ForPeople(ex);
                }
                if (chunk is null)
                {
                    int lastBlock = block + length / blockSize - 1;
                    read.Problems.Add(why is null ? WindowsMsg.ViewIndexBlocksNotHeldText(block, lastBlock) : WindowsMsg.ViewIndexBlocksNotReadText(block, lastBlock, why));
                    block += length / blockSize;
                }
                else
                    for (int at = 0; at + blockSize <= length; at += blockSize, block++)
                    {
                        bool used = bitmap is null || block / 8 < bitmap.Length && (bitmap[block / 8] >> (block % 8) & 1) != 0;
                        index.ReadBlock(chunk.AsSpan(at, blockSize).ToArray(), block, used);
                    }
                offset += length;
                read.Read = offset;
            }
        }

        /// <summary>An index's $BITMAP (a bit per block, set when it is in use), kept in its record or read from its clusters; null: none read.</summary>
        private byte[]? IndexBitmap(SafeFileHandle volume, NtfsRecord record, ViewIndexRead read)
        {
            var pieces = record.Attributes.Where(a => a.Type == NtfsAttributeTypes.Bitmap && a.Name == read.Name).ToList();
            if (pieces.Count == 0)
            {
                read.Problems.Add(WindowsMsg.ViewIndexHasNoBitmapText(read.Name));
                return null;
            }
            if (pieces[0].Resident) return pieces[0].Value;
            var runs = pieces.Where(a => !a.Resident).SelectMany(a => a.Runs).OrderBy(r => r.Vcn).ToList();
            if (runs.All(OnVolume)) return ReadRuns(volume, runs, pieces.Max(a => a.Size), 1 << 20);
            read.Problems.Add(WindowsMsg.ViewIndexBitmapOutsideText(read.Name));
            return null;
        }

        /// <summary>
        /// The object ID and birth IDs Windows reports for the item (FSCTL_GET_OBJECT_ID): null IDs with no error when it
        /// has none, with the error when Windows did not say.
        /// </summary>
        private ((Guid ObjectId, Guid BirthVolume, Guid BirthObject, Guid Domain)? Ids, int Error) ReportedObjectId()
        {
            var output = new byte[64];
            int error = Ioctl(_item, FsctlGetObjectId, [], output, out int got);
            if (error is ErrorFileNotFound or ErrorObjectIdNotFound) return (null, 0);
            if (error != 0 || got < 16) return (null, error != 0 ? error : ErrorInvalidParameter);
            Guid At(int offset) => got >= offset + 16 ? new Guid(output.AsSpan(offset, 16)) : Guid.Empty;
            return ((At(0), At(16), At(32), At(48)), 0);
        }

        /// <summary>The tag of the item's reparse point as Windows reports it (FSCTL_GET_REPARSE_POINT, else the attribute tag), null when it has none.</summary>
        private (uint? Tag, LocalizedText Source) ReportedReparseTag()
        {
            if ((_attributes & 0x400) == 0) return (null, LocalizedText.Empty);
            var output = new byte[16 * 1024];
            if (Ioctl(_item, FsctlGetReparsePoint, [], output, out int got) == 0 && got >= 8)
                return (BinaryPrimitives.ReadUInt32LittleEndian(output), ReportValues.Code("FSCTL_GET_REPARSE_POINT"));
            return (_reparseTag != 0 ? _reparseTag : null, WindowsMsg.SourceAttributeTagText);
        }

        private static LocalizedText Id(Guid id) => id == Guid.Empty ? WindowsMsg.ValueNoneText : ReportValues.Code(id.ToString("B"));

        private static LocalizedText RecordAt(ViewIndexEntry e) => WindowsMsg.RecordAndItsSequenceText(e.Record, e.Sequence);

        private LocalizedText Whose(ViewIndexEntry e) =>
            e.Record != _record!.Number ? WindowsMsg.IndexEntryOfOtherRecordText
            : e.Sequence == _record.Sequence ? WindowsMsg.IndexEntryOfThisItemText
            : WindowsMsg.IndexEntryOfEarlierItemText(e.Sequence);

        /// <summary>What was read of an index: its record, its entries in use, its blocks, and whether the scan reached its end.</summary>
        private static LocalizedText Extent(ViewIndexRead read, Func<long, LocalizedText> inUse)
        {
            var index = read.Index!;
            LocalizedText place = WindowsMsg.IndexFileAndRecordText(read.File, read.Record), entries = inUse(index.Live);
            if (read.Size == 0) return Fmt.Parts(place, entries, WindowsMsg.IndexAllInRootText);
            if (index.Blocks == 0) return Fmt.Parts(place, entries, WindowsMsg.IndexBlocksNotReadText);
            return Fmt.Parts(place, entries, WindowsMsg.IndexBlocksInUseText(index.Blocks, RecordText.Short(index.BlockSize), index.BlocksInUse),
                read.Truncated ? WindowsMsg.IndexPartlyReadText(RecordText.Short(read.Read), RecordText.Short(read.Size)) : WindowsMsg.IndexAllReadText);
        }
        private InspectionSection? ObjectIdIndexSection()
        {
            if (_objectIds is not { } read || _record is null) return null;
            var title = WindowsMsg.SectionOfIndexText(read.Section, "$ObjId:$O");
            var lines = Wrap(WindowsMsg.ObjectIdIndexNoteText);
            if (read.Failed is not null || read.Index is null) return new InspectionSection(title, []) { Lines = [.. lines, .. Wrap(read.Failed ?? WindowsMsg.IndexNotReadText)] };
            var fields = new List<InspectionField> { (WindowsMsg.FieldIndexText, Extent(read, WindowsMsg.IndexObjectIdsInUseText)) };
            var entries = read.Index.Entries;
            var live = entries.Where(e => !e.InSlack).ToList();
            var (reported, error) = ReportedObjectId();
            bool agrees = true;
            var entry = reported is { } r
                ? live.FirstOrDefault(e => e.ObjectId == r.ObjectId)
                : live.FirstOrDefault(e => e.Record == _record.Number && e.Sequence == _record.Sequence);
            if (entry is not null)
            {
                fields.Add((WindowsMsg.FieldItsEntryText, Fmt.Route(Id(entry.ObjectId), RecordAt(entry))));
                fields.Add((WindowsMsg.FieldBirthVolumeText, Id(entry.BirthVolume)));
                fields.Add((WindowsMsg.FieldBirthObjectText, Id(entry.BirthObject)));
                fields.Add((WindowsMsg.FieldDomainText, Id(entry.Domain)));
            }
            LocalizedText compared;
            if (error != 0)
                compared = WindowsMsg.ObjectIdNotComparedText(SystemText(error));
            else if (reported is { } ids)
            {
                if (entry is null)
                {
                    agrees = read.Truncated;
                    compared = read.Truncated
                        ? WindowsMsg.ObjectIdNotInPartReadText(Id(ids.ObjectId), read.Name) : WindowsMsg.ObjectIdMissingText(Id(ids.ObjectId), read.Name);
                }
                else
                {
                    var differences = new List<LocalizedText>();
                    if (entry.Record != _record.Number || entry.Sequence != _record.Sequence)
                        differences.Add(WindowsMsg.IndexNamesOtherRecordText(entry.Record, entry.Sequence, _record.Number, _record.Sequence));
                    if (entry.BirthVolume != ids.BirthVolume) differences.Add(WindowsMsg.WindowsReportsBirthVolumeText(Id(ids.BirthVolume)));
                    if (entry.BirthObject != ids.BirthObject) differences.Add(WindowsMsg.WindowsReportsBirthObjectText(Id(ids.BirthObject)));
                    if (entry.Domain != ids.Domain) differences.Add(WindowsMsg.WindowsReportsDomainText(Id(ids.Domain)));
                    agrees = differences.Count == 0;
                    compared = agrees
                        ? WindowsMsg.ObjectIdMatchesText("FSCTL_GET_OBJECT_ID")
                        : Fmt.LabelValue(WindowsMsg.DifferentFromWindowsText("FSCTL_GET_OBJECT_ID"), Fmt.Clauses([.. differences]));
                }
            }
            else if (entry is not null)
            {
                agrees = false;
                compared = WindowsMsg.ObjectIdExtraText(read.Name);
            }
            else compared = read.Truncated ? WindowsMsg.NoObjectIdMatchesInPartReadText(read.Name) : WindowsMsg.NoObjectIdMatchesText(read.Name);
            fields.Add((WindowsMsg.FieldComparedText, compared));
            // An entry in use for this record other than its own: an earlier item's, which NTFS should have removed.
            foreach (var other in live.Where(e => e != entry && e.Record == _record.Number))
            {
                agrees = false;
                lines.AddRange(Wrap(other.Sequence == _record.Sequence ? WindowsMsg.ObjectIdEntryLeftOfThisItemText(Id(other.ObjectId))
                    : WindowsMsg.ObjectIdEntryLeftOfEarlierItemText(Id(other.ObjectId), other.Sequence), "⚠ "));
            }
            if (!agrees) _warnings.Add(WindowsMsg.ObjectIdIndexDisagreesText(read.Section));
            return ViewIndexSection(title, read, fields, lines, entries.Where(e => e.InSlack).ToList(),
                [WindowsMsg.FieldObjectIdText, WindowsMsg.FieldRecordText, WindowsMsg.FieldBirthVolumeText, WindowsMsg.FieldBirthObjectText, WindowsMsg.ColumnWhoseText],
                e => [Id(e.ObjectId), WindowsMsg.RecordSlashSequenceText(e.Record, e.Sequence), Id(e.BirthVolume), Id(e.BirthObject), Whose(e)]);
        }
        private InspectionSection? ReparseIndexSection()
        {
            if (_reparsePoints is not { } read || _record is null) return null;
            var title = WindowsMsg.SectionOfIndexText(read.Section, "$Reparse:$R");
            var lines = Wrap(WindowsMsg.ReparseIndexNoteText);
            if (read.Failed is not null || read.Index is null) return new InspectionSection(title, []) { Lines = [.. lines, .. Wrap(read.Failed ?? WindowsMsg.IndexNotReadText)] };
            var fields = new List<InspectionField> { (WindowsMsg.FieldIndexText, Extent(read, WindowsMsg.IndexReparsePointsInUseText)) };
            var entries = read.Index.Entries;
            var live = entries.Where(e => !e.InSlack).ToList();
            var (tag, source) = ReportedReparseTag();
            bool agrees = true;
            var entry = live.FirstOrDefault(e => e.Record == _record.Number && e.Sequence == _record.Sequence);
            if (entry is not null) fields.Add((WindowsMsg.FieldItsEntryText, Fmt.Route(WindowsMsg.ReparseEntryTagText(RecordText.ReparseTag(entry.Tag)), RecordAt(entry))));
            LocalizedText compared;
            if (tag is { } reported)
            {
                if (entry is null)
                {
                    agrees = read.Truncated;
                    compared = read.Truncated ? WindowsMsg.ReparseNotInPartReadText($"0x{reported:X8}", read.Name) : WindowsMsg.ReparseMissingText($"0x{reported:X8}", read.Name);
                }
                else
                {
                    agrees = entry.Tag == reported;
                    compared = agrees ? WindowsMsg.ReparseMatchesText(source, $"0x{reported:X8}") : WindowsMsg.ReparseDifferentText(read.Name, $"0x{entry.Tag:X8}", $"0x{reported:X8}", source);
                }
            }
            else if (entry is not null)
            {
                agrees = false;
                compared = WindowsMsg.ReparseExtraText(read.Name, $"0x{entry.Tag:X8}");
            }
            else compared = read.Truncated ? WindowsMsg.NoReparseMatchesInPartReadText(read.Name) : WindowsMsg.NoReparseMatchesText(read.Name);
            fields.Add((WindowsMsg.FieldComparedText, compared));
            foreach (var other in live.Where(e => e != entry && e.Record == _record.Number))
            {
                agrees = false;
                lines.AddRange(Wrap(other.Sequence == _record.Sequence ? WindowsMsg.ReparseEntryLeftOfThisItemText($"0x{other.Tag:X8}")
                    : WindowsMsg.ReparseEntryLeftOfEarlierItemText($"0x{other.Tag:X8}", other.Sequence), "⚠ "));
            }
            if (!agrees) _warnings.Add(WindowsMsg.ReparseIndexDisagreesText(read.Section));
            return ViewIndexSection(title, read, fields, lines, entries.Where(e => e.InSlack).ToList(),
                [WindowsMsg.FieldTagText, WindowsMsg.FieldRecordText, WindowsMsg.ColumnWhoseText], e => [RecordText.ReparseTag(e.Tag), WindowsMsg.RecordSlashSequenceText(e.Record, e.Sequence), Whose(e)]);
        }
        /// <summary>What both index sections show besides the item's entry: the problems met reading the index, and its entries left behind for this record.</summary>
        private InspectionSection ViewIndexSection(LocalizedText title, ViewIndexRead read, List<InspectionField> fields, List<LocalizedText> lines,
            List<ViewIndexEntry> left, LocalizedText[] columns, Func<ViewIndexEntry, LocalizedText[]> row)
        {
            var problems = read.Problems.Concat(read.Index!.Problems).ToList();
            foreach (var problem in problems) lines.AddRange(Wrap(problem, "• "));
            if (problems.Count > 0) _warnings.Add(WindowsMsg.IndexProblemsText(read.File, read.Name, problems.Count, read.Section));
            fields.Add((WindowsMsg.FieldLeftBehindText, left.Count == 0 ? WindowsMsg.IndexNothingLeftBehindText : WindowsMsg.IndexLeftBehindCountText(left.Count)));
            var children = new List<InspectionSection>();
            if (left.Count > 0)
                children.Add(new InspectionSection(WindowsMsg.SectionLeftBehindInIndexText(read.Name, left.Count), [])
                {
                    Lines = Wrap(WindowsMsg.LeftBehindInIndexNoteText(read.Name)),
                    Table = new InspectionTable(columns, [.. left.Take(300).Select(row)]) { More = left.Count > 300 ? WindowsMsg.MoreNotListedText(left.Count - 300) : null },
                });
            return new InspectionSection(title, fields) { Lines = lines, Children = children };
        }
    }
}
