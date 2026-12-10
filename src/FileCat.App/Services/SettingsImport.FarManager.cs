using System.Globalization;
using System.Xml.Linq;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.App.Services;

internal static partial class SettingsImport
{
    private static void ReadFarManager(string path, ImportReview review)
    {
        var root = ReadXml(path);
        if (root.Name != "farconfig") throw new InvalidDataException("This is not a Far Manager .farconfig export.");
        var general = root.Element("generalconfig");
        var local = root.Element("localconfig");
        if (local is null)
            review.Note("This export contains no local panel state. Include Far Manager’s local profile to import the starting folders.");
        review.AddWorkspace("Far Manager", ReadFarPanel(general, local, "Panel.Left", review),
            ReadFarPanel(general, local, "Panel.Right", review), FarFlag(local, "Panel", "LeftFocus") == false);
        review.Preference(ImportedPreference.FunctionKeys, FarFlag(general, "Screen", "KeyBar"));
        review.Preference(ImportedPreference.NaturalSort, FarFlag(general, "System.Sort", "DigitsAsNumbers"));
        if (OperatingSystem.IsWindows()) review.Preference(ImportedPreference.ShowHidden, FarFlag(general, "Panel", "ShowHidden"));
        var left = FarFlag(general, "Panel.Left", "DirectoriesFirst");
        var right = FarFlag(general, "Panel.Right", "DirectoriesFirst");
        if (left == right) review.Preference(ImportedPreference.DirectoriesFirst, left);
        else review.Note("Far Manager’s directories-first preference can be imported when both panels explicitly agree.");

        var shortcuts = root.Element("shortcuts")?.Element("hierarchicalconfig")?.Elements("key")
            .FirstOrDefault(key => (string?)key.Attribute("name") == "Shortcuts");
        if (shortcuts is not null) ReadFarShortcuts(shortcuts, review);
    }

    private static PanelState? ReadFarPanel(XElement? general, XElement? local, string panel, ImportReview review)
    {
        string? path = FarSetting(local, panel, "Folder", "text");
        if (string.IsNullOrEmpty(path)) return null;
        ulong? mode = FarNumber(general, panel, "SortMode");
        SortField? sort = mode switch
        {
            0 => SortField.None, 1 => SortField.Name, 2 => SortField.Extension, 3 => SortField.Modified,
            4 => SortField.Created, 6 => SortField.Size, _ => null,
        };
        if (mode.HasValue && sort is null) review.Note("Some Far Manager sort modes have no FileCat equivalent.");
        bool descending = FarFlag(general, panel, "ReverseSortOrder") == true;
        return Panel([FolderTab(review, path, sort: sort, descending: descending)], 0, review);
    }

    private static void ReadFarShortcuts(XElement shortcuts, ImportReview review)
    {
        foreach (var group in shortcuts.Elements("key"))
        {
            if (Number((string?)group.Attribute("name")) is not int slot || slot is < 0 or > 9) continue;
            var fields = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var value in group.Elements("value"))
                if ((string?)value.Attribute("name") is { } name) fields.TryAdd(name, value);

            bool first = true;
            foreach (var key in fields.Keys.Where(key => key.StartsWith("Shortcut", StringComparison.Ordinal))
                .OrderBy(key => Number(key[8..]) ?? int.MaxValue))
            {
                string suffix = key[8..];
                if (Number(suffix) is not >= 0) continue;
                string? path = FarText(fields[key]);
                if (string.IsNullOrEmpty(path)) continue;
                var plugin = fields.GetValueOrDefault("PluginGuid" + suffix);
                string? pluginId = FarText(plugin);
                if (plugin is not null && (!Guid.TryParse(pluginId, out var guid) || guid != Guid.Empty) ||
                    HasFarPluginValue(fields.GetValueOrDefault("PluginFile" + suffix)) ||
                    HasFarPluginValue(fields.GetValueOrDefault("PluginData" + suffix)))
                {
                    review.Note("Far Manager plugin shortcuts were skipped.");
                    continue;
                }
                int before = review.Bookmarks.Count;
                review.AddBookmark(path, FarText(fields.GetValueOrDefault("Name" + suffix)), slot: first ? slot : null);
                if (review.Bookmarks.Count > before) first = false;
            }
        }
    }

    private static string? FarText(XElement? field) =>
        (string?)field?.Attribute("type") == "text" ? (string?)field!.Attribute("value") : null;

    private static bool HasFarPluginValue(XElement? field) => field is not null && FarText(field) != string.Empty;

    private static string? FarSetting(XElement? section, string key, string name, string type) =>
        (string?)section?.Elements("setting").LastOrDefault(node =>
            (string?)node.Attribute("key") == key && (string?)node.Attribute("name") == name && (string?)node.Attribute("type") == type)
            ?.Attribute("value");

    private static ulong? FarNumber(XElement? section, string key, string name) =>
        ulong.TryParse(FarSetting(section, key, name, "qword"), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value)
            ? value : null;

    private static bool? FarFlag(XElement? section, string key, string name) =>
        FarNumber(section, key, name) switch { 0 => false, 1 => true, _ => null };
}
