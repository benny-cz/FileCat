using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>FILE_REMOTE_PROTOCOL_INFO's flags: what the connection to a file on another computer is.</summary>
internal enum RemoteConnection : uint { Loopback = 1, Offline = 2, PersistentHandle = 4, Encrypted = 8, Signed = 0x10, MutuallyAuthenticated = 0x20 }

/// <summary>What an SMB server says it supports (SMB2_GLOBAL_CAP_*).</summary>
internal enum SmbServerCapability : uint
{
    Dfs = 1, Leasing = 2, LargeMtu = 4, Multichannel = 8, PersistentHandles = 0x10, DirectoryLeasing = 0x20, Encryption = 0x40, Notifications = 0x80,
}

/// <summary>What an SMB share says of itself (SMB2_SHARE_CAP_*).</summary>
internal enum SmbShareCapability : uint
{
    Dfs = 8, ContinuousAvailability = 0x10, ScaleOut = 0x20, Cluster = 0x40, Asymmetric = 0x80, RedirectToOwner = 0x100,
}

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
        private readonly List<LocalizedText> _warnings = [];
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
        private LocalizedText? _journalProblem;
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
                _sections.Add(new InspectionSection(WindowsMsg.SectionNeedsAdministratorText, [])
                {
                    Lines = Wrap(_ntfs ? _isFolder ? WindowsMsg.AdministratorAddsToNtfsFolderText : WindowsMsg.AdministratorAddsToNtfsFileText
                        : fat ? WindowsMsg.AdministratorAddsToFatText : WindowsMsg.AdministratorAddsToRefsText),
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
                _warnings.Add(WindowsMsg.SupplementaryDataOmittedText);
            else if (Core.HiddenData.HiddenDataSection.Of(new WindowsHiddenData(), path) is { } hidden) _sections.Add(hidden);
            if (SecuritySection() is { } security) _sections.Add(security);
            if (EfsSection() is { } efs) _sections.Add(efs);
            if (SecureSection() is { } secure) _sections.Add(secure);
            if (remote is not null) _sections.Add(remote);
            if (_index is { } index) _sections.Add(IndexSection(index));
            if (_record is not null) _sections.Add(RecordSection(_record));
            ct.ThrowIfCancellationRequested();
            var system = FileSystemText;
            return new InspectionReport(_remote ? WindowsMsg.FileSystemRecordOnNetworkText(system) : WindowsMsg.FileSystemRecordOfText(system), _sections, _warnings);
        }

        /// <summary>The file system's name; where Windows gives none, the words that say so.</summary>
        private LocalizedText FileSystemText => _fileSystem.Length > 0 ? ReportValues.Code(_fileSystem) : WindowsMsg.UnknownFileSystemText;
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
            else _warnings.Add(WindowsMsg.TimesNotReadText(LastError()));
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
                _warnings.Add(ErrorText.ForPeople(ex));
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
                    catch (IOException ex) { _warnings.Add(WindowsMsg.MftRecordNotReadText(ErrorText.ForPeople(ex))); }
                    if (_record is not null)
                    {
                        if (_record.Sequence != UsnRecord.SequenceOf(id))
                            _warnings.Add(WindowsMsg.MftRecordOfOtherItemText(_record.Sequence, UsnRecord.SequenceOf(id)));
                        foreach (var problem in _record.Problems) _warnings.Add(WindowsMsg.MftRecordProblemText(problem));
                        if (_record.IsDirectory && _clusterSize > 0)
                        {
                            try { _index = ReadIndex(volume, _record); }
                            catch (IOException ex) { _warnings.Add(WindowsMsg.FolderIndexNotReadText(ErrorText.ForPeople(ex))); }
                        }
                        ReadViewIndexes(volume);
                    }
                }
                try { ReadJournal(volume); }
                catch (IOException ex) { _journalProblem = WindowsMsg.ChangeJournalNotReadText(ErrorText.ForPeople(ex)); }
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
                else record.Problems.Add(WindowsMsg.ExtensionRecordNotReadText(extension));
            }
            return record;
        }

        private static byte[]? RecordBytes(SafeFileHandle volume, long number, int recordSize)
        {
            Span<byte> input = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(input, number);
            var output = new byte[12 + recordSize];
            int error = Ioctl(volume, FsctlGetNtfsFileRecord, input, output, out int got);
            // l10n: technical (the system's own message)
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
                _journalProblem = WindowsMsg.ChangeJournalOffText;
                return;
            }
            // l10n: technical (the system's own message)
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
            var fields = new List<InspectionField> { (WindowsMsg.FieldPathText, ReportValues.LocalPath(path)) };
            if (FinalPath(_item) is { } real && !string.Equals(real, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !string.Equals(real, path, StringComparison.OrdinalIgnoreCase))
                fields.Add((WindowsMsg.FieldRealPathText, ReportValues.LocalPath(real)));
            fields.Add((WindowsMsg.FieldKindText, Kind()));
            fields.Add((WindowsMsg.FieldVolumeText, Fmt.Parts(ReportValues.LocalPath(root),
                label.Length > 0 ? WindowsMsg.VolumeSystemAndLabelText(FileSystemText, label) : FileSystemText,
                WindowsMsg.VolumeSerialText(string.Create(CultureInfo.InvariantCulture, $"{serial >> 16:X4}-{serial & 0xFFFF:X4}")))));
            if (_id is { } id)
            {
                if (_ntfs && !_remote)
                {
                    long record = UsnRecord.RecordOf(id);
                    fields.Add((WindowsMsg.FieldMftRecordText, WindowsMsg.RecordNumberAndSequenceText(record, $"0x{record:X}", UsnRecord.SequenceOf(id))));
                    fields.Add((WindowsMsg.FieldFileIdText, ReportValues.Code($"0x{(ulong)id:X16}")));
                }
                else fields.Add((WindowsMsg.FieldFileIdText, ReportValues.Code(id >> 64 == 0 ? $"0x{(ulong)id:X16}" : $"0x{id:X32}")));
            }
            // A file with several names has a parent for each: the names below (or its $FILE_NAMEs) say them.
            if (_latest is { } usn && !_remote && _links <= 1)
                fields.Add((WindowsMsg.FieldParentText, Fmt.Parts(
                    _ntfs ? WindowsMsg.RecordAndItsSequenceText(UsnRecord.RecordOf(usn.ParentId), UsnRecord.SequenceOf(usn.ParentId)) : WindowsMsg.ItemIdText($"0x{usn.ParentId:X}"),
                    PathOfId(usn.ParentId) is { } parentPath ? ReportValues.LocalPath(parentPath) : null)));
            fields.Add((WindowsMsg.FieldAttributesText, RecordText.Attributes(_attributes)));
            if (ShortName() is { } alias) fields.Add((WindowsMsg.FieldShortNameText, alias));
            List<LocalizedText> lines = [];
            if (_links > 1)
            {
                fields.Add((WindowsMsg.FieldHardLinksText, WindowsMsg.HardLinksSeveralText(_links)));
                lines = Links(root);
            }
            else if (_links == 1) fields.Add((WindowsMsg.FieldHardLinksText, WindowsMsg.HardLinksOneText));
            return new InspectionSection(WindowsMsg.SectionItemText, fields) { Lines = lines };
        }

        private LocalizedText Kind()
        {
            if ((_attributes & 0x400) == 0) return _isFolder ? WindowsMsg.KindFolderText : WindowsMsg.KindFileText;
            return _reparseTag switch
            {
                0xA000_000C => _isFolder ? WindowsMsg.KindLinkToFolderText : WindowsMsg.KindLinkToFileText,
                0xA000_0003 => WindowsMsg.KindJunctionText,
                _ => _isFolder ? WindowsMsg.KindFolderWithReparsePointText : WindowsMsg.KindFileWithReparsePointText,
            };
        }

        private InspectionSection TimesSection()
        {
            bool fat = _fileSystem is "FAT" or "FAT32" or "FAT12" or "FAT16";
            var fields = new List<InspectionField> { (WindowsMsg.FieldCreatedText, RecordText.Time(_created)), (WindowsMsg.FieldModifiedText, RecordText.Time(_modified)) };
            if (_ntfs || _refs) fields.Add((_ntfs ? WindowsMsg.FieldMftChangedText : WindowsMsg.FieldChangedText, RecordText.Time(_changed)));
            fields.Add((WindowsMsg.FieldAccessedText, RecordText.Time(_accessed)));
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            // l10n: technical (a time zone as its distance from UTC)
            string zone = $"UTC{(offset < TimeSpan.Zero ? "−" : "+")}{offset:hh\\:mm}";
            var note = fat ? WindowsMsg.TimesNoteFatText(zone)
                : _fileSystem == "exFAT" ? WindowsMsg.TimesNoteExfatText(zone)
                : Fmt.Sentences(WindowsMsg.TimesNoteText(zone), _ntfs ? WindowsMsg.TimesNoteNtfsText : null);
            return new InspectionSection(_ntfs ? WindowsMsg.SectionTimesOfNtfsText("$STANDARD_INFORMATION") : WindowsMsg.SectionTimesText, fields) { Lines = Wrap(note) };
        }

        private InspectionSection NamesSection(NtfsRecord record)
        {
            var children = new List<InspectionSection>();
            foreach (var name in record.Names.OrderBy(n => n.IsDosAlias))
            {
                var fields = new List<InspectionField>
                {
                    (WindowsMsg.FieldCreatedText, RecordText.Time(name.Created)),
                    (WindowsMsg.FieldModifiedText, RecordText.Time(name.Modified)),
                    (WindowsMsg.FieldMftChangedText, RecordText.Time(name.Changed)),
                    (WindowsMsg.FieldAccessedText, RecordText.Time(name.Accessed)),
                    (WindowsMsg.FieldSizeAsNotedText, WindowsMsg.SizeAndAllocatedText(name.Size, name.Allocated)),
                    (WindowsMsg.FieldFlagsText, RecordText.NtfsAttributes(name.Flags)),
                };
                if ((name.Flags & 0x400) != 0 && name.ReparseOrEa != 0) fields.Add((WindowsMsg.FieldReparseTagText, RecordText.ReparseTag(name.ReparseOrEa)));
                else if (name.ReparseOrEa != 0) fields.Add((WindowsMsg.FieldExtendedDataText, WindowsMsg.ExtendedDataValueText($"0x{name.ReparseOrEa:X8}")));
                children.Add(new InspectionSection(PathOfId((UInt128)((ulong)name.ParentSequence << 48 | (ulong)name.ParentRecord)) is { } folder
                    ? WindowsMsg.NameInFolderText(name.Name, name.NamespaceText, PathValue.Local(folder))
                    : WindowsMsg.NameInFolderRecordText(name.Name, name.NamespaceText, name.ParentRecord), fields));
            }
            return new InspectionSection(WindowsMsg.SectionNamesText("$FILE_NAME"), []) { Lines = Wrap(WindowsMsg.NamesNoteText), Children = children };
        }

        private InspectionSection ChecksSection()
        {
            var names = _record?.Names ?? [];
            var findings = TimestampChecks.Check(_created, _modified, _ntfs || _refs ? _changed : 0, _accessed, names, _history, _formatted, DateTime.UtcNow);
            // What $LogFile's before and after images show (times set back), with the rest.
            findings = [.. findings, .. _logFindings];
            var lines = new List<LocalizedText>();
            foreach (var finding in findings) lines.AddRange(Wrap(finding.Text, finding.Strong ? "⚠ " : "• "));
            if (findings.Count == 0) lines.Add(WindowsMsg.TimestampsNothingUnusualText);
            if (_ntfs && names.Count == 0 && !_remote) lines.AddRange(Wrap(WindowsMsg.StrongestChecksDidNotRunText));
            int strong = findings.Count(f => f.Strong);
            if (strong > 0) _warnings.Insert(0, WindowsMsg.TimestampSignsText(strong));
            return new InspectionSection(WindowsMsg.SectionTimestampChecksText, []) { Lines = lines };
        }
        private InspectionSection JournalSection()
        {
            var fields = new List<InspectionField>();
            var lines = new List<LocalizedText>();
            var children = new List<InspectionSection>();
            if (_journalProblem is not null && _journal is null)
            {
                lines.AddRange(Wrap(_journalProblem));
            }
            else if (_latest is { } usn)
            {
                if (usn.Usn == 0) lines.AddRange(Wrap(_journal is null ? WindowsMsg.JournalOffOrUnchangedText : WindowsMsg.JournalUnchangedText));
                else
                {
                    // The item's own USN names its latest journal entry; the entry itself (time, reasons) is in the journal.
                    var entry = _history.LastOrDefault(r => r.Usn == usn.Usn);
                    fields.Add((WindowsMsg.FieldLatestUsnText, entry is null ? ReportValues.Count(usn.Usn)
                        : Fmt.Parts(ReportValues.Count(usn.Usn), RecordText.Time(entry.Time), UsnRecord.ReasonsText(entry.Reasons))));
                    if (entry is not null && UsnRecord.SourceText(entry.SourceInfo) is { } source) fields.Add((WindowsMsg.FieldMadeByText, source));
                    if (entry is null && _journal is { } current && usn.Usn < current.FirstUsn) lines.AddRange(Wrap(WindowsMsg.JournalLatestOverwrittenText));
                    else if (entry is null && _journal is null && !privileged) lines.AddRange(Wrap(WindowsMsg.JournalEntriesNeedAdministratorText));
                }
            }
            else lines.Add(WindowsMsg.JournalLatestNotReadText);
            if (_journal is { } j)
            {
                fields.Add((WindowsMsg.FieldJournalText, Fmt.Parts(WindowsMsg.ItemIdText($"0x{j.JournalId:X16}"), WindowsMsg.JournalUsnsText(j.FirstUsn, j.NextUsn))));
                fields.Add((WindowsMsg.FieldJournalSizeText, Fmt.Parts(
                    WindowsMsg.JournalSizesText(RecordText.Short(j.MaximumSize), RecordText.Short(j.AllocationDelta)),
                    j.RangeTracking ? WindowsMsg.JournalRangeTrackingText : null)));
                if (_history.Count > 0)
                {
                    children.Add(new InspectionSection(WindowsMsg.SectionItemHistoryText, [])
                    {
                        Table = new InspectionTable([WindowsMsg.ColumnTimeText, ReportValues.Code("USN"), WindowsMsg.ColumnWhatHappenedText, WindowsMsg.ColumnNameText],
                            [.. _history.TakeLast(HistoryShown).Select(r => new[]
                                { RecordText.Time(r.Time), ReportValues.Count(r.Usn), UsnRecord.ReasonsText(r.Reasons), ReportValues.Outside(r.Name) })])
                        {
                            More = _history.Count > HistoryShown ? WindowsMsg.EarlierEntriesNotListedText(_history.Count - HistoryShown) : null,
                        },
                    });
                }
                else lines.AddRange(Wrap(WindowsMsg.JournalHoldsNothingText));
                if (_sameName.Count > 0)
                {
                    children.Add(new InspectionSection(WindowsMsg.SectionOtherItemsOfNameText, [])
                    {
                        Lines = Wrap(WindowsMsg.OtherItemsOfNameNoteText),
                        Table = new InspectionTable([WindowsMsg.ColumnTimeText, _ntfs ? WindowsMsg.ColumnRecordAndSequenceText : WindowsMsg.FieldFileIdText, WindowsMsg.ColumnWhatHappenedText],
                            [.. _sameName.TakeLast(HistoryShown).Select(r => new[]
                            {
                                RecordText.Time(r.Time),
                                _ntfs ? WindowsMsg.RecordSlashSequenceText(UsnRecord.RecordOf(r.FileId), UsnRecord.SequenceOf(r.FileId)) : ReportValues.Code($"0x{r.FileId:X}"),
                                UsnRecord.ReasonsText(r.Reasons),
                            })]),
                    });
                }
            }
            else if (_journalProblem is not null && _journal is not null) lines.AddRange(Wrap(_journalProblem));
            return new InspectionSection(WindowsMsg.SectionChangeJournalText("$UsnJrnl"), fields) { Lines = lines, Children = children };
        }

        private InspectionSection? ObjectIdSection()
        {
            var output = new byte[64];
            if (Ioctl(_item, FsctlGetObjectId, [], output, out int got) != 0 || got < 16) return null;
            var ids = output.AsSpan();
            var fields = new List<InspectionField>();
            void Add(LocalizedText name, ReadOnlySpan<byte> bytes)
            {
                var guid = new Guid(bytes);
                if (guid != Guid.Empty) fields.Add((name, Fmt.Parts(ReportValues.Code(guid.ToString("B")), RecordText.GuidOrigin(guid))));
            }
            Add(WindowsMsg.FieldObjectIdText, ids[..16]);
            if (got >= 64)
            {
                Add(WindowsMsg.FieldBirthVolumeText, ids.Slice(16, 16));
                Add(WindowsMsg.FieldBirthObjectText, ids.Slice(32, 16));
                Add(WindowsMsg.FieldDomainText, ids.Slice(48, 16));
            }
            return new InspectionSection(WindowsMsg.SectionObjectIdText("$OBJECT_ID"), fields) { Lines = Wrap(WindowsMsg.ObjectIdNoteText) };
        }

        private InspectionSection? ReparseSection()
        {
            if ((_attributes & 0x400) == 0) return null;
            var output = new byte[16 * 1024];
            if (Ioctl(_item, FsctlGetReparsePoint, [], output, out int got) != 0)
                return new InspectionSection(WindowsMsg.SectionReparsePointText, [(WindowsMsg.FieldTagText, RecordText.ReparseTag(_reparseTag))])
                    { Lines = [WindowsMsg.ReparseDataNotReadText(LastError())] };
            var payload = got is >= 0 and <= 16 * 1024
                ? ReparsePayloadReader.Parse(output.AsSpan(0, got))
                : new ReparsePayload(_reparseTag, null, ReparsePayloadState.Malformed, []);
            if (payload.State == ReparsePayloadState.Malformed)
                return new InspectionSection(WindowsMsg.SectionReparsePointText, [(WindowsMsg.FieldTagText, RecordText.ReparseTag(payload.Tag))])
                    { Lines = [WindowsMsg.ReparseDataMalformedText] };
            var fields = new List<InspectionField> { (WindowsMsg.FieldTagText, RecordText.ReparseTag(payload.Tag)) };
            if (payload.Vendor is { } vendor) fields.Add((WindowsMsg.FieldVendorText, ReportValues.Code(vendor.ToString("B"))));
            if (RecordText.ReparseTarget(payload) is { } target) fields.Add((WindowsMsg.FieldReparseSaysText, target));
            fields.Add((WindowsMsg.FieldDataText, ReportValues.Bytes((ulong)payload.RawData.Length)));
            return new InspectionSection(WindowsMsg.SectionReparsePointText, fields) { Lines = RecordText.HexLines(payload.RawData.AsSpan(), 128) };
        }
        private InspectionSection LayoutSection()
        {
            var fields = new List<InspectionField>();
            if (!_isFolder) fields.Add((WindowsMsg.FieldSizeText, RecordText.Bytes(_size)));
            fields.Add((WindowsMsg.FieldAllocatedText, RecordText.Bytes(_allocated)));
            Span<byte> compression = stackalloc byte[16];
            if (!_isFolder && Info(_item, 8 /* FileCompressionInfo */, compression))
            {
                long onDisk = BinaryPrimitives.ReadInt64LittleEndian(compression);
                ushort format = BinaryPrimitives.ReadUInt16LittleEndian(compression[8..]);
                if (format != 0)
                {
                    fields.Add((WindowsMsg.FieldCompressionText, WindowsMsg.CompressionInUnitsText(format switch
                    {
                        2 => WindowsMsg.CompressionOfNtfsText("LZNT1"),
                        3 => ReportValues.Code("XPRESS"),
                        4 => ReportValues.Code("XPRESS Huffman"),
                        5 => ReportValues.Code("LZNT1 standard"),
                        _ => WindowsMsg.CompressionFormatText(format),
                    }, RecordText.Bytes(1L << compression[10]))));
                    fields.Add((WindowsMsg.FieldOnDiskText, RecordText.Bytes(onDisk)));
                }
            }
            if (_clusterSize > 0) fields.Add((WindowsMsg.FieldClusterSizeText, RecordText.Bytes(_clusterSize)));
            if ((_attributes & 0x200) != 0 && !_isFolder)
                fields.Add((WindowsMsg.FieldSparseText, CloudOrOffline ? WindowsMsg.SparseNotQueriedText : SparseRanges()));
            var data = _record?.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.Data && a.Name.Length == 0 && a.StartVcn == 0);
            if (data is { Resident: true }) fields.Add((WindowsMsg.FieldResidentText, WindowsMsg.ResidentValueText(data.Size)));
            var lines = new List<LocalizedText>();
            InspectionTable? table = null;
            if (!_remote)
            {
                var extentObservation = Extents();
                var extents = extentObservation.Value!;
                if (extents.Count > 0)
                {
                    if (extentObservation.State == FactState.Known)
                        fields.Add((_isFolder ? WindowsMsg.FieldIndexClustersText : WindowsMsg.FieldFragmentsText,
                            WindowsMsg.FragmentsAndExtentsText(CountFragments(extents), extents.Count)));
                    else fields.Add((WindowsMsg.FieldExtentInventoryText, WindowsMsg.ExtentInventoryPrefixText(extentObservation.State.DisplayName(), extents.Count)));
                    table = new InspectionTable([ReportValues.Code("VCN"), ReportValues.Code("LCN"), WindowsMsg.ColumnClustersText, WindowsMsg.ColumnWhereText],
                        [.. extents.Take(ExtentsShown).Select(e => new[]
                        {
                            ReportValues.Count(e.Vcn), e.IsSparse ? NotThere : ReportValues.Count(e.Lcn), ReportValues.Count(e.Length),
                            e.IsSparse ? _record is null && (_attributes & 0x800) != 0 ? WindowsMsg.CompressedAwayText : WindowsMsg.SparseNothingStoredText
                                : _clusterSize > 0 ? WindowsMsg.AtByteText(e.Lcn * _clusterSize) : LocalizedText.Empty,
                        })])
                    {
                        More = extents.Count > ExtentsShown ? WindowsMsg.MoreExtentsNotListedText(extents.Count - ExtentsShown) : null,
                    };
                }
                else if (extentObservation.State == FactState.Known)
                    fields.Add((WindowsMsg.ColumnClustersText, _size == 0 ? WindowsMsg.ClustersNoneForEmptyStreamText : WindowsMsg.ClustersNoneReturnedText));
                if (extentObservation.Reason is { } extentProblem) lines.Add(WindowsMsg.ClusterInventoryIncompleteText(extentProblem));
            }
            if (_isFolder && table is not null) lines.AddRange(Wrap(WindowsMsg.FolderClustersNoteText));
            return new InspectionSection(WindowsMsg.SectionLayoutText, fields) { Table = table, Lines = lines };
        }

        /// <summary>What a cell holds where there is no value.</summary>
        private static LocalizedText NotThere => ReportValues.Code("—");
        /// <summary>The item's raw directory entry on a FAT or exFAT volume, read from the volume (as administrator).</summary>
        private InspectionSection FatSection(string root)
        {
            string relative = path.Length > root.Length ? path[root.Length..] : "";
            if (relative.Length == 0)
                return new InspectionSection(WindowsMsg.SectionDirectoryEntryText, []) { Lines = [WindowsMsg.RootHasNoDirectoryEntryText] };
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
                return FatEntries.Describe(Read, relative, out LocalizedText? problem) ??
                    new InspectionSection(WindowsMsg.SectionDirectoryEntryText, []) { Lines = Wrap(problem ?? WindowsMsg.DirectoryEntryNotFoundText) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new InspectionSection(WindowsMsg.SectionDirectoryEntryText, []) { Lines = Wrap(WindowsMsg.VolumeNotReadText(ErrorText.ForPeople(ex))) };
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

        private LocalizedText SparseRanges()
        {
            Span<byte> initial = stackalloc byte[24];
            if (!TryRangeFacts(_item, initial, _size, ct)) return WindowsMsg.SparseChangedBeforeQueryText;
            if (WindowsStorageTransforms.SyncRootProblem(_item, ct) is { } cloud) return WindowsMsg.SparseQueryOmittedText(cloud.Text);
            using var handle = ReOpenForRanges(_item, FileReadData | FileReadAttributes | Synchronize, ShareAll, OpenReparsePoint);
            if (handle.IsInvalid) return WindowsMsg.SparseRangesNotReadText(LastError());
            Span<byte> before = stackalloc byte[24], after = stackalloc byte[24];
            if (!TryRangeFacts(handle, before, _size, ct) || !initial.SequenceEqual(before)) return WindowsMsg.SparseChangedBeforeQueryText;
            var observation = ReadAllocatedRangePages(_size, (offset, length, output) =>
            {
                Span<byte> input = stackalloc byte[16];
                BinaryPrimitives.WriteInt64LittleEndian(input, offset);
                BinaryPrimitives.WriteInt64LittleEndian(input[8..], length);
                int error = Ioctl(handle, FsctlQueryAllocatedRanges, input, output, out int returned);
                return (error, returned);
            }, ct);
            if (!TryRangeFacts(handle, after, _size, ct) || !before.SequenceEqual(after)) return WindowsMsg.SparseChangedDuringQueryText;
            if (observation.State != FactState.Known)
                return WindowsMsg.SparseInventoryStateText(observation.State, observation.Reason ?? WindowsMsg.SparseNoInventoryText);
            var ranges = observation.Value!;
            var stored = WindowsMsg.SparseStoredRangesText(ranges.Sum(r => r.Length), _size, ranges.Count);
            if (ranges.Count == 0) return stored;
            var shown = ranges.Take(8).Select(r => Fmt.Range(ReportValues.Count(r.Offset), ReportValues.Count(r.Offset + r.Length)));
            return Fmt.LabelValue(stored, Fmt.List(ranges.Count > 8 ? shown.Append(ReportValues.Code("…")) : shown, ListKind.Plain));
        }

        private InspectionSection? SecuritySection()
        {
            const uint Owner = 1, Group = 2, Dacl = 4, Label = 0x10;
            int error = GetSecurityInfo(_item, 1 /* SE_FILE_OBJECT */, Owner | Group | Dacl | Label, out nint owner, out nint group, out _, out _, out nint descriptor);
            if (error != 0) return new InspectionSection(WindowsMsg.SectionSecurityText, []) { Lines = [WindowsMsg.SecurityNotReadText(SystemText(error))] };
            try
            {
                var fields = new List<InspectionField>();
                if (owner != 0) fields.Add((WindowsMsg.FieldOwnerText, Account(owner)));
                if (group != 0) fields.Add((WindowsMsg.FieldGroupText, Account(group)));
                if (_record?.Standard is { HasExtendedFields: true } si) fields.Add((WindowsMsg.FieldSecurityIdText, WindowsMsg.SecurityIdValueText(si.SecurityId)));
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
                        if (access.Dacl is not null) fields.Add((WindowsMsg.FieldPermissionsText, access.Dacl));
                        foreach (var finding in access.Findings.Where(f => f.Strong)) _warnings.Add(Fmt.LabelValue(WindowsMsg.FieldPermissionsText, finding.Text));
                        if (access.Entries.Count > 0)
                        {
                            // Who last: an account's name or an unknown SID can be long, and the other columns stay in view.
                            LocalizedText[] columns = _isFolder
                                ? [WindowsMsg.ColumnTypeText, WindowsMsg.ColumnRightsText, WindowsMsg.ColumnAppliesToText, WindowsMsg.ColumnInheritedText, WindowsMsg.ColumnWhoText]
                                : [WindowsMsg.ColumnTypeText, WindowsMsg.ColumnRightsText, WindowsMsg.ColumnInheritedText, WindowsMsg.ColumnWhoText];
                            var rows = access.Entries.Select(e =>
                            {
                                var inherited = e.Inherited ? WindowsMsg.ValueYesText : LocalizedText.Empty;
                                return _isFolder ? new[] { e.Type, e.Rights, e.AppliesTo, inherited, e.Who } : [e.Type, e.Rights, inherited, e.Who];
                            });
                            var lines = new List<LocalizedText>();
                            foreach (var finding in access.Findings) lines.AddRange(Wrap(finding.Text, finding.Strong ? "⚠ " : "• "));
                            children.Add(new InspectionSection(WindowsMsg.SectionAccessText, []) { Table = new InspectionTable(columns, [.. rows]), Lines = lines });
                        }
                        children.Add(new InspectionSection(ReportValues.Code("SDDL"), []) { Lines = AccessText.SddlLines(sddl) });
                    }
                    finally { LocalFree(text); }
                }
                return new InspectionSection(WindowsMsg.SectionSecurityText, fields) { Children = children };
            }
            finally { LocalFree(descriptor); }
        }

        private static LocalizedText Account(nint sid) => Account(new SecurityIdentifier(sid).Value);

        /// <summary>An account's name and SID; the SID alone, with words that say so, where this computer knows no account by it.</summary>
        private static LocalizedText Account(string sid) => AccountName(sid) is { } name
            ? WindowsMsg.AccountAndSidText(name, sid) : WindowsMsg.AccountUnknownHereText(sid);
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
            var fields = new List<InspectionField>
            {
                (WindowsMsg.FieldEntriesText, WindowsMsg.IndexNamesInUseText(live.Count)),
                (WindowsMsg.FieldBlocksText, index.Blocks > 0 ? WindowsMsg.IndexBlocksText(index.Blocks, RecordText.Bytes(index.BlockSize), index.BlocksInUse) : WindowsMsg.IndexInRecordText),
            };
            var children = new List<InspectionSection>();
            if (left.Count > 0)
            {
                children.Add(new InspectionSection(WindowsMsg.SectionLeftBehindCountText(left.Count), [])
                {
                    Lines = Wrap(WindowsMsg.LeftBehindNoteText),
                    Table = new InspectionTable([WindowsMsg.ColumnNameText, WindowsMsg.FieldRecordText, WindowsMsg.ColumnCreatedUtcText, WindowsMsg.ColumnModifiedUtcText, WindowsMsg.FieldSizeText, WindowsMsg.ColumnWhereItIsText],
                        [.. left.Take(300).Select(n => new[]
                        {
                            ReportValues.Outside(n.Name.Name), n.Record > 0 ? WindowsMsg.RecordSlashSequenceText(n.Record, n.Sequence) : WindowsMsg.RecordUnknownText,
                            RecordText.TimeSeconds(n.Name.Created), RecordText.TimeSeconds(n.Name.Modified), ReportValues.Count(n.Name.Size), WhereNow(n),
                        })])
                    {
                        More = left.Count > 300 ? WindowsMsg.MoreNotListedText(left.Count - 300) : null,
                    },
                });
            }
            else children.Add(new InspectionSection(WindowsMsg.SectionLeftBehindText, []) { Lines = [WindowsMsg.LeftBehindNothingText] });
            return new InspectionSection(WindowsMsg.SectionFolderIndexText("$I30"), fields) { Children = children };

            // Where its item is now, when its reference survived: renamed or moved away, or gone.
            LocalizedText WhereNow(IndexName n)
            {
                if (n.Record <= 0 || PathOfId((UInt128)((ulong)n.Sequence << 48 | (ulong)n.Record)) is not { } at) return WindowsMsg.ItemGoneText;
                return string.Equals(Path.GetDirectoryName(at.TrimEnd('\\')), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                    ? WindowsMsg.RenamedToText(Path.GetFileName(at.TrimEnd('\\'))) : WindowsMsg.MovedToText(PathValue.Local(at));
            }
        }

        private InspectionSection RecordSection(NtfsRecord record)
        {
            var state = new List<LocalizedText> { record.InUse ? WindowsMsg.RecordInUseText : WindowsMsg.RecordFreeText };
            if (record.IsDirectory) state.Add(WindowsMsg.RecordOfFolderText);
            if (record.InExtend) state.Add(WindowsMsg.RecordInExtendText);
            if (record.HasViewIndex) state.Add(WindowsMsg.RecordHasViewIndexText);
            var fields = new List<InspectionField>
            {
                (WindowsMsg.FieldRecordText, WindowsMsg.RecordAndSequenceText(record.Number, record.Sequence)),
                (WindowsMsg.FieldStateText, Fmt.List(state, ListKind.Plain)),
                (WindowsMsg.FieldLinksText, ReportValues.Plain(record.LinkCount)),
                (WindowsMsg.FieldLogLsnText("$LogFile"), WindowsMsg.LogLsnValueText(ReportValues.Within(record.Lsn), $"0x{record.Lsn:X}")),
                (WindowsMsg.FieldSpaceText, WindowsMsg.SpaceUsedText(record.UsedSize, record.AllocatedSize)),
                (WindowsMsg.FieldNextAttributeIdText, ReportValues.Plain(record.NextAttributeId)),
            };
            if (record.Standard is { HasExtendedFields: true } si)
            {
                fields.Add((WindowsMsg.FieldUsnInStandardInformationText, ReportValues.Count(si.Usn)));
                if (si.OwnerId != 0) fields.Add((WindowsMsg.FieldQuotaOwnerIdText, ReportValues.Plain(si.OwnerId)));
                if (si.QuotaCharged != 0) fields.Add((WindowsMsg.FieldQuotaChargedText, RecordText.Bytes(si.QuotaCharged)));
            }
            if (record.Standard is { } s && (s.MaxVersions != 0 || s.Version != 0 || s.ClassId != 0))
                fields.Add((WindowsMsg.FieldUndocumentedText, WindowsMsg.UndocumentedValueText($"0x{s.MaxVersions:X8} 0x{s.Version:X8} 0x{s.ClassId:X8}")));
            if (record.EaInformation is { } ea) fields.Add((WindowsMsg.FieldEasText, WindowsMsg.EasValueText(ea.PackedSize, ea.UnpackedSize, ea.NeedEa)));
            var children = new List<InspectionSection>();
            if (record.AttributeList.Count > 0)
                children.Add(new InspectionSection(WindowsMsg.SectionAttributeListText, [])
                {
                    Table = new InspectionTable([WindowsMsg.ColumnTypeText, WindowsMsg.ColumnNameText, WindowsMsg.ColumnFromVcnText, WindowsMsg.ColumnInRecordText, WindowsMsg.ColumnIdText],
                        [.. record.AttributeList.Select(e => new[]
                        {
                            ReportValues.Code(NtfsAttributeTypes.Name(e.Type)), ReportValues.Outside(e.Name), ReportValues.Count(e.StartVcn),
                            WindowsMsg.RecordSlashSequenceText(e.Record, e.RecordSequence), ReportValues.Plain(e.Id),
                        })]),
                });
            if (RunsSection(record) is { } runs) children.Add(runs);
            if (record.Attributes.FirstOrDefault(a => a.Type == NtfsAttributeTypes.Data && a.Name.Length == 0 && a.Resident) is { Value.Length: > 0 } resident)
                children.Add(new InspectionSection(WindowsMsg.SectionResidentContentText(resident.Size), []) { Lines = RecordText.HexLines(resident.Value, 256) });
            int nonzero = record.Slack.Count(b => b != 0);
            if (nonzero > 0)
                children.Add(new InspectionSection(WindowsMsg.SectionRecordSlackText(record.Slack.Length, nonzero), [])
                {
                    Lines = [.. Wrap(WindowsMsg.RecordSlackNoteText), .. RecordText.HexLines(record.Slack, 256)],
                });
            return new InspectionSection(WindowsMsg.FieldMftRecordText, fields)
            {
                Table = new InspectionTable([WindowsMsg.ColumnIdText, WindowsMsg.ColumnTypeText, WindowsMsg.ColumnNameText, WindowsMsg.ColumnFormText, WindowsMsg.FieldSizeText,
                        WindowsMsg.FieldAllocatedText, WindowsMsg.FieldFlagsText, WindowsMsg.ColumnInRecordText],
                    [.. record.Attributes.Select(a => new[]
                    {
                        ReportValues.Plain(a.Id), ReportValues.Code(a.TypeName), ReportValues.Outside(a.Name),
                        a.Resident ? WindowsMsg.FormResidentText : WindowsMsg.FormRunsText(a.Runs.Count, a.StartVcn),
                        ReportValues.Count(a.Size), ReportValues.Count(a.Allocated), AttributeFlags(a),
                        a.InRecord == record.Number ? LocalizedText.Empty : ReportValues.Count(a.InRecord),
                    })]),
                Children = children,
            };
        }

        private static LocalizedText AttributeFlags(NtfsAttribute a)
        {
            var flags = new List<LocalizedText>();
            if (a.IsCompressed) flags.Add(WindowsMsg.AttributeCompressedText);
            if (a.IsEncrypted) flags.Add(WindowsMsg.AttributeEncryptedText);
            if (a.IsSparse) flags.Add(WindowsMsg.AttributeSparseText);
            if (a.Indexed) flags.Add(WindowsMsg.AttributeIndexedText);
            return Fmt.List(flags, ListKind.Plain);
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

        private LocalizedText? ShortName()
        {
            if (Path.GetPathRoot(path) is { } root && string.Equals(root.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
            var data = new byte[592];
            nint find;
            fixed (byte* d = data) find = FindFirstFile(WindowsFileOperations.Long(path.TrimEnd('\\')), d);
            if (find == -1) return null;
            FindClose(find);
            string alias = MemoryMarshal.Cast<byte, char>(data.AsSpan(564, 28)).ToString().Split('\0')[0];
            return alias.Length > 0 ? ReportValues.Outside(alias) : WindowsMsg.ShortNameNoneText;
        }

        private List<LocalizedText> Links(string root)
        {
            // Each name comes relative to the volume's root ("\Folder\file.txt").
            var links = new List<LocalizedText>();
            char* buffer = stackalloc char[1024];
            uint length = 1024;
            nint find = FindFirstFileName(WindowsFileOperations.Long(path), 0, &length, buffer);
            if (find == -1) return [WindowsMsg.HardLinkNamesNotListedText(LastError())];
            try
            {
                do
                {
                    links.Add(ReportValues.LocalPath(root.TrimEnd('\\') + new string(buffer)));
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
            var name = protocol switch
            {
                0x0002_0000 => ReportValues.Code("SMB"),
                0x0042_0000 => ReportValues.Code("NFS"),
                0x002E_0000 => ReportValues.Code("WebDAV"),
                0x0036_0000 => WindowsMsg.RemoteDesktopRedirectionText,
                0x0048_0000 => ReportValues.Code("Plan 9 (WSL)"),
                0x0026_0000 => WindowsMsg.OfflineFilesText,
                _ => WindowsMsg.NetworkProviderText($"0x{protocol:X8}"),
            };
            var fields = new List<InspectionField>
                { (WindowsMsg.FieldProtocolText, WindowsMsg.ProtocolAndVersionText(name, revision > 0 ? $"{major}.{minor}.{revision}" : $"{major}.{minor}")) };
            Add(WindowsMsg.FieldConnectionText, Words<RemoteConnection>(flags, WindowsMsg.RemoteConnectionNameText));
            if (protocol == 0x0002_0000 && major >= 2)
            {
                Add(WindowsMsg.FieldServerCanText, Words<SmbServerCapability>(BinaryPrimitives.ReadUInt32LittleEndian(info[52..]), WindowsMsg.SmbServerCapabilityNameText));
                Add(WindowsMsg.FieldShareIsText, Words<SmbShareCapability>(BinaryPrimitives.ReadUInt32LittleEndian(info[56..]), WindowsMsg.SmbShareCapabilityNameText));
            }
            return new InspectionSection(WindowsMsg.SectionNetworkFileText, fields);

            void Add(LocalizedText label, LocalizedText words)
            {
                if (!words.IsEmpty) fields.Add((label, words));
            }
        }

        /// <summary>The flags of <typeparamref name="T"/> that a number holds, as a list; empty where it holds none of them.</summary>
        private static LocalizedText Words<T>(uint value, Func<T, LocalizedText> name) where T : struct, Enum =>
            Fmt.List(Enum.GetValues<T>().Where(flag => (value & Convert.ToUInt32(flag, CultureInfo.InvariantCulture)) != 0).Select(name), ListKind.Plain);

        private static List<LocalizedText> Wrap(LocalizedText text, string first = "") => RecordText.Wrap(text, first: first);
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
        var shown = PathValue.Local(path);
        if (error is 2 or 3)
        {
            var gone = WindowsMsg.ItemDoesNotExistText(shown);
            throw Fault.Attach(new FileNotFoundException(gone.ToString(), path), gone);
        }
        if (error == 5) throw Fault.New<UnauthorizedAccessException>(WindowsMsg.ItemAccessDeniedText(shown));
        var failure = Fault.New<IOException>(WindowsMsg.ItemNotOpenedText(shown, SystemText(error)));
        failure.HResult = error;
        throw failure;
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
        if (!GetVolumeInformationByHandle(handle, label, 261, out uint serial, out _, out _, fileSystem, 261)) return ("", 0, "");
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

    /// <summary>What Windows says of an error number.</summary>
    private static LocalizedText SystemText(int error) => ErrorText.ForPeople(new Win32Exception(error));

    private static LocalizedText LastError() => SystemText(Marshal.GetLastPInvokeError());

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
