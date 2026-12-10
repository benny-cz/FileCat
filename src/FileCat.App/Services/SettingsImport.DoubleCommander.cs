using System.Xml.Linq;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.App.Services;

internal static partial class SettingsImport
{
    private static void ReadDoubleCommander(string path, bool profileFolder, ImportReview review)
    {
        XElement? primary = profileFolder ? null : ReadDoubleRoot(path);
        bool profile = profileFolder || Path.GetFileName(path).Equals("doublecmd.xml", StringComparison.OrdinalIgnoreCase);
        string directory = profileFolder ? path : Path.GetDirectoryName(path)!;
        XElement? config = profileFolder ? Companion("doublecmd.xml", "Layout", "Behaviours", "FilesViews", "Tabs", "DirectoryHotList", "ConfigVersion") : primary;
        XElement? live = profile ? Companion("tabs.xml", "Tabs") : null;
        XElement? local = profile ? Companion("localconfig.xml", "DirectoryHotList") : null;
        XElement? favorites = (profile ? Companion("favoritetabs.xml", "FavoriteTabsList") : null) ?? primary;
        if (profileFolder && config is null && live is null && local is null && favorites is null)
            throw new InvalidDataException("This folder contains no recognized Double Commander profile files.");

        var layout = config?.Element("Layout");
        var sorting = config?.Element("FilesViews")?.Element("Sorting");
        bool rows = Flag(layout?.Element("HorizontalFilePanels")?.Value) == true;
        bool activeRight = Flag(config?.Element("Behaviours")?.Element("ActiveRight")?.Value) == true;
        review.Preference(ImportedPreference.Toolbar, Flag((string?)layout?.Element("ButtonBar")?.Attribute("Enabled")));
        review.Preference(ImportedPreference.CommandLine, Flag(layout?.Element("CmdLine")?.Value));
        review.Preference(ImportedPreference.FunctionKeys, Flag(layout?.Element("KeyButtons")?.Value));
        review.Preference(ImportedPreference.NaturalSort, Flag(sorting?.Element("NaturalSorting")?.Value));
        int? folderMode = Number(sorting?.Element("SortFolderMode")?.Value);
        review.Preference(ImportedPreference.DirectoriesFirst, folderMode switch { 0 or 1 => true, 2 => false, _ => null });
        if (folderMode == 0) review.Note("Double Commander sorts directories by name in this profile. FileCat uses the tab’s sort field for directories.");

        var opened = live?.Element("Tabs")?.Element("OpenedTabs") ?? config?.Element("Tabs")?.Element("OpenedTabs");
        if (opened is not null)
        {
            string label = profile || Path.GetFileName(path).Equals("tabs.xml", StringComparison.OrdinalIgnoreCase)
                ? "Double Commander" : Path.GetFileNameWithoutExtension(path);
            review.AddWorkspace(label, ReadDoublePanel(opened.Element("Left"), review),
                ReadDoublePanel(opened.Element("Right"), review), activeRight, rows);
        }

        var hotlist = local?.Element("DirectoryHotList") ?? config?.Element("DirectoryHotList");
        if (hotlist is not null) ReadDoubleHotlist(hotlist, review);
        if (favorites?.Element("FavoriteTabsList") is { } list)
            ReadDoubleFavorites(list, favorites.Element("ActualTabs"), activeRight, rows, review);

        XElement? Companion(string name, params string[] children) => ReadCompanion(directory, name, file =>
        {
            var root = ReadXml(file);
            if (root.Name != "doublecmd" || !children.Any(child => root.Element(child) is not null))
                throw new InvalidDataException("This file is missing the expected Double Commander settings.");
            return root;
        }, review);
    }

    private static XElement ReadDoubleRoot(string path)
    {
        var root = ReadXml(path);
        if (root.Name != "doublecmd" || !root.Elements().Any(child =>
                child.Name.LocalName is "Tabs" or "FavoriteTabsList" or "DirectoryHotList" or "Layout" or "ConfigVersion"))
            throw new InvalidDataException("This is not a recognized Double Commander configuration, tab set, or hotlist.");
        return root;
    }

    private static PanelState? ReadDoublePanel(XElement? element, ImportReview review)
    {
        if (element is null) return null;
        return Panel(element.Elements("Tab").Select(tab => ReadDoubleTab(tab, review)),
            Number(element.Element("ActiveTab")?.Value) ?? 0, review);
    }

    private static XElement? ActiveDoubleElement(IEnumerable<XElement> nodes) =>
        nodes.FirstOrDefault(node => Flag((string?)node.Attribute("Active")) == true) ?? nodes.LastOrDefault();

