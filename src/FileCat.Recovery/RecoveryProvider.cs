using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Recovery;

/// <summary>
/// What a recovery row shows in the Kind and Details columns: the state, and why. A deleted folder has no content of its
/// own to judge: it says so, and its items carry their own states. A folder that was not deleted says so, and how many
/// deleted items it holds (why it is listed), instead of two blank cells.
/// </summary>
public sealed record RecoveryEntryTag(RecoveryState? State, string Reasons, int Ordinal, bool Uncertain, bool DeletedFolder = false,
    bool Live = false, int DeletedInside = 0) : IDisplayDetails
{
    public string? SourceToken { get; init; }
    public string? SourceIdentity { get; init; }

    /// <summary>A partly lost or uncertain file's ranges that recovery reads back as zeros (file offsets, in order).</summary>
    public IReadOnlyList<(long Offset, long Length)> ZeroFilled { get; init; } = [];

    /// <summary>A folder's partly lost and uncertain files, at any depth, among those its recovery copies.</summary>
    public RecoveryInside Inside { get; init; }

    /// <summary>
    /// Where a file's bytes are read from, in order: image offsets and what holds each place now (the first 64 runs).
    /// Empty for a folder and for content stored inside its entry.
    /// </summary>
    public IReadOnlyList<RecoveryRun> Runs { get; init; } = [];

    /// <summary>How many runs the file has in all (<see cref="Runs"/> keeps the first 64).</summary>
    public int RunCount { get; init; }

    /// <summary>The content is stored inside the file-system entry itself (NTFS resident data): it has no runs.</summary>
    public bool Resident { get; init; }

    /// <summary>
    /// A partly lost or uncertain file's bytes that are not its own, as numbers; <see cref="Reasons"/> states them in words
    /// and <see cref="Notes"/> leaves that sentence out, for a host that words and formats them itself. Null when none.
    /// </summary>
    public RecoveryLoss? Loss { get; init; }

    /// <summary><see cref="Reasons"/> without the sentence that states <see cref="Loss"/>.</summary>
    public string Notes { get; init; } = "";

    /// <summary>
    /// Only the first cluster is recorded (FAT): <see cref="Runs"/> past it are FileCat's guess of one continuous run. For a
    /// deleted folder, <see cref="Runs"/> holds the first cluster of its list of contents.
    /// </summary>
    public bool RunGuessed { get; init; }

    public string KindText => DeletedFolder ? "Deleted folder" : State switch
    {
        RecoveryState.Recoverable => "Recoverable",
        RecoveryState.Uncertain => "Uncertain",
        RecoveryState.Partial => "Partly lost",
        RecoveryState.Overwritten => "Overwritten",
        RecoveryState.NameOnly => "Name only",
        null when Live => "Not deleted",
        _ => string.Empty,
    };

    public string DetailsText => DetailsWith(CultureInfo.CurrentCulture);

    /// <summary>The same details with the count in <paramref name="numbers"/>' style (the terminal keeps invariant groups).</summary>
    public string DetailsWith(IFormatProvider numbers) => Live && State is null && DeletedInside > 0
        ? $"Holds {DeletedInside.ToString("N0", numbers)} deleted item{(DeletedInside == 1 ? "" : "s")}." + (Reasons.Length > 0 ? " " + Reasons : "")
        : Reasons;
}

/// <summary>
/// How many files below a folder are partly lost, how many uncertain (a guessed start or name), and how many incomplete:
/// partly lost only where FAT's one-run guess met other data, so their other pieces may be intact in free space.
/// </summary>
public readonly record struct RecoveryInside(int Partial, int Uncertain, int Incomplete = 0);

/// <summary>Which deeper search a hint is about: a disk's space in no partition, or a FAT volume's free space.</summary>
public enum RecoverySearchKind { Disk, FreeSpace }

/// <summary>
/// Where a deeper search could find more, for a host's own words (<see cref="RecoveryProvider.SearchHint"/>): the
/// <see cref="Bytes"/> it reads, whether it ran already, and (free space) how many deleted folders' lists may go on there.
/// </summary>
public readonly record struct RecoverySearchHint(RecoverySearchKind Kind, long Bytes, bool Searched, int OpenListings);

/// <summary>
/// One run of a file's content: <see cref="Length"/> bytes at <see cref="ImageOffset"/> in the image or disk (null when the
/// run has no place there: a missing or genuinely zero range), and what holds that place now.
/// </summary>
public readonly record struct RecoveryRun(long? ImageOffset, long Length, ExtentState State);

/// <summary>A volume row in a source's list of volumes.</summary>
public sealed record RecoveryVolumeTag(string FileSystem, string Details) : IDisplayDetails
{
    public string? SourceToken { get; init; }
    public string? SourceIdentity { get; init; }
    public string KindText => FileSystem;
    public string DetailsText => Details;

    /// <summary>What <see cref="Details"/> is made of, for a volume FileCat could read; null for an unknown one.</summary>
    public RecoveryVolumeFacts? Facts { get; init; }

    /// <summary>The volume's partly lost and uncertain files, among those its recovery copies.</summary>
    public RecoveryInside Inside { get; init; }
}

/// <summary>
/// What a readable volume row's details say, kept in parts so a host can show the numbers in its own style and the volume
/// label, the one part read from the image, as it shows untrusted text. With the current culture, " · " and the label as
/// it is, <see cref="Describe"/> gives the row's <see cref="RecoveryVolumeTag.Details"/>.
/// </summary>
public sealed class RecoveryVolumeFacts
{
    private readonly VolumeOrigin _origin;
    private readonly long _offset, _length;
    private readonly bool _damagedStart, _wholeFileSystem;
    private readonly int _count;

    internal RecoveryVolumeFacts(VolumeOrigin origin, long offset, bool damagedStart, string? label, long length, int count,
        bool wholeFileSystem)
    {
        _origin = origin;
        _offset = offset;
        _damagedStart = damagedStart;
        Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        _length = length;
        _count = count;
        _wholeFileSystem = wholeFileSystem;
    }

    /// <summary>The volume's own label as read from the image; null when it has none.</summary>
    public string? Label { get; }

    /// <summary>Where the volume starts in its source, in bytes, and how long it is.</summary>
    public long Offset => _offset;

    public long Length => _length;

    /// <summary>What says the volume is there: the partition table, only its backup copy, or a search.</summary>
    public VolumeOrigin Origin => _origin;

    /// <summary>The volume's first sector is damaged: its file system was read from a backup boot sector.</summary>
    public bool DamagedStart => _damagedStart;

    /// <summary>
    /// How many items the volume's scan lists: deleted items, or all files when the file system is lost as a whole
    /// (<see cref="WholeFileSystem"/>).
    /// </summary>
    public int Count => _count;

    public bool WholeFileSystem => _wholeFileSystem;

    /// <summary>The details: the volume's origin, its label as <paramref name="label"/> shows it, its size and item count.</summary>
    public string Describe(IFormatProvider numbers, string separator, Func<string, string> label)
    {
        ArgumentNullException.ThrowIfNull(label);
        string? origin = _origin switch
        {
            VolumeOrigin.Search => "Lost partition at " + PartitionSearch.Place(_offset, numbers),
            VolumeOrigin.BackupTable => "Listed only in the backup partition table",
            _ => _damagedStart ? "First sector damaged" : null,
        };
        string what = _count.ToString(numbers) + (_wholeFileSystem ? " file" : " deleted item") + (_count == 1 ? "" : "s");
        return string.Join(separator, new[] { origin, Label is null ? null : label(Label), RecoveryItem.Bytes(_length, numbers), what }
            .Where(part => part is not null));
    }
}

