using Avalonia.Platform.Storage;
using FileCat.App.Services;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Recovery;
using FileCat.Recovery.Unix;

namespace FileCat.App.ViewModels;

/// <summary>
/// Integrated recovery (plan §17, P10): the deleted items of a disk image, a drive, or a whole disk (read by FileCat
/// itself when it runs as administrator, otherwise through the administrator helper), browsed and recovered like any
/// folder. A whole disk also shows partitions that were deleted, or whose table was lost (D-46). A scan opens in a tab of
/// its own, so the panels stay where they are and the other panel remains the place to recover to.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>File systems whose deleted items a scan finds, as Windows, Linux, and macOS name them.</summary>
    private static readonly string[] RecoverableFormats = ["NTFS", "FAT", "FAT12", "FAT16", "FAT32", "exFAT", .. UnixDisks.RecoverableTypes];

    private static bool IsRecoverableDrive(DriveTag drive) =>
        drive.Ready && drive.DriveType is "Fixed" or "Removable" && drive.Format is { } format && RecoverableFormats.Contains(format, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Recover deleted files (plan §17): asks what to scan, a drive or a disk image, with the drive of this panel's folder
    /// (or the drive or image under the cursor) already chosen, and shows the scan in a new tab. Inside a scan of a FAT
    /// volume it also offers to search that volume's free space.
    /// </summary>
    private async Task FindDeletedAsync()
    {
        var tab = ActiveTab;
        var panel = Workspace.ActivePanel;
        if (tab?.Location is null || panel is null) return;
        var location = tab.Location;
        var icons = Services.Icons;
        var choices = new List<(ChoiceItem Item, Func<Task> Run)>();
        int selected = -1;
        if (location.Scheme == Schemes.Recovery)
        {
            // What a scan can still do here: search a FAT volume's free space, or the disk's space in no partition.
            if (Services.Recovery.DescribeFreeSpaceSearch(location) is { Searched: false } search)
            {
                selected = choices.Count;
                choices.Add((new ChoiceItem("Search this volume's free space",
                    $"{search.Volume}: reads its {Formatters.SizeWithUnit(search.FreeBytes)} of free space for deleted folders' contents that FAT no longer points to"),
                    () => SearchFreeSpaceAsync(tab, location)));
            }
            if (Services.Recovery.DescribeDiskSearch(location) is { Searched: false } disk)
            {
                if (selected < 0) selected = choices.Count;
                choices.Add((new ChoiceItem("Search this disk for deleted partitions",
                    $"Reads all {Formatters.SizeWithUnit(disk.Unpartitioned)} that lie in no partition, a megabyte at a time, for partitions that were deleted or whose table was lost"),
                    () => SearchDiskAsync(tab, location)));
            }
        }
        bool hasFocus = tab.Listing.TryGetFocused(out var focused);
        if (hasFocus && focused.Kind == EntryKind.File && DiskImages.IsImageName(focused.Name) && tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath is { } image)
        {
            if (selected < 0) selected = choices.Count;
            var entry = focused;
            var folder = Location.FileSystem(Path.GetDirectoryName(image)!);
            choices.Add((new ChoiceItem(Path.GetFileName(image), "The disk image under the cursor", "image") { Icon = () => icons.GetIcon(entry, folder) },
                () => OpenImageScanAsync(panel, image)));
        }
        if (OperatingSystem.IsWindows())
        {
            string? focusedDrive = hasFocus && focused.Kind == EntryKind.Drive && focused.Tag is DriveTag d ? d.RootPath : null;
            string? here = location.IsFileSystem ? Path.GetPathRoot(location.Path) : null;
            int preferred = -1;
            foreach (var drive in await RecoverableDrivesAsync())
            {
                bool isHere = string.Equals(drive.RootPath, here, StringComparison.OrdinalIgnoreCase);
                bool isFocused = string.Equals(drive.RootPath, focusedDrive, StringComparison.OrdinalIgnoreCase);
                if (isFocused || isHere && preferred < 0) preferred = choices.Count;
                var row = new EntryData(drive.RootPath.TrimEnd('\\'), EntryKind.Drive) { Tag = drive };
                string? folder = isHere ? location.Path : null;
                choices.Add((new ChoiceItem(DriveName(drive), RecoveryDriveDetail(drive), isHere ? "this folder's drive" : isFocused ? "under the cursor" : null)
                    { Icon = () => icons.GetIcon(row) }, () => FindDeletedOnDriveAsync(panel, drive, folder)));
            }
            if (selected < 0) selected = preferred;
            // Whole disks: their partitions, and the ones that were deleted or that Windows cannot read.
            foreach (var disk in await Task.Run(FileCat.Platform.Windows.Recovery.DeviceTopology.Disks))
            {
                var row = new EntryData(DiskName(disk), EntryKind.Drive) { Tag = new DriveTag(disk.Device, disk.Model, IsRemovable(disk) ? "Removable" : "Fixed", null, -1, disk.Length, true) };
                choices.Add((new ChoiceItem(DiskName(disk), DiskDetail(disk)) { Icon = () => icons.GetIcon(row) }, () => FindDeletedOnDiskAsync(panel, disk)));
            }
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            // Mounted FAT, exFAT, and NTFS volumes (this folder's chosen), then whole disks (D-47).
            var devices = await Task.Run(UnixDisks.List);
            string? here = location.IsFileSystem ? location.Path : null;
            string? focusedMount = hasFocus && focused.Kind == EntryKind.Drive && focused.Tag is DriveTag d ? d.RootPath : null;
            int preferred = -1;
            foreach (var volume in devices.Where(IsRecoverableVolume))
            {
                string mount = volume.MountPoints[0];
                bool isHere = here is not null && volume.MountPoints.Any(m => Holds(m, here));
                bool isFocused = volume.MountPoints.Contains(focusedMount);
                if (isFocused || isHere && preferred < 0) preferred = choices.Count;
                var row = new EntryData(mount, EntryKind.Drive) { Tag = new DriveTag(mount, null, volume.Removable ? "Removable" : "Fixed", volume.FileSystem, -1, volume.Length, true) };
                string? folder = isHere ? here : null;
                choices.Add((new ChoiceItem(mount, $"{volume.FileSystem} · {Formatters.SizeWithUnit(volume.Length)}{(volume.Bus.Length > 0 ? " " + volume.Bus : "")} · {volume.Name}",
                    isHere ? "this folder's drive" : isFocused ? "under the cursor" : null) { Icon = () => icons.GetIcon(row) }, () => FindDeletedOnUnixDeviceAsync(panel, volume, folder)));
            }
            if (selected < 0) selected = preferred;
            foreach (var disk in devices.Where(IsWholeSourceChoice))
            {
                var row = new EntryData(disk.Name, EntryKind.Drive) { Tag = new DriveTag(disk.Device, disk.Model, disk.Removable ? "Removable" : "Fixed", null, -1, disk.Length, true) };
                var parts = devices.Where(v => v.Disk == disk.Device).ToList();
                string mounted = string.Join(", ", parts.SelectMany(v => v.MountPoints).Concat(disk.MountPoints));
                string detail = $"{(disk.IsLayeredVolume ? "Mapped source" : "Whole disk")}, {Formatters.SizeWithUnit(disk.Length)}{(disk.Bus.Length > 0 ? " " + disk.Bus : "")} · " +
                                (mounted.Length > 0 ? "mounted at " + mounted : disk.IsLayeredVolume ? "not mounted" : parts.Count == 0 ? "no partitions" : "nothing mounted") + " · also finds deleted partitions";
                choices.Add((new ChoiceItem($"{(disk.IsLayeredVolume ? "Mapped source" : "Disk")} {disk.Name}" + (disk.Model is null ? "" : ": " + disk.Model), detail) { Icon = () => icons.GetIcon(row) },
                    () => FindDeletedOnUnixDeviceAsync(panel, disk, null)));
            }
        }
        choices.Add((new ChoiceItem("Disk image file…", "Choose a raw .img, .dd, or .bin file, or a fixed .vhd, on any drive"), () => ChooseImageAsync(panel, location)));
        var r = await Dialogs.ChooseAsync(new ChoiceOptions("Recover deleted files", choices.Select(c => c.Item).ToList())
        {
            SelectedIndex = Math.Max(0, selected),
            Icons = icons,
            Hint = "Where were the files deleted? · Enter scans it; nothing there is changed · Esc closes",
        });
        if (r.Index < 0 || r.Index >= choices.Count) return;
        await choices[r.Index].Run();
    }

    /// <summary>"Disk 4: Kingston XS1000".</summary>
    private static string DiskName(FileCat.Platform.Windows.Recovery.PhysicalDisk disk) =>
        $"Disk {disk.Number}" + (disk.Model is null ? "" : ": " + disk.Model);

    private static bool IsRemovable(FileCat.Platform.Windows.Recovery.PhysicalDisk disk) => disk.Removable || disk.Bus is "USB" or "SD card" or "MMC";

    private static string DiskDetail(FileCat.Platform.Windows.Recovery.PhysicalDisk disk)
    {
        string size = Formatters.SizeWithUnit(disk.Length) + (disk.Bus.Length > 0 ? " " + disk.Bus : "");
        string drives = disk.Drives.Count == 0 ? "no drives" : (disk.Drives.Count == 1 ? "drive " : "drives ") + string.Join(", ", disk.Drives);
        string system = HoldsWindows(disk) ? " · Windows runs from it" : "";
        return $"Whole disk, {size} · {drives}{system} · also finds deleted partitions and ones Windows cannot read";
    }

    private static bool HoldsWindows(FileCat.Platform.Windows.Recovery.PhysicalDisk disk) =>
        disk.Drives.Contains(Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase);

    /// <summary>"D: Data", or "D:" for a drive without a label.</summary>
    private static string DriveName(DriveTag drive) =>
        drive.RootPath.TrimEnd('\\') + (string.IsNullOrWhiteSpace(drive.Label) ? "" : " " + drive.Label!.Trim());

    private static string RecoveryDriveDetail(DriveTag drive)
    {
        string kind = drive.DriveType == "Removable" ? "removable drive" : "drive";
        string detail = $"{drive.Format} · {Formatters.SizeWithUnit(drive.TotalBytes)} {kind}";
        return string.Equals(Path.GetPathRoot(Environment.SystemDirectory), drive.RootPath, StringComparison.OrdinalIgnoreCase)
            ? detail + " · Windows runs from it and keeps writing to it"
            : detail;
    }

    /// <summary>The drives a scan can read (local NTFS, FAT, and exFAT), each as it describes itself within a moment.</summary>
    private async Task<IReadOnlyList<DriveTag>> RecoverableDrivesAsync()
    {
        if (Services.Providers.For(new Location(Schemes.Computer, string.Empty)) is not ComputerProvider computer) return [];
        var drives = await computer.QueryDrivesAsync(TimeSpan.FromMilliseconds(700), CancellationToken.None);
        return drives.Where(IsRecoverableDrive).ToList();
    }

    /// <summary>What the context menu offers for the item under the cursor: a scan of this drive or image, or nothing.</summary>
    public string? RecoveryOfferForFocus()
    {
        var tab = ActiveTab;
        if (tab?.Location is null || !tab.Listing.TryGetFocused(out var f)) return null;
        if (f.Kind == EntryKind.Drive && f.Tag is DriveTag drive && Services.Recovery.OpenDevice is not null && IsRecoverableDrive(drive)) return "Recover deleted files from this drive…";
        if (f.Kind == EntryKind.File && tab.Location.IsFileSystem && DiskImages.IsImageName(f.Name)) return "Recover deleted files from this disk image…";
        return null;
    }

    /// <summary>The context menu's recovery: straight to the scan of the drive or image under the cursor.</summary>
    public async void RecoverFromFocus()
    {
        try
        {
            var tab = ActiveTab;
            var panel = Workspace.ActivePanel;
            if (tab?.Location is null || panel is null || RecoveryOfferForFocus() is null || !tab.Listing.TryGetFocused(out var f)) return;
            if (f.Kind == EntryKind.Drive && f.Tag is DriveTag drive)
            {
                if (OperatingSystem.IsWindows()) await FindDeletedOnDriveAsync(panel, drive, null);
                else if (await Task.Run(UnixDisks.List) is var devices && devices.FirstOrDefault(v => IsRecoverableVolume(v) && v.MountPoints.Contains(drive.RootPath)) is { } volume)
                    await FindDeletedOnUnixDeviceAsync(panel, volume, null);
                else Notify($"{drive.RootPath} is not a local volume FileCat can read directly.", true);
            }
            else if (tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath is { } image) await OpenImageScanAsync(panel, image);
        }
        catch (Exception ex)
        {
            AppLog.Error("Recover deleted files failed", ex);
            Notify("Recover deleted files failed: " + ex.Message, true);
        }
    }

    /// <summary>The Windows context menu's recovery: the scan of that disk image, in a new tab of the active panel.</summary>
    public async void RecoverImage(string image)
    {
        try
        {
            if (Workspace.ActivePanel is { } panel) await OpenImageScanAsync(panel, image);
        }
        catch (Exception ex)
        {
            AppLog.Error("Recover deleted files failed", ex);
            Notify("Recover deleted files failed: " + ex.Message, true);
        }
    }

    private async Task ChooseImageAsync(PanelViewModel panel, Location current)
    {
        var top = View.TopLevel;
        if (top is null) return;
        var start = current.IsFileSystem ? await top.StorageProvider.TryGetFolderFromPathAsync(current.Path) : null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Disk image to recover deleted files from",
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = [new FilePickerFileType("Disk images") { Patterns = DiskImages.Extensions.Select(e => "*" + e).ToArray() }, FilePickerFileTypes.All],
        });
        if (files.Count == 0) return;
        if (files[0].TryGetLocalPath() is not { } image)
        {
            Notify("Choose a disk image on a drive of this computer.", true);
            return;
        }
        await OpenImageScanAsync(panel, image);
    }

    /// <summary>A disk image's deleted items in a new tab: its only volume directly, or the list of its volumes.</summary>
    private async Task OpenImageScanAsync(PanelViewModel panel, string image)
    {
        int volumes, lost;
        try
        {
            (volumes, lost) = await Task.Run(() =>
            {
                using var source = new ImageFileSource(image);
                // The table's volumes, and the ones found where partitions usually start (deleted, or a lost table).
                var listed = PartitionTable.Find(source, []);
                int found = PartitionSearch.Quick(source, listed, CancellationToken.None).Count;
                return (listed.Count + found, found + listed.Count(s => s.Lost));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify($"\"{Path.GetFileName(image)}\" cannot be read as a disk image: {ex.Message}", true);
            return;
        }
        panel.OpenTab(RecoveryProvider.ForImage(image, volumes == 1 ? 1 : null));
        Notify(volumes == 0
            ? $"\"{Path.GetFileName(image)}\" shows no partition table and no NTFS, FAT, or exFAT file system where partitions usually start. Recover deleted files in its tab searches all of it for deleted partitions."
            : lost > 0
                ? $"{(lost == 1 ? "A partition" : $"{lost} partitions")} that the partition table no longer lists {(lost == 1 ? "was" : "were")} found: {(volumes == 1 ? "its files are" : "the image's partitions are")} in a new tab. Mark what to recover and copy it (F5) to a folder on another drive."
                : "The deleted items are in a new tab: mark what to recover and copy it (F5) to a folder on another drive.", volumes == 0);
    }

    /// <summary>
    /// Search free space, inside a recovery view: the scan read what the file system records; this also reads the
    /// volume's free space once for deleted folders' lists of contents that FAT no longer points to.
    /// </summary>
    private async Task SearchFreeSpaceAsync(TabViewModel tab, Location location)
    {
        var search = Services.Recovery.DescribeFreeSpaceSearch(location);
        if (search is null)
        {
            Notify(location.Session is null
                ? "Open a volume first: its free space can then be searched for more deleted items."
                : "Only FAT volumes lose track of deleted folders' contents; this volume's scan already shows all it records.", true);
            return;
        }
        if (search.Searched)
        {
            Notify("This volume's free space was searched already.");
            return;
        }
        string open = search.OpenListings > 0
            ? $" {search.OpenListings} deleted folder{(search.OpenListings == 1 ? "'s list" : "s' lists")} of contents may go on there."
            : "";
        string text = $"The scan read what the file system records. Searching free space also reads all {Formatters.SizeWithUnit(search.FreeBytes)} of free space on {search.Volume}, " +
                      "once and in order, for deleted folders' lists of contents that FAT no longer points to." + open +
                      " That takes minutes on a USB stick and longer on large drives; nothing is written, and Esc stops it.";
        if (!await Dialogs.ConfirmReviewAsync("Search free space", text,
            [$"Read {Formatters.SizeWithUnit(search.FreeBytes)} of free space on {Formatters.SafeName(search.Volume)}",
             "Read-only search; it may take minutes or longer", "Esc stops the search"], "Search")) return;
        Services.Recovery.SearchFreeSpace(location);
        tab.Refresh();
    }

    internal Func<bool, bool> HasWindowsRecoveryBroker { get; set; } =
        static portable => FileCat.Platform.Windows.Elevation.ElevationBroker.Locate(portable, out _) is not null;

    /// <summary>Why drives cannot be scanned here, or null when they can (FileCat runs as administrator, or its helper can ask).</summary>
    private string? DriveScanProblem()
    {
        if (Services.Recovery.OpenDevice is null)
            return "Scanning drives directly is not available here. Make an image of the drive on another drive (for example with dd), then recover deleted files from the image.";
        if (!OperatingSystem.IsWindows()) return null; // the system asks for approval when the drive is opened
        if (WindowsTokenAuthority.IsHighIntegrity || HasWindowsRecoveryBroker(Services.Paths.IsPortable)) return null;
        return $"Reading a drive needs administrator rights, and {(Services.Paths.IsPortable ? "portable FileCat" : "this FileCat build")} has no installed helper to ask Windows for them. " +
               "Choose Tools → Open FileCat as administrator and close this window before scanning a drive. You can also recover from a disk image.";
    }

    /// <summary>
    /// A drive: after a confirmation, its scan opens in a new tab (read by FileCat itself when it runs as administrator,
    /// otherwise through the helper, which Windows asks to approve). With <paramref name="folder"/>, the tab then goes to
    /// that folder, or as close to it as the scan goes.
    /// </summary>
    internal async Task FindDeletedOnDriveAsync(PanelViewModel panel, DriveTag drive, string? folder, Func<bool?>? otherProcesses = null,
        string? expectedIdentity = null, string? expectedDevice = null)
    {
        if (drive.DriveType is "Network" or "CD-ROM" or "CDRom" || !drive.Ready)
        {
            Notify($"{drive.RootPath} cannot be scanned for deleted files: only local drives with NTFS, FAT, or exFAT can.", true);
            return;
        }
        string? device = FileCat.Platform.Windows.Recovery.DeviceTopology.VolumeDevice(drive.RootPath);
        if (device is null)
        {
            Notify($"{drive.RootPath} is not a local volume FileCat can read directly.", true);
            return;
        }
        if (expectedDevice is not null && !string.Equals(device, expectedDevice, StringComparison.OrdinalIgnoreCase))
        {
            Notify("The selected volume changed. Select the drive again.", true);
            return;
        }
        // Retain the selected volume's physical interface before the confirmation/administrator wait.
        // A volume GUID and disk number can both be reused by a cloned replacement meanwhile.
        var selectedDisk = await Task.Run(() =>
        {
            var numbers = FileCat.Platform.Windows.Recovery.DeviceTopology.DisksOf(device);
            return numbers is { Count: 1 }
                ? FileCat.Platform.Windows.Recovery.DeviceTopology.Disks().SingleOrDefault(d => d.Number == numbers[0])
                : null;
        });
        string? selectedIdentity = FileCat.Platform.Windows.Recovery.SelectedDiskInterfaceSource.VolumeSelectionIdentity(selectedDisk);
        if (selectedIdentity is null)
        {
            Notify($"{drive.RootPath} cannot be scanned: Windows did not provide one backing disk interface and identity FileCat can verify when it opens the volume. Select the drive again.", true);
            return;
        }
        if (expectedIdentity is not null && !string.Equals(selectedIdentity, expectedIdentity, StringComparison.Ordinal))
        {
            Notify("The selected drive’s backing disk changed. Select the drive again.", true);
            return;
        }
        string name = $"drive {drive.RootPath.TrimEnd('\\')}" + (string.IsNullOrWhiteSpace(drive.Label) ? "" : $" ({drive.Label})");
        if (DriveScanProblem() is { } problem)
        {
            await OfferAdministratorRecoveryAsync(problem, name, new(AdministratorTaskKind.RecoveryVolume)
            { Paths = [drive.RootPath], Device = device, Detail = selectedIdentity, Context = folder });
            return;
        }
        bool system = string.Equals(Path.GetPathRoot(Environment.SystemDirectory), drive.RootPath, StringComparison.OrdinalIgnoreCase);
        var safety = await Task.Run(() => CheckDiskSafety(device, name, otherProcesses: otherProcesses));
        if (safety.Refusal is not null)
        {
            await RefuseScanAsync(safety);
            return;
        }
        string how = WindowsTokenAuthority.IsHighIntegrity
            ? "FileCat runs as administrator and reads the drive itself, only reading: FileCat changes nothing on it. "
            : "Windows asks for administrator approval, and FileCat's helper then only reads the drive: FileCat changes nothing on it. ";
        // A drive with a letter is mounted: Windows writes its own pending changes to it, sooner while it is read (release
        // plan V09's trace of the system drive: NTFS wrote its metadata out as FileCat read the volume).
        string text = $"Scan {name} for deleted files? " + how +
                      (system ? "Windows runs from this drive and keeps writing to it, so deleted files can be overwritten at any moment; for the best chance, image the drive from another computer. "
                       : "Windows keeps it mounted and may still write its own pending changes to it while FileCat reads; for the best chance, scan it while nothing else uses it, or image it. ") +
                      safety.HeldOff +
                      "The scan opens in a new tab. Recover files to another disk, and write nothing to this one meanwhile.";
        if (!await EnterDeviceScanAsync(device, name)) return;
        HoldOff(safety);
        if (!await Dialogs.ConfirmReviewAsync("Recover deleted files", text,
            [$"Source: {Formatters.SafeName(name)}", "FileCat only reads the drive; Windows may still write to a mounted drive",
             "Recover files to another disk; write nothing to this one"], "Scan"))
        {
            ReleaseHoldOff();
            return;
        }
        if (!await RecheckDeviceSafetyAsync(device, name, otherProcesses)) return;
        _deviceScanned = true;
        // Off the UI thread: the provider's lock waits while a scan in another tab runs.
        var root = await Task.Run(() => Services.Recovery.ForDevice(device, name, 1, identity: selectedIdentity));
        var scan = panel.OpenTab(root);
        if (folder is not null && folder.Length > drive.RootPath.Length)
            GoToFolderWhenScanned(scan, root, folder[drive.RootPath.Length..].Replace('\\', '/').Trim('/'));
    }

    /// <summary>
    /// A whole disk: after a confirmation, its scan opens in a new tab with the disk's partitions, those found where no
    /// partition is listed (deleted, or a lost table), and those whose first sector is damaged, read from a backup.
    /// </summary>
    internal async Task FindDeletedOnDiskAsync(PanelViewModel panel, FileCat.Platform.Windows.Recovery.PhysicalDisk disk, Func<bool?>? otherProcesses = null)
    {
        string? selectedIdentity = FileCat.Platform.Windows.Recovery.SelectedDiskInterfaceSource.WholeDiskSelectionIdentity(disk);
        string? interfacePath = disk.InterfacePath;
        if (selectedIdentity is null || interfacePath is null)
        {
            Notify($"Disk {disk.Number} cannot be scanned: Windows did not provide a device interface and identity FileCat can verify when it opens the disk.", true);
            return;
        }
        string name = $"disk {disk.Number}" + (disk.Model is null ? "" : $" ({disk.Model})");
        if (DriveScanProblem() is { } problem)
        {
            await OfferAdministratorRecoveryAsync(problem, name, new(AdministratorTaskKind.RecoveryDisk)
            { Device = interfacePath, Detail = selectedIdentity });
            return;
        }
        bool system = HoldsWindows(disk);
        // Admission must follow the selected interface that the reader will open, not a reusable disk number.
        var safety = await Task.Run(() => CheckDiskSafety(interfacePath, name, otherProcesses: otherProcesses));
        if (safety.Refusal is not null)
        {
            await RefuseScanAsync(safety);
            return;
        }
        string how = WindowsTokenAuthority.IsHighIntegrity
            ? "FileCat runs as administrator and reads the disk itself, only reading: FileCat changes nothing on it. "
            : "Windows asks for administrator approval, and FileCat's helper then only reads the disk: FileCat changes nothing on it. ";
        string text = $"Scan {name} for deleted files? The scan lists the disk's partitions, and looks where partitions usually start for ones that were deleted or whose table was lost. " + how +
                      (system ? "Windows runs from this disk and keeps writing to it, so deleted files can be overwritten at any moment; for the best chance, image the disk from another computer. "
                       : disk.Drives.Count > 0 ? $"Windows keeps its drives mounted ({string.Join(", ", disk.Drives)}) and may still write its own pending changes to them while FileCat reads; for the best chance, take them offline in Disk Management first (the disk stays in this list). " : "") +
                      safety.HeldOff +
                      "The scan opens in a new tab. Recover files to another disk, and write nothing to this one meanwhile.";
        if (!await EnterDeviceScanAsync(interfacePath, name)) return;
        HoldOff(safety);
        if (!await Dialogs.ConfirmReviewAsync("Recover deleted files", text,
            [$"Source: {Formatters.SafeName(name)}", "FileCat only reads the disk; mounted Windows drives may still be written to",
             "Recover files to another disk; write nothing to this one"], "Scan"))
        {
            ReleaseHoldOff();
            return;
        }
        if (!await RecheckDeviceSafetyAsync(interfacePath, name, otherProcesses)) return;
        _deviceScanned = true;
        // Open the selected PnP link, not its reusable PhysicalDrive number; then compare the held handle's identity. Off the
        // UI thread: the provider's lock waits while a scan in another tab runs.
        var diskRoot = await Task.Run(() => Services.Recovery.ForDevice(interfacePath, name, length: disk.Length, identity: selectedIdentity));
        panel.OpenTab(diskRoot);
        Notify("The disk's partitions are in a new tab, lost ones marked as such: open one, mark what to recover, and copy it (F5) to a folder on another disk.");
    }

    private async Task OfferAdministratorRecoveryAsync(string problem, string source, AdministratorTask task)
    {
        if (Services.Recovery.OpenDevice is null || !CanRequestAdministratorTask)
        {
            Notify(problem, true);
            return;
        }
        await RequestAdministratorTaskAsync(task, "Review recovery as administrator",
            $"Carry {Formatters.SafeName(source)} into the administrator window. Close the original FileCat window before starting the scan.");
    }

    /// <summary>
    /// Whether a device's scan can leave its disk alone (release plan V09, I09), worked out before anything is shown:
    /// <see cref="Refusal"/> says why it cannot (with <see cref="Command"/>, the way to start FileCat that can); otherwise
    /// what FileCat holds off while the scan is open, since the Shell and gpg write into folders of the user's on that disk.
    /// </summary>
    internal sealed record DiskSafety(string? Refusal, string? Command, bool PauseShellPictures, bool PauseSignatures)
    {
        /// <summary>What the confirmation says FileCat holds off while the scan is open.</summary>
        public string HeldOff => (PauseShellPictures, PauseSignatures) switch
        {
            (true, true) => "While the scan is open, FileCat asks Windows for no file pictures and runs no GnuPG checks: both write into folders on this disk. ",
            (true, false) => "While the scan is open, FileCat asks Windows for no file pictures: Windows writes them into a cache on this disk. ",
            (false, true) => "While the scan is open, FileCat runs no GnuPG checks: gpg writes into its folder on this disk. ",
            _ => "",
        };
    }

    /// <summary>
    /// FileCat writes to its own folders while it works (settings, history, logs, journals, caches, scratch, the helper's
    /// exchange), and each write can land where deleted files still lie. A warning followed by such writes would not keep
    /// them safe, so a device whose disk holds any of those folders, or where that cannot be told, is not scanned at all.
    /// A FileCat started with its files elsewhere (--data) also waits for the usual one to be closed when that one's files
    /// are on the disk.
    /// </summary>
    internal DiskSafety CheckDiskSafety(string device, string name, string? baseDirectory = null, Func<bool?>? otherProcesses = null)
    {
        var shares = Services.Recovery.SharesDisk;
        bool? Shares(string folder) => shares?.Invoke(device, folder);
        (List<string> Known, List<string> Unknown) Check(IEnumerable<(string What, string Folder)> folders)
        {
            var known = new List<string>();
            var unknown = new List<string>();
            foreach (var group in folders.GroupBy(f => f.What))
            {
                var answers = group.Select(f => Shares(f.Folder)).ToList();
                string shown = $"{group.Key} ({group.First().Folder})";
                if (answers.Contains(true)) known.Add(shown);
                else if (answers.Contains(null)) unknown.Add(shown);
            }
            return (known, unknown);
        }
        IEnumerable<(string What, string Folder)> OwnWriteFolders()
        {
            foreach (var folder in AppStartupWritePlan.ForSelected(Services.Paths).WriteFolders) yield return folder;
            if (SingleInstance.ExtraWriteFolder is { } ipc) yield return ("the instance connection", ipc);
        }
        var (own, unsure) = Check(OwnWriteFolders());
        if (own.Count > 0 || unsure.Count > 0)
        {
            string command = DataCommand(SuggestedDataFolder(device) ?? (OperatingSystem.IsWindows() ? @"X:\FileCat data" : "/media/USB/FileCat data"));
            string refusal = $"FileCat does not scan {name}. " +
                             (own.Count > 0 ? $"It keeps files of its own on that disk and writes to them while it works, and each write can land where deleted files still lie: {string.Join("; ", own)}. " : "") +
                             (unsure.Count > 0 ? $"It cannot tell whether these files of its own, which it writes to while it works, are on that disk: {string.Join("; ", unsure)}. " : "") +
                             "\n\nTo recover from that disk, close FileCat and start it with all of its files in a folder on another disk (a USB stick, say), then scan the disk there and recover to another disk:\n\n" +
                             command + "\n\nSafer still: make an image of the disk from another computer, and recover from the image.";
            return new DiskSafety(refusal, command, false, false);
        }
        string? profile = App.StartupOptions.Profile;
        if ((otherProcesses ?? RecoveryProcessCensus.OtherFileCatRunning)() != false)
            return new DiskSafety($"FileCat does not scan {name} yet: other FileCat processes may still write to this disk. " +
                                  "Close other FileCat windows, wait for their helpers to finish, then ask for the scan again. " +
                                  "If none are open, check that process information is accessible.", null, false, false);
        if (Services.Paths.DataRoot is not null)
        {
            if (SingleInstance.UsualProfiles(profile, baseDirectory) is not { } profiles)
                return new DiskSafety($"FileCat does not scan {name} yet: it cannot tell whether another FileCat is writing to its usual files. Close other FileCat windows and check access to those folders first.", null, false, false);
            foreach (string usualProfile in profiles)
            {
                if (!SingleInstance.UsualInstanceRunning(usualProfile, baseDirectory)) continue;
                if (SingleInstance.UsualWriteFolders(usualProfile, baseDirectory) is not { } running)
                    return new DiskSafety($"FileCat does not scan {name} yet: the FileCat that keeps its files in their usual places is still running, " +
                                          "and FileCat cannot tell where its instance connection and temporary files are kept. Close that FileCat first.", null, false, false);
                var (usual, usualUnsure) = Check(running);
                if (usual.Count > 0 || usualUnsure.Count > 0)
                    return new DiskSafety($"FileCat does not scan {name} yet: the FileCat that keeps its files in their usual places is still running, and it writes to them while it works: " +
                                          string.Join("; ", usual.Concat(usualUnsure)) + (usual.Count > 0 ? " are on that disk." : " may be on that disk.") +
                                          " Close it, then ask for the scan again here.", null, false, false);
            }
        }
        bool shellCache = OperatingSystem.IsWindows() && Services.ShellPictures is not null &&
                          Shares(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer")) != false;
        bool gpg = Shares(Core.Verification.OpenPgp.Home()) != false;
        return new DiskSafety(null, null, shellCache, gpg);
    }

    private async Task RefuseScanAsync(DiskSafety safety)
    {
        if (safety.Command is null)
        {
            await Dialogs.AlertAsync("Recover deleted files", safety.Refusal!);
            return;
        }
        if (await Dialogs.ConfirmAsync("Recover deleted files", safety.Refusal!, "Copy the command", cancelText: "Close"))
        {
            CopyTextToClipboard(safety.Command);
            Notify("The command is on the clipboard: close FileCat, then run it (the folder it names must be on another disk).");
        }
    }

    private async Task<bool> RecheckDeviceSafetyAsync(string device, string name, Func<bool?>? otherProcesses)
    {
        // The confirmation can stay open while another instance starts or a write folder's disk changes.
        // Revalidate all admission checks before authorizing a device location or invoking its reader.
        DiskSafety safety;
        try { safety = await Task.Run(() => CheckDiskSafety(device, name, otherProcesses: otherProcesses)); }
        catch { ReleaseHoldOff(); throw; }
        if (safety.Refusal is not null)
        {
            ReleaseHoldOff();
            await RefuseScanAsync(safety);
            return false;
        }
        HoldOff(safety);
        return true;
    }

    /// <summary>Set once a device's scan was confirmed: what was held off for it stays held off until FileCat closes.</summary>
    private bool _deviceScanned;

    /// <summary>
    /// This window's hold on the machine-wide exclusive scan (<see cref="AppServices.EnterDeviceScan"/>). Taken before a
    /// device's question is shown and kept, like what is held off, until FileCat closes once a device was scanned: device
    /// readers and their helpers outlive the tab, and recovered files are written while the scan is open.
    /// </summary>
    private IDisposable? _deviceScanHold;

    /// <summary>
    /// Enter the exclusive machine scan before a device's question is shown: no other FileCat window or terminal session
    /// runs then, and none can start while the question is open or the scan is in use. From then on this FileCat's own file
    /// changes must stay off the device's disk (<see cref="AdmitWritesDuringScan"/>). False, after saying why, when the
    /// scan cannot be had now.
    /// </summary>
    private async Task<bool> EnterDeviceScanAsync(string device, string name)
    {
        // Linux reads a live device only under the machine guard's exclusive scan (terminal gate 1).
        if (OperatingSystem.IsLinux() && Services.EnterDeviceScan is null)
        {
            await Dialogs.AlertAsync("Recover deleted files", $"FileCat does not scan {name}: this FileCat was started without " +
                "the machine launch guard, and on Linux a disk is read for deleted files only under its exclusive scan. " +
                "Start the installed FileCat, or open a disk image instead.");
            return false;
        }
        // Without a machine guard (tests) only this FileCat's own writes are kept off the disk.
        if (Services.EnterDeviceScan is { } enter && Volatile.Read(ref _deviceScanHold) is null)
        {
            string? refusal = null;
            var hold = await Task.Run(() => enter(out refusal));
            if (hold is null)
            {
                await Dialogs.AlertAsync("Recover deleted files", $"FileCat does not scan {name} yet. {refusal}");
                return false;
            }
            if (Interlocked.CompareExchange(ref _deviceScanHold, hold, null) is not null) hold.Dispose();
        }
        lock (_scanDevices) _scanDevices.Add(device);
        Services.Jobs.WriteAdmission = AdmitWritesDuringScan;
        return true;
    }

    /// <summary>
    /// The devices this FileCat holds the exclusive scan for (asked about or scanned): while any is held, its own file
    /// changes may write only to other physical disks, as its own folders and recovery destinations already do.
    /// </summary>
    private readonly List<string> _scanDevices = [];

    /// <summary>
    /// The job manager's check while a scan is held: every write scope must be a local path (or the local file an archive
    /// is in) known to be on another disk than every held device, or a remote location. A change that does not say
    /// where it writes, or a place whose disk cannot be told, is refused before anything is written.
    /// </summary>
    internal string? AdmitWritesDuringScan(IReadOnlyList<string>? writes)
    {
        string[] devices;
        lock (_scanDevices) devices = [.. _scanDevices];
        return Core.Jobs.DeviceScanWrites.Admit(writes, devices, Services.Recovery.SharesDisk, Formatters.SafeName);
    }

    /// <summary>
    /// The local path a job's write scope lands on: the path itself, or the local file an archive member lives in; null
    /// for a remote location (<paramref name="remote"/>) or anything else, such as "all locations".
    /// </summary>
    internal static string? WriteDiskPath(string write, out bool remote) => Core.Jobs.DeviceScanWrites.DiskPath(write, out remote);

    /// <summary>
    /// From the moment a device is chosen, before its question is shown: what writes into folders on its disk (the
    /// Shell's picture caches, GnuPG's folder) is held off, for good once the scan is confirmed.
    /// </summary>
    private void HoldOff(DiskSafety safety)
    {
        if (safety.PauseShellPictures && Services.ShellPictures is { } shell) shell.Paused = true;
        if (safety.PauseSignatures && Core.Verification.VerificationService.Current is { } verification) verification.SignatureToolsPaused = true;
    }

    /// <summary>The question was declined: what was held off for it goes on, unless a device was scanned earlier.</summary>
    private void ReleaseHoldOff()
    {
        if (_deviceScanned) return;
        if (Services.ShellPictures is { } shell) shell.Paused = false;
        if (Core.Verification.VerificationService.Current is { } verification) verification.SignatureToolsPaused = false;
        lock (_scanDevices) _scanDevices.Clear();
        Services.Jobs.WriteAdmission = null;
        Interlocked.Exchange(ref _deviceScanHold, null)?.Dispose();
    }

    /// <summary>The command that starts this FileCat with everything it writes in <paramref name="folder"/>.</summary>
    private static string DataCommand(string folder)
    {
        // An AppImage runs from a folder that is gone once it ends: the image itself is what to start again.
        string program = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? image : Environment.ProcessPath ?? "FileCat";
        static string Quote(string text) => OperatingSystem.IsWindows() ? $"\"{text}\"" : "'" + text.Replace("'", "'\\''") + "'";
        if (OperatingSystem.IsWindows()) return $"{Quote(program)} --data {Quote(folder)}";
        // Linux and macOS: the runtime's debugger/diagnostics endpoints also go to the data folder. FileCat's instance
        // lock lives in its profile's local directory; the actual socket location is included in the scan's write guard.
        string temp = Quote(Path.Combine(folder, "tmp"));
        return $"mkdir -p {temp} && TMPDIR={temp} {Quote(program)} --data {Quote(folder)}";
    }

    /// <summary>A folder on a local drive known to lie on another disk than <paramref name="device"/>, with room; null when none is.</summary>
    private string? SuggestedDataFolder(string device)
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                string root = drive.RootDirectory.FullName;
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                if (!OperatingSystem.IsWindows() && !(root.StartsWith("/media/", StringComparison.Ordinal) || root.StartsWith("/run/media/", StringComparison.Ordinal) ||
                                                      root.StartsWith("/mnt/", StringComparison.Ordinal) || root.StartsWith("/Volumes/", StringComparison.Ordinal))) continue;
                if (drive.AvailableFreeSpace >= 1L << 30 && Services.Recovery.SharesDisk?.Invoke(device, root) == false) return Path.Combine(root, "FileCat data");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>A mounted partition or mapped volume with a file system a scan reads.</summary>
    internal static bool IsRecoverableVolume(UnixBlockDevice device) =>
        (device.Disk is not null || device.IsLayeredVolume) && device.MountPoints.Count > 0 && UnixDisks.RecoverableTypes.Contains(device.FileSystem);

    /// <summary>An unmounted mapped layer must still be selectable, so its contents can be identified by a read-only scan.</summary>
    internal static bool IsWholeSourceChoice(UnixBlockDevice device) =>
        device.Disk is null && (!device.IsLayeredVolume || device.MountPoints.Count == 0);

    /// <summary>Whether <paramref name="path"/> lies at or below the mount point <paramref name="mount"/>.</summary>
    private static bool Holds(string mount, string path) => path == mount || mount == "/" || path.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>
    /// A partition or a whole disk on Linux or macOS (D-47): after a confirmation, its scan opens in a new tab (a partition
    /// at its files; with <paramref name="folder"/>, at that folder or as close as the scan goes). The drive is read
    /// directly when this user may, otherwise the system asks for approval first.
    /// </summary>
    internal async Task FindDeletedOnUnixDeviceAsync(PanelViewModel panel, UnixBlockDevice device, string? folder, Func<bool?>? otherProcesses = null)
    {
        if (device.Identity is null)
        {
            Notify($"{device.Name} cannot be scanned: Unix did not provide a device identity FileCat can verify when it opens the device. Select it again.", true);
            return;
        }
        bool disk = IsWholeSourceChoice(device);
        string name = disk ? $"{(device.IsLayeredVolume ? "mapped source" : "disk")} {device.Name}" + (device.Model is null ? "" : $" ({device.Model})") : $"{device.MountPoints.FirstOrDefault() ?? device.Name} ({device.Name})";
        // Linux (terminal gate 1): the scan holds the device exclusively, which the system refuses while a file system on it
        // (or on one of its partitions) is mounted or something else uses it. Say so, and what to do, before anything else.
        bool exclusive = OperatingSystem.IsLinux();
        if (exclusive)
        {
            IReadOnlyList<string> use;
            try { use = await Task.Run(() => UnixDisks.LinuxUse(device, UnixDisks.List())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { use = []; }
            if (use.Count > 0)
            {
                await Dialogs.AlertAsync("Recover deleted files", LinuxInUseRefusal(device, name, use));
                return;
            }
        }
        var mounts = disk ? (await Task.Run(UnixDisks.List)).Where(v => v.Disk == device.Device).SelectMany(v => v.MountPoints).ToList() : device.MountPoints.ToList();
        bool system = mounts.Contains("/") || mounts.Contains("/System/Volumes/Data");
        // The checks (the census among them) before the device is opened even to see whether reading it needs approval:
        // another FileCat found refuses the scan before anything opens the device (terminal gate 1).
        var safety = await Task.Run(() => CheckDiskSafety(device.Device, name, otherProcesses: otherProcesses));
        if (safety.Refusal is not null)
        {
            await RefuseScanAsync(safety);
            return;
        }
        bool authorize;
        try { authorize = await Task.Run(() => NeedsDiskReadApproval(device.Device)); }
        catch (IOException ex)
        {
            Notify($"Could not open {Formatters.SafeName(name)} for reading. {ex.Message}", true);
            return;
        }
        string approval = OperatingSystem.IsMacOS()
            ? "macOS may ask you to approve read-only access to this device."
            : "Linux may ask you to approve read-only access to this device.";
        string text = $"Scan {name} for deleted files? " + (disk ? "The scan lists this source's partitions, and looks where partitions usually start for ones that were deleted or whose table was lost. " : "") +
                      (authorize ? approval + " " : "") +
                      (exclusive ? "While FileCat reads it, it holds the device exclusively: no file system on it can be mounted, so no FileCat, of this version or an older one, and no other program writes files to it. "
                       : system ? "The system runs from this disk and keeps writing to it, so deleted files can be overwritten at any moment; for the best chance, image the disk from another computer. "
                       : mounts.Count > 0 ? $"It is mounted ({string.Join(", ", mounts)}), so programs can write to it while FileCat reads: unmounting it first keeps it unchanged (its disk stays in this list). " : "") +
                      safety.HeldOff +
                      "The scan opens in a new tab. Recover files to another disk, and write nothing to this one meanwhile.";
        if (!await EnterDeviceScanAsync(device.Device, name)) return;
        HoldOff(safety);
        if (!await Dialogs.ConfirmReviewAsync("Recover deleted files", text,
            [$"Source: {Formatters.SafeName(name)}", authorize ? approval : "FileCat only reads this source.",
             exclusive ? "Recover files to another disk. FileCat holds this one so that nothing can mount it."
                 : "Recover files to another disk. Mounted programs may still write to this one."],
            authorize ? "Authorize and scan" : "Scan"))
        {
            ReleaseHoldOff();
            return;
        }
#if FILECAT_TEST_HOOKS
        await Task.Run(() => Core.Diagnostics.TraceCheckpoints.Pass("after-consent"));
#endif
        // Linux (terminal gate 1): the device opens now, held exclusively but not read, so that the checks below, the
        // census among them, run while nothing can mount it: a FileCat found then is refused before any byte is read, and
        // one that starts later cannot write to the device. Nothing is read before the checks pass.
        IBlockSource? held = null;
        if (exclusive)
        {
            held = await OpenHeldDeviceAsync(device.Device, name);
            if (held is null) return;
        }
        bool rechecked;
        try { rechecked = await RecheckDeviceSafetyAsync(device.Device, name, otherProcesses); }
        catch { held?.Dispose(); throw; }
        if (!rechecked)
        {
            held?.Dispose();
            return;
        }
        _deviceScanned = true;
        // Bind the original list entry to the descriptor received after any authorization wait. Off the UI thread: the
        // provider's lock waits while a scan in another tab runs.
        var root = await Task.Run(() => Services.Recovery.ForDevice(device.Device, name, disk ? null : 1, device.Length, device.Identity, held));
        var scan = panel.OpenTab(root);
        if (!disk && folder is not null && device.MountPoints.FirstOrDefault(m => Holds(m, folder)) is { } mount && folder.Length > mount.TrimEnd('/').Length)
            GoToFolderWhenScanned(scan, root, folder[mount.TrimEnd('/').Length..].Trim('/'));
    }

    /// <summary>
    /// Linux (terminal gate 1): the chosen device opened through the reader that holds it exclusively (asking the system
    /// for read access when this user lacks it), before anything is read. Null, after saying why and ending what the
    /// question held, when it cannot be opened so: in use, not approved, or gone.
    /// </summary>
    private async Task<IBlockSource?> OpenHeldDeviceAsync(string device, string name)
    {
        try
        {
            if (Services.Recovery.OpenDevice is not { } open) throw new NotSupportedException("Reading drives directly is not available here.");
            return await Task.Run(() =>
            {
                // An earlier scan of this device holds it exclusively: this choice replaces it, so it closes first. Off the UI
                // thread: the provider's lock waits while a scan in another tab runs.
                Services.Recovery.ReleaseDevice(device);
                return open(device, name, CancellationToken.None);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException)
        {
            ReleaseHoldOff();
            await Dialogs.AlertAsync("Recover deleted files", ex is OperationCanceledException
                ? $"FileCat did not scan {name}: reading it was not approved."
                : ex is DeviceInUseException ? ex.Message : $"FileCat did not scan {name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Linux (terminal gate 1): why a device that is in use is not scanned, and what to do: unmount it (and every other
    /// partition of its disk), then choose the whole disk.
    /// </summary>
    internal static string LinuxInUseRefusal(UnixBlockDevice device, string name, IReadOnlyList<string> use) =>
        $"FileCat does not scan {name} while it is in use: {string.Join("; ", use)}. " +
        "FileCat reads a disk for deleted files only while it can hold the disk exclusively: then nothing can mount it, and " +
        "no FileCat, of this version or an older one, and no other program writes files to it during the scan. " +
        "Unmount it first (Unmount or Eject in Files, or udisksctl unmount -b with the partition), stop what else uses it, " +
        (device.Disk is { } whole ? $"then choose the disk {Path.GetFileName(whole)} in Recover deleted files." : "then choose it again.");

    /// <summary>Match the device reader, which asks for authorization only when ordinary access is denied.</summary>
    private static bool NeedsDiskReadApproval(string device)
    {
        try
        {
            using var handle = File.OpenHandle(device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Search a disk for deleted partitions, inside its scan: the scan looked where partitions usually start; this reads
    /// every megabyte (and every cylinder boundary) of the space no partition holds, with its progress in the tab.
    /// </summary>
    private async Task SearchDiskAsync(TabViewModel tab, Location location)
    {
        var search = Services.Recovery.DescribeDiskSearch(location);
        if (search is null or { Searched: true })
        {
            Notify(search is null ? "This disk has no space outside its partitions to search." : "This disk was searched for deleted partitions already.");
            return;
        }
        string text = $"The scan looked where partitions usually start. Searching the disk also reads every megabyte of the {Formatters.SizeWithUnit(search.Unpartitioned)} " +
                      "that lie in no partition, for partitions that were deleted or whose table was lost, and for ones whose first sector is damaged. " +
                      "That takes minutes on a USB stick and can take hours on a large hard disk; nothing is written, and Esc stops it (what was found before stays).";
        if (!await Dialogs.ConfirmReviewAsync("Search for deleted partitions", text,
            [$"Read {Formatters.SizeWithUnit(search.Unpartitioned)} outside known partitions",
             "Read-only search; it may take hours on a large disk", "Esc stops the search; findings already made remain"], "Search")) return;
        Services.Recovery.SearchDisk(location);
        // What the search finds appears among the disk's partitions: it runs where they are listed.
        var partitions = new Location(Schemes.Recovery, string.Empty, location.Container);
        if (Equals(tab.Location, partitions)) tab.Refresh();
        else tab.Navigate(partitions);
    }

    /// <summary>
    /// Once the scan lists the volume, goes to the folder the user came from, or as close to it as the scan goes:
    /// folders with nothing deleted below them are not part of a scan. Leaving the tab's first listing cancels it.
    /// </summary>
    private void GoToFolderWhenScanned(TabViewModel scan, Location root, string folder)
    {
        if (folder.Length == 0) return;
        var listing = scan.Listing;
        void Handler(object? sender, ListingChange change)
        {
            if (!Equals(listing.Location, root))
            {
                listing.Changed -= Handler;
                return;
            }
            if (listing.State is ListingState.Loading or ListingState.Empty) return;
            listing.Changed -= Handler;
            if (listing.State == ListingState.Complete && Services.Recovery.ClosestFolder(root, folder) is { } closest && !Equals(closest, root))
                scan.Navigate(closest);
        }
        listing.Changed += Handler;
    }
}
