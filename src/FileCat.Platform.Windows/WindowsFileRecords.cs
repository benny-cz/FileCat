using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Records;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>
/// What NTFS, ReFS, FAT, and exFAT record about a file or folder (D-56), read through a handle that asks only to read
/// attributes, so nothing changes: all four times to 100 ns, IDs and parent, hard links, the 8.3 name, the latest
/// change-journal entry, object ID, reparse data (a cloud placeholder's state, from the Cloud Files API), clusters on the
/// volume, compression, sparse ranges, security, who can decrypt an EFS-encrypted item, and for files on SMB shares the
/// connection. As administrator on NTFS also the MFT record ($FILE_NAME times that programs cannot set, every attribute
/// and its runs, the record's slack), the item's entries in $Extend's $ObjId and $Reparse indexes, and its history in
/// the change journal.
/// </summary>
public sealed unsafe partial class WindowsFileRecords : IFileRecords
{
    private const uint FileReadData = 0x1, FileReadAttributes = 0x80, ReadControl = 0x0002_0000, Synchronize = 0x0010_0000, GenericRead = 0x8000_0000;
    private const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x0200_0000, OpenReparsePoint = 0x0020_0000;
    private const uint FsctlReadFileUsnData = 0x0009_00EB, FsctlGetObjectId = 0x0009_009C, FsctlGetReparsePoint = 0x0009_00A8,
        FsctlGetRetrievalPointers = 0x0009_0073, FsctlQueryAllocatedRanges = 0x0009_40CF, FsctlGetNtfsVolumeData = 0x0009_0064,
        FsctlGetNtfsFileRecord = 0x0009_0068;
    private const int ErrorHandleEof = 38, ErrorInvalidParameter = 87, ErrorMoreData = 234;
    private const int ExtentsShown = 200, HistoryKept = 2000, HistoryShown = 400;

    public bool IsSupported => true;

    /// <summary>Tests: read as a process without administrator rights would, even when this one has them.</summary>
    internal bool AssumeNotPrivileged { get; init; }

    /// <summary>How much of the change journal is read for one item's history (its newest part when larger).</summary>
    internal static long JournalReadLimit { get; set; } = 2L << 30;

    public InspectionReport Read(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // With Cloud Files placeholders exposed on this thread, like the details tiers, so another provider's placeholder
        // gets its Cloud Files section (FILECAT_CLOUD_PLACEHOLDER_EXPOSURE_PLAN.md). The reader runs synchronously.
        var reader = new Reader(Path.GetFullPath(path), !AssumeNotPrivileged && Environment.IsPrivilegedProcess, ct) { ViewIndexLimit = ViewIndexReadLimit };
        return PlaceholderView.Exposed(reader.Run);
    }

    private sealed partial class Reader(string path, bool privileged, CancellationToken ct)
    {
        private readonly List<InspectionSection> _sections = [];
        private readonly List<string> _warnings = [];
        private SafeFileHandle _item = null!;
        private string _fileSystem = "";
        private bool _ntfs, _refs, _remote;
        private long _created, _accessed, _modified, _changed;
        private uint _attributes;
        private long _size = -1, _allocated = -1;
        private bool _isFolder;
        private int _links;
        private UInt128? _id;
        private UsnRecord? _latest;
        private NtfsRecord? _record;
        private UsnJournalInfo? _journal;
        private string? _journalProblem;
        private List<UsnRecord> _history = [];
        private List<UsnRecord> _sameName = [];
        private DateTime? _formatted;
        private int _clusterSize;
        private uint _reparseTag;
        private (List<IndexName> Names, int Blocks, int BlocksInUse, int BlockSize)? _index;
        private bool CloudOrOffline => ReparsePresentation.IsCloudTag(_reparseTag) ||
            (_attributes & (uint)(FileAttributes.Offline | CloudFiles.RecallOnDataAccess)) != 0;

        public InspectionReport Run()
        {
            using var item = OpenItem(path);
            _item = item;
            string root = VolumeRoot(path);
            var (label, serial, fileSystem) = VolumeInformation(item);
            _fileSystem = fileSystem;
            _ntfs = fileSystem == "NTFS";
            _refs = fileSystem == "ReFS";
            var remote = RemoteProtocol(item);
            // FileRemoteProtocolInfo can be unavailable on a mapped share. Its root still identifies a network drive;
            // do not issue the EFS user/recovery pathname queries against that server.
            _remote = remote is not null || PathUtil.IsUncPath(path) ||
                Native.NativeMethods.GetDriveType(root) == Native.NativeMethods.DRIVE_REMOTE;
            ReadBasics();
            _clusterSize = _remote ? 0 : ClusterSize(root);
            _latest = FileUsn(item);
            if ((_ntfs || _refs) && !_remote) _formatted = RootCreated(root);

            if (privileged && (_ntfs || _refs) && !_remote) ReadPrivileged(root);

            _sections.Add(ItemSection(root, label, serial));
            // Said before the parts it would add, so a partial report is known to be one without scrolling.
            bool fat = _fileSystem is "FAT" or "FAT32" or "FAT12" or "FAT16" or "exFAT";
            if ((_ntfs || _refs || fat) && !_remote && !privileged)
                _sections.Add(new InspectionSection("Needs administrator rights", [])
                {
                    Lines = Wrap(_ntfs
                        ? "Run FileCat as administrator to add: the MFT record (the $FILE_NAME times that the strongest timestamp checks compare, every attribute and its runs, and the record's slack); "
                          + (_isFolder ? "the names left behind in its index ($I30 slack); " : "")
                          + "what $LogFile still records about it; its descriptor in $Secure ($SII and $SDS), checked against its hash and mirror copy; its entries in the $ObjId and $Reparse indexes; and the change journal's size and this item's history in it."
                        : fat ? "Run FileCat as administrator to add its raw directory entry: the 8.3 name and case bits, every time as FAT keeps it, and its first cluster and chain."
                        : "Run FileCat as administrator to add the change journal's size and this item's history in it."),
                });
            _sections.Add(TimesSection());
            if (_record is { Names.Count: > 0 } record) _sections.Add(NamesSection(record));
            _sections.Add(ChecksSection());
            if (!_remote && (_ntfs || _refs)) _sections.Add(JournalSection());
            if (LogSection() is { } log) _sections.Add(log);
            if (ObjectIdSection() is { } objectId) _sections.Add(objectId);
            if (ReparseSection() is { } reparse) _sections.Add(reparse);
            if (CloudSection() is { } cloud) _sections.Add(cloud);
            if (ObjectIdIndexSection() is { } objectIds) _sections.Add(objectIds);
            if (ReparseIndexSection() is { } reparsePoints) _sections.Add(reparsePoints);
            _sections.Add(LayoutSection());
            if (fat && !_remote && privileged) _sections.Add(FatSection(root));
            if (CloudOrOffline)
                _warnings.Add("Supplementary data was omitted for this cloud-managed or offline item.");
            else if (Core.HiddenData.HiddenDataSection.Of(new WindowsHiddenData(), path) is { } hidden) _sections.Add(hidden);
            if (SecuritySection() is { } security) _sections.Add(security);
            if (EfsSection() is { } efs) _sections.Add(efs);
            if (SecureSection() is { } secure) _sections.Add(secure);
            if (remote is not null) _sections.Add(remote);
            if (_index is { } index) _sections.Add(IndexSection(index));
            if (_record is not null) _sections.Add(RecordSection(_record));
            ct.ThrowIfCancellationRequested();
            return new InspectionReport($"File-system record · {(_remote ? "network file on " : "")}{fileSystem}", _sections, _warnings);
        }

