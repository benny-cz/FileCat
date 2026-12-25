using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.FileSystem;

/// <summary>Information shown for a drive row.</summary>
public sealed record DriveTag(string RootPath, string? Label, DriveKind Kind, string? Format, long FreeBytes, long TotalBytes, bool Ready, string? RemoteName = null)
{
    /// <summary>The kind in words.</summary>
    [DisplayText]
    public string DriveType => NamesMsg.DriveKindName(Kind);

    /// <summary><see cref="DriveType"/>, for a longer text.</summary>
    public LocalizedText DriveTypeText => NamesMsg.DriveKindNameText(Kind);

    /// <summary>
    /// The free space the row's Size column shows ("120 GB free"), which sorting by size orders drives by (the row's own
    /// size is the capacity); -1 when it shows none: the drive is not ready, or its capacity could not be read.
    /// </summary>
    public long ShownFreeBytes => Ready && TotalBytes > 0 ? FreeBytes : -1;
}

/// <summary>
/// "This PC": the list of drives/volumes (mount points on Unix). Each drive is queried with its own
/// timeout so one hung network or removable drive cannot block the list (§6.3).
/// </summary>
public class ComputerProvider : ResourceProvider
{
    private static readonly TimeSpan DriveQueryTimeout = TimeSpan.FromSeconds(2);

    public override string Scheme => Schemes.Computer;

    /// <summary>The name of the list of drives: "This PC" on Windows, "Computer" elsewhere.</summary>
    public static LocalizedText PlaceName => FileSystemMsg.DriveListNameText(Loc.Host);

    public override string GetDisplayPath(Location location) => PlaceName;

    public override string GetDisplayName(Location location) => GetDisplayPath(location);

    public override Location? GetParent(Location location) => null;

    [return: Technical]
    public override string GetDeviceKey(Location location) => "computer";

    public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;

    public override LocalizedText ExplainUnavailable(Location location, LocationCapabilities capability) => capability switch
    {
        LocationCapabilities.Delete or LocationCapabilities.Recycle => FileSystemMsg.DrivesNotDeletedFromHereOpenText,
        LocationCapabilities.Rename => FileSystemMsg.DrivesNameItsLabelWhichItsText(),
        LocationCapabilities.MoveSource => FileSystemMsg.DrivesCannotMovedOpenDriveEnterText,
        LocationCapabilities.CreateDirectory or LocationCapabilities.CreateFile => FileSystemMsg.OpenDriveEnterToCreateFoldersText,
        LocationCapabilities.TransferTarget => FileSystemMsg.OpenDriveEnterToCopyMoveText,
        _ => base.ExplainUnavailable(location, capability),
    };

    public override bool TryParse(string text, Location? current, out Location? location)
    {
        var t = text.Trim();
        location = CatalogNames.Matches(t, FileSystemMsg.DriveListNameText(HostSystem.Windows))
            || CatalogNames.Matches(t, FileSystemMsg.DriveListNameText(Loc.Host)) || t.Equals("computer:", StringComparison.OrdinalIgnoreCase)
            ? new Location(Schemes.Computer, string.Empty)
            : null;
        return location is not null;
    }

