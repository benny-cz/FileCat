using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.State;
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
            throw new IOException($"The volume mounted at {root} changed. Open its change journal again from the current folder.");
        string device = mountedDevice ?? @"\\.\" + root.TrimEnd('\\');
        var handle = CreateFile(device, GenericRead, 3, 0, 3, unbuffered ? 0x2000_0000u : 0, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (error == 5) throw new UnauthorizedAccessException($"The volume {root} cannot be read directly: reading it needs administrator rights.");
        throw new IOException($"The volume {root} cannot be read directly: {new Win32Exception(error).Message}");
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

        private readonly Dictionary<UInt128, string?> _paths = [];
        private readonly Dictionary<UInt128, (string Name, UInt128 Parent)> _seen = [];

        /// <summary>Remembers a folder's name and parent from an entry about it.</summary>
        public void Learn(UsnRecord record)
        {
            if ((record.Attributes & 0x10) != 0 && (record.Reasons & 0x1000 /* old name */) == 0) _seen[record.FileId] = (record.Name, record.ParentId);
        }

        /// <summary>The folder's path now, or for a folder that is gone, its name as the journal saw it (each answered once).</summary>
        public string Path(UInt128 id)
        {
            if (_paths.TryGetValue(id, out var known) && known is not null) return known;
            return _paths[id] = PathOf(hint, id, refs) ?? Gone(id);
        }

        private string Gone(UInt128 id)
        {
            // Its name as the journal last saw it, under the nearest folder that still exists (a few levels at most).
            var names = new List<string>();
            var current = id;
            for (int depth = 0; depth < 32 && _seen.TryGetValue(current, out var entry); depth++)
            {
                names.Add(entry.Name);
                string? parentPath = _paths.TryGetValue(entry.Parent, out var cached) ? cached : PathOf(hint, entry.Parent, refs);
                if (parentPath is not null && !parentPath.EndsWith(" (gone)", StringComparison.Ordinal))
                    return string.Join('\\', [parentPath.TrimEnd('\\'), .. Enumerable.Reverse(names)]) + " (gone)";
                current = entry.Parent;
            }
            return refs ? $"folder 0x{id:X} (gone)" : $"folder record {UsnRecord.RecordOf(id):N0} (gone)";
        }

        public void Dispose() => hint.Dispose();

        public static Folders Open(string root, bool refs, string? device = null)
        {
            var handle = CreateFile(device is null ? root : device + "\\", FileReadAttributes | Synchronize, 7, 0, 3, 0x0200_0000 /* backup semantics */, 0);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw new IOException($"{root} cannot be opened: {new Win32Exception(error).Message}");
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
    private readonly bool _refs;

    internal JournalEntryTag(IReadOnlyList<UsnRecord> steps, int stepCount, bool open, string folder, string? renamedFrom, SafeFileHandle hint, bool refs)
    {
        Steps = steps;
        StepCount = stepCount;
        Open = open;
        Record = steps[^1];
        DetailsText = folder;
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

    /// <summary>For a rename, the old name ("old.txt"); for a move to another folder, the old path.</summary>
    public string? RenamedFrom { get; }

    /// <summary>Everything the change's records say happened.</summary>
    public uint Reasons => Steps.Aggregate(0u, (all, s) => all | s.Reasons);

    private bool Moved => RenamedFrom?.Contains('\\') == true;

    public string KindText
    {
        get
        {
            // Every row but a still-open one ends in a close: the list leaves "closed" to F3.
            string text = UsnRecord.ReasonsShort(Reasons & ~Renames & ~UsnRecord.Close);
            if ((Reasons & Renames) != 0)
            {
                string rename = RenamedFrom is { } old ? (Moved ? "moved from " : "renamed from ") + old : "renamed";
                text = text == "none" ? rename : rename + ", " + text;
            }
            if (text == "none") text = Open ? "opened" : "opened and closed";
            return Open ? text + " (still open)" : text;
        }
    }

    /// <summary>The folder the entry names, as its path is now (or as the journal last saw it, when it is gone).</summary>
    public string DetailsText { get; }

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
        var sb = new StringBuilder();
        sb.AppendLine("Change journal entry");
        sb.AppendLine();
        void Line(string name, string value) => sb.Append("  ").Append(name.PadRight(14)).Append("  ").AppendLine(value);
        Line("Name", Record.Name);
        if (RenamedFrom is { } old) Line(Moved ? "Moved from" : "Renamed from", old);
        Line("Time", RecordText.Time(Record.Time) + (Open ? " (the item was still open)" : ""));
        Line("What happened", $"{UsnRecord.ReasonsText(Reasons)} (0x{Reasons:X8})");
        if (UsnRecord.SourceText(Record.SourceInfo) is { } source) Line("Made by", source);
        Line("USN", Record.Usn.ToString("N0", CultureInfo.CurrentCulture));
        Line("Attributes", RecordText.Attributes(Record.Attributes));
        Line("File", Id(Record.FileId));
        Line("Folder", Id(Record.ParentId) + " · " + DetailsText);
        if (Record.SecurityId != 0) Line("Security ID", Record.SecurityId.ToString(CultureInfo.CurrentCulture));
        Line("Entry version", Record.Version.ToString(CultureInfo.InvariantCulture));
        var now = Locate();
        sb.AppendLine();
        sb.AppendLine(now is { } at
            ? $"  The item is now {System.IO.Path.Join(at.Folder, at.Name)} (Enter in the list goes there)."
            : "  The item no longer exists under this ID: it was deleted, or its record was reused.");
        // Each record of the change, as the journal wrote them.
        sb.AppendLine();
        sb.AppendLine(Steps.Count < StepCount
            ? $"Records ({StepCount:N0}; the first and the latest {Steps.Count - 1:N0} shown)"
            : $"Records ({StepCount:N0})");
        sb.AppendLine("  " + "USN".PadLeft(19) + "  " + "Time".PadRight(31) + "  What happened · name");
        for (int i = 0; i < Steps.Count; i++)
        {
            var s = Steps[i];
            if (i == 1 && Steps.Count < StepCount) sb.AppendLine("  " + "…".PadLeft(19));
            sb.Append("  ").Append(s.Usn.ToString("N0", CultureInfo.CurrentCulture).PadLeft(19)).Append("  ")
              .Append(RecordText.Time(s.Time).PadRight(31)).Append("  ").Append(UsnRecord.ReasonsShort(s.Reasons)).Append(" · ").AppendLine(s.Name);
        }
        return sb.ToString();
    }

    private string Id(UInt128 id) => _refs || id >> 64 != 0
        ? $"ID 0x{id:X}"
        : $"record {UsnRecord.RecordOf(id).ToString("N0", CultureInfo.CurrentCulture)}, sequence {UsnRecord.SequenceOf(id)}";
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
    public static string? WhyNot(string path) => Resolve(path).Problem;

    /// <summary>Resolve the mount and capture its volume identity before administrator approval.</summary>
    public static (Location? Journal, string? Problem) Resolve(string path)
    {
        const string network = "A network share's change journal stays on its server.";
        if (PathUtil.IsUncPath(path)) return (null, network);
        try
        {
            string root = WindowsFileRecords.VolumeRoot(path);
            if (NativeMethods.GetDriveType(root) == NativeMethods.DRIVE_REMOTE) return (null, network);
            if (DeviceTopology.VolumeDevice(root) is not { } device)
                return (null, $"FileCat could not identify a local volume at {root}.");
            string format = FileSystemName(device + "\\");
            return format is "NTFS" or "ReFS" ? (new Location(Schemes.Journal, root, session: device), null)
                : (null, $"{format} keeps no change journal. FileCat reads change journals on NTFS and ReFS.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return (null, ex.Message); }
    }

    private static unsafe string FileSystemName(string root)
    {
        char* name = stackalloc char[64];
        if (!NativeMethods.GetVolumeInformation(root, null, 0, out _, out _, out _, name, 64))
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        return new string(name);
    }

    public override string GetDisplayPath(Location location) => $"{PathUtil.WithUpperDrive(location.Path)} › change journal";

    public override string GetDisplayName(Location location) => $"{PathUtil.WithUpperDrive(location.Path).TrimEnd('\\')} change journal";

    public override Location? GetParent(Location location) => Location.FileSystem(location.Path);

    public override string GetDeviceKey(Location location) => PathUtil.GetDeviceKey(location.Path);

    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;

    public override string ExplainUnavailable(Location location, LocationCapabilities capability) =>
        "The change journal is read only: Enter goes to an entry's item, F3 shows the whole entry.";

    public override Location? GetChildLocation(Location parent, in EntryData entry) => null;

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.Run(() =>
    {
        if (!WindowsTokenAuthority.IsHighIntegrity)
            throw new UnauthorizedAccessException("Reading a volume's change journal needs administrator rights. Choose Tools → Change journal of this drive to request access.");
        string root = location.Path;
        using var volume = UsnJournalReader.OpenVolume(root, expectedDevice: location.Session);
        var journal = UsnJournalReader.Query(volume, out int error);
        if (journal is null)
            throw new IOException(error == UsnJournalReader.ErrorJournalNotActive
                ? $"The change journal is off on {root}: nothing records its changes."
                : $"The change journal of {root} cannot be read: {new System.ComponentModel.Win32Exception(error).Message}");
        bool refs = FileSystemName(location.Session is { } device ? device + "\\" : root) == "ReFS";
        var folders = FoldersByMount.GetOrAdd((root.ToUpperInvariant(), location.Session),
            _ => UsnJournalReader.Folders.Open(root, refs, location.Session));
        // One row per change: an item's records gather until its close record.
        var open = new Dictionary<UInt128, Change>();
        EntryData Row(Change change, bool stillOpen)
        {
            var last = change.Recent.Last();
            var steps = change.Count > change.Recent.Count ? [change.First!, .. change.Recent] : change.Recent.ToList();
            string? renamedFrom = null;
            if (change.OldName is { } old && (old.ParentId != last.ParentId || !string.Equals(old.Name, last.Name, StringComparison.Ordinal)))
                renamedFrom = old.ParentId != last.ParentId ? System.IO.Path.Join(folders.Path(old.ParentId), old.Name) : old.Name;
            return new EntryData(last.Name, (last.Attributes & 0x10) != 0 ? EntryKind.Directory : EntryKind.File, -1, RecordText.ToUtc(last.Time)?.Ticks ?? 0)
            {
                Attributes = last.Attributes,
                Tag = new JournalEntryTag(steps, change.Count, stillOpen, folders.Path(last.ParentId), renamedFrom, folders.Hint, refs),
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
            sink.ReportIssue("The volume changed faster than its journal was read: its oldest entries were overwritten meanwhile, so this list begins later than the journal did.");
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
