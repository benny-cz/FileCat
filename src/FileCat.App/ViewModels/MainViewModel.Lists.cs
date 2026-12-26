using FileCat.App.Services;
using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.App.Messages;
using FileCat.Core.Jobs;

namespace FileCat.App.ViewModels;

/// <summary>Type-to-filter lists: location menu, histories, bookmarks, tabs, panels, palette (plan §11, §4.4).</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// The location menu (Alt+F1 for the source panel, Alt+F2 for the target, or a panel's own button): every place,
    /// as <see cref="Places"/> lists them. The drives are asked anew, each within a moment.
    /// </summary>
    /// <param name="activate">Whether the panel becomes the source; Alt+F2 points the target elsewhere and the keyboard stays.</param>
    private async Task ShowLocationMenuAsync(PanelViewModel? panel, bool activate = true)
    {
        if (panel?.ActiveTab is null) return;
        // The drives This PC lists, as each describes itself within a moment: a dropped network drive shows as not
        // responding instead of holding up the menu (the queries run off the UI thread).
        var computer = Services.Providers.For(new Location(Schemes.Computer, string.Empty)) as ComputerProvider;
        var drives = computer is null ? [] : await computer.QueryDrivesAsync(TimeSpan.FromMilliseconds(700), CancellationToken.None);
        var shown = Places(drives).SelectMany(p => p.Variants.Prepend(p)).ToList();
        var items = shown.Select(p => new ChoiceItem(p.Title, p.Detail) { Icon = p.Icon }).ToList();
        // A drive letter typed first opens that drive at once, as in Salamander's and Total Commander's drive menus.
        var letters = new Dictionary<char, int>();
        for (int i = 0; i < shown.Count; i++)
            if (shown[i].Letter is { } letter) letters[letter] = i;
        string title = Workspace.Panels.Count >= 2 && ReferenceEquals(panel, Workspace.ActivePanel) ? ListsMsg.LocationTitleSource(panel.Number)
            : Workspace.Panels.Count >= 2 && ReferenceEquals(panel, Workspace.ActiveTarget) ? ListsMsg.LocationTitleTarget(panel.Number)
            : ListsMsg.LocationTitle(panel.Number);
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(title, items)
        {
            Hint = Fmt.Parts(letters.Count > 0 ? ListsMsg.DriveLetterHintText : null, ListsMsg.LocationHintText()),
            Icons = Services.Icons,
            Accelerators = letters,
        });
        if (r.Index < 0) return;
        await OpenPlaceAsync(panel, shown[r.Index], r.Alternate, activate);
    }

    /// <summary>
    /// Opens a place in a panel, in a new tab when asked: a drive at the folder another panel shows there (Total
    /// Commander does the same), or the connection dialog.
    /// </summary>
    /// <param name="activate">Whether the panel becomes the source (the keyboard goes with it).</param>
    public async Task OpenPlaceAsync(PanelViewModel panel, Place place, bool newTab, bool activate = true)
    {
        if (place.Connects)
        {
            await ConnectSftpAsync(panel);
            return;
        }
        if (place.Opens is { } open)
        {
            open();
            return;
        }
        if (place.Location is not { } chosen) return;
        if (place.Drive is not null && FolderOnDrive(panel, chosen) is { } there) chosen = there;
        if (newTab) panel.OpenTab(chosen);
        else panel.ActiveTab?.Navigate(chosen);
        if (activate) Workspace.Activate(panel);
        View.FocusActivePanel();
    }

    /// <summary>A place button: the place opens in its panel, which becomes the source; a failure is said, not thrown.</summary>
    public async void OpenPlace(PanelViewModel panel, Place place, bool newTab)
    {
        try
        {
            await OpenPlaceAsync(panel, place, newTab);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Opening {place.Title.ToEnglish()} failed", ex);
            Notify(ListsMsg.PlaceNotOpenedText(place.Title, ErrorText.ForPeople(ex)), true);
        }
    }

    /// <summary>
    /// Every place the location menu offers, and the place buttons above each panel show (D-52, D-53), in the menu's
    /// order: <paramref name="drives"/>, This PC, phones, working sets, the Registry, the home and special folders,
    /// bookmarks, saved servers, and a new connection.
    /// </summary>
    public List<Place> Places(IReadOnlyList<DriveTag> drives)
    {
        var icons = Services.Icons;
        var places = new List<Place>();
        // Folders as Explorer shows them where it lists them (Desktop, Documents, and Downloads have their own icons).
        Func<Avalonia.Media.IImage?> FolderIcon(Location loc)
        {
            if (!loc.IsFileSystem) return loc.Scheme switch
            {
                Schemes.Registry => () => icons.GetPlaceIcon(IconKind.RegistryKey),
                Schemes.Computer => () => icons.GetPlaceIcon(IconKind.Computer),
                Schemes.Sftp or Schemes.Ftp => () => icons.GetPlaceIcon(IconKind.Server),
                _ => () => icons.GetPlaceIcon(IconKind.Folder),
            };
            var path = loc.Path.TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(path);
            var entry = new EntryData(Path.GetFileName(path), EntryKind.Directory);
            var folder = parent is null ? null : Location.FileSystem(parent);
            return () => icons.GetIcon(entry, folder);
        }
        foreach (var tag in drives)
        {
            string name = PathUtil.IsWindows ? tag.RootPath.TrimEnd('\\') : tag.RootPath;
            var drive = new EntryData(name, EntryKind.Drive) { Tag = tag };
            bool lettered = PathUtil.IsWindows && name.Length == 2 && name[1] == ':' && char.IsAsciiLetter(name[0]);
            places.Add(new Place(LocalizedText.Foreign(name), DriveDetail(tag), Location.FileSystem(tag.RootPath), () => icons.GetIcon(drive))
            {
                Group = PlaceGroup.Drives,
                Drive = tag,
                Letter = lettered ? char.ToUpperInvariant(name[0]) : null,
                BarLabel = LocalizedText.Foreign(lettered ? name[..1].ToUpperInvariant() : name == "/" ? "/" : Path.GetFileName(name.TrimEnd('/'))),
            });
        }
        places.Add(new Place(ComputerProvider.PlaceName, ListsMsg.AllDrivesText, new Location(Schemes.Computer, string.Empty), () => icons.GetPlaceIcon(IconKind.Computer)) { Group = PlaceGroup.Devices });
        // The computers and file servers on the local network, and their shares (D-54).
        if (Services.Providers.IsRegistered(Schemes.Network))
            places.Add(new Place(Core.Network.NetworkDiscovery.PlaceName, ListsMsg.NetworkDetailText, new Location(Schemes.Network, string.Empty),
                () => icons.GetPlaceIcon(IconKind.Network)) { Group = PlaceGroup.Devices });
        if (Services.Providers.IsRegistered(Schemes.Mtp))
            places.Add(new Place(FileCat.Platform.Windows.Mtp.MtpProvider.PlaceName, ListsMsg.DevicesDetailText, FileCat.Platform.Windows.Mtp.MtpProvider.Devices,
                () => icons.GetPlaceIcon(IconKind.Phone)) { Group = PlaceGroup.Devices });
        int workingSets = Services.WorkingSets.All.Count;
        places.Add(new Place(ListsMsg.WorkingSetsText, workingSets == 0 ? ListsMsg.NoWorkingSetsText : ListsMsg.WorkingSetCountText(workingSets),
            Core.Search.ResultSetProvider.WorkingSetList, () => icons.GetPlaceIcon(IconKind.Collection)) { Group = PlaceGroup.Collections });
        if (Services.Providers.IsRegistered(Schemes.Registry))
        {
            // l10n: technical (the views of the Registry, as a location keeps them)
            var views = new[] { "default", "64", "32" }.Select(view => new Place(ListsMsg.RegistryText(FileCat.Platform.Windows.WindowsRegistryProvider.ViewLabel(view)),
                ListsMsg.RegistryDetailText, FileCat.Platform.Windows.WindowsRegistryProvider.Home(view),
                () => icons.GetPlaceIcon(IconKind.RegistryKey)) { Group = PlaceGroup.Collections }).ToList();
            places.Add(views[0] with { Variants = views.Skip(1).ToList() });
        }
        foreach (var (name, folder) in new[]
                 {
                     (ListsMsg.HomeText, Environment.SpecialFolder.UserProfile), (ListsMsg.DesktopText, Environment.SpecialFolder.DesktopDirectory),
                     (ListsMsg.DocumentsText, Environment.SpecialFolder.MyDocuments),
                 })
        {
            var p = Core.Platform.FlatpakSandbox.UserFolder(folder);
            if (!string.IsNullOrEmpty(p)) places.Add(new Place(name, DialogText.WholePath(p), Location.FileSystem(p), FolderIcon(Location.FileSystem(p))) { Group = PlaceGroup.Folders });
        }
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) places.Add(new Place(ListsMsg.DownloadsText, DialogText.WholePath(downloads), Location.FileSystem(downloads), FolderIcon(Location.FileSystem(downloads))) { Group = PlaceGroup.Folders });
        // Windows' Recycle Bin, beside Downloads (the owner's choice): FileCat's read-only view of it in the panel, and
        // Windows' own window, where items are restored to where they were or removed for good, as its second entry.
        if (Services.Shell.CanOpenRecycleBin)
        {
            var bin = Services.Shell.RecycleBinHasItems() == true ? IconKind.RecycleBinFull : IconKind.RecycleBin;
            var window = new Place(ListsMsg.BinInWindowsText, ListsMsg.BinInWindowsDetailText, null,
                () => icons.GetPlaceIcon(bin)) { Group = PlaceGroup.Folders, Opens = Services.Shell.OpenRecycleBin };
            places.Add(Services.Providers.IsRegistered(Schemes.RecycleBin)
                ? new Place(ListsMsg.BinText, ListsMsg.BinDetailText,
                    new Location(Schemes.RecycleBin, string.Empty), () => icons.GetPlaceIcon(bin)) { Group = PlaceGroup.Folders, Variants = [window] }
                : window with { Title = ListsMsg.BinText });
        }
        // The cloud providers' folders (OneDrive, Dropbox, iCloud Drive, …) by the names they give them, with the icon
        // their folder carries (OneDrive's is a known folder's; the others name theirs in desktop.ini, which is read only
        // for a folder marked read-only or system, so the folder's real attributes go with it).
        foreach (var root in Services.CloudSyncRoots)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(root.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var cloud = Location.FileSystem(root.Path);
            var entry = new EntryData(Path.GetFileName(root.Path), EntryKind.Directory) { Attributes = (uint)attributes };
            var holder = Path.GetDirectoryName(root.Path) is { } parent ? Location.FileSystem(parent) : null;
            places.Add(new Place(LocalizedText.Foreign(root.Provider), DialogText.WholePath(root.Path), cloud, () => icons.GetIcon(entry, holder)) { Group = PlaceGroup.Folders });
        }
        foreach (var b in Services.History.Bookmarks.Where(b => b.Location is not null).OrderBy(b => b.Slot ?? 99))
        {
            string display = Services.Providers.Display(b.Location!);
            // A bookmark set with Ctrl+Shift+digit is named by its whole path: on its button, its folder's name says enough.
            string name = string.IsNullOrEmpty(b.Name) || b.Name == display ? Services.Providers.For(b.Location!).GetDisplayName(b.Location!) : b.Name;
            places.Add(new Place(LocalizedText.Foreign((b.Slot is { } s ? $"[{s}] " : "★ ") + (string.IsNullOrEmpty(b.Name) ? display : b.Name)), DialogText.ShownPath(display), b.Location!, FolderIcon(b.Location!))
            {
                Group = PlaceGroup.Bookmarks,
                BarLabel = LocalizedText.Foreign(name),
                BarTip = b.Slot is { } slot ? ListsMsg.BookmarkKeyTipText(LocalizedText.Of(MessageArg.Command(CommandIds.BookmarkGoPrefix + slot))) : null,
            });
        }
        foreach (var p in Services.Settings.RemoteProfiles)
        {
            string name = p.Name.Length > 0 ? p.Name : p.Display;
            places.Add(new Place(Fmt.LabelValue(LocalizedText.Of(MessageArg.Code(RemoteProtocols.ShortName(p.Protocol))), LocalizedText.Foreign(name)),
                Fmt.Parts(LocalizedText.Foreign(p.Display), p.InitialPath is { Length: > 0 } ip ? LocalizedText.Foreign(ip) : null), Remote.Sftp.SftpProvider.At(p, p.InitialPath),
                () => icons.GetPlaceIcon(IconKind.Server)) { Group = PlaceGroup.Servers, BarLabel = LocalizedText.Foreign(name) });
        }
        places.Add(new Place(ListsMsg.ConnectToServerText, ListsMsg.ConnectDetailText, null, () => icons.GetPlaceIcon(IconKind.Server))
        {
            Group = PlaceGroup.Servers,
            Connects = true,
            BarLabel = ListsMsg.ConnectShortText,
        });
        return places;
    }

    /// <summary>
    /// The folder another panel shows on the drive <paramref name="root"/> (the active panel first, then the target, then
    /// the others), or null when none is there.
    /// </summary>
    private Location? FolderOnDrive(PanelViewModel panel, Location root)
    {
        var comparison = PathUtil.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var others = new[] { Workspace.ActivePanel, Workspace.ActiveTarget }.Concat(Workspace.Panels).OfType<PanelViewModel>().Distinct().Where(p => p != panel);
        foreach (var other in others)
        {
            if (other.ActiveTab?.Location is not { IsFileSystem: true } there) continue;
            string? otherRoot = PathUtil.IsWindows ? Path.GetPathRoot(there.Path) : UnixFiles.MountOf(there.Path)?.Name;
            if (otherRoot is not null && string.Equals(otherRoot.TrimEnd('\\', '/'), root.Path.TrimEnd('\\', '/'), comparison)) return there;
        }
        return null;
    }

    /// <summary>
    /// "SYSTEM · 214 GB free": the label (on Linux and macOS, where the label is the mount point, the file system
    /// instead), then free space; or why the drive says nothing.
    /// </summary>
    internal static LocalizedText DriveDetail(DriveTag tag)
    {
        if (tag.Kind is DriveKind.NotResponding or DriveKind.Unavailable) return tag.DriveTypeText;
        if (!tag.Ready) return tag.Kind == DriveKind.CDRom ? ListsMsg.NoDiscText : ListsMsg.NotReadyText;
        var name = !string.IsNullOrEmpty(tag.Label) && tag.Label != tag.RootPath ? LocalizedText.Foreign(tag.Label)
            : tag.Format is { } format ? LocalizedText.Foreign(format) : tag.DriveTypeText;
        return Fmt.Parts(name, tag.FreeBytes >= 0 ? ListsMsg.FreeOnDriveText(tag.FreeBytes) : null);
    }

    private async Task ShowFolderHistoryAsync(bool findFolder = false)
    {
        var entries = Services.History.Folders.Where(h => h.Location is not null)
            .OrderByDescending(h => h.Pinned).ThenByDescending(h => h.LastUsedUtc).ToList();
        var bookmarks = Services.History.Bookmarks.Where(b => b.Location is not null).ToList();
        var items = new List<ChoiceItem>();
        var locs = new List<Location>();
        foreach (var h in entries)
        {
            items.Add(new ChoiceItem(Services.Providers.Display(h.Location!), Formatters.Date(h.LastUsedUtc.ToUniversalTime().Ticks), h.Pinned ? ListsMsg.Pinned : null) { Pinned = h.Pinned });
            locs.Add(h.Location!);
        }
        int scanIndex = -1;
        if (findFolder)
        {
            foreach (var b in bookmarks)
            {
                items.Add(new ChoiceItem(Services.Providers.Display(b.Location!), ListsMsg.Bookmark));
                locs.Add(b.Location!);
            }
            if (ActiveTab?.Location is { IsFileSystem: true } here)
            {
                scanIndex = items.Count;
                items.Add(new ChoiceItem(ListsMsg.ScanEntry, Services.Providers.Display(here), ListsMsg.Bounded));
                locs.Add(here);
            }
        }
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(findFolder ? ListsMsg.FindFolderTitle : ListsMsg.FolderHistoryTitle, items)
        {
            Hint = ListsMsg.FolderHistoryHint(),
            AllowDelete = true,
            AllowPin = true,
        });
        ApplyHistoryEdits(Services.History.Folders, entries, r);
        if (r.Index < 0) return;
        if (r.Index == scanIndex)
        {
            await ScanFoldersAsync(locs[r.Index]);
            return;
        }
        var panel = r.Alternate ? RequireTarget() : Workspace.ActivePanel;
        panel?.ActiveTab?.Navigate(locs[r.Index]);
    }

    /// <summary>
    /// Find folder's explicit, bounded scan (plan §11): folders below <paramref name="root"/>, off the UI thread, at
    /// most <see cref="FolderScan.DefaultLimit"/> folders or five seconds, then a type-to-filter list.
    /// </summary>
    private async Task ScanFoldersAsync(Location root)
    {
        var shownRoot = PathValue.Shown(Services.Providers.Display(root));
        Notify(ListsMsg.ScanningText(shownRoot));
        var (folders, stopped, unreadable) = await Task.Run(() => FolderScan.Run(root.Path, FolderScan.DefaultLimit, TimeSpan.FromSeconds(5)));
        if (folders.Count == 0)
        {
            Notify(stopped ? ListsMsg.ScanFoundNothingText : ListsMsg.NoFoldersBelowText);
            return;
        }
        var items = folders.Select(f => new ChoiceItem(Path.GetRelativePath(root.Path, f), null)).ToList();
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(stopped ? ListsMsg.FirstFoldersBelowTitle(shownRoot, folders.Count) : ListsMsg.FoldersBelowTitle(shownRoot, folders.Count), items)
        {
            Hint = Fmt.Parts(ListsMsg.ScanHintText(), unreadable > 0 ? ListsMsg.ScanUnreadableText(unreadable) : null),
        });
        if (r.Index < 0) return;
        var panel = r.Alternate ? RequireTarget() : Workspace.ActivePanel;
        panel?.ActiveTab?.Navigate(Location.FileSystem(folders[r.Index]));
    }


    private async Task ShowFileHistoryAsync()
    {
        var entries = Services.History.Files.Where(h => h.Location is not null && h.Name is not null)
            .OrderByDescending(h => h.Pinned).ThenByDescending(h => h.LastUsedUtc).ToList();
        if (entries.Count == 0)
        {
            // An empty list would say nothing about what it will hold.
            Notify(ListsMsg.NoFilesYetText());
            return;
        }
        var items = entries.Select(h => new ChoiceItem(h.Name!, Services.Providers.Display(h.Location!)) { Pinned = h.Pinned }).ToList();
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(ListsMsg.FileHistoryTitle, items)
        {
            Hint = ListsMsg.FileHistoryHint(),
            AllowDelete = true,
            AllowPin = true,
        });
        ApplyHistoryEdits(Services.History.Files, entries, r);
        if (r.Index < 0) return;
        var h = entries[r.Index];
        ActiveTab?.Navigate(h.Location!, h.Name);
    }

    /// <summary>Applies pins and removals made in a history chooser (indices beyond the history are other rows).</summary>
    private void ApplyHistoryEdits(List<HistoryEntry> history, List<HistoryEntry> shown, ChoiceResult r)
    {
        foreach (int i in r.PinToggled)
        {
            if (i < shown.Count) shown[i].Pinned = !shown[i].Pinned;
        }
        foreach (var d in r.Deleted.OrderByDescending(i => i))
        {
            if (d < shown.Count) history.Remove(shown[d]);
        }
        if (r.PinToggled.Count > 0 || r.Deleted.Count > 0) Services.SaveHistory();
    }

    private async Task ShowBookmarksAsync()
    {
        var list = Services.History.Bookmarks.Where(b => b.Location is not null).OrderBy(b => b.Slot ?? 99).ThenBy(b => b.Name).ToList();
        var items = list.Select(b => new ChoiceItem((b.Slot is { } s ? $"[{s}] " : string.Empty) + b.Name, Services.Providers.Display(b.Location!), b.Slot is { } sl ? LocalizedText.Of(MessageArg.Command(CommandIds.BookmarkGoPrefix + sl)) : null)).ToList();
        bool analysisListing = ActiveTab?.Location?.Scheme == Schemes.AnalysisFolder;
        if (!analysisListing) items.Add(new ChoiceItem(ListsMsg.AddLocation, ListsMsg.AddLocationDetail));
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(ListsMsg.BookmarksTitle, items)
        {
            Hint = analysisListing ? AnalysisPanelFolderProvider.BookmarkRefusal : ListsMsg.BookmarksHint(),
            AllowDelete = true,
        });
        foreach (var d in r.Deleted.OrderByDescending(i => i)) if (d < list.Count) Services.History.Bookmarks.Remove(list[d]);
        if (r.Deleted.Count > 0) Services.SaveHistory();
        if (r.Index < 0) return;
        if (r.Index == list.Count)
        {
            var loc = ActiveTab?.Location;
            if (loc is null) return;
            if (loc.Scheme == Schemes.AnalysisFolder) { Notify(AnalysisPanelFolderProvider.BookmarkRefusal); return; }
            var name = await Dialogs.PromptAsync(new PromptOptions(ListsMsg.AddBookmarkTitle, ListsMsg.BookmarkName) { Text = Services.Providers.For(loc).GetDisplayName(loc) });
            if (name is null) return;
            Services.History.Bookmarks.Add(new BookmarkEntry { Name = name.Text, Location = loc });
            Services.SaveHistory();
            return;
        }
        var panel = r.Alternate ? RequireTarget() : Workspace.ActivePanel;
        panel?.ActiveTab?.Navigate(list[r.Index].Location!);
    }

    private async Task ShowTabListAsync()
    {
        var all = Workspace.Panels.SelectMany(p => p.Tabs.Select(t => (Panel: p, Tab: t))).ToList();
        var items = all.Select(x => new ChoiceItem(x.Tab.TabHeader, x.Tab.DisplayPath, ListsMsg.PanelNumber(x.Panel.Number))).ToList();
        int current = all.FindIndex(x => ReferenceEquals(x.Tab, ActiveTab));
        var closed = Workspace.RecentlyClosed.Where(s => s.Location is not null).ToList();
        items.AddRange(closed.Select(s => new ChoiceItem("↺ " + Services.Providers.For(s.Location!).GetDisplayName(s.Location!), Services.Providers.Display(s.Location!), ListsMsg.RecentlyClosed)));
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(ListsMsg.TabsTitle, items) { SelectedIndex = Math.Max(0, current), Hint = ListsMsg.TabsHint() });
        if (r.Index < 0) return;
        if (r.Index < all.Count)
        {
            var (p, t) = all[r.Index];
            p.ActiveTab = t;
            Workspace.Activate(p);
        }
        else
        {
            Workspace.ReopenClosed(r.Index - all.Count);
        }
        View.FocusActivePanel();
    }

    private async Task PickPanelAsync(bool focus)
    {
        var source = Workspace.ActivePanel;
        if (source is null) return;
        var candidates = Workspace.Panels.Where(p => focus || !ReferenceEquals(p, source)).ToList();
        if (candidates.Count == 0)
        {
            Notify(ListsMsg.NoOtherPanelText);
            return;
        }
        var items = candidates.Select(p => new ChoiceItem($"{p.Number}: {p.ActiveTab?.Title}", p.ActiveTab?.DisplayPath, p.IsActive ? ListsMsg.Active : p.IsTarget ? ListsMsg.Target : null)).ToList();
        // The current target is chosen: to keep it, or as the panel to go to (the active panel would change nothing).
        var target = Workspace.GetTarget(source);
        int preselected = target is null ? -1 : candidates.IndexOf(target);
        if (preselected < 0 && focus) preselected = (candidates.IndexOf(source) + 1) % candidates.Count;
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(focus ? ListsMsg.FocusPanelTitle : ListsMsg.TargetTitle(source.Number), items)
        {
            Hint = focus ? ListsMsg.FocusPanelHint() : ListsMsg.TargetHint(),
            SelectedIndex = Math.Max(0, preselected),
        });
        if (r.Index < 0) return;
        var chosen = candidates[r.Index];
        if (focus) Workspace.Activate(chosen);
        else if (Workspace.Panels.Count <= 2) Notify(ListsMsg.OtherPanelIsTargetText);
        else
        {
            SetPanelTarget(source, chosen);
            return;
        }
        View.FocusActivePanel();
    }

    /// <summary>
    /// Makes <paramref name="target"/> the panel <paramref name="source"/> copies and moves to (three or more panels):
    /// Shift+F12, the active panel's "→ n" chip, or "Set as target" on the target itself. The keyboard stays in the active panel.
    /// </summary>
    public void SetPanelTarget(PanelViewModel source, PanelViewModel target)
    {
        if (Workspace.Panels.Count <= 2 || ReferenceEquals(source, target) || !Workspace.Panels.Contains(source) || !Workspace.Panels.Contains(target)) return;
        Workspace.SetTarget(source, target);
        Notify(ListsMsg.TargetSetText(source.Number, target.Number));
        View.FocusActivePanel();
    }

    /// <summary>The command search in a dialog, for where the window shows no search box (plan §4.4).</summary>
    public async Task ShowPaletteAsync()
    {
        var entries = CommandSearchEntries();
        var indexes = entries.Select((e, i) => (e.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var items = entries.Select(e => new ChoiceItem(e.Title, CommandSearch.Detail(e), e.Gesture, e.Id)).ToList();
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(ListsMsg.PaletteTitle, items)
        {
            Hint = ListsMsg.PaletteHint(),
            Search = q => CommandSearch.Rank(q, entries, Services.History.RecentCommands, int.MaxValue, allWhenEmpty: true)
                .Select(e => (Entry: e, Index: indexes[e.Id]))
                .Select(found => new ChoiceMatch(found.Index, ReferenceEquals(found.Entry, entries[found.Index]) ? null : found.Entry.Title)).ToList(),
        });
        if (r.Index < 0) return;
        View.FocusActivePanel();
        RunFromSearch(entries[r.Index].Id);
    }

    /// <summary>
    /// Every command the search offers, with where it is in the menus and whether it applies here now. Numbered
    /// bookmark commands stay out (the bookmark list has them); column profiles show their names.
    /// </summary>
    internal IReadOnlyList<CommandSearch.Entry> CommandSearchEntries()
    {
        var entries = new List<CommandSearch.Entry>();
        foreach (var d in Services.Commands.All)
        {
            if (!MainMenuModel.IsPlatformApplicable(d.Id) || !AdvertisesEfsCommand(d.Id)) continue;
            if (d.Id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal)
                || d.Id.StartsWith(CommandIds.BookmarkGoPrefix, StringComparison.Ordinal)
                || d.Id.StartsWith(CommandIds.BookmarkTargetPrefix, StringComparison.Ordinal))
                continue;
            string title = d.ShownTitle;
            string? englishTitle = d.OwnTitle is null ? d.EnglishTitle : null;
            if (d.Id.StartsWith(CommandIds.ColumnProfilePrefix, StringComparison.Ordinal))
            {
                if (!int.TryParse(d.Id.AsSpan(CommandIds.ColumnProfilePrefix.Length), out int profile) || profile >= Services.Columns.Count) continue;
                var columns = ListsMsg.ColumnsCommandText(Services.Columns.NameOf(profile));
                (title, englishTitle) = (columns.ToString(), columns.ToEnglish());
            }
            // Who has given a command a name of their own finds it by FileCat's too.
            IReadOnlyList<string> keywords = Loc.Keywords(d.Keywords), english = d.EnglishKeywords;
            if (d.OwnTitle is not null) (keywords, english) = ([d.Title.ToString(), .. keywords], [d.EnglishTitle, .. english]);
            var availability = GetAvailability(d.Id);
            entries.Add(new CommandSearch.Entry(d.Id, title, d.Category.DisplayName(), Services.Keymap.GetGestureText(d.Id),
                MainMenuModel.PathOf(d.Id), keywords, availability.Enabled, availability.Reason, d.Description, englishTitle, english));
        }
        return entries;
    }

    /// <summary>Remembers a command run from the search, the palette, or a menu: the search lists it first when empty.</summary>
    public void RememberCommand(string id) => AppServices.RememberText(Services.History.RecentCommands, id, 20);

    /// <summary>Runs a command chosen in the search; one that applies here is remembered as recently used.</summary>
    internal void RunFromSearch(string id)
    {
        if (GetAvailability(id).Enabled) RememberCommand(id);
        // Verifying, chosen here with nothing marked, is about the folder (D-57): a file alone is checked from its context
        // menu, or marked.
        if (id == CommandIds.VerifyChecksums && ActiveTab is { Listing.HasMarks: false, Location.IsFileSystem: true })
        {
            VerifyFolder();
            return;
        }
        Execute(id);
    }

    private async Task ShowKeyboardReferenceAsync() => await ShowKeyboardReferenceForSearchAsync();

    /// <summary>Returns true when Help was dismissed without running a command, so search can restore its draft.</summary>
    internal async Task<bool> ShowKeyboardReferenceForSearchAsync(bool remapOnly = false)
    {
        // After a shortcut changes, the reference opens again on that command with the new shortcut shown.
        string? selected = null;
        while (true)
        {
            var choice = await Dialogs.KeyboardReferenceAsync(KeyboardHelpEntries(remapOnly), selected, remapOnly);
            if (choice is null) return true;
            if (choice.ChangeShortcut)
            {
                await ChangeShortcutAsync(choice.CommandId);
                selected = choice.CommandId;
                continue;
            }
            View.FocusActivePanel();
            await ExecuteAsync(choice.CommandId);
            return false;
        }
    }

    private KeyboardHelpEntry[] KeyboardHelpEntries(bool remapOnly)
    {
        return Services.Commands.All
            .Where(d => AdvertisesEfsCommand(d.Id) && !d.Id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal)
                && !d.Id.StartsWith(CommandIds.BookmarkGoPrefix, StringComparison.Ordinal)
                && !d.Id.StartsWith(CommandIds.BookmarkTargetPrefix, StringComparison.Ordinal)
                && !d.Id.StartsWith(CommandIds.ColumnProfilePrefix, StringComparison.Ordinal)
                && (!remapOnly || d.Id != CommandIds.ChangeShortcut))
            .Select(d =>
            {
                var availability = GetAvailability(d.Id);
                return new KeyboardHelpEntry(d.Id, d.ShownTitle, d.Category,
                    Services.Keymap.GetGestureText(d.Id), d.Description, availability.Enabled, availability.Reason,
                    d.Context.DisplayName(),
                    d.DefaultGestures.Length == 0 ? ListsMsg.Unbound : KeyNames.DisplayList(d.DefaultGestures));
            })
            .ToArray();
    }
}

