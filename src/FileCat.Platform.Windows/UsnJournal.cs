using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Native;
using FileCat.Platform.Windows.Recovery;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>
/// A volume's USN change journal, read through a volume handle opened only to read (administrator rights): what the
/// journal holds (FSCTL_QUERY_USN_JOURNAL) and its entries in order (FSCTL_READ_USN_JOURNAL, versions 2 and 3).
/// Reading changes nothing, and entries overwritten while it reads are skipped from the new oldest one.
/// </summary>
internal static unsafe partial class UsnJournalReader
{
    private const uint GenericRead = 0x8000_0000, FileReadAttributes = 0x80, Synchronize = 0x0010_0000;
    private const uint FsctlQueryUsnJournal = 0x0009_00F4, FsctlReadUsnJournal = 0x0009_00BB;
    public const int ErrorJournalNotActive = 1179, ErrorJournalEntryDeleted = 1181;

    /// <summary>The volume that holds <paramref name="root"/> ("C:\", "C:\Mount\Data\"), opened to read.</summary>
    /// <param name="unbuffered">
    /// Reads bypass the cache (FILE_FLAG_NO_BUFFERING): what is on the disk, not a page of the volume cached before
    /// NTFS wrote it anew through the file it belongs to ($LogFile, $MFT). Reads must then be sector-aligned in memory,
    /// offset, and length.
    /// </param>
    public static SafeFileHandle OpenVolume(string root, bool unbuffered = false, string? expectedDevice = null)
    {
        var mountedDevice = DeviceTopology.VolumeDevice(root);
        if (expectedDevice is not null && !string.Equals(mountedDevice, expectedDevice, StringComparison.OrdinalIgnoreCase))
            throw Fault.New<IOException>(WindowsMsg.VolumeAtFolderChangedText(PathValue.Local(root)));
        string device = mountedDevice ?? @"\\.\" + root.TrimEnd('\\');
        var handle = CreateFile(device, GenericRead, 3, 0, 3, unbuffered ? 0x2000_0000u : 0, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (error == 5) throw Fault.New<UnauthorizedAccessException>(WindowsMsg.VolumeNeedsAdministratorText(PathValue.Local(root)));
        throw Fault.New<IOException>(WindowsMsg.VolumeNotReadDirectlyText(PathValue.Local(root), ErrorText.ForPeople(new Win32Exception(error))));
    }

    /// <summary>What the journal holds, or null with the error (1179: the journal is off).</summary>
    public static UsnJournalInfo? Query(SafeFileHandle volume, out int error)
    {
        var info = new byte[80];
        error = Ioctl(volume, FsctlQueryUsnJournal, [], info, out int got);
        return error == 0 ? UsnJournalInfo.Parse(info.AsSpan(0, got)) : null;
    }

    /// <summary>A device control call on the volume (tests stand in for the file system with one).</summary>
    internal delegate int DeviceControl(uint code, ReadOnlySpan<byte> input, Span<byte> output, out int returned);

    /// <summary>
    /// The entries from <paramref name="start"/> to the journal's end as it was when asked, in batches as the file system
    /// hands them out (about a megabyte each). Entries overwritten while it reads (a busy volume wraps its journal faster
    /// than it is read) are skipped: reading goes on from the new oldest entry, as often as that happens, and
    /// <paramref name="overwritten"/> hears from where.
    /// </summary>
    public static void Read(SafeFileHandle volume, UsnJournalInfo journal, long start, CancellationToken ct, Action<List<UsnRecord>> batch,
        Action<long>? overwritten = null) =>
        Read((uint code, ReadOnlySpan<byte> input, Span<byte> output, out int returned) => Ioctl(volume, code, input, output, out returned),
            journal, start, ct, batch, overwritten);

    internal static void Read(DeviceControl device, UsnJournalInfo journal, long start, CancellationToken ct, Action<List<UsnRecord>> batch,
        Action<long>? overwritten)
    {
        var input = new byte[48];
        var output = new byte[1 << 20];
        var info = new byte[80];
        while (start < journal.NextUsn)
        {
            ct.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt64LittleEndian(input, start);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), 0xFFFF_FFFF); // every reason
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32), journal.JournalId);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(40), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(42), 3);
            int error = device(FsctlReadUsnJournal, input, output, out int got);
            if (error == ErrorJournalEntryDeleted)
            {
                // The oldest entries were overwritten while this read: go on from the new oldest. It is always past the
                // entry asked for, so a journal that keeps wrapping only moves the start on, towards the end read to; going
                // on once only, a busy CI runner's journal wrapped a second time and the whole read failed (run 36941532909).
                if (device(FsctlQueryUsnJournal, [], info, out int length) != 0 || UsnJournalInfo.Parse(info.AsSpan(0, length)) is not { } again ||
                    again.FirstUsn <= start) break;
                start = again.FirstUsn;
                overwritten?.Invoke(start);
                continue;
            }
            // l10n: technical (the system's own message)
            if (error != 0) throw new IOException(new Win32Exception(error).Message) { HResult = error };
            if (got <= 8) break;
            long next = BinaryPrimitives.ReadInt64LittleEndian(output);
            var records = UsnRecord.ParseAll(output.AsSpan(0, got), 8);
            if (records.Count > 0) batch(records);
            if (next <= start) break;
            start = next;
        }
    }

    /// <summary>
    /// Paths of folders by their file ID, opened through a handle on the volume (so a folder that was renamed or moved is
    /// found where it is now); folders that are gone are named from the journal's own entries when it saw them.
    /// </summary>
    public sealed class Folders(SafeFileHandle hint, string root, bool refs) : IDisposable
    {
        /// <summary>A handle on the volume to open items by ID from.</summary>
        public SafeFileHandle Hint => hint;

        /// <summary>The volume's root.</summary>
        public string Root => root;

        private readonly Dictionary<UInt128, JournalFolder> _folders = [];
        private readonly Dictionary<UInt128, (string Name, UInt128 Parent)> _seen = [];

        /// <summary>Remembers a folder's name and parent from an entry about it.</summary>
        public void Learn(UsnRecord record)
        {
            if ((record.Attributes & 0x10) != 0 && (record.Reasons & 0x1000 /* old name */) == 0) _seen[record.FileId] = (record.Name, record.ParentId);
        }

        /// <summary>The folder's path now, or for a folder that is gone, its name as the journal saw it (each answered once).</summary>
        public JournalFolder Of(UInt128 id)
        {
            if (_folders.TryGetValue(id, out var known)) return known;
            return _folders[id] = PathOf(hint, id, refs) is { } path ? new JournalFolder(path, ReportValues.LocalPath(path)) : Gone(id);
        }

        private JournalFolder Gone(UInt128 id)
        {
            // Its name as the journal last saw it, under the nearest folder that still exists (a few levels at most).
            var names = new List<string>();
            var current = id;
            for (int depth = 0; depth < 32 && _seen.TryGetValue(current, out var entry); depth++)
            {
                names.Add(entry.Name);
                string? parentPath = _folders.TryGetValue(entry.Parent, out var cached) ? cached.Path : PathOf(hint, entry.Parent, refs);
                if (parentPath is not null)
                    return new(null, WindowsMsg.FolderGoneAtText(PathValue.Local(string.Join('\\', [parentPath.TrimEnd('\\'), .. Enumerable.Reverse(names)]))));
                current = entry.Parent;
            }
            return new(null, refs ? WindowsMsg.FolderGoneIdText($"0x{id:X}") : WindowsMsg.FolderGoneRecordText(UsnRecord.RecordOf(id)));
        }
        public void Dispose() => hint.Dispose();

        public static Folders Open(string root, bool refs, string? device = null)
        {
            var handle = CreateFile(device is null ? root : device + "\\", FileReadAttributes | Synchronize, 7, 0, 3, 0x0200_0000 /* backup semantics */, 0);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw Fault.New<IOException>(WindowsMsg.ItemNotOpenedText(PathValue.Local(root), ErrorText.ForPeople(new Win32Exception(error))));
            }
            return new Folders(handle, root, refs);
        }
    }

    /// <summary>Where the item with this file ID is now (its full path), or null when it is gone or cannot be opened.</summary>
    public static string? PathOf(SafeFileHandle hint, UInt128 id, bool refs)
    {
        Span<byte> descriptor = stackalloc byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(descriptor, 24);
        bool extended = refs || id >> 64 != 0;
        BinaryPrimitives.WriteInt32LittleEndian(descriptor[4..], extended ? 2 : 0);
        if (extended) BinaryPrimitives.WriteUInt128LittleEndian(descriptor[8..], id);
        else BinaryPrimitives.WriteUInt64LittleEndian(descriptor[8..], (ulong)id);
        SafeFileHandle handle;
        fixed (byte* d = descriptor) handle = OpenFileById(hint, d, FileReadAttributes | Synchronize, 7, 0, 0x0200_0000 | 0x0020_0000);
        using (handle)
        {
            if (handle.IsInvalid) return null;
            var buffer = new char[1024];
            uint length;
            fixed (char* b = buffer) length = GetFinalPathNameByHandle(handle, b, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length) return null;
            string final = new(buffer, 0, (int)length);
            if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + final[8..];
            return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
        }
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

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle OpenFileById(SafeFileHandle volumeHint, byte* id, uint access, uint share, nint security, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, uint* returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle handle, char* path, uint size, uint flags);
}