        // ---- Reading ----------------------------------------------------------------------------------------

        private void ReadBasics()
        {
            Span<byte> basic = stackalloc byte[40];
            if (Info(_item, 0 /* FileBasicInfo */, basic))
            {
                _created = BinaryPrimitives.ReadInt64LittleEndian(basic);
                _accessed = BinaryPrimitives.ReadInt64LittleEndian(basic[8..]);
                _modified = BinaryPrimitives.ReadInt64LittleEndian(basic[16..]);
                _changed = BinaryPrimitives.ReadInt64LittleEndian(basic[24..]);
                _attributes = BinaryPrimitives.ReadUInt32LittleEndian(basic[32..]);
            }
            else _warnings.Add("Its times and attributes could not be read: " + LastError());
            Span<byte> standard = stackalloc byte[24];
            if (Info(_item, 1 /* FileStandardInfo */, standard))
            {
                _allocated = BinaryPrimitives.ReadInt64LittleEndian(standard);
                _size = BinaryPrimitives.ReadInt64LittleEndian(standard[8..]);
                _links = (int)BinaryPrimitives.ReadUInt32LittleEndian(standard[16..]);
                _isFolder = standard[21] != 0;
            }
            else _isFolder = (_attributes & 0x10) != 0;
            Span<byte> id = stackalloc byte[24];
            if (Info(_item, 18 /* FileIdInfo */, id)) _id = BinaryPrimitives.ReadUInt128LittleEndian(id[8..]);
            Span<byte> tag = stackalloc byte[8];
            if ((_attributes & 0x400) != 0 && Info(_item, 9 /* FileAttributeTagInfo */, tag)) _reparseTag = BinaryPrimitives.ReadUInt32LittleEndian(tag[4..]);
        }

        private void ReadPrivileged(string root)
        {
            SafeFileHandle volume;
            // Unbuffered: $LogFile, $I30, and $SDS clusters as they are on the disk now (see ReadAligned).
            try { volume = UsnJournalReader.OpenVolume(root, unbuffered: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _warnings.Add(ex.Message);
                return;
            }
            using (volume)
            {
                if (_ntfs) _volumeClusters = VolumeClusters(volume);
                if (_ntfs && _id is { } id)
                {
                    try
                    {
                        _record = MftRecord(volume, UsnRecord.RecordOf(id));
                        if (MftRecord(volume, 0)?.Standard is { } mft) _formatted = RecordText.ToUtc(mft.Created) ?? _formatted;
                    }
                    catch (IOException ex) { _warnings.Add("The MFT record could not be read: " + ex.Message); }
                    if (_record is not null)
                    {
                        if (_record.Sequence != UsnRecord.SequenceOf(id))
                            _warnings.Add($"The MFT record's sequence number ({_record.Sequence}) is not the item's ({UsnRecord.SequenceOf(id)}): it changed while being read.");
                        foreach (var problem in _record.Problems) _warnings.Add("MFT record: " + problem);
                        if (_record.IsDirectory && _clusterSize > 0)
                        {
                            try { _index = ReadIndex(volume, _record); }
                            catch (IOException ex) { _warnings.Add("Its index could not be read: " + ex.Message); }
                        }
                        ReadViewIndexes(volume);
                    }
                }
                try { ReadJournal(volume); }
                catch (IOException ex) { _journalProblem = "The change journal could not be read: " + ex.Message; }
                if (_ntfs) ReadLogAndSecure(volume, ct);
            }
        }

        /// <summary>The record and its extension records, with an attribute list kept outside the record read from its clusters.</summary>
        private NtfsRecord? MftRecord(SafeFileHandle volume, long number)
        {
            int recordSize = RecordSize(volume);
            var raw = RecordBytes(volume, number, recordSize);
            if (raw is null) return null;
            var record = NtfsRecord.Parse(raw, number, live: true);
            if (record.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.AttributeList && !a.Resident) is { } list && _clusterSize > 0)
                record.AddAttributeList(ReadRuns(volume, list, 1 << 20));
            foreach (long extension in record.AttributeList.Select(e => e.Record).Where(r => r != number).Distinct().Take(64))
            {
                ct.ThrowIfCancellationRequested();
                if (RecordBytes(volume, extension, recordSize) is { } more) record.AddExtension(more, extension);
                else record.Problems.Add($"Extension record {extension:N0} could not be read.");
            }
            return record;
        }

