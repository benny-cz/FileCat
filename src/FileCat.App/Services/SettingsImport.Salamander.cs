using System.Globalization;
using System.Text;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.App.Services;

internal static partial class SettingsImport
{
    private const string SalamanderRoot = @"HKEY_CURRENT_USER\Software\Altap\Altap Salamander 4.0\";

    private sealed record SalamanderValue(string? Text, uint? Dword);

    private static void ReadSalamander(string path, int? codePage, ImportReview review)
    {
        var (text, _) = ReadText(path, codePage, mixedValues: false);
        using var lines = new StringReader(text);
        string? header = lines.ReadLine()?.Trim();
        if (header is not ("REGEDIT4" or "Windows Registry Editor Version 5.00"))
            throw new InvalidDataException("Select an exported Salamander REGEDIT4 or Registry Editor Version 5 file.");

        var sections = new Dictionary<string, Dictionary<string, SalamanderValue>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, SalamanderValue>? section = null;
        while (lines.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                string key = line[1..^1];
                section = null;
                if (!key.StartsWith(SalamanderRoot, StringComparison.OrdinalIgnoreCase)) continue;
                key = key[SalamanderRoot.Length..];
                if (key.Equals("Configuration", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Left Panel", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Right Panel", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith(@"Hot Paths\", StringComparison.OrdinalIgnoreCase) && Number(key[10..]) is >= 0 and <= 30)
                {
                    if (!sections.TryGetValue(key, out section))
                        sections[key] = section = new(StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }
            if (section is null || !ReadRegistryString(line, out string name, out int end)) continue;
            string value = line[end..].TrimStart();
            if (!value.StartsWith('=')) continue;
            value = value[1..].TrimStart();
            if (ReadRegistryString(value, out string decoded, out end) && end == value.Length)
                section[name] = new SalamanderValue(decoded, null);
            else if (value.StartsWith("dword:", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(value.AsSpan(6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint word))
                section[name] = new SalamanderValue(null, word);
        }
        if (sections.Count == 0) throw new InvalidDataException("This export has no supported Altap Salamander 4.0 settings.");

        var config = sections.GetValueOrDefault("Configuration");
        bool newerOnTop = SalamanderFlag(config, "Sort Newer On Top") == true;
        review.AddWorkspace("Salamander",
            ReadSalamanderPanel(sections.GetValueOrDefault("Left Panel"), newerOnTop, review),
            ReadSalamanderPanel(sections.GetValueOrDefault("Right Panel"), newerOnTop, review),
            SalamanderFlag(config, "Right Panel Focused") == true);
        review.Preference(ImportedPreference.Toolbar, SalamanderFlag(config, "Show Top ToolBar"));
        review.Preference(ImportedPreference.CommandLine, SalamanderFlag(config, "Command Line"));
        review.Preference(ImportedPreference.FunctionKeys, SalamanderFlag(config, "Show Bottom ToolBar"));
        review.Preference(ImportedPreference.NaturalSort, SalamanderFlag(config, "Sort Detects Numbers"));
        if (OperatingSystem.IsWindows())
            review.Preference(ImportedPreference.ShowHidden, !SalamanderFlag(config, "Hide Hidden and System Files and Directories"));

        for (int i = 1; i <= 30; i++)
        {
            var shortcut = sections.GetValueOrDefault(@"Hot Paths\" + i.ToString(CultureInfo.InvariantCulture));
            if (i == 10 && string.IsNullOrEmpty(shortcut?.GetValueOrDefault("Path")?.Text))
                shortcut = sections.GetValueOrDefault(@"Hot Paths\0");
            review.AddBookmark(shortcut?.GetValueOrDefault("Path")?.Text, shortcut?.GetValueOrDefault("Name")?.Text,
                slot: i == 10 ? 0 : i < 10 ? i : null);
        }
    }

    private static bool ReadRegistryString(string text, out string value, out int end)
    {
        value = string.Empty;
        end = 0;
        if (!text.StartsWith('"')) return false;
        var decoded = new StringBuilder();
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                value = decoded.ToString();
                end = i + 1;
                return true;
            }
            if (text[i] == '\\' && (++i == text.Length || text[i] is not ('\\' or '"'))) return false;
            decoded.Append(text[i]);
        }
        return false;
    }

    private static bool? SalamanderFlag(Dictionary<string, SalamanderValue>? values, string name) =>
        values?.GetValueOrDefault(name)?.Dword switch { 0 => false, 1 => true, _ => null };

    private static PanelState? ReadSalamanderPanel(Dictionary<string, SalamanderValue>? panel, bool newerOnTop, ImportReview review)
    {
        if (panel is null) return null;
        uint? mode = panel.GetValueOrDefault("Sort Type")?.Dword;
        SortField? sort = mode switch
        {
            0 => SortField.Name, 1 => SortField.Extension, 2 => SortField.Modified, 3 => SortField.Size,
            4 => SortField.Attributes, _ => null,
        };
        if (mode is > 4) review.Note("Some Salamander sort modes have no FileCat equivalent.");
        bool descending = (SalamanderFlag(panel, "Reverse Sort") == true) ^ (sort == SortField.Modified && newerOnTop);
        return Panel([FolderTab(review, panel.GetValueOrDefault("Path")?.Text, sort: sort, descending: descending)], 0, review);
    }
}