/// <summary>A folder that the change journal names.</summary>
/// <param name="Path">Where it is now, or null when it is gone.</param>
/// <param name="Text">Its path; for one that is gone, where the journal last saw it, or its number.</param>
internal sealed record JournalFolder(string? Path, LocalizedText Text);

/// <summary>What an item was called before a change; for a move, with the folder that it came from.</summary>
internal sealed record JournalOrigin(string Name, JournalFolder? Folder = null)
{
    /// <summary>The old name ("old.txt"); for a move to another folder, the old path.</summary>
    public LocalizedText Text => Folder is null ? ReportValues.Outside(Name)
        : Folder.Path is { } path ? ReportValues.LocalPath(System.IO.Path.Join(path, Name)) : WindowsMsg.ItemInGoneFolderText(Folder.Text, Name);
}

/// <summary>
/// One change as a row: the journal's records for an item from one opening to its close (NTFS writes one per step and a
/// last one, at close, with all of them), shown as that last record: what happened (Kind), in which folder (Details).
/// A rename says the old name (a move the old place); a change whose item is still open says so. Enter goes to the
/// item, F3 shows the change with each of its records.
/// </summary>
public sealed class JournalEntryTag : IDisplayDetails, ILocatableEntry, IReportedEntry
{
    /// <summary>Records kept per change for its report: the first and the latest (a log kept open writes thousands).</summary>
    public const int MaxSteps = 64;
    private const uint Renames = 0x0000_1000 | 0x0000_2000;
    private readonly SafeFileHandle _hint;
    private readonly JournalFolder _folder;
    private readonly bool _refs;