    private static TabState ReadDoubleTab(XElement tab, ImportReview review)
    {
        var fileView = tab.Element("FileView");
        string? path = tab.Element("Path")?.Value;
        if (fileView?.Element("History") is { } history)
        {
            var entry = ActiveDoubleElement(history.Elements("Entry"));
            if (!string.Equals((string?)entry?.Element("FileSource")?.Attribute("Type"), "FileSystem", StringComparison.OrdinalIgnoreCase))
                return FolderTab(review, null);
            path = ActiveDoubleElement(entry!.Element("Paths")?.Elements("Path") ?? [])?.Value;
        }

        int lockMode = Number(tab.Element("Options")?.Value) ?? 0;
        var root = Folder(tab.Element("LockPath")?.Value);
        if (lockMode == 1) review.Note("Strictly locked tabs use FileCat’s navigation lock. Changing folders opens another tab.");
        else if (lockMode is < 0 or > 3) review.Note("Some Double Commander tab lock modes have no FileCat equivalent.");
        if (lockMode is 1 or 2 or 3 && root is not null) path = root.Path;
        else if (lockMode is 1 or 2 or 3 && !string.IsNullOrEmpty(tab.Element("LockPath")?.Value))
            review.Note("Some lock roots could not be imported. Their tabs lock at the imported folder instead.");

        var sorts = fileView?.Element("Sortings")?.Elements("Sorting");
        var primary = sorts?.FirstOrDefault();
        if (sorts?.Skip(1).Any() == true) review.Note("Double Commander’s secondary sort fields are omitted.");
        var (sort, descending) = ReadDoubleSort(primary, review);
        return FolderTab(review, path, tab.Element("Title")?.Value, sort, descending, lockMode, root);
    }

    private static (SortField? Field, bool Descending) ReadDoubleSort(XElement? node, ImportReview review)
    {
        if (node is null) return (null, false);
        int? direction = Number(node.Element("Direction")?.Value);
        if (direction == 0) return (SortField.None, false);
        int? function = Number(node.Element("Function")?.Value);
        SortField? sort = function switch
        {
            0 or 12 => SortField.Name, 1 => SortField.Extension, 2 => SortField.Size, 3 => SortField.Attributes,
            7 => SortField.Modified, 8 => SortField.Created, _ => null,
        };
        if (function == 12) review.Note("Double Commander’s base-name sort uses FileCat’s full-name sort.");
        else if (sort is null) review.Note("Some Double Commander sort fields have no FileCat equivalent.");
        return (sort, direction == 2);
    }

    private static void ReadDoubleHotlist(XElement list, ImportReview review)
    {
        var groups = new List<string>();
        int depth = 0;
        foreach (var item in list.Elements("HotDir"))
        {
            string name = (string?)item.Attribute("Name") ?? string.Empty;
            if (HotlistGroup(name, groups, ref depth)) continue;
            review.AddBookmark((string?)item.Attribute("Path"), name, groups);
            if (!string.IsNullOrEmpty((string?)item.Attribute("Target")))
                review.Note("Double Commander’s paired hotlist destinations are omitted. Each bookmark opens one folder.");
        }
    }

    private static void ReadDoubleFavorites(XElement list, XElement? actual, bool activeRight, bool rows, ImportReview review)
    {
        var locations = new Dictionary<Guid, XElement>();
        foreach (var node in actual?.Elements() ?? [])
        {
            string name = node.Name.LocalName;
            if (name.StartsWith("GUID", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(name.AsSpan(4), out var id))
                locations.TryAdd(id, node);
        }
        var groups = new List<string>();
        int depth = 0;
        foreach (var item in list.Elements("FavoriteTabs"))
        {
            string name = (string?)item.Attribute("Name") ?? "Double Commander favorite";
            if (HotlistGroup(name, groups, ref depth)) continue;
            if (!Guid.TryParse((string?)item.Attribute("UniqueID"), out var id) || !locations.TryGetValue(id, out var set))
            {
                review.Note("Some Double Commander favorites were missing their saved tab data.");
                continue;
            }
            if (review.Workspaces.Count >= 64)
            {
                review.Note("Only the first 64 tab sets are available in one import.");
                break;
            }
            if (groups.Count > 0) name = string.Join(" - ", groups) + " - " + name;
            review.AddWorkspace(name, ReadDoublePanel(set.Element("Left"), review), ReadDoublePanel(set.Element("Right"), review),
                activeRight, rows);
            if ((string?)item.Attribute("DestLeft") is { } left && left != "0" ||
                (string?)item.Attribute("DestRight") is { } right && right != "1" ||
                item.Attribute("ExistingKeep") is not null)
                review.Note("Double Commander favorites open as saved workspaces with their recorded panels and tabs.");
        }
    }
}