    public override async Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
    {
        var drives = GetDriveRoots();
        var tasks = drives.Select(root => Task.Run(() => QueryListed(root), ct)).ToArray();
        for (int i = 0; i < drives.Count; i++)
        {
            DriveTag tag;
            try
            {
                if (await tasks[i].WaitAsync(DriveQueryTimeout, ct).ConfigureAwait(false) is not { } answered) continue;
                tag = answered;
            }
            catch (TimeoutException)
            {
                tag = new DriveTag(drives[i], null, DriveKind.NotResponding, null, -1, -1, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                tag = new DriveTag(drives[i], null, DriveKind.Unavailable, null, -1, -1, false);
            }
            var name = PathUtil.IsWindows ? drives[i].TrimEnd('\\') : drives[i];
            var e = new EntryData(name, EntryKind.Drive, tag.Ready ? tag.TotalBytes : -1)
            {
                Tag = tag,
                Flags = tag.Ready ? EntryFlags.None : EntryFlags.Unavailable,
            };
            sink.AddBatch([e]);
        }
    }

    /// <summary>
    /// The drives this list shows, each as it describes itself within <paramref name="budget"/>: a drive that takes
    /// longer (a dropped network share) is listed as not responding rather than holding up the caller.
    /// </summary>
    public async Task<IReadOnlyList<DriveTag>> QueryDrivesAsync(TimeSpan budget, CancellationToken ct)
    {
        var roots = GetDriveRoots();
        var tasks = roots.Select(root => Task.Run(() => QueryListed(root), ct)).ToArray();
        try
        {
            await Task.WhenAll(tasks).WaitAsync(budget, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Past the budget, or a drive failed: each one's own outcome is read below.
        }
        var tags = new List<DriveTag>(roots.Count);
        for (int i = 0; i < roots.Count; i++)
        {
            var task = tasks[i];
            if (task.IsCompletedSuccessfully)
            {
                if (task.Result is { } tag) tags.Add(tag);
            }
            else tags.Add(new DriveTag(roots[i], null, task.IsCompleted ? DriveKind.Unavailable : DriveKind.NotResponding, null, -1, -1, false));
        }
        return tags;
    }

    /// <summary>
    /// A drive's description, or null for a Unix mount point that is not one to list: not a folder (a file bound over
    /// another), or memory-backed scratch space (tmpfs). Runs in its own task: statfs can hang on a dead network mount.
    /// </summary>
    private DriveTag? QueryListed(string root)
    {
        if (PathUtil.IsWindows) return QueryDrive(root);
        if (!Directory.Exists(root)) return null;
        // The sandbox's own top folder is in memory: its size says nothing about the system's disk.
        if (root == "/" && Platform.FlatpakSandbox.IsActive) return new DriveTag(root, FileSystemMsg.FlatpakOfFileCat, DriveKind.Ram, null, -1, -1, true);
        var tag = QueryDrive(root);
        return tag.Kind == DriveKind.Ram && root != "/" ? null : tag;
    }

    /// <summary>The roots this list shows now (drive letters, or mount points on Unix); no drive is queried.</summary>
    public IReadOnlyList<string> CurrentRoots() => GetDriveRoots();

    protected virtual IReadOnlyList<string> GetDriveRoots()
    {
        try
        {
            var roots = DriveInfo.GetDrives().Select(d => d.Name);
            if (PathUtil.IsWindows) return roots.ToList();
            return (Platform.FlatpakSandbox.IsActive
                ? SandboxRoots(roots, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), MountPoints.IsWholeVolume)
                : roots.Where(IsRealMount)).ToList();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    /// <summary>Unix: "/" and the places where volumes are mounted, not the pseudo file systems.</summary>
    internal static bool IsRealMount(string root) => root == "/" || VolumePlaces.Any(place => root.StartsWith(place, StringComparison.Ordinal));

    // Fedora and Arch mount removable drives in /run/media. Image-based systems keep /home and /mnt in /var.
    [Technical]
    private static readonly string[] VolumePlaces = ["/media", "/run/media", "/mnt", "/var/mnt", "/Volumes", "/home", "/var/home"];

    /// <summary>
    /// The mounts to list in FileCat's Flatpak. Its sandbox mounts single folders of the system's volume, /mnt and /media among
    /// them. The one with the home folder stands for that volume, wherever that is (below /var on image-based systems); the
    /// rest would list it again.
    /// </summary>
    internal static IEnumerable<string> SandboxRoots(IEnumerable<string> roots, string homeFolder, Func<string, bool> isWholeVolume)
    {
        var mounts = roots.ToList();
        // HOME can be named through a link, as /home is on image-based systems: the mount is where that leads.
        string home = MountPoints.LongestPrefix(mounts, UnixFiles.RealPath(homeFolder) ?? homeFolder);
        return mounts.Where(root => root == "/" || root == home || IsRealMount(root) && isWholeVolume(root));
    }

    protected virtual DriveTag QueryDrive(string root)
    {
        var d = new DriveInfo(root);
        var kind = KindOf(d.DriveType);
        if (!d.IsReady) return new DriveTag(root, null, kind, null, -1, -1, false);
        string? label = null, format = null;
        long free = -1, total = -1;
        try { label = d.VolumeLabel; } catch (Exception) { }
        try { format = d.DriveFormat; } catch (Exception) { }
        try { free = d.AvailableFreeSpace; total = d.TotalSize; } catch (Exception) { }
        return new DriveTag(root, label, kind, format, free, total, true);
    }

    internal static DriveKind KindOf(DriveType type) => type switch
    {
        DriveType.NoRootDirectory => DriveKind.NoRootDirectory,
        DriveType.Removable => DriveKind.Removable,
        DriveType.Fixed => DriveKind.Fixed,
        DriveType.Network => DriveKind.Network,
        DriveType.CDRom => DriveKind.CDRom,
        DriveType.Ram => DriveKind.Ram,
        _ => DriveKind.Unknown,
    };

    public override Location? GetChildLocation(Location parent, in EntryData entry)
    {
        if (entry.Kind != EntryKind.Drive || entry.Has(EntryFlags.Unavailable)) return null;
        var root = entry.Tag is DriveTag t ? t.RootPath : entry.Name + Path.DirectorySeparatorChar;
        return Location.FileSystem(root);
    }

    public override string? GetNameInParent(Location location) => null;
}