    internal JournalEntryTag(IReadOnlyList<UsnRecord> steps, int stepCount, bool open, JournalFolder folder, JournalOrigin? renamedFrom, SafeFileHandle hint, bool refs)
    {
        Steps = steps;
        StepCount = stepCount;
        Open = open;
        Record = steps[^1];
        _folder = folder;
        RenamedFrom = renamedFrom;
        _hint = hint;
        _refs = refs;
    }

    /// <summary>The change's last record (at close, or the latest while the item is still open).</summary>
    public UsnRecord Record { get; }

    /// <summary>The change's records, oldest first (up to <see cref="MaxSteps"/> of <see cref="StepCount"/>).</summary>
    public IReadOnlyList<UsnRecord> Steps { get; }

    public int StepCount { get; }

    /// <summary>No close record yet: the item was still open when the journal was read.</summary>
    public bool Open { get; }

    /// <summary>For a rename, the old name; for a move to another folder, the old place.</summary>
    internal JournalOrigin? RenamedFrom { get; }

    /// <summary>Everything the change's records say happened.</summary>
    public uint Reasons => Steps.Aggregate(0u, (all, s) => all | s.Reasons);

    public string KindText
    {
        get
        {
            // Every row but a still-open one ends in a close: the list leaves "closed" to F3.
            uint shown = Reasons & ~Renames & ~UsnRecord.Close;
            var parts = new List<LocalizedText>();
            if ((Reasons & Renames) != 0)
                parts.Add(RenamedFrom is not { } old ? WindowsMsg.JournalRenamedText
                    : old.Folder is null ? WindowsMsg.JournalRenamedFromText(old.Name) : WindowsMsg.JournalMovedFromText(old.Text));
            if (shown != 0) parts.Add(UsnRecord.ReasonsShort(shown));
            if (parts.Count == 0) parts.Add(Open ? WindowsMsg.JournalOpenedText : WindowsMsg.JournalOpenedAndClosedText);
            var change = Fmt.List(parts, ListKind.Plain);
            return Open ? WindowsMsg.JournalStillOpen(change) : change;
        }
    }

