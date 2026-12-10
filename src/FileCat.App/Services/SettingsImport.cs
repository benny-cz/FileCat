using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.Services;

internal enum ImportSource { TotalCommander, DoubleCommander, Salamander, FarManager }

internal enum ImportedPreference { Toolbar, CommandLine, FunctionKeys, ShowHidden, NaturalSort, DirectoriesFirst }

internal enum ImportedPanelOrder { Known, FirstSideUnknown, SingleSideUnknown }

internal sealed record ImportedWorkspace(WorkspaceState State, ImportedPanelOrder Order)
{
    internal WorkspaceState Arrange(string name, bool? firstOnRight = null)
    {
        var panels = State.Panels.ToList();
        if (Order == ImportedPanelOrder.SingleSideUnknown && firstOnRight.HasValue)
            panels.Add(SettingsImport.ComputerPanel());
        if (Order != ImportedPanelOrder.Known && firstOnRight == true)
            panels.Reverse();
        return new WorkspaceState
        {
            Name = name,
            Panels = panels,
            ActivePanelId = State.ActivePanelId,
            Layout = State.Layout,
        };
    }
}

internal sealed class ImportReview
{
    internal List<ImportedWorkspace> Workspaces { get; } = [];
    internal List<BookmarkEntry> Bookmarks { get; } = [];
    internal Dictionary<ImportedPreference, bool> Preferences { get; } = [];
    internal List<string> Notes { get; } = [];
    internal bool HasItems => Workspaces.Count + Bookmarks.Count + Preferences.Count > 0;

    internal void Note(string message)
    {
        const int maxNotes = 40;
        if (Notes.Count < maxNotes && !Notes.Contains(message)) Notes.Add(message);
        else if (Notes.Count == maxNotes && !Notes.Contains(message)) Notes.Add("Additional import notes were omitted.");
    }

    internal void AddBookmark(string? path, string? name, IReadOnlyList<string>? groups = null, int? slot = null)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (SettingsImport.Folder(path) is not { } location)
        {
            Note("Some bookmarks used a command, plugin, or a folder path unsupported on this computer and were skipped.");
            return;
        }
        name = string.IsNullOrWhiteSpace(name) ? SettingsImport.FolderName(location) : name.Trim();
        if (name.Length + (groups?.Sum(group => group.Length + 3) ?? 0) > 1024 || Bookmarks.Count >= 2000)
        {
            Note("Bookmark import is limited to 2,000 bookmarks and 1,024 characters per name.");
            return;
        }
        if (groups is { Count: > 0 }) name = string.Join(" / ", groups) + " / " + name;
        Bookmarks.Add(new BookmarkEntry { Name = name, Location = location, Slot = slot });
    }

    internal void AddWorkspace(string name, PanelState? left, PanelState? right, bool activeRight,
        bool rows = false, ImportedPanelOrder order = ImportedPanelOrder.Known)
    {
        if (left is null && right is null) return;
        if (Workspaces.Count >= 64)
        {
            Note("Only the first 64 tab sets are available in one import.");
            return;
        }
        var active = (activeRight ? right : left) ?? left ?? right!;
        if ((left?.Tabs.Count ?? 0) + (right?.Tabs.Count ?? 0) > SettingsImport.MaxWorkspaceTabs)
        {
            Note("A tab set exceeded FileCat’s limit of 512 tabs and was skipped.");
            return;
        }
        if (order != ImportedPanelOrder.SingleSideUnknown && (left is null || right is null))
        {
            left ??= SettingsImport.ComputerPanel();
            right ??= SettingsImport.ComputerPanel();
            Note("A panel with no importable folders opens at Computer.");
        }
        var state = new WorkspaceState
        {
            Name = name,
            Panels = new[] { left, right }.OfType<PanelState>().ToList(),
            ActivePanelId = active.Id,
            Layout = rows ? "Rows" : "Columns",
        };
        Workspaces.Add(new ImportedWorkspace(state, order));
    }

    internal void Preference(ImportedPreference key, bool? value)
    {
        if (value.HasValue) Preferences[key] = value.Value;
    }
}