/// <summary>
/// The deleted items of a disk image or a drive as a read-only location (plan §17): the source's volumes, then each
/// volume's folders with the deleted files and folders they held. Nothing is ever written to the source: F3 previews
/// and F5 recovers into another folder, which for a drive must be on another physical disk. Locations: the source is the
/// container (a file-system location for an image, a <see cref="Schemes.Device"/> location for a drive),
/// <see cref="Location.Session"/> the volume number (none for the list of volumes), and <see cref="Location.Path"/> the
/// folder inside the volume ('/'-separated; items that share a name carry "\0" and their ordinal).
/// </summary>
public sealed class RecoveryProvider : ResourceProvider, IUnprotectedContentOutput, ISelectedSourceReview
{
    /// <summary>
    /// A host's own words where a deeper search could find more (space in no partition, a FAT volume's free space). Null
    /// keeps the desktop's, which name its Recover deleted files command in the Tools menu.
    /// </summary>
    public Func<RecoverySearchHint, string>? SearchHint { get; init; }

    private const int MaxSessions = 4;
    // Unix source paths can differ only by case. Admission and cached scans must not cross that boundary.
    private readonly ConcurrentDictionary<string, Session> _sessions = new(PathUtil.SafetyComparer);
    private readonly ConcurrentDictionary<string, string> _deviceNames = new(PathUtil.SafetyComparer);
    /// <summary>Devices that are one volume (a drive, a partition) rather than a whole disk.</summary>
    private readonly ConcurrentDictionary<string, bool> _volumeDevices = new(PathUtil.SafetyComparer);
    /// <summary>The size each device had when the user chose it.</summary>
    private readonly ConcurrentDictionary<string, long> _deviceLengths = new(PathUtil.SafetyComparer);
    /// <summary>Kernel identity of a selected whole disk, checked against the handle opened for scanning.</summary>
    private readonly ConcurrentDictionary<string, string> _deviceIdentities = new(PathUtil.SafetyComparer);
    private readonly object _scanLock = new();
    // A device may be opened after one explicit choice only. Cached sessions can be reused or rescanned,
    // but a tab whose session was evicted must not silently open a later device at the same path.
    private readonly HashSet<string> _pendingDeviceChoices = new(PathUtil.SafetyComparer);
    /// <summary>Readers a caller opened (and checked while holding them) for a pending choice, not yet read.</summary>
    private readonly ConcurrentDictionary<string, IBlockSource> _openedDevices = new(PathUtil.SafetyComparer);

    /// <summary>Stable image-file identity, following links; the platform supplies Windows IDs.</summary>
    public Func<string, string?> GetSourceIdentity { get; set; } =
        path => UnixFiles.Stat(path, followLinks: true)?.Identity.ToString();

    /// <summary>Identity of the actual opened source; required when a path identity is known.</summary>
    public Func<Microsoft.Win32.SafeHandles.SafeFileHandle, string?> GetOpenedSourceIdentity { get; set; } =
        handle => UnixFiles.Stat(handle)?.Identity.ToString();

    // Replaceable only by the friend test assembly to exercise filesystems without a usable change token.
    internal Func<string, string?> GetImageChangeToken { get; set; } = SourceChangeToken.FromPath;



    private sealed class Session(IBlockSource source, IReadOnlyList<RecoveryVolume> volumes, bool device,
        Action? verifyImageContent = null, Action? verifyListing = null) : IDisposable
    {
        public string? ImageIdentity { get; init; }
        public string? ImageToken { get; init; }
        public IBlockSource Source { get; } = source;
        public Action? VerifyImageContent { get; } = verifyImageContent;
        public Action? VerifyListing { get; } = verifyListing;
        private readonly ImageLifetime? _image = device ? null : new ImageLifetime(source);
        public IReadOnlyList<RecoveryVolume> Volumes { get; set; } = volumes;
        public DateTime Used { get; set; } = DateTime.UtcNow;

        /// <summary>Scan again on next use, keeping the source (a drive keeps its helper session).</summary>
        public bool Stale { get; set; }

        /// <summary>That scan also searches free space (the user asked; minutes on large drives).</summary>
        public bool SearchFreeSpace { get; set; }

        /// <summary>That scan also searches all space no partition holds for deleted partitions (the user asked).</summary>
        public bool SearchDisk { get; set; }

        /// <summary>The volumes shown come from a scan that searched the whole disk for deleted partitions.</summary>
        public bool DiskSearched { get; set; }

        public IBlockSource Window(RecoveryVolume v) => _image is null
            ? new WindowSource(Source, v.Offset, v.Length, $"{Source.Description}, {v.Title}")
            : _image.Acquire(v.Offset, v.Length, $"{Source.Description}, {v.Title}");

        public void Dispose()
        {
            if (_image is null) Source.Dispose();
            else _image.Retire();
        }
    }

    // Only image files can outlive their cached scan. Device admission is still tied to a current path:
    // extending a retired device reader here would need a separate held-source identity contract.
    private sealed class ImageLifetime(IBlockSource source)
    {
        private readonly object _gate = new();
        private int _readers;
        private bool _retired;
        private bool _closed;