    /// <summary>The folder the entry names, as its path is now (or as the journal last saw it, when it is gone).</summary>
    public string DetailsText => _folder.Text;

    public (string Folder, string Name)? Locate()
    {
        string? path;
        try { path = UsnJournalReader.PathOf(_hint, Record.FileId, _refs); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { return null; }
        if (path is null) return null;
        string trimmed = path.TrimEnd('\\');
        return System.IO.Path.GetDirectoryName(trimmed) is { } folder ? (folder, System.IO.Path.GetFileName(trimmed)) : null;
    }

    public string ReportTitle => Record.Name;

    public string Report()
    {
        var time = RecordText.Time(Record.Time);
        var fields = new List<InspectionField> { (WindowsMsg.ColumnNameText, ReportValues.Outside(Record.Name)) };
        if (RenamedFrom is { } old) fields.Add((old.Folder is null ? WindowsMsg.FieldRenamedFromText : WindowsMsg.FieldMovedFromText, old.Text));
        fields.Add((WindowsMsg.ColumnTimeText, Open ? WindowsMsg.JournalTimeStillOpenText(time) : time));
        fields.Add((WindowsMsg.ColumnWhatHappenedText, WindowsMsg.ReasonsAndNumberText(UsnRecord.ReasonsText(Reasons), $"0x{Reasons:X8}")));
        if (UsnRecord.SourceText(Record.SourceInfo) is { } source) fields.Add((WindowsMsg.FieldMadeByText, source));
        fields.Add((ReportValues.Code("USN"), ReportValues.Count(Record.Usn)));
        fields.Add((WindowsMsg.FieldAttributesText, RecordText.Attributes(Record.Attributes)));
        fields.Add((WindowsMsg.FieldFileText, Id(Record.FileId)));
        fields.Add((WindowsMsg.FieldFolderText, Fmt.Parts(Id(Record.ParentId), _folder.Text)));
        if (Record.SecurityId != 0) fields.Add((WindowsMsg.FieldSecurityIdText, ReportValues.Plain(Record.SecurityId)));
        fields.Add((WindowsMsg.FieldEntryVersionText, ReportValues.Plain(Record.Version)));
        var place = Locate() is { } at ? WindowsMsg.JournalItemNowText(PathValue.Local(System.IO.Path.Join(at.Folder, at.Name))) : WindowsMsg.JournalItemGoneText;
        // Each record of the change, as the journal wrote them; a mark stands where records between the first and the latest are left out.
        bool cut = Steps.Count < StepCount;
        var rows = Steps.Select(s => new[]
            { ReportValues.Count(s.Usn), RecordText.Time(s.Time), Fmt.Parts(UsnRecord.ReasonsShort(s.Reasons), ReportValues.Outside(s.Name)) }).ToList();
        if (cut) rows.Insert(1, [ReportValues.Code("…"), LocalizedText.Empty, LocalizedText.Empty]);
        return new InspectionReport(WindowsMsg.SectionJournalEntryText,
        [
            new(LocalizedText.Empty, fields) { Lines = [place] },
            new(cut ? WindowsMsg.SectionJournalRecordsShownText(StepCount, Steps.Count - 1) : WindowsMsg.SectionJournalRecordsText(StepCount), [])
                { Table = new([ReportValues.Code("USN"), WindowsMsg.ColumnTimeText, WindowsMsg.ColumnWhatHappenedAndNameText], rows) },
        ], []).ToReportText();
    }

    private LocalizedText Id(UInt128 id) => _refs || id >> 64 != 0
        ? WindowsMsg.ItemIdText($"0x{id:X}") : WindowsMsg.RecordAndItsSequenceText(UsnRecord.RecordOf(id), UsnRecord.SequenceOf(id));
}

/// <summary>
/// A volume's change journal as a place (D-56): its entries as rows, newest first, with the time to the second, what
/// happened, the item's name, and its folder; Enter goes to the item where it is now, F3 shows the whole entry. Reading
/// the journal needs administrator rights.
/// </summary>
public sealed class UsnJournalProvider : ResourceProvider
{
    // One folder cache and volume handle per volume, kept across refreshes (their rows use it to find items).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Root, string? Volume), UsnJournalReader.Folders> FoldersByMount = new();