/// <summary>The groups of places, in the location menu's order; the place buttons leave a gap between groups.</summary>
public enum PlaceGroup { Drives, Devices, Collections, Folders, Bookmarks, Servers }

/// <summary>
/// A place the location menu (Alt+F1, Alt+F2) offers and the place buttons above each panel show (D-52, D-53).
/// <see cref="Location"/> is null only for a new connection and for a place that opens outside FileCat (<see cref="Opens"/>).
/// </summary>
public sealed record Place(LocalizedText Title, LocalizedText? Detail, Location? Location, Func<Avalonia.Media.IImage?> Icon)
{
    public PlaceGroup Group { get; init; }

    /// <summary>The drive it is, which opens at the folder another panel shows there.</summary>
    public DriveTag? Drive { get; init; }

    /// <summary>The drive letter that opens it at once in the menu.</summary>
    public char? Letter { get; init; }

    /// <summary>What its button says beside the icon, where the icon alone would not tell it apart (a drive's letter, a bookmark's name).</summary>
    public LocalizedText? BarLabel { get; init; }

    /// <summary>More for its button's tip (a bookmark's key).</summary>
    public LocalizedText? BarTip { get; init; }

    /// <summary>Other views of the place (the Registry's 64-bit and 32-bit views): listed after it in the menu, on its button's menu.</summary>
    public IReadOnlyList<Place> Variants { get; init; } = [];

    /// <summary>Opens the connection dialog instead of a place.</summary>
    public bool Connects { get; init; }

    /// <summary>Opens outside FileCat instead of in a panel: Windows' Recycle Bin, whose items only it can restore.</summary>
    public Action? Opens { get; init; }

    /// <summary>Opens in a panel (not a dialog or a window of its own), so also in a new tab.</summary>
    public bool OpensInPanel => !Connects && Opens is null;
}