internal static partial class SettingsImport
{
    internal const int MaxWorkspaceTabs = 512;
    internal const int MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxPathLength = 4096;
    private const int MaxGroupDepth = 16;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string PreferenceLabel(ImportedPreference key) => key switch
    {
        ImportedPreference.Toolbar => "Show toolbar",
        ImportedPreference.CommandLine => "Show command line",
        ImportedPreference.FunctionKeys => "Show function key bar",
        ImportedPreference.ShowHidden => "Show hidden and system files",
        ImportedPreference.NaturalSort => "Natural number sorting",
        ImportedPreference.DirectoriesFirst => "Directories first",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    internal static bool CurrentPreference(AppSettings settings, ImportedPreference key) => key switch
    {
        ImportedPreference.Toolbar => settings.ShowToolbar,
        ImportedPreference.CommandLine => settings.ShowCommandLine,
        ImportedPreference.FunctionKeys => settings.ShowFunctionKeyBar,
        ImportedPreference.ShowHidden => settings.ShowHidden,
        ImportedPreference.NaturalSort => settings.NaturalSort,
        ImportedPreference.DirectoriesFirst => settings.DirectoriesFirst,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    internal static void SetPreference(AppSettings settings, ImportedPreference key, bool value)
    {
        switch (key)
        {
            case ImportedPreference.Toolbar: settings.ShowToolbar = value; break;
            case ImportedPreference.CommandLine: settings.ShowCommandLine = value; break;
            case ImportedPreference.FunctionKeys: settings.ShowFunctionKeyBar = value; break;
            case ImportedPreference.ShowHidden: settings.ShowHidden = value; break;
            case ImportedPreference.NaturalSort: settings.NaturalSort = value; break;
            case ImportedPreference.DirectoriesFirst: settings.DirectoriesFirst = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(key));
        }
    }

    internal static ImportReview Read(ImportSource source, string path, bool profileFolder = false, int? codePage = null)
    {
        var review = new ImportReview();
        switch (source)
        {
            case ImportSource.TotalCommander: ReadTotalCommander(path, codePage, review); break;
            case ImportSource.DoubleCommander: ReadDoubleCommander(path, profileFolder, review); break;
            case ImportSource.Salamander: ReadSalamander(path, codePage, review); break;
            case ImportSource.FarManager: ReadFarManager(path, review); break;
            default: throw new ArgumentOutOfRangeException(nameof(source));
        }
        return review;
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
        long length = stream.Length;
        if (length > MaxFileBytes) throw new InvalidDataException("The selected file exceeds the 8 MiB import limit.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("The source file changed while it was being read.");
        return bytes;
    }

    private static XElement ReadXml(string path)
    {
        using var input = new MemoryStream(ReadFile(path));
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxFileBytes,
        });
        return XDocument.Load(reader).Root ?? throw new InvalidDataException("The XML export has no root element.");
    }