    public override string Scheme => Schemes.Journal;

    /// <summary>The change journal of the volume whose root is <paramref name="root"/> ("C:\").</summary>
    public static Location Of(string root) => new(Schemes.Journal, root);

    /// <summary>The change journal of the volume that holds <paramref name="path"/> (its own, for a volume mounted in a folder).</summary>
    public static Location ForPath(string path) => Of(WindowsFileRecords.VolumeRoot(path));

    /// <summary>Why the volume that holds <paramref name="path"/> has no change journal to list, or null when it may have one.</summary>
    public static LocalizedText? WhyNot(string path) => Resolve(path).Problem;

    /// <summary>Resolve the mount and capture its volume identity before administrator approval.</summary>
    public static (Location? Journal, LocalizedText? Problem) Resolve(string path)
    {
        if (PathUtil.IsUncPath(path)) return (null, WindowsMsg.JournalOnServerText);
        try
        {
            string root = WindowsFileRecords.VolumeRoot(path);
            if (NativeMethods.GetDriveType(root) == NativeMethods.DRIVE_REMOTE) return (null, WindowsMsg.JournalOnServerText);
            if (DeviceTopology.VolumeDevice(root) is not { } device)
                return (null, WindowsMsg.VolumeNotIdentifiedText(PathValue.Local(root)));
            string format = FileSystemName(device + "\\");
            return format is "NTFS" or "ReFS" ? (new Location(Schemes.Journal, root, session: device), null)
                : (null, WindowsMsg.FileSystemKeepsNoJournalText(format));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return (null, ErrorText.ForPeople(ex)); }
    }

    private static unsafe string FileSystemName(string root)
    {
        char* name = stackalloc char[64];
        if (!NativeMethods.GetVolumeInformation(root, null, 0, out _, out _, out _, name, 64))
            // l10n: technical (the system's own message)
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        return new string(name);
    }

    public override string GetDisplayPath(Location location) => TextDirection.StripIsolates(WindowsMsg.ChangeJournalPlace(PathValue.Local(PathUtil.WithUpperDrive(location.Path))));

    public override string GetDisplayName(Location location) => TextDirection.StripIsolates(WindowsMsg.ChangeJournalName(PathValue.Local(PathUtil.WithUpperDrive(location.Path).TrimEnd('\\'))));

    public override Location? GetParent(Location location) => Location.FileSystem(location.Path);

