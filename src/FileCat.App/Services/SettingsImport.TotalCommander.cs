using System.Text;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.App.Services;

internal static partial class SettingsImport
{
    private static void ReadTotalCommander(string path, int? codePage, ImportReview review)
    {
        var ini = ReadTotalCommanderIni(path, codePage);
        if (ini.Count == 0) throw new InvalidDataException("This file has no recognized Total Commander sections.");
        var export = ini.GetValueOrDefault("activetabs");
        var other = ini.GetValueOrDefault("inactivetabs");
        if (export is not null || other is not null)
        {
            var first = ReadTotalPanel(export, null, profile: false, review);
            var second = ReadTotalPanel(other, null, profile: false, review);
            var order = first is null || second is null ? ImportedPanelOrder.SingleSideUnknown : ImportedPanelOrder.FirstSideUnknown;
            review.AddWorkspace(Path.GetFileNameWithoutExtension(path), first ?? second, first is null ? null : second,
                activeRight: false, order: order);
            if (other is not null && (first is null) != (second is null))
                review.Note("Only one group in the tab export contained importable folders.");
            return;
        }

        var configuration = ini.GetValueOrDefault("Configuration");
        var layout = ini.GetValueOrDefault("Layout");
        review.AddWorkspace("Total Commander", ReadTotalPanel(ini.GetValueOrDefault("LeftTabs"), ini.GetValueOrDefault("Left"), true, review),
            ReadTotalPanel(ini.GetValueOrDefault("RightTabs"), ini.GetValueOrDefault("Right"), true, review),
            Bit(Number(configuration?.GetValueOrDefault("ActiveRight"))) == true);
        review.Preference(ImportedPreference.Toolbar, Bit(Number(layout?.GetValueOrDefault("ButtonBar"))));
        review.Preference(ImportedPreference.CommandLine, Bit(Number(layout?.GetValueOrDefault("CmdLine"))));
        review.Preference(ImportedPreference.FunctionKeys, Bit(Number(layout?.GetValueOrDefault("KeyButtons"))));

        var hotlist = ini.GetValueOrDefault("DirMenu");
        string? redirect = hotlist?.GetValueOrDefault("RedirectSection");
        if (redirect is not null && redirect is not ("0" or ""))
        {
            // Only a named sibling may be opened automatically. The chooser also accepts a hotlist by itself.
            hotlist = IsIniSibling(redirect) && !Path.GetFileName(path).Equals(redirect, StringComparison.OrdinalIgnoreCase)
                ? ReadCompanion(Path.GetDirectoryName(path)!, redirect, file => ReadTotalCommanderIni(file, codePage), review)?
                    .GetValueOrDefault("DirMenu")
                : null;
            if (hotlist is null || hotlist.ContainsKey("RedirectSection"))
            {
                review.Note("The redirected directory hotlist could not be included. Select its INI file separately.");
                hotlist = null;
            }
        }
        if (hotlist is not null) ReadTotalHotlist(hotlist, review);
    }