    private static T? ReadCompanion<T>(string directory, string fileName, Func<string, T> read, ImportReview review) where T : class
    {
        try { return read(Path.Combine(directory, fileName)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or DecoderFallbackException)
        {
            review.Note("Could not read " + fileName + ". Check the profile folder or select the file separately.");
            return null;
        }
    }

    private static Encoding LegacyEncoding(int? codePage) =>
        (codePage == 65001 ? StrictUtf8 : CodePagesEncodingProvider.Instance.GetEncoding(codePage ?? 0))
        ?? CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    // A Total Commander INI may mix ANSI values with UTF-8 values marked by their own BOM.
    private static (string Text, Encoding? ValueEncoding) ReadText(string path, int? codePage, bool mixedValues)
    {
        ReadOnlySpan<byte> bytes = ReadFile(path);
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
            return (StrictUtf8.GetString(bytes[3..]), null);
        if (bytes.StartsWith(Encoding.Unicode.Preamble))
            return (Encoding.Unicode.GetString(bytes[2..]), null);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
            return (Encoding.BigEndianUnicode.GetString(bytes[2..]), null);
        Encoding legacy = LegacyEncoding(codePage);
        return mixedValues ? (Encoding.Latin1.GetString(bytes), legacy) : (legacy.GetString(bytes), null);
    }

    private static string DecodeIniValue(string value, Encoding? legacy)
    {
        if (legacy is null) return value;
        ReadOnlySpan<byte> bytes = Encoding.Latin1.GetBytes(value);
        return bytes.StartsWith(Encoding.UTF8.Preamble) ? StrictUtf8.GetString(bytes[3..]) : legacy.GetString(bytes);
    }

    private static int? Number(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : null;

    private static bool? Bit(int? value) => value switch { 0 => false, 1 => true, _ => null };

    private static bool? Flag(string? value) =>
        bool.TryParse(value, out bool result) ? result : Bit(Number(value));

    internal static Location? Folder(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength || path.Any(char.IsControl)) return null;
        if (OperatingSystem.IsWindows())
        {
            path = path.Replace('/', '\\');
            bool drive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            if (!drive)
            {
                if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                string[] unc = path[2..].Split('\\', 3);
                if (unc.Length < 2 || unc[0] is "" or "." or ".." || unc[1] is "" or "." or ".." ||
                    unc[1].Equals("pipe", StringComparison.OrdinalIgnoreCase) || unc[1].Equals("mailslot", StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            if (path.AsSpan(drive ? 2 : 0).ContainsAny(":<>\"|?*")) return null;
        }
        else if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal)) return null;

        try { return Location.FileSystem(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    internal static string FolderName(Location location)
    {
        string leaf = Path.GetFileName(location.Path);
        return leaf.Length == 0 ? location.Path : leaf;
    }

    internal static PanelState ComputerPanel() => new()
    {
        Tabs = [new TabState { Location = new Location(Schemes.Computer, string.Empty) }],
    };

    private static TabState FolderTab(ImportReview review, string? path, string? title = null, SortField? sort = null,
        bool descending = false, int lockMode = 0, Location? root = null)
    {
        var location = Folder(path);
        if (location is null)
        {
            review.Note("Some tabs used a plugin or an unsupported or missing folder path and were skipped.");
            return new TabState();
        }
        if (title?.Length > FileCat.App.ViewModels.TabViewModel.MaxCustomNameLength)
        {
            title = null;
            review.Note("Some tab names exceeded 200 characters. Those tabs use automatic names.");
        }
        return new TabState
        {
            Location = location,
            CustomName = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            SortField = sort ?? SortField.Name,
            SortDescending = descending && sort is not (null or SortField.None),
            Locked = lockMode is 1 or 2 or 3,
            ReturnToRoot = lockMode == 2,
            LockedRoot = lockMode is 1 or 2 or 3 ? root ?? location : null,
        };
    }

    private static PanelState? Panel(IEnumerable<TabState> rows, int selected, ImportReview review)
    {
        var panel = new PanelState();
        long nearest = long.MaxValue;
        int index = 0;
        foreach (var row in rows)
        {
            if (row.Location is not null)
            {
                long distance = Math.Abs(index - (long)selected);
                // On an equal distance select the row after the skipped tab, as when a tab closes.
                if (distance <= nearest)
                {
                    nearest = distance;
                    panel.ActiveTab = panel.Tabs.Count;
                }
                panel.Tabs.Add(row);
                if (panel.Tabs.Count > MaxWorkspaceTabs) break;
            }
            index++;
        }
        if (panel.Tabs.Count > 0 && nearest != 0)
            review.Note("A selected source tab was unavailable. The nearest importable tab is selected.");
        return panel.Tabs.Count == 0 ? null : panel;
    }

    private static bool HotlistGroup(string name, List<string> groups, ref int depth)
    {
        if (name == "--")
        {
            if (depth > 0) depth--;
            if (depth < groups.Count) groups.RemoveAt(groups.Count - 1);
        }
        else if (name.Length > 1 && name[0] == '-' && name[1] != '-')
        {
            depth++;
            if (depth <= MaxGroupDepth) groups.Add(name[1..]);
        }
        else return name == "-";
        return true;
    }
}