    public override string GetDeviceKey(Location location) => PathUtil.GetDeviceKey(location.Path);

    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;

    public override LocalizedText ExplainUnavailable(Location location, LocationCapabilities capability) =>
        WindowsMsg.ChangeJournalReadOnlyText();

    public override Location? GetChildLocation(Location parent, in EntryData entry) => null;

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.Run(() =>
    {
        if (!WindowsTokenAuthority.IsHighIntegrity)
            throw Fault.New<UnauthorizedAccessException>(WindowsMsg.ChangeJournalNeedsAdministratorText);
        string root = location.Path;
        using var volume = UsnJournalReader.OpenVolume(root, expectedDevice: location.Session);
        var journal = UsnJournalReader.Query(volume, out int error);
        if (journal is null)
            throw Fault.New<IOException>(error == UsnJournalReader.ErrorJournalNotActive
                ? WindowsMsg.ChangeJournalOffOnText(PathValue.Local(root))
                : WindowsMsg.ChangeJournalOfVolumeNotReadText(PathValue.Local(root), ErrorText.ForPeople(new Win32Exception(error))));
        bool refs = FileSystemName(location.Session is { } device ? device + "\\" : root) == "ReFS";
        var folders = FoldersByMount.GetOrAdd((root.ToUpperInvariant(), location.Session),
            _ => UsnJournalReader.Folders.Open(root, refs, location.Session));
        // One row per change: an item's records gather until its close record.
        var open = new Dictionary<UInt128, Change>();
        EntryData Row(Change change, bool stillOpen)
        {
            var last = change.Recent.Last();
            var steps = change.Count > change.Recent.Count ? [change.First!, .. change.Recent] : change.Recent.ToList();
            JournalOrigin? renamedFrom = null;
            if (change.OldName is { } old && (old.ParentId != last.ParentId || !string.Equals(old.Name, last.Name, StringComparison.Ordinal)))
                renamedFrom = new(old.Name, old.ParentId != last.ParentId ? folders.Of(old.ParentId) : null);
            return new EntryData(last.Name, (last.Attributes & 0x10) != 0 ? EntryKind.Directory : EntryKind.File, -1, RecordText.ToUtc(last.Time)?.Ticks ?? 0)
            {
                Attributes = last.Attributes,
                Tag = new JournalEntryTag(steps, change.Count, stillOpen, folders.Of(last.ParentId), renamedFrom, folders.Hint, refs),
            };
        }
        bool overwritten = false;
        UsnJournalReader.Read(volume, journal, journal.FirstUsn, ct, records =>
        {
            var batch = new List<EntryData>(records.Count / 2 + 1);
            foreach (var r in records)
            {
                folders.Learn(r);
                if (!open.TryGetValue(r.FileId, out var change)) open[r.FileId] = change = new Change();
                change.Add(r);
                if ((r.Reasons & UsnRecord.Close) == 0) continue;
                open.Remove(r.FileId);
                batch.Add(Row(change, stillOpen: false));
            }
            sink.AddBatch(batch.ToArray());
        }, _ => overwritten = true);
        // Changes whose items are still open: as far as they went.
        sink.AddBatch(open.Values.Select(c => Row(c, stillOpen: true)).ToArray());
        if (overwritten)
            sink.ReportIssue(WindowsMsg.JournalOverwrittenMeanwhileText);
    }, ct);

    /// <summary>An item's records since its last close: the first, the latest ones, and the one naming it before a rename.</summary>
    private sealed class Change
    {
        public UsnRecord? First;
        public readonly Queue<UsnRecord> Recent = new();
        public int Count;
        public UsnRecord? OldName;

        public void Add(UsnRecord record)
        {
            Count++;
            First ??= record;
            if ((record.Reasons & 0x0000_1000) != 0) OldName ??= record;
            Recent.Enqueue(record);
            if (Recent.Count > JournalEntryTag.MaxSteps - 1) Recent.Dequeue();
        }
    }
}