        public IBlockSource Acquire(long start, long length, string description)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_retired, this);
                var window = new ImageWindow(this, new WindowSource(source, start, length, description));
                _readers++;
                return window;
            }
        }

        public int Read(WindowSource window, long offset, Span<byte> bytes)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return window.Read(offset, bytes);
            }
        }

        public void Retire()
        {
            lock (_gate) { _retired = true; CloseIfUnused(); }
        }

        public void Release()
        {
            lock (_gate) { _readers--; CloseIfUnused(); }
        }

        private void CloseIfUnused()
        {
            if (!_retired || _readers != 0 || _closed) return;
            _closed = true;
            source.Dispose();
        }

        private sealed class ImageWindow(ImageLifetime owner, WindowSource window) : IBlockSource
        {
            private ImageLifetime? _owner = owner;
            public string Description => window.Description;
            public long Length => window.Length;
            public int Read(long offset, Span<byte> bytes) =>
                (Volatile.Read(ref _owner) ?? throw new ObjectDisposedException(nameof(ImageWindow))).Read(window, offset, bytes);
            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
        }
    }

    public override string Scheme => Schemes.Recovery;

    /// <summary>
    /// Opens a drive for reading (the Windows adapter: through the administrator helper, after the user approves); null
    /// where drives cannot be read directly. Arguments: the device, what the user knows it as, cancellation.
    /// </summary>
    public Func<string, string, CancellationToken, IBlockSource>? OpenDevice { get; set; }

    /// <summary>Whether a folder lies on a physical disk the device lies on: true, false, or null when unknown.</summary>
    public Func<string, string, bool?>? SharesDisk { get; set; }

    /// <summary>The deleted items of a disk image: its only volume, or the list of its volumes.</summary>
    public static Location ForImage(string imagePath, int? volume = null) =>
        new(Schemes.Recovery, string.Empty, Location.FileSystem(imagePath), volume?.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// The deleted items of a drive or a disk (\\?\Volume{…} or \\.\PhysicalDriveN; /dev/sdb1 or /dev/sdb; /dev/rdisk4s1);
    /// <paramref name="name"/> is what the user calls it. With <paramref name="volume"/>, the device is one volume (a drive,
    /// a partition) and opens at that volume; without, it is a whole disk and opens at its list of volumes. This is the only
    /// way a device's scan opens, after the user chose it and its checks passed: a device location reached otherwise (a
    /// bookmark, the folder history) is refused. With <paramref name="length"/> (its size when it was chosen), a device that
    /// opens with another size is refused: a disk replaced meanwhile can take the chosen one's name. With
    /// <paramref name="opened"/>, the caller already opened the device through <see cref="OpenDevice"/> (Linux: with its
    /// exclusive claim, terminal gate 1) and checked again while holding it; the scan reads that reader instead of opening
    /// another, and takes it over.
    /// </summary>
    public Location ForDevice(string device, string name, int? volume = null, long length = 0, string? identity = null,
        IBlockSource? opened = null)
    {
        lock (_scanLock)
        {
            // This is a fresh explicit choice after the caller's safety checks, not an ordinary repeat or rescan.
            // A replaced device can reuse the same path (and size): do not inherit the previous reader or scan.
            if (_sessions.TryRemove("device|" + device, out var previous)) previous.Dispose();
            if (_openedDevices.TryRemove(device, out var stale)) stale.Dispose();
            if (opened is not null) _openedDevices[device] = opened;
            _deviceNames[device] = name;
            if (volume is not null) _volumeDevices[device] = true;
            else _volumeDevices.TryRemove(device, out _);
            if (length > 0) _deviceLengths[device] = length;
            else _deviceLengths.TryRemove(device, out _);
            if (!string.IsNullOrEmpty(identity)) _deviceIdentities[device] = identity;
            else _deviceIdentities.TryRemove(device, out _);
            _pendingDeviceChoices.Add(device);
        }
        return new(Schemes.Recovery, string.Empty, new Location(Schemes.Device, device), volume?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Closes this provider's reader of <paramref name="device"/> before the device is chosen again: its cached scan, or a
    /// reader handed to <see cref="ForDevice"/> and not read yet, with that choice. On Linux each reader holds the device
    /// exclusively (terminal gate 1), so a new reader of the same device cannot open while an earlier one is held; and a
    /// choice whose reader closed must not stay behind for a listing to open afresh, without the checks its caller took
    /// under the claim. A fresh choice replaces the earlier scan anyway.
    /// <para>
    /// With <paramref name="only"/>, a choice dropped before its scan opened (its tab could not open): that reader and its
    /// choice close, if nothing took them meanwhile; a newer choice of the same device, or a scan already reading the
    /// reader, stays. The provider's lock waits while a scan runs: hosts call this off their UI loop.
    /// </para>
    /// </summary>
    public void ReleaseDevice(string device, IBlockSource? only = null)
    {
        lock (_scanLock)
        {
            if (only is not null)
            {
                if (_openedDevices.TryGetValue(device, out var pending) && ReferenceEquals(pending, only) &&
                    _openedDevices.TryRemove(device, out _))
                {
                    _pendingDeviceChoices.Remove(device);
                    only.Dispose();
                }
                return;
            }
            if (_sessions.TryRemove("device|" + device, out var previous)) previous.Dispose();
            if (_openedDevices.TryRemove(device, out var stale)) stale.Dispose();
            _pendingDeviceChoices.Remove(device);
        }
    }

    public static bool IsDevice(Location location) => location.Container?.Scheme == Schemes.Device;

    private static string SourcePath(Location location) =>
        location.Container is { } c && (c.IsFileSystem || c.Scheme == Schemes.Device) ? c.Path : throw new InvalidOperationException("A recovery location without its source.");

    private string SourceName(Location location) =>
        IsDevice(location) ? _deviceNames.GetValueOrDefault(SourcePath(location)) ?? SourcePath(location) : SourcePath(location);

    // ---- Navigation ---------------------------------------------------------------------------------------

    public override string GetDisplayPath(Location location)
    {
        var (source, volume, folders) = GetDisplayParts(location);
        var parts = new List<string> { source + " › deleted items" };
        if (volume is not null) parts.Add(volume);
        if (folders.Count > 0) parts.Add(string.Join(Path.DirectorySeparatorChar, folders));
        return string.Join(" › ", parts);
    }

    /// <summary>
    /// The parts of <see cref="GetDisplayPath"/>: the source (an image's path or a drive's name), "volume N" when the source
    /// shows several, and the folders inside the volume as shown (a name that several items share carries its ordinal). A
    /// host that escapes the names read from the source joins them with separators of its own.
    /// </summary>
    public (string Source, string? Volume, IReadOnlyList<string> Folders) GetDisplayParts(Location location) =>
        (SourceName(location), location.Session is { } volume && !IsOnlyVolume(location) ? "volume " + volume : null,
            location.Path.Length > 0 ? location.Path.Split('/').Select(Display).ToArray() : []);

    public override string GetDisplayName(Location location)
    {
        if (location.Path.Length > 0) return Display(location.Path[(location.Path.LastIndexOf('/') + 1)..]);
        if (location.Session is { } volume && !IsOnlyVolume(location)) return "Volume " + volume;
        return IsDevice(location) ? SourceName(location) : Path.GetFileName(SourcePath(location));
    }

    public override string? GetNameInParent(Location location)
    {
        if (location.Path.Length > 0) return location.Path[(location.Path.LastIndexOf('/') + 1)..].Split('\0')[0];
        if (location.Session is { } volume && !IsOnlyVolume(location)) return VolumeName(int.Parse(volume, CultureInfo.InvariantCulture));
        return IsDevice(location) ? null : Path.GetFileName(SourcePath(location));
    }

    public override Location? GetParent(Location location)
    {
        if (location.Path.Length > 0)
        {
            int slash = location.Path.LastIndexOf('/');
            return location.WithPath(slash < 0 ? string.Empty : location.Path[..slash]);
        }
        if (location.Session is not null && !IsOnlyVolume(location)) return new Location(Schemes.Recovery, string.Empty, location.Container);
        if (IsDevice(location)) return new Location(Schemes.Computer, string.Empty);
        return Location.FileSystem(Path.GetDirectoryName(SourcePath(location)) ?? SourcePath(location));
    }

    public override string GetDeviceKey(Location location) => IsDevice(location) ? SourcePath(location) : PathUtil.GetDeviceKey(SourcePath(location));

    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate | LocationCapabilities.ReadContent;

    public override string ExplainUnavailable(Location location, LocationCapabilities capability) => capability switch
    {
        LocationCapabilities.MoveSource => "Recovery never changes the source: copy (recover) items with F5 instead.",
        LocationCapabilities.CreateDirectory or LocationCapabilities.CreateFile or LocationCapabilities.Delete or LocationCapabilities.Rename or
            LocationCapabilities.TransferTarget or LocationCapabilities.ExternalEdit or LocationCapabilities.Recycle =>
            "Recovery only reads: nothing in the source is changed or cleaned up. Copy (recover) items with F5 to a folder.",
        _ => base.ExplainUnavailable(location, capability),
    };

    /// <summary>A drive's deleted files are recovered only to another physical disk: writing to the source can overwrite them.</summary>
    public override string? CheckTransferDestination(Location source, string destinationDirectory)
    {
        if (source.Scheme != Schemes.Recovery || !IsDevice(source)) return null;
        if (_sessions.TryGetValue(Key(source), out var session) &&
            session.Source is IDevicePathGuard identity && !identity.IsCurrentDevicePath(SourcePath(source)))
            return $"Nothing was copied: {SourceName(source)} changed or was removed since it was opened. Select the device again before recovering files.";
        // A helper/direct reader may still hold the original device after its path is reused.
        // Once opened, its held identity takes precedence over classifying that path again.
        bool? shares = session?.Source is IDeviceDestinationGuard held
            ? held.SharesDestinationDisk(destinationDirectory)
            : SharesDisk?.Invoke(SourcePath(source), destinationDirectory);
        return shares switch
        {
            false => null,
            true => $"Nothing was copied: {destinationDirectory} is on the same physical disk as {SourceName(source)}, and writing there can overwrite the very files being recovered. Choose a folder on another disk.",
            _ => $"Nothing was copied: FileCat cannot tell whether {destinationDirectory} is on the same physical disk as {SourceName(source)}, where writing could overwrite the files being recovered. Choose a folder on a disk you know is separate (another drive, a USB stick, or a network share).",
        };
    }

    /// <summary>A volume device holds one volume; an image's count is known once it was scanned.</summary>
    private bool IsOnlyVolume(Location location) =>
        IsVolumeDevice(location) || _sessions.TryGetValue(Key(location), out var s) && s.Volumes.Count == 1;

    /// <summary>A device that is one volume (a drive, a partition), not a whole disk.</summary>
    private bool IsVolumeDevice(Location location) =>
        IsDevice(location) && (SourcePath(location).StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || _volumeDevices.ContainsKey(SourcePath(location)));

    private static string VolumeName(int number) => "Volume " + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>A path segment as shown: the name without the ordinal that tells same-named items apart.</summary>
    private static string Display(string segment) => segment.Split('\0')[0];

    // ---- Listing --------------------------------------------------------------------------------------------

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        var session = GetSession(location, ct, sink);
        if (location.Session is null)
        {
            var rows = new List<EntryData>();
            for (int i = 0; i < session.Volumes.Count; i++)
            {
                var v = session.Volumes[i];
                int count = v.WholeFileSystem ? Files(v.Root) : Count(v.Root);
                var facts = v.FileSystem == "Unknown" ? null
                    : new RecoveryVolumeFacts(v.Origin, v.Offset, v.DamagedStart, v.Label, v.Length, count, v.WholeFileSystem);
                string details = facts is null ? string.Join(" ", v.Warnings)
                    : facts.Describe(CultureInfo.CurrentCulture, " · ", label => label);
                rows.Add(new EntryData(VolumeName(i + 1), EntryKind.Directory)
                {
                    Tag = new RecoveryVolumeTag(v.FileSystem, details)
                    {
                        SourceToken = session.ImageToken, SourceIdentity = session.ImageIdentity, Facts = facts,
                        Inside = facts is null ? default : Unsure(v.Root, v.WholeFileSystem),
                    },
                    Flags = v.FileSystem == "Unknown" ? EntryFlags.Unavailable : EntryFlags.None,
                });
            }
            if (DescribeDiskSearch(session, location) is { } search)
                sink.ReportIssue(SearchHint?.Invoke(new RecoverySearchHint(RecoverySearchKind.Disk, search.Unpartitioned, search.Searched, 0)) ??
                    (search.Searched
                    ? $"The search for deleted partitions read all {RecoveryItem.Bytes(search.Unpartitioned)} of this disk that is in no partition."
                    : $"{RecoveryItem.Bytes(search.Unpartitioned)} of this disk is in no partition. Recover deleted files (Tools menu) here offers to search it for deleted partitions."));
            // The issue callback may change the image. Admit its catalog after that callback,
            // before any volume rows are published to the caller.
            session.VerifyListing?.Invoke();
            sink.AddBatch(rows.ToArray());
            return Task.CompletedTask;
        }
        var (volume, folder) = Resolve(session, location);
        if (location.Path.Length == 0 && Explain(volume) is { } explanation) sink.ReportIssue(explanation);
        foreach (var warning in volume.Warnings) sink.ReportIssue(warning);
        // An empty volume says why rather than looking like a failed listing (its own warnings, if any, explain more).
        if (location.Path.Length == 0 && folder.Children.Count == 0 && volume.Warnings.Count == 0)
            sink.ReportIssue(volume.WholeFileSystem
                ? $"No files were found on this {volume.FileSystem} volume."
                : $"No deleted items were found on this {volume.FileSystem} volume. Deleted files leave traces only until their entries or space are used again.");
        if (location.Path.Length == 0 && volume.FreeSpaceSearched && SearchHint is { } searchedHint)
            sink.ReportIssue(searchedHint(new RecoverySearchHint(RecoverySearchKind.FreeSpace, volume.FreeBytes ?? 0, true, volume.OpenListings)));
        if (location.Path.Length == 0 && volume.OpenListings == 0 && !volume.FreeSpaceSearched && volume.FreeBytes > 0 &&
            SearchHint is { } offer)
            sink.ReportIssue(offer(new RecoverySearchHint(RecoverySearchKind.FreeSpace, volume.FreeBytes ?? 0, false, 0)));
        if (location.Path.Length == 0 && volume.OpenListings > 0 && !volume.FreeSpaceSearched)
            sink.ReportIssue(SearchHint?.Invoke(new RecoverySearchHint(RecoverySearchKind.FreeSpace, volume.FreeBytes ?? 0, false, volume.OpenListings)) ??
                $"The lists of contents of {volume.OpenListings} deleted folder{(volume.OpenListings == 1 ? "" : "s")} may go on where FAT no longer points. " +
                $"Recover deleted files (Tools menu) here offers to search the {RecoveryItem.Bytes(volume.FreeBytes ?? 0)} of free space for the rest.");
        var batch = new List<EntryData>(folder.Children.Count);
        foreach (var item in folder.Children)
        {
            ct.ThrowIfCancellationRequested();
            bool lost = !item.IsDirectory && item.State is RecoveryState.Overwritten or RecoveryState.NameOnly;
            batch.Add(new EntryData(item.Name, item.IsDirectory ? EntryKind.Directory : EntryKind.File, item.IsDirectory ? -1 : item.Size, item.ModifiedUtc?.Ticks ?? 0)
            {
                Created = item.CreatedUtc?.Ticks ?? 0,
                Tag = new RecoveryEntryTag(item.IsDeleted || volume.WholeFileSystem && !item.IsDirectory ? item.State : null, string.Join(" ", item.Evidence), item.Ordinal,
                    item.NameUncertain, item.IsDirectory && item.IsDeleted, Live: !item.IsDeleted,
                    DeletedInside: item.IsDirectory ? Count(item) : 0)
                {
                    SourceToken = session.ImageToken, SourceIdentity = session.ImageIdentity,
                    Loss = item.Loss,
                    Notes = string.Join(" ", item.Evidence.Where(note => !string.Equals(note, item.LossNote, StringComparison.Ordinal))),
                    ZeroFilled = item.IsDirectory ? [] : ZeroFilled(item),
                    Inside = item.IsDirectory ? Unsure(item, volume.WholeFileSystem) : default,
                    // A deleted FAT folder's one run is where its list of contents starts.
                    Runs = item.Resident is not null ? [] : Runs(item, volume.Offset),
                    RunCount = item.Resident is not null ? 0 : item.Extents.Count,
                    RunGuessed = item.RunGuessed,
                    Resident = !item.IsDirectory && item.Resident is not null,
                },
                Flags = lost ? EntryFlags.Unavailable : EntryFlags.None,
            });
        }
        // Issue/progress callbacks can run user code after GetSession verified the image.
        // Do not publish a catalog assembled from an image changed in that interval.
        session.VerifyListing?.Invoke();
        sink.AddBatch(batch.ToArray());
        return Task.CompletedTask;
    }

    private static int Count(RecoveryItem folder) => folder.Children.Sum(c => (c.IsDeleted ? 1 : 0) + (c.IsDirectory ? Count(c) : 0));

    /// <summary>
    /// Where a partly lost or uncertain file's recovered content reads back as zeros, in file offsets: bytes in use by other
    /// data now or unreadable (the scanners record a missing tail as unreadable).
    /// </summary>
    private static IReadOnlyList<(long Offset, long Length)> ZeroFilled(RecoveryItem item)
    {
        if (item.State is not (RecoveryState.Partial or RecoveryState.Uncertain) || item.Resident is not null || item.Compression is not null)
            return [];
        var ranges = new List<(long Offset, long Length)>();
        long at = 0;
        foreach (var extent in item.Extents)
        {
            if (at >= item.Size) break;
            long length = Math.Min(extent.Length, item.Size - at);
            if (extent.State is ExtentState.InUse or ExtentState.Unreadable)
            {
                if (ranges.Count > 0 && ranges[^1].Offset + ranges[^1].Length == at)
                    ranges[^1] = (ranges[^1].Offset, ranges[^1].Length + length);
                else ranges.Add((at, length));
            }
            at += length;
        }
        if (at < item.Size) ranges.Add((at, item.Size - at));
        return ranges;
    }

    /// <summary>A file's first 64 runs with their image offsets: a missing or genuinely zero run has no place in the image.</summary>
    private static IReadOnlyList<RecoveryRun> Runs(RecoveryItem item, long volumeOffset) => item.Extents.Take(64)
        .Select(extent => new RecoveryRun(extent.State is ExtentState.Zero || extent.State is ExtentState.Unreadable && extent.Offset == 0
            ? null : volumeOffset + extent.Offset, extent.Length, extent.State))
        .ToArray();

    /// <summary>Partly lost and uncertain files below a folder, among the items its recovery would copy.</summary>
    private static RecoveryInside Unsure(RecoveryItem folder, bool wholeFileSystem)
    {
        int partial = 0, uncertain = 0, incomplete = 0;
        foreach (var child in folder.Children)
        {
            if (child.IsDirectory)
            {
                var inner = Unsure(child, wholeFileSystem);
                partial += inner.Partial;
                uncertain += inner.Uncertain;
                incomplete += inner.Incomplete;
            }
            else if (child.IsDeleted || wholeFileSystem)
            {
                if (child.State == RecoveryState.Partial && child.Loss is { Guessed: true }) incomplete++;
                else if (child.State == RecoveryState.Partial) partial++;
                else if (child.State == RecoveryState.Uncertain || child.State == RecoveryState.Recoverable && child.NameUncertain) uncertain++;
            }
        }
        return new RecoveryInside(partial, uncertain, incomplete);
    }

    private static int Files(RecoveryItem folder) => folder.Children.Sum(c => c.IsDirectory ? Files(c) : 1);

    /// <summary>Why a volume lists all of its files rather than its deleted ones, and how FileCat came to read it.</summary>
    private static string? Explain(RecoveryVolume volume) => volume.Origin switch
    {
        VolumeOrigin.Search => $"This partition is in no partition table: it was deleted, or the table was lost. FileCat found it because {volume.Found}. " +
                               "All of its files are listed, not only deleted ones; each can be recovered until something is written over that part of the disk.",
        VolumeOrigin.BackupTable => "Only the copy of the GPT partition table at the end of the disk lists this partition: the table at its start is damaged or was erased. " +
                                    "All of its files are listed, not only deleted ones.",
        _ when volume.DamagedStart => $"This volume's first sector is damaged, so the operating system may not read it (Windows calls such a volume RAW). FileCat read it because {volume.Found}. " +
                                      "All of its files are listed, not only deleted ones.",
        _ => null,
    };

    public override Location? GetChildLocation(Location parent, in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return GetParent(parent);
        if (entry.Kind != EntryKind.Directory) return null;
        if (parent.Session is null)
            return entry.Name.StartsWith("Volume ", StringComparison.Ordinal) && int.TryParse(entry.Name.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                ? new Location(Schemes.Recovery, string.Empty, parent.Container, n.ToString(CultureInfo.InvariantCulture))
                : null;
        string segment = entry.Tag is RecoveryEntryTag { Ordinal: > 0 } t ? entry.Name + "\0" + t.Ordinal.ToString(CultureInfo.InvariantCulture) : entry.Name;
        return parent.WithPath(parent.Path.Length == 0 ? segment : parent.Path + "/" + segment);
    }

    public override Location? GetChildLocation(ItemRef item)
    {
        if (item.Kind != EntryKind.Directory) return null;
        if (item.Parent.Session is null) return GetChildLocation(item.Parent, new EntryData(item.Name, item.Kind));
        string segment = item.Ordinal > 0 ? item.Name + "\0" + item.Ordinal.ToString(CultureInfo.InvariantCulture) : item.Name;
        return item.Parent.WithPath(item.Parent.Path.Length == 0 ? segment : item.Parent.Path + "/" + segment);
    }

    public override ItemRef GetItemRef(Location listing, in EntryData entry) =>
        new(listing, entry.Name, entry.Kind, entry.Size, entry.Modified)
        {
            Ordinal = entry.Tag is RecoveryEntryTag recoveryEntry ? recoveryEntry.Ordinal : 0,
            Flags = entry.Flags,
            RecoverySourceToken = entry.Tag switch
            {
                RecoveryEntryTag t => t.SourceToken,
                RecoveryVolumeTag t => t.SourceToken,
                _ => null,
            },
            RecoverySourceIdentity = entry.Tag switch
            {
                RecoveryEntryTag t => t.SourceIdentity,
                RecoveryVolumeTag t => t.SourceIdentity,
                _ => null,
            },
            RecoveryEvidence = entry.Tag switch
            {
                RecoveryEntryTag t => t.KindText + ": " + t.DetailsText,
                RecoveryVolumeTag t => t.KindText + ": " + t.DetailsText,
                _ => null,
            },
            RecoveryDetails = entry.Tag is RecoveryEntryTag or RecoveryVolumeTag ? (IDisplayDetails)entry.Tag : null,
        };

    public bool MatchesSelectedSources(IReadOnlyList<ItemRef> items, CancellationToken ct)
    {
        try
        {
            lock (_scanLock)
            {
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.Parent.Scheme != Schemes.Recovery) return false;
                    Session session;
                    if (IsDevice(item.Parent))
                    {
                        // A live disk's item (terminal gate 1): the scan that listed it must still be open, its reader still
                        // naming the chosen device and holding it exclusively, so that nothing can have mounted it since.
                        if (!_sessions.TryGetValue(Key(item.Parent), out var held) || held.Stale ||
                            held.Source is not IExclusiveDeviceClaim { HoldsExclusiveClaim: true }) return false;
                        session = held;
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(item.RecoverySourceToken) || string.IsNullOrEmpty(item.RecoverySourceIdentity)) return false;
                        string image = SourcePath(item.Parent);
                        if (!string.Equals(GetSourceIdentity(image), item.RecoverySourceIdentity, StringComparison.Ordinal) ||
                            !string.Equals(GetImageChangeToken(image), item.RecoverySourceToken, StringComparison.Ordinal)) return false;
                        session = GetSession(item.Parent, ct);
                        if (session.ImageToken != item.RecoverySourceToken || session.ImageIdentity != item.RecoverySourceIdentity) return false;
                    }
                    session.VerifyListing?.Invoke();
                    if (item.Parent.Session is null)
                    {
                        if (item.Kind != EntryKind.Directory || !item.Name.StartsWith("Volume ", StringComparison.Ordinal) ||
                            !int.TryParse(item.Name.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                            number < 1 || number > session.Volumes.Count) return false;
                        continue;
                    }
                    var (_, folder) = Resolve(session, item.Parent);
                    var current = folder.Child(item.Name, item.Ordinal);
                    if (current is null || item.Kind != (current.IsDirectory ? EntryKind.Directory : EntryKind.File) ||
                        item.Size != (current.IsDirectory ? -1 : current.Size) ||
                        item.Modified != (current.ModifiedUtc?.Ticks ?? 0)) return false;
                }
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    // ---- Content ----------------------------------------------------------------------------------------------

    public override IContentSource? OpenContent(ItemRef item) => OpenContent(item, output: null);

    IContentSource? IUnprotectedContentOutput.OpenUnprotectedOutput(ItemRef item, ContentOutputKind kind) => OpenContent(item, kind);

    IContentSource? IUnprotectedContentOutput.OpenUnprotectedOutput(ItemRef item, ContentOutputKind kind, out OutputEfsObservation? provenance) =>
        OpenContent(item, kind, out provenance);

    void IUnprotectedContentOutput.RequireClearOutputSource(Location location, ContentOutputKind kind)
    {
        lock (_scanLock)
        {
            var session = GetSession(location, CancellationToken.None);
            if (!IsDevice(location) && session.Source is ImageFileSource image)
                VerifyImageOutput(image, kind);
        }
    }

    private static void VerifyImageOutput(ImageFileSource image, ContentOutputKind? output)
    {
        var protection = image.ObserveEfsProtection();
        if (output is null || protection == OutputEfsObservation.State.Clear) return;
        if (protection == OutputEfsObservation.State.Unknown)
            throw new IOException("FileCat cannot verify Windows EFS protection for this disk image, so it cannot prepare this output.");
        throw new IOException(output switch
        {
            ContentOutputKind.Drag => "This disk image uses Windows EFS. FileCat cannot stage its files for dragging without losing that protection. Use a reviewed recovery that preserves EFS.",
            ContentOutputKind.DiskCache => "This disk image uses Windows EFS. FileCat cannot keep its recovered content in a disk cache that lacks EFS protection.",
            ContentOutputKind.RemoteUpload => "This disk image uses Windows EFS. FileCat cannot upload its recovered files without losing that protection.",
            _ => "This disk image uses Windows EFS. FileCat cannot verify that this recovery will retain EFS protection.",
        });
    }

    private IContentSource? OpenContent(ItemRef item, ContentOutputKind? output) => OpenContent(item, output, out _);

    private IContentSource? OpenContent(ItemRef item, ContentOutputKind? output, out OutputEfsObservation? provenance)
    {
        provenance = null;
        lock (_scanLock)
        {
            var session = GetSession(item.Parent, CancellationToken.None);
            if (!IsDevice(item.Parent) &&
                (item.RecoverySourceToken is not null && item.RecoverySourceToken != session.ImageToken ||
                 item.RecoverySourceIdentity is not null && item.RecoverySourceIdentity != session.ImageIdentity))
                throw new IOException("The selected disk image changed since its deleted items were listed. Refresh and select it again.");
            var (volume, folder) = Resolve(session, item.Parent);
            var found = folder.Child(item.Name, item.Ordinal) is { IsDirectory: false } file ? file
                        : throw new FileNotFoundException($"\"{item.Name}\" is not among the deleted items any more.");
            if (found.State == RecoveryState.Overwritten)
                throw new InvalidDataException($"\"{found.Name}\" is overwritten: the space it used holds other data now, so nothing of it can be recovered.");
            if (found.State == RecoveryState.NameOnly)
                throw new InvalidDataException($"Only the name of \"{found.Name}\" survives: {string.Join(" ", found.Evidence)}");
            // A same-size in-place rewrite can restore mtime and keep the same file identity. Without
            // a native change token there is no way to attest that a held image still has the scanned
            // bytes, so do not issue a reader that would return unauthenticated deleted-file content.
            bool device = IsDevice(item.Parent);
            if (!device && session.VerifyImageContent is null)
                throw new IOException("This disk image is on a filesystem without a usable change token. Move it to a filesystem with change tracking, then open it again before recovering deleted content.");
            Action? verifySource = device ? session.VerifyListing : session.VerifyImageContent;
            if (OperatingSystem.IsWindows() && !device && session.Source is ImageFileSource image)
            {
                VerifyImageOutput(image, output);
                provenance = image.OutputProtection;
                var verifyRevision = verifySource;
                verifySource = () =>
                {
                    VerifyImageOutput(image, output);
                    verifyRevision?.Invoke();
                };
            }
            var window = session.Window(volume);
            // A device may change after this content handle opens. Keep the selected path
            // bound around every later read, including reads already in progress at a swap.
            try { return new RecoveryContent(window, found, ownsVolume: !device, verifySource); }
            catch { window.Dispose(); throw; }
        }
    }

    // ---- Sessions ---------------------------------------------------------------------------------------------

    private static (RecoveryVolume Volume, RecoveryItem Folder) Resolve(Session session, Location location)
    {
        if (!int.TryParse(location.Session, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > session.Volumes.Count)
            throw new DirectoryNotFoundException("This volume is not on the source any more.");
        var volume = session.Volumes[number - 1];
        var folder = volume.Root;
        if (location.Path.Length > 0)
        {
            foreach (var segment in location.Path.Split('/'))
            {
                var parts = segment.Split('\0');
                int ordinal = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int o) ? o : 0;
                folder = folder.Child(parts[0], ordinal) is { IsDirectory: true } child ? child
                         : throw new DirectoryNotFoundException($"\"{parts[0]}\" is not among the deleted items any more.");
            }
        }
        return (volume, folder);
    }

    /// <summary>An image is scanned again when it changes; a drive is identified by its device alone.</summary>
    private string Key(Location location) => IsDevice(location) ? Key(location, null, null)
        : Key(location, GetSourceIdentity(SourcePath(location)), GetImageChangeToken(SourcePath(location)));

    private static string Key(Location location, string? identity, string? changeToken)
    {
        string path = SourcePath(location);
        if (IsDevice(location)) return "device|" + path;
        var info = new FileInfo(path);
        return $"{info.FullName}|{(info.Exists ? info.Length : -1)}|{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}|{identity}|{changeToken}";
    }

    /// <summary>What searching a volume's free space involves, for the user to decide (<see cref="SearchFreeSpace"/>).</summary>
    public sealed record FreeSpaceSearch(string Volume, long FreeBytes, int OpenListings, bool Searched);

    /// <summary>The file system of the scanned volume shown at <paramref name="location"/> ("FAT12", "NTFS"); null before a scan.</summary>
    public string? FileSystemOf(Location location)
    {
        if (location.Scheme != Schemes.Recovery || location.Session is null || !_sessions.TryGetValue(Key(location), out var session)) return null;
        if (!int.TryParse(location.Session, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > session.Volumes.Count) return null;
        return session.Volumes[number - 1].FileSystem;
    }

    /// <summary>
    /// The volume shown at <paramref name="location"/>, if its free space can be searched (FAT, already scanned); null
    /// otherwise: other file systems keep deleted folders' contents where the scan finds them.
    /// </summary>
    public FreeSpaceSearch? DescribeFreeSpaceSearch(Location location)
    {
        if (location.Scheme != Schemes.Recovery || location.Session is null || !_sessions.TryGetValue(Key(location), out var session)) return null;
        if (!int.TryParse(location.Session, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > session.Volumes.Count) return null;
        var volume = session.Volumes[number - 1];
        return volume.FreeBytes is { } free ? new FreeSpaceSearch(volume.Title, free, volume.OpenListings, volume.FreeSpaceSearched) : null;
    }

    /// <summary>
    /// The folder of a scanned volume closest to <paramref name="path"/> ('/'-separated, inside the volume): the path
    /// itself when the scan shows it, else its deepest ancestor that it shows (a scan leaves out folders with nothing
    /// deleted below them). Letter case is ignored, as NTFS, FAT, and exFAT ignore it; a live folder is preferred to a
    /// deleted one of the same name. Null before the volume was scanned.
    /// </summary>
    public Location? ClosestFolder(Location volume, string path)
    {
        if (volume.Scheme != Schemes.Recovery || !_sessions.TryGetValue(Key(volume), out var session) || session.Stale) return null;
        if (!int.TryParse(volume.Session, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > session.Volumes.Count) return null;
        var folder = session.Volumes[number - 1].Root;
        var segments = new List<string>();
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = folder.Children.Where(c => c.IsDirectory && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.IsDeleted).ThenBy(c => c.Name == name ? 0 : 1).FirstOrDefault();
            if (next is null) break;
            segments.Add(next.Ordinal > 0 ? next.Name + "\0" + next.Ordinal.ToString(CultureInfo.InvariantCulture) : next.Name);
            folder = next;
        }
        return volume.WithPath(string.Join('/', segments));
    }

    /// <summary>What searching a disk for deleted partitions involves: the space no partition holds, and whether it was searched.</summary>
    public sealed record DiskSearch(long Unpartitioned, bool Searched);

    /// <summary>Space in no partition smaller than this is left alone by the hint (partitions are aligned with room before them).</summary>
    private const long NoticeableGap = 4L * 1024 * 1024;

    /// <summary>
    /// The disk shown at <paramref name="location"/>, if it can be searched for deleted partitions: a disk image or a whole
    /// disk (not a volume) with noticeable space in no partition, already scanned. Null otherwise.
    /// </summary>
    public DiskSearch? DescribeDiskSearch(Location location) =>
        location.Scheme == Schemes.Recovery && _sessions.TryGetValue(Key(location), out var session) ? DescribeDiskSearch(session, location) : null;

    private DiskSearch? DescribeDiskSearch(Session session, Location location)
    {
        if (IsVolumeDevice(location)) return null;
        // The hint needs one gap large enough to matter; its size is all that the search reads (every gap of 64 KiB or
        // more, the aligned room before the first partition too: a 48 MiB disk with two 20 MiB partitions reads 8 MiB).
        var gaps = PartitionSearch.Gaps(session.Source.Length, session.Volumes.Select(v => (v.Offset, v.Length)));
        return gaps.Any(g => g.Length >= NoticeableGap) || session.DiskSearched
            ? new DiskSearch(gaps.Sum(g => g.Length), session.DiskSearched) : null;
    }

    /// <summary>
    /// How many items the scan lists at <paramref name="location"/>'s level: a source's volumes, or a volume's deleted items
    /// (all its files when its file system is lost as a whole); null before a scan. A host compares it before and after a
    /// deeper search to say what the search found.
    /// </summary>
    public int? ItemCount(Location location)
    {
        if (location.Scheme != Schemes.Recovery || !_sessions.TryGetValue(Key(location), out var session)) return null;
        if (location.Session is null) return session.Volumes.Count;
        if (!int.TryParse(location.Session, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > session.Volumes.Count) return null;
        var volume = session.Volumes[number - 1];
        return volume.WholeFileSystem ? Files(volume.Root) : Count(volume.Root);
    }

    /// <summary>The next listing of the location's source scans it again and searches all space in no partition for deleted partitions.</summary>
    public void SearchDisk(Location location)
    {
        if (location.Scheme == Schemes.Recovery && _sessions.TryGetValue(Key(location), out var session))
        {
            session.SearchDisk = true;
            session.Stale = true;
        }
    }

    /// <summary>The next listing of the location's source scans it again and searches its FAT volumes' free space too.</summary>
    public void SearchFreeSpace(Location location)
    {
        if (location.Scheme == Schemes.Recovery && _sessions.TryGetValue(Key(location), out var session))
        {
            session.SearchFreeSpace = true;
            session.Stale = true;
        }
    }

    /// <summary>The scan of the location's source: made once (it only reads), kept while the source is unchanged.</summary>
    private Session GetSession(Location location, CancellationToken ct, IEnumerationSink? sink = null)
    {
        string path = SourcePath(location);
        bool device = IsDevice(location);
        if (!device && !File.Exists(path)) throw new FileNotFoundException("The disk image no longer exists.", path);
        string? identity = device ? null : GetSourceIdentity(path);
        string? changeToken = device ? null : GetImageChangeToken(path);
        string key = Key(location, identity, changeToken);
        bool reuse = device || !string.IsNullOrEmpty(identity) && !string.IsNullOrEmpty(changeToken);
        void VerifyImageScan(IBlockSource scanned)
        {
            if (device || scanned is not ImageFileSource image) return;
            if (identity is not null && !string.Equals(GetSourceIdentity(path), identity, StringComparison.Ordinal))
                throw new IOException("The disk image changed while it was being scanned. Open it again.");
            if (changeToken is not null &&
                (image.CurrentChangeToken() != changeToken || GetImageChangeToken(path) != changeToken))
                throw new IOException("The disk image changed while it was being scanned. Open it again.");
        }
        void VerifySourceListing(IBlockSource scanned)
        {
            VerifyImageScan(scanned);
            if (device && scanned is IDevicePathGuard held && !held.IsCurrentDevicePath(path))
                throw new IOException("The selected device changed or was removed while its deleted items were listed. Select it again.");
        }
        Session? cached;
        if (reuse && _sessions.TryGetValue(key, out cached) && !cached.Stale)
        {
            VerifySourceListing(cached.Source);
            cached.Used = DateTime.UtcNow;
            return cached;
        }
        lock (_scanLock)
        {
            if (reuse && _sessions.TryGetValue(key, out cached))
            {
                if (cached.Stale)
                {
                    bool searchFreeSpace = cached.SearchFreeSpace, searchDisk = cached.SearchDisk;
                    cached.SearchFreeSpace = cached.SearchDisk = false;
                    try
                    {
                        var scanned = Scan(cached.Source, device, ct, searchFreeSpace, sink, searchDisk);
                        if (!device && cached.Source is ImageFileSource image) image.ObserveEfsProtection();
                        VerifySourceListing(cached.Source);
                        cached.Volumes = scanned;
                        cached.DiskSearched = searchDisk;
                        cached.Stale = false;
                    }
                    catch (OperationCanceledException) when (searchFreeSpace || searchDisk)
                    {
                        cached.Stale = false; // stopped: what the quick scan found stays
                        throw;
                    }
                }
                cached.Used = DateTime.UtcNow;
                return cached;
            }
            // An unidentified image is reopened for each content/listing request. Preserve the
            // user's pending/completed search mode, so fresh scans still contain those results.
            bool searchImageFreeSpace = false, searchImageDisk = false;
            if (!reuse && _sessions.TryGetValue(key, out cached))
            {
                searchImageFreeSpace = cached.SearchFreeSpace || cached.Volumes.Any(v => v.FreeSpaceSearched);
                searchImageDisk = cached.SearchDisk || cached.DiskSearched;
            }
            // An image that changed since its scan is scanned again; the old session goes.
            if (!device)
                foreach (var old in _sessions.Where(s => s.Key.StartsWith(Path.GetFullPath(path) + "|", PathUtil.SafetyComparison)).ToList())
                    if (_sessions.TryRemove(old.Key, out var stale)) stale.Dispose();
            if (device && !_pendingDeviceChoices.Remove(path))
                throw new UnauthorizedAccessException("A drive's deleted files are scanned only when you ask for it: right-click the drive or disk and choose Find deleted files, so that FileCat can first check that it may.");
            IBlockSource source = device
                ? _openedDevices.TryRemove(path, out var preopened) ? preopened
                : (OpenDevice ?? throw new NotSupportedException("Reading drives directly is not available here: make an image of the drive on another drive, then open the image."))
                    .Invoke(path, SourceName(location), ct)
                : new ImageFileSource(path, handle =>
                {
                    OpenedSourceIdentity.RequireMatch(handle, identity, GetOpenedSourceIdentity);
                    if (changeToken is not null && SourceChangeToken.FromHandle(handle) != changeToken)
                        throw new IOException("The disk image changed before it could be opened. Open it again.");
                });
            try
            {
                if (device && _deviceLengths.TryGetValue(path, out long chosen) && source.Length != chosen)
                    throw new IOException($"{SourceName(location)} is not the disk that was chosen: it now holds {source.Length:N0} bytes, not {chosen:N0}. " +
                                          "A disk plugged in meanwhile can take another one's place: choose it again from the list of drives.");
                if (device && _deviceIdentities.TryGetValue(path, out string? selectedIdentity) &&
                    (source is not IDeviceSelectionIdentity opened || !string.Equals(opened.SelectionIdentity, selectedIdentity, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException($"{SourceName(location)} is not the disk that was chosen: its device identity changed or could not be verified. Choose it again from the list of drives.");
                Action? verifyImageContent = null;
                if (!device && changeToken is not null && source is ImageFileSource image)
                {
                    // A held content reader needs this one identity query, not the provider and its other cached sessions.
                    Func<string, string?> getIdentity = GetSourceIdentity;
                    verifyImageContent = () =>
                    {
                        // Without a path identity we cannot distinguish an in-place rewrite from a rename that
                        // advanced the opened file's metadata token. Refuse changed-token reads in either case.
                        if (identity is null)
                        {
                            if (image.CurrentChangeToken() != changeToken)
                                throw new IOException("The disk image changed while its deleted content was being read. Open it again.");
                            return;
                        }
                        string? currentIdentity = getIdentity(path);
                        if (currentIdentity is null)
                            throw new IOException("The disk image's path identity cannot be verified while reading it.");
                        // A replaced path can leave this handle on the former file. Its change token may
                        // advance for a rename, so we cannot distinguish that from a later rewrite of the
                        // former file. Refuse the stale path rather than return unverified recovered bytes.
                        if (!string.Equals(currentIdentity, identity, StringComparison.Ordinal))
                            throw new IOException("The disk image no longer names the source being read. Open it again.");
                        if (image.CurrentChangeToken() != changeToken)
                            throw new IOException("The disk image changed while its deleted content was being read. Open it again.");
                    };
                }
                var volumes = Scan(source, device, ct, searchImageFreeSpace, sink, searchImageDisk);
                if (!device && source is ImageFileSource scannedImage) scannedImage.ObserveEfsProtection();
                VerifySourceListing(source);
                var session = new Session(source, volumes, device,
                    verifyImageContent, () => VerifySourceListing(source))
                { DiskSearched = searchImageDisk, ImageIdentity = identity, ImageToken = changeToken };
                _sessions[key] = session;
                while (_sessions.Count > MaxSessions)
                {
                    var oldest = _sessions.OrderBy(s => s.Value.Used).First();
                    if (_sessions.TryRemove(oldest.Key, out var evicted)) evicted.Dispose();
                }
                return session;
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }
    }

    private static IReadOnlyList<RecoveryVolume> Scan(IBlockSource source, bool device, CancellationToken ct, bool searchFreeSpace = false, IEnumerationSink? sink = null,
        bool searchDisk = false)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var volumes = RecoveryScanner.Scan(source, ct, new RecoveryScanOptions
        {
            SearchFreeSpace = searchFreeSpace,
            Progress = sink is null ? null : (done, total) => sink.ReportProgress(SearchProgress(done, total, clock.Elapsed)),
            SearchDisk = searchDisk,
            DiskProgress = sink is null ? null : (done, total) => sink.ReportProgress(SearchProgress(done, total, clock.Elapsed, "Searching for deleted partitions")),
        });
        if (device)
        {
            // Linux holds the device exclusively (terminal gate 1): nothing can mount it while the scan reads it.
            string warning = source is IExclusiveDeviceClaim { HoldsExclusiveClaim: true }
                ? "FileCat holds this device exclusively while it reads it: no file system on it can be mounted, so no FileCat and no other program writes files to it meanwhile. A program that writes to the raw device itself still could. Recover to another disk."
                : "This drive is in use while FileCat reads it: the operating system and other programs can change it at any moment, so this is a snapshot, and deleted files can be overwritten while you work. Recover to another disk, and write nothing to this one meanwhile.";
            foreach (var v in volumes) v.Warnings.Insert(0, warning);
        }
        return volumes;
    }

    /// <summary>"Searching free space: 40% (3 of 7.4 GiB), about 3 minutes left".</summary>
    internal static string SearchProgress(long done, long total, TimeSpan elapsed, string what = "Searching free space")
    {
        string text = $"{what}: {(total > 0 ? done * 100 / total : 100)}% ({RecoveryItem.Bytes(done)} of {RecoveryItem.Bytes(total)})";
        if (done <= 0 || done >= total || elapsed < TimeSpan.FromSeconds(3)) return text;
        double left = elapsed.TotalSeconds * (total - done) / done;
        return text + (left < 90 ? $", about {Math.Max(1, (int)Math.Round(left / 10) * 10)} seconds left" : $", about {(int)Math.Round(left / 60)} minutes left");
    }

    /// <summary>Reread: scans the source again (a drive keeps its approved helper session; an image is simply read again).</summary>
    public void Forget(Location location)
    {
        lock (_scanLock)
        {
            if (location.Scheme != Schemes.Recovery) return;
            if (IsDevice(location))
            {
                if (_sessions.TryGetValue(Key(location), out var session)) session.Stale = true;
                return;
            }
            string image = Path.GetFullPath(SourcePath(location));
            foreach (var s in _sessions.Where(s => s.Key.StartsWith(image + "|", PathUtil.SafetyComparison)).ToList())
                if (_sessions.TryRemove(s.Key, out var old)) old.Dispose();
        }
    }

    /// <summary>Retires cached sessions. Drives close immediately; active image readers release their source when closed.</summary>
    public void CloseAll()
    {
        lock (_scanLock)
        {
            foreach (var key in _sessions.Keys.ToList())
                if (_sessions.TryRemove(key, out var session)) session.Dispose();
            foreach (var key in _openedDevices.Keys.ToList())
                if (_openedDevices.TryRemove(key, out var opened)) opened.Dispose();
            _pendingDeviceChoices.Clear();
        }
    }
}