    private static bool IsIniSibling(string value) =>
        value.Length <= 255 && !value.Any(char.IsControl) &&
        !value.AsSpan().ContainsAny("/\\:<>\"|?*") && value.EndsWith(".ini", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, Dictionary<string, string>> ReadTotalCommanderIni(string path, int? codePage)
    {
        var (text, encoding) = ReadText(path, codePage, mixedValues: true);
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Left", "Right", "LeftTabs", "RightTabs", "ActiveTabs", "InactiveTabs", "Configuration", "Layout", "DirMenu",
        };
        Dictionary<string, string>? section = null;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            line = line.AsSpan().Trim(" \t").ToString();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                string name = line[1..^1].Trim();
                if (!supported.Contains(name)) section = null;
                else if (!sections.TryGetValue(name, out section))
                    sections[name] = section = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int equals = line.IndexOf('=');
            if (section is null || equals <= 0) continue;
            string key = line[..equals].Trim();
            section[key] = DecodeIniValue(line.AsSpan(equals + 1).Trim(" \t").ToString(), encoding);
        }
        return sections;
    }

    private static PanelState? ReadTotalPanel(Dictionary<string, string>? tabs, Dictionary<string, string>? panel,
        bool profile, ImportReview review)
    {
        if (tabs is null && panel is null) return null;
        int selected = Number(tabs?.GetValueOrDefault("activetab")) ?? 0;
        var rows = new List<TabState>();
        if (tabs is not null)
        {
            foreach (string key in NumberedKeys(tabs, "", "_path"))
            {
                string id = key[..^5];
                string[] options = tabs.GetValueOrDefault(id + "_options")?.Split('|', 8) ?? [];
                int lockMode = Number(options.ElementAtOrDefault(5)) ?? 0;
                NoteTotalLock(review, lockMode);
                rows.Add(FolderTab(review, tabs[key], tabs.GetValueOrDefault(id + "_caption"),
                    TotalSort(Number(options.ElementAtOrDefault(1)), review),
                    Bit(Number(options.ElementAtOrDefault(2))) == true, lockMode));
            }
        }
        if (profile)
        {
            string? path = panel?.GetValueOrDefault("path");
            if (path is not null || rows.Count > 0)
            {
                selected = Math.Clamp(selected, 0, rows.Count);
                int lockMode = Number(tabs?.GetValueOrDefault("activelocked")) ?? 0;
                NoteTotalLock(review, lockMode);
                rows.Insert(selected, FolderTab(review, path, tabs?.GetValueOrDefault("activecaption"),
                    TotalSort(Number(panel?.GetValueOrDefault("sortorder")), review),
                    Bit(Number(panel?.GetValueOrDefault("negative Sortorder"))) == true, lockMode));
            }
        }
        return Panel(rows, selected, review);
    }

    private static SortField? TotalSort(int? mode, ImportReview review)
    {
        if (mode is < 0 or > 4) review.Note("Some Total Commander sort modes have no FileCat equivalent.");
        return mode switch { 0 => SortField.Name, 1 => SortField.Extension, 2 => SortField.Size, 3 => SortField.Modified, 4 => SortField.None, _ => null };
    }

    private static void NoteTotalLock(ImportReview review, int lockMode)
    {
        if (lockMode == 1) review.Note("Strictly locked tabs use FileCat’s navigation lock. Changing folders opens another tab.");
        else if (lockMode == 2) review.Note("Locks that allow directory changes use FileCat’s return-to-root lock.");
        else if (lockMode != 0) review.Note("Some Total Commander tab lock modes have no FileCat equivalent.");
    }

    private static void ReadTotalHotlist(Dictionary<string, string> hotlist, ImportReview review)
    {
        var groups = new List<string>();
        int depth = 0;
        foreach (string key in NumberedKeys(hotlist, "menu", ""))
        {
            string id = key[4..];
            string name = RemoveMenuAccelerators(hotlist[key]);
            if (HotlistGroup(name, groups, ref depth)) continue;
            string? command = hotlist.GetValueOrDefault("cmd" + id);
            if (string.IsNullOrEmpty(command)) continue;
            if (command.Length <= 3 || !command.StartsWith("cd", StringComparison.OrdinalIgnoreCase) || !char.IsWhiteSpace(command[2]))
            {
                review.Note("Some Total Commander hotlist entries were commands and were skipped.");
                continue;
            }
            string folder = command[3..].Trim();
            if (folder.StartsWith('"') && folder.EndsWith('"') && folder.Length > 1) folder = folder[1..^1];
            review.AddBookmark(folder, name, groups);
            if (!string.IsNullOrEmpty(hotlist.GetValueOrDefault("path" + id)))
                review.Note("Total Commander’s paired hotlist destinations are omitted. Each bookmark opens one folder.");
        }
    }

    private static string RemoveMenuAccelerators(string name)
    {
        var label = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] == '&')
            {
                i++;
                if (i == name.Length) break;
            }
            label.Append(name[i]);
        }
        return label.ToString();
    }

    private static IEnumerable<string> NumberedKeys(Dictionary<string, string> section, string prefix, string suffix) =>
        section.Keys.Where(key => key.Length > prefix.Length + suffix.Length &&
                key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Select(key => (Index: Number(key[prefix.Length..(key.Length - suffix.Length)]) ?? -1, Key: key))
            .Where(item => item.Index >= 0)
            .OrderBy(item => item.Index)
            .Select(item => item.Key);
}