        private static byte[]? RecordBytes(SafeFileHandle volume, long number, int recordSize)
        {
            Span<byte> input = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(input, number);
            var output = new byte[12 + recordSize];
            int error = Ioctl(volume, FsctlGetNtfsFileRecord, input, output, out int got);
            if (error != 0) throw new IOException(new Win32Exception(error).Message) { HResult = error };
            if (got < 12) return null;
            // A record not in use is answered with the nearest one below it that is.
            long answered = BinaryPrimitives.ReadInt64LittleEndian(output) & 0xFFFF_FFFF_FFFF;
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(8)), (uint)(got - 12));
            return answered == number ? output.AsSpan(12, length).ToArray() : null;
        }

        private byte[] ReadRuns(SafeFileHandle volume, NtfsAttribute attribute, int max) => ReadRuns(volume, attribute.Runs, attribute.Size, max);

        private byte[] ReadRuns(SafeFileHandle volume, IEnumerable<NtfsRun> runs, long size, int max)
        {
            var data = new byte[(int)Math.Min(Math.Max(0, size), max)];
            if (_clusterSize <= 0) return data;
            foreach (var run in runs)
            {
                // Runs come from disk: one before the value's start, past its end, or off the volume is not read.
                if (run.IsSparse || run.Vcn < 0 || run.Vcn >= (data.Length + (long)_clusterSize - 1) / _clusterSize || !OnVolume(run)) continue;
                long start = run.Vcn * _clusterSize;
                int count = (int)Math.Min(run.Length * _clusterSize, data.Length - start);
                // Volume reads must be whole sectors: read whole clusters, then keep what belongs to the value.
                var clusters = new byte[(count + _clusterSize - 1) / _clusterSize * _clusterSize];
                int read = ReadAligned(volume, clusters, run.Lcn * _clusterSize);
                clusters.AsSpan(0, Math.Min(count, read)).CopyTo(data.AsSpan((int)start));
            }
            return data;
        }

        /// <summary>
        /// A folder's $I30 index: the entries of its root (in the record) and of its blocks ($INDEX_ALLOCATION, read from the
        /// volume, at most 16 MiB), with what was left behind in each; a block the index's bitmap marks unused is all left behind.
        /// </summary>
        private (List<IndexName> Names, int Blocks, int BlocksInUse, int BlockSize) ReadIndex(SafeFileHandle volume, NtfsRecord folder)
        {
            var names = new List<IndexName>();
            var root = folder.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.IndexRoot && a.Name == "$I30");
            if (root?.Value is { } rootValue) names.AddRange(NtfsIndex.ReadRoot(rootValue, folder.Number, folder.Sequence));
            int blockSize = root?.Value is { } value ? NtfsIndex.BlockSize(value) : 0;
            var pieces = folder.Attributes.Where(a => a.Type == NtfsAttributeTypes.IndexAllocation && a.Name == "$I30" && !a.Resident).ToList();
            if (pieces.Count == 0 || blockSize is < 512 or > 65536) return (names, 0, 0, blockSize);
            long size = pieces.Max(a => a.Size);
            var data = ReadRuns(volume, pieces.SelectMany(a => a.Runs).OrderBy(r => r.Vcn), size, 16 << 20);
            byte[]? bitmap = folder.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.Bitmap && a.Name == "$I30")?.Value;
            int blocks = 0, inUse = 0;
            for (int at = 0, i = 0; at + blockSize <= data.Length; at += blockSize, i++)
            {
                ct.ThrowIfCancellationRequested();
                blocks++;
                bool used = bitmap is null || i / 8 < bitmap.Length && (bitmap[i / 8] >> (i % 8) & 1) != 0;
                if (used) inUse++;
                foreach (var name in NtfsIndex.ReadBlock(data.AsSpan(at, blockSize).ToArray(), folder.Number, folder.Sequence))
                    names.Add(used ? name : name with { InSlack = true });
            }
            return (names, blocks, inUse, blockSize);
        }

        private void ReadJournal(SafeFileHandle volume)
        {
            _journal = UsnJournalReader.Query(volume, out int error);
            if (error == UsnJournalReader.ErrorJournalNotActive)
            {
                _journalProblem = "The change journal is off on this volume: nothing records its changes.";
                return;
            }
            if (error != 0) throw new IOException(new Win32Exception(error).Message);
            if (_journal is null || _id is not { } id) return;
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            UInt128? parent = _latest?.ParentId;
            var mine = new Queue<UsnRecord>();
            var others = new Queue<UsnRecord>();
            UsnJournalReader.Read(volume, _journal, Math.Max(_journal.FirstUsn, _journal.NextUsn - JournalReadLimit), ct, records =>
            {
                foreach (var r in records)
                {
                    if (r.FileId == id) Keep(mine, r);
                    else if (parent is { } p && r.ParentId == p && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) Keep(others, r);
                }
            });
            _history = [.. mine];
            _sameName = [.. others];

            static void Keep(Queue<UsnRecord> kept, UsnRecord record)
            {
                kept.Enqueue(record);
                if (kept.Count > HistoryKept) kept.Dequeue();
            }
        }

        // ---- Sections ---------------------------------------------------------------------------------------

        private InspectionSection ItemSection(string root, string label, uint serial)
        {
            var fields = new List<(string, string)> { ("Path", path) };
            if (FinalPath(_item) is { } real && !string.Equals(real, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !string.Equals(real, path, StringComparison.OrdinalIgnoreCase))
                fields.Add(("Real path", real));
            fields.Add(("Kind", Kind()));
            fields.Add(("Volume", $"{root} · {_fileSystem}{(label.Length > 0 ? $" “{label}”" : "")} · serial {serial >> 16:X4}-{serial & 0xFFFF:X4}"));
            if (_id is { } id)
            {
                if (_ntfs && !_remote)
                {
                    fields.Add(("MFT record", $"{UsnRecord.RecordOf(id):N0} (0x{UsnRecord.RecordOf(id):X}), sequence {UsnRecord.SequenceOf(id)}"));
                    fields.Add(("File ID", $"0x{(ulong)id:X16}"));
                }
                else fields.Add(("File ID", id >> 64 == 0 ? $"0x{(ulong)id:X16}" : $"0x{id:X32}"));
            }
            // A file with several names has a parent for each: the names below (or its $FILE_NAMEs) say them.
            if (_latest is { } usn && !_remote && _links <= 1)
                fields.Add(("Parent", (_ntfs ? $"record {UsnRecord.RecordOf(usn.ParentId):N0}, sequence {UsnRecord.SequenceOf(usn.ParentId)}" : $"ID 0x{usn.ParentId:X}")
                    + (PathOfId(usn.ParentId) is { } parentPath ? " · " + parentPath : "")));
            fields.Add(("Attributes", RecordText.Attributes(_attributes)));
            if (ShortName() is { } alias) fields.Add(("8.3 name", alias));
            var lines = new List<string>();
            if (_links > 1)
            {
                fields.Add(("Hard links", $"{_links} names, all of them this same file:"));
                lines.AddRange(Links(root));
            }
            else if (_links == 1) fields.Add(("Hard links", "1 (this name only)"));
            return new InspectionSection("Item", fields) { Lines = lines };
        }

        private string Kind()
        {
            string what = _isFolder ? "folder" : "file";
            if ((_attributes & 0x400) == 0) return what;
            return _reparseTag switch
            {
                0xA000_000C => $"symbolic link ({what})",
                0xA000_0003 => "junction (mount point)",
                _ => $"{what} with a reparse point",
            };
        }

        private InspectionSection TimesSection()
        {
            bool fat = _fileSystem is "FAT" or "FAT32" or "FAT12" or "FAT16";
            var fields = new List<(string, string)> { ("Created", RecordText.Time(_created)), ("Modified", RecordText.Time(_modified)) };
            if (_ntfs || _refs) fields.Add((_ntfs ? "MFT changed" : "Changed", RecordText.Time(_changed)));
            fields.Add(("Accessed", RecordText.Time(_accessed)));
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            string zone = $"UTC{(offset < TimeSpan.Zero ? "−" : "+")}{offset:hh\\:mm}";
            string note = fat ? $"UTC; this computer is {zone}. FAT keeps modification times to 2 seconds, creation times to 10 ms, and access as a date only."
                : _fileSystem == "exFAT" ? $"UTC; this computer is {zone}. exFAT keeps times to 10 ms (access to 2 seconds) with the time zone they were written in."
                : $"UTC, to the 100 ns the file system keeps; this computer is {zone}." +
                  (_ntfs ? " These are the times Windows shows, and programs can set them; when one sets the others, NTFS moves the MFT change time to the present unless it sets that too." : "");
            return new InspectionSection(_ntfs ? "Times ($STANDARD_INFORMATION)" : "Times", fields) { Lines = Wrap(note) };
        }

        private InspectionSection NamesSection(NtfsRecord record)
        {
            var children = new List<InspectionSection>();
            foreach (var name in record.Names.OrderBy(n => n.IsDosAlias))
            {
                var fields = new List<(string, string)>
                {
                    ("Created", RecordText.Time(name.Created)),
                    ("Modified", RecordText.Time(name.Modified)),
                    ("MFT changed", RecordText.Time(name.Changed)),
                    ("Accessed", RecordText.Time(name.Accessed)),
                    ("Size as noted", $"{name.Size:N0} bytes, {name.Allocated:N0} allocated"),
                    ("Flags", RecordText.NtfsAttributes(name.Flags)),
                };
                if ((name.Flags & 0x400) != 0 && name.ReparseOrEa != 0) fields.Add(("Reparse tag", RecordText.ReparseTag(name.ReparseOrEa)));
                else if (name.ReparseOrEa != 0) fields.Add(("Extended data", $"0x{name.ReparseOrEa:X8} (with EAs: their size, as NTFS noted it)"));
                string folder = PathOfId((UInt128)((ulong)name.ParentSequence << 48 | (ulong)name.ParentRecord)) ?? $"folder record {name.ParentRecord:N0}";
                children.Add(new InspectionSection($"“{name.Name}” · {name.NamespaceText} · in {folder}", fields));
            }
            return new InspectionSection("Names ($FILE_NAME)", [])
            {
                Lines = Wrap("NTFS writes these when a name is made or changed; programs cannot set them. It updates the sizes lazily, so they may be out of date."),
                Children = children,
            };
        }

        private InspectionSection ChecksSection()
        {
            var names = _record?.Names ?? [];
            var findings = TimestampChecks.Check(_created, _modified, _ntfs || _refs ? _changed : 0, _accessed, names, _history, _formatted, DateTime.UtcNow);
            // What $LogFile's before and after images show (times set back), with the rest.
            findings = [.. findings, .. _logFindings];
            var lines = new List<string>();
            foreach (var finding in findings) lines.AddRange(Wrap(finding.Text, finding.Strong ? "⚠ " : "• "));
            if (findings.Count == 0) lines.Add("Nothing unusual in what can be compared here.");
            if (_ntfs && names.Count == 0 && !_remote)
                lines.AddRange(Wrap("Without the MFT record (administrator rights), the times programs cannot set ($FILE_NAME) are not compared: the strongest checks did not run."));
            int strong = findings.Count(f => f.Strong);
            if (strong > 0) _warnings.Insert(0, $"Timestamp checks: {strong} sign{(strong == 1 ? "" : "s")} that its times were set rather than kept (see below).");
            return new InspectionSection("Timestamp checks", []) { Lines = lines };
        }

        private InspectionSection JournalSection()
        {
            var fields = new List<(string, string)>();
            var lines = new List<string>();
            var children = new List<InspectionSection>();
            if (_journalProblem is not null && _journal is null)
            {
                lines.AddRange(Wrap(_journalProblem));
            }
            else if (_latest is { } usn)
            {
                if (usn.Usn == 0)
                    lines.AddRange(Wrap(_journal is null
                        ? "No change of it is journaled: the journal is off, or it has not changed since the journal began."
                        : "No change of it is journaled since the journal began."));
                else
                {
                    // The item's own USN names its latest journal entry; the entry itself (time, reasons) is in the journal.
                    var entry = _history.LastOrDefault(r => r.Usn == usn.Usn);
                    fields.Add(("Latest USN", usn.Usn.ToString("N0", CultureInfo.CurrentCulture) +
                        (entry is not null ? $" · {RecordText.Time(entry.Time)} · {UsnRecord.ReasonsText(entry.Reasons)}" : "")));
                    if (entry is not null && UsnRecord.SourceText(entry.SourceInfo) is { } source) fields.Add(("Made by", source));
                    if (entry is null && _journal is { } current && usn.Usn < current.FirstUsn)
                        lines.AddRange(Wrap("Its latest change is older than the journal's oldest entry, so the journal no longer says what it was."));
                    else if (entry is null && _journal is null && !privileged)
                        lines.AddRange(Wrap("The journal's entries (when and what) need administrator rights to read."));
                }
            }
            else lines.Add("Its latest journal entry could not be read.");
            if (_journal is { } j)
            {
                fields.Add(("Journal", $"ID 0x{j.JournalId:X16} · USNs {j.FirstUsn:N0} to {j.NextUsn:N0}"));
                fields.Add(("Journal size", $"keeps about {RecordText.Short(j.MaximumSize)}, trimmed {RecordText.Short(j.AllocationDelta)} at a time" +
                    (j.RangeTracking ? " · range tracking on" : "")));
                if (_history.Count > 0)
                {
                    var rows = _history.TakeLast(HistoryShown).Select(r => new[] { RecordText.Time(r.Time), r.Usn.ToString("N0", CultureInfo.CurrentCulture), UsnRecord.ReasonsText(r.Reasons), r.Name }).ToList();
                    children.Add(new InspectionSection("History of this item (oldest first)", [])
                    {
                        Table = new InspectionTable(["Time", "USN", "What happened", "Name"], rows)
                        {
                            More = _history.Count > HistoryShown ? $"{_history.Count - HistoryShown:N0} earlier entries are not listed." : null,
                        },
                    });
                }
                else lines.AddRange(Wrap("The journal holds nothing about this item: its entries were overwritten (the journal keeps only the newest), or it has not changed since the journal began."));
                if (_sameName.Count > 0)
                {
                    var rows = _sameName.TakeLast(HistoryShown).Select(r => new[]
                    {
                        RecordText.Time(r.Time), _ntfs ? $"{UsnRecord.RecordOf(r.FileId):N0}/{UsnRecord.SequenceOf(r.FileId)}" : $"0x{r.FileId:X}",
                        UsnRecord.ReasonsText(r.Reasons),
                    }).ToList();
                    children.Add(new InspectionSection("Other items that had this name in this folder", [])
                    {
                        Lines = Wrap("Earlier files by this name: programs that save by writing a new file and renaming it over the old one leave these, as do deleted and replaced files."),
                        Table = new InspectionTable(["Time", _ntfs ? "Record/sequence" : "File ID", "What happened"], rows),
                    });
                }
            }
            else if (_journalProblem is not null && _journal is not null) lines.AddRange(Wrap(_journalProblem));
            return new InspectionSection("Change journal ($UsnJrnl)", fields) { Lines = lines, Children = children };
        }

        private InspectionSection? ObjectIdSection()
        {
            var output = new byte[64];
            if (Ioctl(_item, FsctlGetObjectId, [], output, out int got) != 0 || got < 16) return null;
            var ids = output.AsSpan();
            var fields = new List<(string, string)>();
            void Add(string name, ReadOnlySpan<byte> bytes)
            {
                var guid = new Guid(bytes);
                if (guid == Guid.Empty) return;
                fields.Add((name, guid.ToString("B") + (RecordText.GuidOrigin(guid) is { } origin ? " · " + origin : "")));
            }
            Add("Object ID", ids[..16]);
            if (got >= 64)
            {
                Add("Birth volume", ids.Slice(16, 16));
                Add("Birth object", ids.Slice(32, 16));
                Add("Domain", ids.Slice(48, 16));
            }
            return new InspectionSection("Object ID ($OBJECT_ID)", fields)
            {
                Lines = Wrap("Windows gives an item an object ID when a shortcut or link tracking needs to find it after it moves; the birth IDs say where it first got one."),
            };
        }

        private InspectionSection? ReparseSection()
        {
            if ((_attributes & 0x400) == 0) return null;
            var output = new byte[16 * 1024];
            if (Ioctl(_item, FsctlGetReparsePoint, [], output, out int got) != 0)
                return new InspectionSection("Reparse point", [("Tag", RecordText.ReparseTag(_reparseTag))]) { Lines = ["Its data could not be read: " + LastError()] };
            var payload = got is >= 0 and <= 16 * 1024
                ? ReparsePayloadReader.Parse(output.AsSpan(0, got))
                : new ReparsePayload(_reparseTag, null, ReparsePayloadState.Malformed, []);
            if (payload.State == ReparsePayloadState.Malformed)
                return new InspectionSection("Reparse point", [("Tag", RecordText.ReparseTag(payload.Tag))])
                    { Lines = ["Malformed or truncated reparse data; no target interpreted."] };
            var fields = new List<(string, string)> { ("Tag", RecordText.ReparseTag(payload.Tag)) };
            if (payload.Vendor is { } vendor) fields.Add(("Vendor", vendor.ToString("B")));
            if (RecordText.ReparseTarget(payload) is { } target) fields.Add(("Says", target));
            fields.Add(("Data", $"{payload.RawData.Length:N0} bytes"));
            return new InspectionSection("Reparse point", fields) { Lines = RecordText.HexLines(payload.RawData.AsSpan(), 128) };
        }

        private InspectionSection LayoutSection()
        {
            var fields = new List<(string, string)>();
            if (!_isFolder) fields.Add(("Size", RecordText.Bytes(_size)));
            fields.Add(("Allocated", RecordText.Bytes(_allocated)));
            Span<byte> compression = stackalloc byte[16];
            if (!_isFolder && Info(_item, 8 /* FileCompressionInfo */, compression))
            {
                long onDisk = BinaryPrimitives.ReadInt64LittleEndian(compression);
                ushort format = BinaryPrimitives.ReadUInt16LittleEndian(compression[8..]);
                if (format != 0)
                {
                    fields.Add(("Compression", format switch { 2 => "LZNT1 (NTFS compression)", 3 => "XPRESS", 4 => "XPRESS Huffman", 5 => "LZNT1 standard", _ => $"format {format}" } +
                        $", in units of {RecordText.Bytes(1L << compression[10])}"));
                    fields.Add(("On disk", RecordText.Bytes(onDisk)));
                }
            }
            if (_clusterSize > 0) fields.Add(("Cluster size", RecordText.Bytes(_clusterSize)));
            if ((_attributes & 0x200) != 0 && !_isFolder)
                fields.Add(("Sparse", CloudOrOffline ? "yes (stored ranges were not queried for this cloud-managed or offline item)" : SparseRanges()));
            var data = _record?.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.Data && a.Name.Length == 0 && a.StartVcn == 0);
            if (data is { Resident: true })
                fields.Add(("Resident", $"yes: its {data.Size:N0} bytes are kept inside its MFT record, in no cluster of their own"));
            var lines = new List<string>();
            InspectionTable? table = null;
            if (!_remote)
            {
                var extentObservation = Extents();
                var extents = extentObservation.Value!;
                if (extents.Count > 0)
                {
                    if (extentObservation.State == FactState.Known)
                    {
                        int fragments = CountFragments(extents);
                        fields.Add((_isFolder ? "Index clusters" : "Fragments", $"{fragments:N0} ({extents.Count:N0} extent{(extents.Count == 1 ? "" : "s")} on the volume)"));
                    }
                    else fields.Add(("Extent inventory", $"{extentObservation.State}: {extents.Count:N0} validated prefix records"));
                    var rows = extents.Take(ExtentsShown).Select(e => new[]
                    {
                        e.Vcn.ToString("N0", CultureInfo.CurrentCulture), e.IsSparse ? "—" : e.Lcn.ToString("N0", CultureInfo.CurrentCulture),
                        e.Length.ToString("N0", CultureInfo.CurrentCulture),
                        e.IsSparse ? (_record is null && (_attributes & 0x800) != 0 ? "compressed away" : "sparse (nothing stored)") : _clusterSize > 0 ? $"at byte {e.Lcn * _clusterSize:N0}" : "",
                    }).ToList();
                    table = new InspectionTable(["VCN", "LCN", "Clusters", "Where"], rows)
                    {
                        More = extents.Count > ExtentsShown ? $"{extents.Count - ExtentsShown:N0} more returned extents are not listed." : null,
                    };
                }
                else if (extentObservation.State == FactState.Known)
                {
                    fields.Add(("Clusters", _size == 0 ? "none returned for the empty main stream" :
                        "none returned by the mapping query; placement cannot be inferred from this result"));
                }
                if (extentObservation.Reason is { } extentProblem)
                    lines.Add("Its cluster inventory is incomplete: " + extentProblem);
            }
            if (_isFolder && table is not null) lines.AddRange(Wrap("A folder's clusters hold its index of names ($I30)."));
            return new InspectionSection("Layout on disk", fields) { Table = table, Lines = lines };
        }

        /// <summary>The item's raw directory entry on a FAT or exFAT volume, read from the volume (as administrator).</summary>
        private InspectionSection FatSection(string root)
        {
            string relative = path.Length > root.Length ? path[root.Length..] : "";
            if (relative.Length == 0)
                return new InspectionSection("Directory entry", []) { Lines = ["The root folder has no directory entry: the boot sector says where it is."] };
            try
            {
                // Unbuffered, so the entry is what the disk holds (not a page of the volume cached before the folder changed).
                using var volume = UsnJournalReader.OpenVolume(root, unbuffered: true);
                // Volume reads must be whole sectors: 4 KiB covers every sector size.
                byte[] Read(long offset, int count)
                {
                    const int Align = 4096;
                    long start = offset / Align * Align, end = (offset + count + Align - 1) / Align * Align;
                    var buffer = new byte[end - start];
                    int got = ReadAligned(volume, buffer, start);
                    int skip = (int)(offset - start);
                    return buffer.AsSpan(skip, Math.Max(0, Math.Min(count, got - skip))).ToArray();
                }
                return FatEntries.Describe(Read, relative, out string? problem) ?? new InspectionSection("Directory entry", []) { Lines = Wrap(problem ?? "It was not found.") };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new InspectionSection("Directory entry", []) { Lines = Wrap("The volume could not be read: " + ex.Message) };
            }
        }

        private static int CountFragments(IReadOnlyList<NtfsRun> extents)
        {
            int fragments = 0;
            long end = -1;
            foreach (var e in extents)
            {
                if (e.IsSparse) continue;
                if (e.Lcn != end) fragments++;
                end = e.Lcn + e.Length;
            }
            return fragments;
        }

        private ObservedFact<IReadOnlyList<NtfsRun>> Extents() => ReadRetrievalPointers((cursor, output) =>
        {
            Span<byte> input = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(input, cursor);
            int error = Ioctl(_item, FsctlGetRetrievalPointers, input, output, out int returned);
            return (error, returned);
        }, ct);

        private string SparseRanges()
        {
            Span<byte> initial = stackalloc byte[24];
            if (!TryRangeFacts(_item, initial, _size, ct))
                return "yes (the held stream changed or became ineligible before its range query)";
            if (WindowsStorageTransforms.SyncRootProblem(_item, ct) is { } cloud)
                return "yes (range query omitted: " + cloud.Message + ")";
            using var handle = ReOpenForRanges(_item, FileReadData | FileReadAttributes | Synchronize, ShareAll, OpenReparsePoint);
            if (handle.IsInvalid) return "yes (its stored ranges cannot be read: " + new Win32Exception(Marshal.GetLastPInvokeError()).Message + ")";
            Span<byte> before = stackalloc byte[24], after = stackalloc byte[24];
            if (!TryRangeFacts(handle, before, _size, ct) || !initial.SequenceEqual(before))
                return "yes (the held stream changed or became ineligible before its range query)";
            var observation = ReadAllocatedRangePages(_size, (offset, length, output) =>
            {
                Span<byte> input = stackalloc byte[16];
                BinaryPrimitives.WriteInt64LittleEndian(input, offset);
                BinaryPrimitives.WriteInt64LittleEndian(input[8..], length);
                int error = Ioctl(handle, FsctlQueryAllocatedRanges, input, output, out int returned);
                return (error, returned);
            }, ct);
            if (!TryRangeFacts(handle, after, _size, ct) || !before.SequenceEqual(after))
                return "yes (the held stream changed during its range query; no complete inventory is available)";
            if (observation.State != FactState.Known)
                return $"yes (stored-range inventory {observation.State.ToString().ToLowerInvariant()}: {observation.Reason ?? "no complete inventory"})";
            var ranges = observation.Value!;
            long stored = ranges.Sum(r => r.Length);
            string list = string.Join(", ", ranges.Take(8).Select(r => $"{r.Offset:N0}–{r.Offset + r.Length:N0}"));
            return $"{stored:N0} of {_size:N0} bytes in returned allocated ranges, in {ranges.Count:N0} range{(ranges.Count == 1 ? "" : "s")}" + (ranges.Count > 0 ? ": " + list + (ranges.Count > 8 ? ", …" : "") : "");
        }

        private InspectionSection? SecuritySection()
        {
            const uint Owner = 1, Group = 2, Dacl = 4, Label = 0x10;
            int error = GetSecurityInfo(_item, 1 /* SE_FILE_OBJECT */, Owner | Group | Dacl | Label, out nint owner, out nint group, out _, out _, out nint descriptor);
            if (error != 0)
                return new InspectionSection("Security", []) { Lines = [$"Its security descriptor cannot be read: {new Win32Exception(error).Message}"] };
            try
            {
                var fields = new List<(string, string)>();
                if (owner != 0) fields.Add(("Owner", Account(owner)));
                if (group != 0) fields.Add(("Group", Account(group)));
                if (_record?.Standard is { HasExtendedFields: true } si) fields.Add(("Security ID", $"{si.SecurityId} (its descriptor's entry in $Secure)"));
                var children = new List<InspectionSection>();
                if (ConvertSecurityDescriptorToStringSecurityDescriptor(descriptor, 1, Owner | Group | Dacl | Label, out nint text, out _))
                {
                    try
                    {
                        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        string? Name(string sid)
                        {
                            if (!names.TryGetValue(sid, out var name)) names[sid] = name = AccountName(sid);
                            return name;
                        }
                        string sddl = Marshal.PtrToStringUni(text) ?? "";
                        var access = AccessText.Describe(sddl, _isFolder, Name);
                        if (access.Dacl is not null) fields.Add(("Permissions", access.Dacl));
                        foreach (var finding in access.Findings.Where(f => f.Strong)) _warnings.Add("Permissions: " + finding.Text);
                        if (access.Entries.Count > 0)
                        {
                            // Who last: an account's name or an unknown SID can be long, and the other columns stay in view.
                            string[] columns = _isFolder ? ["Type", "Rights", "Applies to", "Inherited", "Who"] : ["Type", "Rights", "Inherited", "Who"];
                            var rows = access.Entries.Select(e => _isFolder
                                ? new[] { e.Type, e.Rights, e.AppliesTo, e.Inherited ? "yes" : "", e.Who }
                                : new[] { e.Type, e.Rights, e.Inherited ? "yes" : "", e.Who }).ToList();
                            var lines = new List<string>();
                            foreach (var finding in access.Findings) lines.AddRange(Wrap(finding.Text, finding.Strong ? "⚠ " : "• "));
                            children.Add(new InspectionSection("Access", []) { Table = new InspectionTable(columns, rows), Lines = lines });
                        }
                        children.Add(new InspectionSection("SDDL", []) { Lines = AccessText.SddlLines(sddl) });
                    }
                    finally { LocalFree(text); }
                }
                return new InspectionSection("Security", fields) { Children = children };
            }
            finally { LocalFree(descriptor); }
        }

        private static string Account(nint sid)
        {
            var id = new SecurityIdentifier(sid);
            return AccountName(id.Value) is { } name ? $"{name} ({id.Value})" : id.Value + " (no account by this ID here)";
        }

        /// <summary>The account a SID string or SDDL alias ("BA") names, or null.</summary>
        private static string? AccountName(string sid)
        {
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (Exception ex) when (ex is ArgumentException or SystemException) { return null; }
        }

        private InspectionSection IndexSection((List<IndexName> Names, int Blocks, int BlocksInUse, int BlockSize) index)
        {
            var live = index.Names.Where(n => !n.InSlack && !n.Name.IsDosAlias).ToList();
            var left = NtfsIndex.LeftBehind(index.Names);
            var fields = new List<(string, string)> { ("Entries", $"{live.Count:N0} names in use") };
            if (index.Blocks > 0) fields.Add(("Blocks", $"{index.Blocks:N0} of {RecordText.Bytes(index.BlockSize)}, {index.BlocksInUse:N0} in use"));
            else fields.Add(("Blocks", "none: the whole index fits inside the folder's MFT record"));
            var children = new List<InspectionSection>();
            if (left.Count > 0)
            {
                var rows = left.Take(300).Select(n =>
                {
                    // Where its item is now, when its reference survived: renamed or moved away, or gone.
                    string now = n.Record > 0 && PathOfId((UInt128)((ulong)n.Sequence << 48 | (ulong)n.Record)) is { } at
                        ? string.Equals(Path.GetDirectoryName(at.TrimEnd('\\')), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                            ? "renamed to " + Path.GetFileName(at.TrimEnd('\\'))
                            : "moved to " + at
                        : "gone";
                    return new[] { n.Name.Name, n.Record > 0 ? $"{n.Record:N0}/{n.Sequence}" : "unknown", RecordText.TimeSeconds(n.Name.Created), RecordText.TimeSeconds(n.Name.Modified), n.Name.Size.ToString("N0", CultureInfo.CurrentCulture), now };
                }).ToList();
                children.Add(new InspectionSection($"Left behind in its index ({left.Count:N0})", [])
                {
                    Lines = Wrap("NTFS moves and removes index entries without clearing the space they used. These names were in this folder and are not now: their items were deleted, renamed, or moved away (where it is says which, when the item's record survived)."),
                    Table = new InspectionTable(["Name", "Record", "Created (UTC)", "Modified (UTC)", "Size", "Where it is"], rows)
                    {
                        More = left.Count > 300 ? $"{left.Count - 300:N0} more are not listed." : null,
                    },
                });
            }
            else children.Add(new InspectionSection("Left behind in its index", []) { Lines = ["Nothing: no earlier names were found in the unused space of its index."] });
            return new InspectionSection("Folder index ($I30)", fields) { Children = children };
        }

        private InspectionSection RecordSection(NtfsRecord record)
        {
            var state = new List<string> { record.InUse ? "in use" : "free" };
            if (record.IsDirectory) state.Add("folder");
            if (record.InExtend) state.Add("in $Extend");
            if (record.HasViewIndex) state.Add("has a view index");
            var fields = new List<(string, string)>
            {
                ("Record", $"{record.Number:N0}, sequence {record.Sequence}"),
                ("State", string.Join(", ", state)),
                ("Links", record.LinkCount.ToString(CultureInfo.CurrentCulture)),
                ("$LogFile LSN", $"{record.Lsn:N0} (0x{record.Lsn:X}): where its last change is logged"),
                ("Space", $"{record.UsedSize:N0} of {record.AllocatedSize:N0} bytes used"),
                ("Next attribute ID", record.NextAttributeId.ToString(CultureInfo.CurrentCulture)),
            };
            if (record.Standard is { HasExtendedFields: true } si)
            {
                fields.Add(("USN (in $STANDARD_INFORMATION)", si.Usn.ToString("N0", CultureInfo.CurrentCulture)));
                if (si.OwnerId != 0) fields.Add(("Quota owner ID", si.OwnerId.ToString(CultureInfo.CurrentCulture)));
                if (si.QuotaCharged != 0) fields.Add(("Quota charged", RecordText.Bytes(si.QuotaCharged)));
            }
            if (record.Standard is { } s && (s.MaxVersions != 0 || s.Version != 0 || s.ClassId != 0))
                fields.Add(("Undocumented", $"0x{s.MaxVersions:X8} 0x{s.Version:X8} 0x{s.ClassId:X8} (once versions and class ID)"));
            if (record.EaInformation is { } ea) fields.Add(("EAs", $"{ea.PackedSize:N0} bytes packed, {ea.UnpackedSize:N0} unpacked, {ea.NeedEa} needed to open it"));
            var rows = record.Attributes.Select(a => new[]
            {
                a.Id.ToString(CultureInfo.CurrentCulture), a.TypeName, a.Name, a.Resident ? "resident" : $"{a.Runs.Count:N0} run{(a.Runs.Count == 1 ? "" : "s")} from VCN {a.StartVcn:N0}",
                a.Size.ToString("N0", CultureInfo.CurrentCulture), a.Allocated.ToString("N0", CultureInfo.CurrentCulture), AttributeFlags(a),
                a.InRecord == record.Number ? "" : a.InRecord.ToString("N0", CultureInfo.CurrentCulture),
            }).ToList();
            var children = new List<InspectionSection>();
            if (record.AttributeList.Count > 0)
                children.Add(new InspectionSection("Attribute list", [])
                {
                    Table = new InspectionTable(["Type", "Name", "From VCN", "In record", "ID"], record.AttributeList.Select(e => new[]
                    {
                        NtfsAttributeTypes.Name(e.Type), e.Name, e.StartVcn.ToString("N0", CultureInfo.CurrentCulture),
                        $"{e.Record:N0}/{e.RecordSequence}", e.Id.ToString(CultureInfo.CurrentCulture),
                    }).ToList()),
                });
            if (RunsSection(record) is { } runs) children.Add(runs);
            if (record.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.Data && a.Name.Length == 0 && a.Resident) is { Value.Length: > 0 } resident)
                children.Add(new InspectionSection($"Resident content ({resident.Size:N0} bytes)", []) { Lines = RecordText.HexLines(resident.Value, 256) });
            int nonzero = record.Slack.Count(b => b != 0);
            if (nonzero > 0)
                children.Add(new InspectionSection($"Record slack ({record.Slack.Length:N0} bytes after its attributes, {nonzero:N0} not zero)", [])
                {
                    Lines = [.. Wrap("What earlier, longer versions of this record left behind: parts of old names, attributes, or small files' content."), .. RecordText.HexLines(record.Slack, 256)],
                });
            return new InspectionSection("MFT record", fields)
            {
                Table = new InspectionTable(["ID", "Type", "Name", "Form", "Size", "Allocated", "Flags", "In record"], rows),
                Children = children,
            };
        }

        private static string AttributeFlags(NtfsAttribute a)
        {
            var flags = new List<string>();
            if (a.IsCompressed) flags.Add("compressed");
            if (a.IsEncrypted) flags.Add("encrypted");
            if (a.IsSparse) flags.Add("sparse");
            if (a.Indexed) flags.Add("indexed");
            return string.Join(", ", flags);
        }

        // ---- Helpers ----------------------------------------------------------------------------------------

        private string? PathOfId(UInt128 id)
        {
            Span<byte> descriptor = stackalloc byte[24];
            BinaryPrimitives.WriteInt32LittleEndian(descriptor, 24);
            bool extended = id >> 64 != 0 || _refs;
            BinaryPrimitives.WriteInt32LittleEndian(descriptor[4..], extended ? 2 : 0);
            if (extended) BinaryPrimitives.WriteUInt128LittleEndian(descriptor[8..], id);
            else BinaryPrimitives.WriteUInt64LittleEndian(descriptor[8..], (ulong)id);
            SafeFileHandle handle;
            fixed (byte* d = descriptor) handle = OpenFileById(_item, d, FileReadAttributes | Synchronize, ShareAll, 0, BackupSemantics | OpenReparsePoint);
            using (handle) return handle.IsInvalid ? null : FinalPath(handle);
        }

        private string? ShortName()
        {
            if (Path.GetPathRoot(path) is { } root && string.Equals(root.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
            var data = new byte[592];
            nint find;
            fixed (byte* d = data) find = FindFirstFile(WindowsFileOperations.Long(path.TrimEnd('\\')), d);
            if (find == -1) return null;
            FindClose(find);
            string alias = MemoryMarshal.Cast<byte, char>(data.AsSpan(564, 28)).ToString().Split('\0')[0];
            return alias.Length > 0 ? alias : "none (its name fits 8.3, or 8.3 names are off on this volume)";
        }

        private List<string> Links(string root)
        {
            // Each name comes relative to the volume's root ("\Folder\file.txt").
            var links = new List<string>();
            char* buffer = stackalloc char[1024];
            uint length = 1024;
            nint find = FindFirstFileName(WindowsFileOperations.Long(path), 0, &length, buffer);
            if (find == -1) return [$"(its names could not be listed: {LastError()})"];
            try
            {
                do
                {
                    links.Add(root.TrimEnd('\\') + new string(buffer));
                    length = 1024;
                } while (links.Count < 1024 && FindNextFileName(find, &length, buffer));
            }
            finally { FindClose(find); }
            return links;
        }

        private InspectionSection? RemoteProtocol(SafeFileHandle handle)
        {
            Span<byte> info = stackalloc byte[116];
            if (!Info(handle, 13 /* FileRemoteProtocolInfo */, info)) return null;
            uint protocol = BinaryPrimitives.ReadUInt32LittleEndian(info[4..]);
            int major = BinaryPrimitives.ReadUInt16LittleEndian(info[8..]), minor = BinaryPrimitives.ReadUInt16LittleEndian(info[10..]), revision = BinaryPrimitives.ReadUInt16LittleEndian(info[12..]);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(info[16..]);
            string name = protocol switch
            {
                0x0002_0000 => "SMB",
                0x0042_0000 => "NFS",
                0x002E_0000 => "WebDAV",
                0x0036_0000 => "Remote Desktop drive redirection",
                0x0048_0000 => "Plan 9 (WSL)",
                0x0026_0000 => "Offline Files",
                _ => $"network provider 0x{protocol:X8}",
            };
            string version = revision > 0 ? $"{major}.{minor}.{revision}" : $"{major}.{minor}";
            var fields = new List<(string, string)> { ("Protocol", $"{name} {version}") };
            var connection = Words(flags, [(1, "loopback (this computer)"), (2, "offline"), (4, "persistent handle"), (8, "encrypted"), (0x10, "signed"), (0x20, "mutually authenticated")]);
            if (connection.Length > 0) fields.Add(("Connection", connection));
            if (protocol == 0x0002_0000 && major >= 2)
            {
                string server = Words(BinaryPrimitives.ReadUInt32LittleEndian(info[52..]), [(1, "DFS"), (2, "leasing"), (4, "large MTU"), (8, "multichannel"), (0x10, "persistent handles"), (0x20, "directory leasing"), (0x40, "encryption"), (0x80, "notifications")]);
                string share = Words(BinaryPrimitives.ReadUInt32LittleEndian(info[56..]), [(8, "DFS"), (0x10, "continuous availability"), (0x20, "scale-out"), (0x40, "cluster"), (0x80, "asymmetric"), (0x100, "redirect to owner")]);
                if (server.Length > 0) fields.Add(("Server can", server));
                if (share.Length > 0) fields.Add(("Share is", share));
            }
            return new InspectionSection("Network file", fields);
        }

        private static string Words(uint value, (uint Flag, string Text)[] names) =>
            string.Join(", ", names.Where(n => (value & n.Flag) != 0).Select(n => n.Text));

        private static List<string> Wrap(string text, string first = "", int width = 110) => RecordText.Wrap(text, width, first);
    }

    // ---- Handles and volumes ----------------------------------------------------------------------------------

    private static SafeFileHandle OpenItem(string path)
    {
        string name = WindowsFileOperations.Long(path);
        // Reading attributes only: opening changes no time. READ_CONTROL adds the security descriptor when allowed.
        var handle = CreateFile(name, FileReadAttributes | ReadControl | Synchronize, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid && Marshal.GetLastPInvokeError() == 5)
        {
            handle.Dispose();
            handle = CreateFile(name, FileReadAttributes | Synchronize, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        }
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw error switch
        {
            2 or 3 => new FileNotFoundException($"{path} does not exist.", path),
            5 => new UnauthorizedAccessException($"{path} cannot be opened: access is denied."),
            _ => new IOException($"{path} cannot be opened: {new Win32Exception(error).Message}") { HResult = error },
        };
    }

    /// <summary>The root of the volume holding the path ("C:\", "C:\Mount\Data\", "\\server\share\").</summary>
    /// <summary>
    /// Reads whole clusters through an unbuffered volume handle, which needs its memory sector-aligned too: through an
    /// aligned native buffer, 4 MiB at a time.
    /// </summary>
    private static int ReadAligned(SafeFileHandle volume, Span<byte> destination, long offset)
    {
        const int Chunk = 4 << 20;
        int done = 0;
        void* buffer = NativeMemory.AlignedAlloc((nuint)Math.Min(destination.Length, Chunk), 4096);
        try
        {
            while (done < destination.Length)
            {
                int length = Math.Min(Chunk, destination.Length - done);
                var span = new Span<byte>(buffer, length);
                int read = RandomAccess.Read(volume, span, offset + done);
                if (read <= 0) break;
                span[..read].CopyTo(destination[done..]);
                done += read;
                if (read < length) break;
            }
            return done;
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    internal static string VolumeRoot(string path)
    {
        var buffer = new char[1024];
        fixed (char* b = buffer)
            if (GetVolumePathName(WindowsFileOperations.Long(path), b, (uint)buffer.Length))
            {
                string root = new string(b);
                if (root.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + root[8..];
                if (root.StartsWith(@"\\?\", StringComparison.Ordinal) && root.Length > 5 && root[5] == ':') root = root[4..];
                return root;
            }
        return Path.GetPathRoot(path) ?? path;
    }

    private static (string Label, uint Serial, string FileSystem) VolumeInformation(SafeFileHandle handle)
    {
        char* label = stackalloc char[261];
        char* fileSystem = stackalloc char[261];
        if (!GetVolumeInformationByHandle(handle, label, 261, out uint serial, out _, out _, fileSystem, 261)) return ("", 0, "unknown file system");
        return (new string(label), serial, new string(fileSystem));
    }

    private static int ClusterSize(string root) =>
        GetDiskFreeSpace(root, out uint sectorsPerCluster, out uint bytesPerSector, out _, out _) ? (int)Math.Min((long)sectorsPerCluster * bytesPerSector, int.MaxValue) : 0;

    /// <summary>When the volume was formatted, as its root folder's creation time says.</summary>
    private static DateTime? RootCreated(string root)
    {
        using var handle = CreateFile(root, FileReadAttributes | Synchronize, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        Span<byte> basic = stackalloc byte[40];
        return !handle.IsInvalid && Info(handle, 0, basic) ? RecordText.ToUtc(BinaryPrimitives.ReadInt64LittleEndian(basic)) : null;
    }

    private static UsnRecord? FileUsn(SafeFileHandle handle)
    {
        Span<byte> versions = [2, 0, 3, 0];
        var output = new byte[4096];
        int error = Ioctl(handle, FsctlReadFileUsnData, versions, output, out int got);
        if (error == ErrorInvalidParameter) error = Ioctl(handle, FsctlReadFileUsnData, [], output, out got); // before Windows 8
        return error == 0 && UsnRecord.TryParse(output.AsSpan(0, got), out var record) ? record : null;
    }

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        uint length;
        fixed (char* b = buffer) length = GetFinalPathNameByHandle(handle, b, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) return null;
        string final = new(buffer, 0, (int)length);
        if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + final[8..];
        return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
    }

    private static bool Info(SafeFileHandle handle, int informationClass, Span<byte> buffer)
    {
        fixed (byte* b = buffer) return GetFileInformationByHandleEx(handle, informationClass, b, (uint)buffer.Length);
    }

    private static int Ioctl(SafeHandle handle, uint code, ReadOnlySpan<byte> input, Span<byte> output, out int returned)
    {
        uint got = 0;
        bool ok;
        fixed (byte* i = input)
        fixed (byte* o = output)
            ok = DeviceIoControl(handle, code, input.IsEmpty ? null : i, (uint)input.Length, output.IsEmpty ? null : o, (uint)output.Length, &got, 0);
        returned = (int)got;
        return ok ? 0 : Marshal.GetLastPInvokeError();
    }

    private static string LastError() => new Win32Exception(Marshal.GetLastPInvokeError()).Message;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle OpenFileById(SafeFileHandle volumeHint, byte* id, uint access, uint share, nint security, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, byte* buffer, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, uint* returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandle(SafeFileHandle handle, char* label, uint labelSize, out uint serial, out uint maxComponent, out uint flags, char* fileSystem, uint fileSystemSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string path, char* root, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle handle, char* path, uint size, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindFirstFile(string path, byte* data);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindFirstFileName(string path, uint flags, uint* length, char* name);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextFileNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileName(nint find, uint* length, char* name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint find);

    [LibraryImport("advapi32.dll")]
    private static partial int GetSecurityInfo(SafeFileHandle handle, int objectType, uint information, out nint owner, out nint group, out nint dacl, out nint sacl, out nint descriptor);

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertSecurityDescriptorToStringSecurityDescriptorW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSecurityDescriptorToStringSecurityDescriptor(nint descriptor, uint revision, uint information, out nint text, out uint length);

    [LibraryImport("advapi32.dll")]
    private static partial int GetSecurityDescriptorLength(nint descriptor);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
