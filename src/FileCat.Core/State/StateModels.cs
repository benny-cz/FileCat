using System.Text.Json.Serialization;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.State;

/// <summary>An external program described as an executable plus structured argument tokens (plan §14.2).</summary>
public sealed class ToolDefinition
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Absolute path of a real executable (not a .cmd/.bat launcher unless ShellMode).</summary>
    [Technical]
    public string Executable { get; set; } = string.Empty;
    /// <summary>Argument tokens; placeholders such as {file}, {files}, {listfile}, {dir}, {target}.</summary>
    [Technical]
    public List<string> Arguments { get; set; } = [];
    [Technical]
    public string WorkingDirectory { get; set; } = "{dir}";
    /// <summary>Explicitly accepts running through a shell (enables .cmd/.bat with metacharacters).</summary>
    public bool ShellMode { get; set; }
    public string? Hotkey { get; set; }
    /// <summary>For per-type associations: "view" (F3), "edit" (F4), or "open" (Enter).</summary>
    public string? Intent { get; set; }
    /// <summary>Optional masks for per-type associations ("*.log;*.txt").</summary>
    [Technical]
    public string? Mask { get; set; }
    /// <summary>Items in a user-command submenu.</summary>
    public List<ToolDefinition>? Children { get; set; }
}

public sealed class SavedFilter
{
    public string Name { get; set; } = string.Empty;
    public string Mask { get; set; } = string.Empty;
}

public sealed class TerminalSettings
{
    /// <summary>
    /// "auto" (Windows: Open terminal opens Windows Terminal, else PowerShell 7, else Windows PowerShell; the command line
    /// runs System32's cmd.exe directly, which Windows' default-terminal setting may host in Windows Terminal), "cmd",
    /// "powershell", "pwsh", "wt" (Windows Terminal; the command line goes through it only where its parsing leaves the
    /// line unchanged, H-19), or "posix".
    /// </summary>
    [Technical]
    public string Shell { get; set; } = OperatingSystem.IsWindows() ? "auto" : "posix";
    public string? CustomExecutable { get; set; }

    /// <summary>1 once "cmd", the default before "auto", has been moved to "auto" (a later choice of cmd stays).</summary>
    public int Defaults { get; set; }

    /// <summary>Settings saved before "auto" existed hold the old default: it becomes "auto" once.</summary>
    public void Upgrade()
    {
        if (Defaults >= 1) return;
        if (Shell == "cmd" && OperatingSystem.IsWindows()) Shell = "auto";
        Defaults = 1;
    }
}

public sealed class ColumnProfile
{
    /// <summary>The names of the profiles that FileCat comes with, as the settings keep them.</summary>
    [Tokens]
    public static class BuiltInNames
    {
        public const string Details = "Details", Brief = "Brief", Full = "Full", Media = "Media", Links = "Links";
    }

    public string Name { get; set; } = BuiltInNames.Details;
    public List<ColumnSetting> Columns { get; set; } = [];

    /// <summary>
    /// A profile's name as people see it: the message of a built-in profile as long as it shows the columns it came with,
    /// otherwise the stored name, which is the user's then.
    /// </summary>
    public static LocalizedText DisplayName(string name, bool hasBuiltInColumns) => (hasBuiltInColumns ? name : null) switch
    {
        BuiltInNames.Details => StateMsg.ColumnProfileDetailsText,
        BuiltInNames.Brief => StateMsg.ColumnProfileBriefText,
        BuiltInNames.Full => StateMsg.ColumnProfileFullText,
        BuiltInNames.Media => StateMsg.ColumnProfileMediaText,
        BuiltInNames.Links => StateMsg.ColumnProfileLinksText,
        _ => LocalizedText.Of(MessageArg.Name(name, ushort.MaxValue)),
    };
}

public sealed class ColumnSetting
{
    [Technical]
    public string Field { get; set; } = "name";
    public double Width { get; set; } = 100;
    public bool Visible { get; set; } = true;
}

/// <summary>The size the user last gave one resizable dialog, in logical pixels (see <see cref="DialogSizeMemory"/>).</summary>
public sealed class DialogSizeSetting
{
    /// <summary>The dialog's stable id, such as "find.advanced".</summary>
    public string Key { get; set; } = string.Empty;
    public double Width { get; set; }
    public double Height { get; set; }
}

public sealed class AppSettings : IVersionedState
{
    public const int CurrentSchema = 1;

    public int SchemaVersion { get; set; } = CurrentSchema;
    /// <summary>Finite, diagnostic-safe preferences. No private paths or inventories and no runtime approval.</summary>
    public Analysis.AnalysisPreferences AnalysisPreferences { get; set; } = new();
    /// <summary>The selected theme's stable identifier. "System" follows the operating system's appearance.</summary>
    [Technical]
    public string Theme { get; set; } = "System";
    /// <summary>Animated theme light, edges, and glitches; off, they stand still. The system's reduce-motion setting also stops them.</summary>
    public bool ThemeAnimations { get; set; } = true;
    public bool ShowHidden { get; set; } = true;
    public bool NaturalSort { get; set; } = true;
    public bool DirectoriesFirst { get; set; } = true;
    public bool ConfirmRecycle { get; set; } = true;
    public bool SizeFolderOnSpace { get; set; } = true;
    /// <summary>Space also sizes folders on network, removable, and cloud-placeholder locations.</summary>
    public bool SizeFolderOnSlowLocations { get; set; }
    public bool ShowFunctionKeyBar { get; set; } = true;
    public bool ShowCommandLine { get; set; } = true;
    public bool ShowToolbar { get; set; } = true;
    /// <summary>Retains the original full command toolbar instead of the focused primary/More layout.</summary>
    public bool ClassicToolbar { get; set; }
    /// <summary>Keep each panel's Places row short; all destinations remain in More and the location menu.</summary>
    public bool CompactPlaces { get; set; } = true;
    /// <summary>Stable identifiers for at most eight places deliberately kept on every panel's row.</summary>
    public List<string> PinnedPlaces { get; set; } = [];
    /// <summary>Preferred height of the expanded operations drawer in logical pixels; clamped to the current window.</summary>
    public double OperationsDrawerHeight { get; set; } = 300;
    /// <summary>The place buttons above each panel: drives and everything else the location menu offers (D-52, D-53).</summary>
    public bool ShowDriveButtons { get; set; } = true;
    public bool ShowTabsAlways { get; set; } = true;
    /// <summary>Existing interface font preference; N applies it without dropping legacy profile values.</summary>
    public string FontFamily { get; set; } = string.Empty;
    /// <summary>Versioned desktop-only palette, rule and font customization. Older profiles use these defaults.</summary>
    public AppearanceCustomization Appearance { get; set; } = new();
    public double FontSize { get; set; } = 13;
    /// <summary>Preferred text size in text, hex and comparison content; independent of list font size.</summary>
    public double ContentFontSize { get; set; } = 13;
    /// <summary>"Compact" retains the original chrome; "Comfortable" enlarges labels and targets without changing file icons.</summary>
    [Technical]
    public string RowDensity { get; set; } = "Compact";
    /// <summary>"Culture" (system short date/time) or an invariant .NET format string.</summary>
    [Technical]
    public string DateFormat { get; set; } = "Culture";
    [Technical]
    public string SizeFormat { get; set; } = "Auto";
    public ToolDefinition? Editor { get; set; }
    public ToolDefinition? Viewer { get; set; }
    public ToolDefinition? DiffTool { get; set; }
    public TerminalSettings Terminal { get; set; } = new();
    public List<ToolDefinition> UserCommands { get; set; } = [];
    /// <summary>Named masks used as <c>@name</c> wherever a mask is accepted (plan §11 saved filters).</summary>
    public List<SavedFilter> SavedFilters { get; set; } = [];
    /// <summary>Named formats for Commands → Create file list; built-in formats stay in the application.</summary>
    public List<Operations.FileListRule> FileListRules { get; set; } = [];
    /// <summary>Find's saved searches (plan §11); one may load whenever Find opens.</summary>
    public List<Search.SavedSearch> SavedSearches { get; set; } = [];
    /// <summary>Folders Find does not search, each switchable.</summary>
    public List<Search.IgnoredFolderEntry> SearchIgnoredFolders { get; set; } = [];
    /// <summary>Find shows its log by itself after a search that could not read something.</summary>
    public bool SearchLogOnErrors { get; set; }
    /// <summary>Saved SFTP connections (no secrets; see <see cref="ISecretStore"/>).</summary>
    public List<RemoteProfile> RemoteProfiles { get; set; } = [];
    public List<ToolDefinition> Associations { get; set; } = [];
    public Dictionary<string, string[]> KeyBindings { get; set; } = new(StringComparer.Ordinal);
    public List<ColumnProfile> ColumnProfiles { get; set; } = [];
    public bool KeepAwakeDuringJobs { get; set; }
    /// <summary>On for new profiles; a saved false value remains an explicit opt-out.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>Only this published version is hidden from automatic update prompts; manual checks still show it.</summary>
    public string? SkippedUpdateVersion { get; set; }
    public bool DiagnosticMode { get; set; }
    public int RecentlyClosedTabs { get; set; } = 25;
    public int HistorySize { get; set; } = 200;
    /// <summary>The budget the page caches of every viewer, editor and comparison share, in MiB (plan §21.2).</summary>
    public int ContentCacheMiB { get; set; } = 64;
    [Technical]
    public string DefaultVerify { get; set; } = "Native";
    public bool QuickSearchMatchAnywhere { get; set; }
    /// <summary>Temporarily hide nonmatching panel rows while quick search is active. Defaults to the classic focus-only behavior.</summary>
    public bool QuickSearchHidesNonmatchingItems { get; set; }
    public bool SingleInstance { get; set; } = true;
    [Technical]
    public string ViewerEncoding { get; set; } = "Auto";
    public bool ViewerWrap { get; set; } = true;
    /// <summary>Last user-sized F3 viewer dimensions in logical pixels; omitted until a viewer is resized.</summary>
    public double? ViewerWidth { get; set; }
    public double? ViewerHeight { get; set; }
    /// <summary>Last user-sized Disk usage window dimensions in logical pixels.</summary>
    public double? DiskUsageWidth { get; set; }
    public double? DiskUsageHeight { get; set; }
    /// <summary>
    /// Sizes the user gave resizable dialogs, the most recently resized first; omitted until a dialog is resized. Read and
    /// changed only through <see cref="DialogSizeMemory"/>, which bounds the list and ignores unusable entries.
    /// </summary>
    public List<DialogSizeSetting>? DialogSizes { get; set; }
    /// <summary>Files up to this size are checked against the checksums and signatures beside them when shown (D-57); larger ones on request.</summary>
    public int VerifyAutomaticallyUpToMiB { get; set; } = 256;
    /// <summary>Thumbnails in quick view and programs' own icons from Windows Shell handlers, run in the restricted helper (TV-16).</summary>
    public bool ShellPictures { get; set; } = true;
    /// <summary>Shell pictures also on network and removable drives, whose handlers may reach the network (opt-in).</summary>
    public bool ShellPicturesOnNetworkAndRemovable { get; set; }
}

public sealed class TabState
{
    public Location? Location { get; set; }
    public string? CustomName { get; set; }
    public bool Locked { get; set; }
    /// <summary>Locked tabs that return to their root when revisited (project roots).</summary>
    public bool ReturnToRoot { get; set; }
    public Location? LockedRoot { get; set; }
    public SortField SortField { get; set; } = SortField.Name;
    public bool SortDescending { get; set; }
    public string? Filter { get; set; }
    public int ColumnProfile { get; set; }
    public bool PictureView { get; set; }
    public string? FocusName { get; set; }
    public List<Location> BackHistory { get; set; } = [];
    public List<Location> ForwardHistory { get; set; } = [];
}

public sealed class PanelState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public List<TabState> Tabs { get; set; } = [];
    public int ActiveTab { get; set; }
    /// <summary>Explicit target panel id; null means the implicit "other panel" with two panels.</summary>
    public string? TargetPanelId { get; set; }
    public double Size { get; set; } = 1;
}

public sealed class WindowPlacement
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;
    public bool Maximized { get; set; }
}

public sealed class WorkspaceState : IVersionedState
{
    public const int CurrentSchema = 1;

    public int SchemaVersion { get; set; } = CurrentSchema;
    // l10n: stored-form (WorkspaceState.Name, as the workspace file keeps it)
    public string Name { get; set; } = "Default";
    public List<PanelState> Panels { get; set; } = [];
    public string? ActivePanelId { get; set; }
    /// <summary>"Columns" (side by side) or "Rows": how P2 laid out every panel, read when <see cref="Tree"/> is missing.</summary>
    [Technical]
    public string Layout { get; set; } = "Columns";
    /// <summary>Where each panel is (ADR-18); a tree that does not show exactly the saved panels is ignored.</summary>
    public PanelLayoutNode? Tree { get; set; }
    public WindowPlacement? Window { get; set; }
    public bool OperationsPaneOpen { get; set; }
}

public sealed class BookmarkEntry
{
    public string Name { get; set; } = string.Empty;
    public Location? Location { get; set; }
    /// <summary>Numbered slot 0–9 (Ctrl+0–9), or null for an unnumbered bookmark.</summary>
    public int? Slot { get; set; }
}

public sealed class HistoryEntry
{
    public Location? Location { get; set; }
    /// <summary>File name within the location for file history; null for folders.</summary>
    public string? Name { get; set; }
    public DateTime LastUsedUtc { get; set; }
    public bool Pinned { get; set; }
}

public sealed class HistoryState : IVersionedState
{
    public const int CurrentSchema = 1;

    public int SchemaVersion { get; set; } = CurrentSchema;
    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public List<HistoryEntry> Folders { get; set; } = [];
    public List<HistoryEntry> Files { get; set; } = [];
    public List<string> CommandLine { get; set; } = [];
    /// <summary>Commands run for each item (Apply command, Ctrl+G).</summary>
    public List<string> ApplyCommands { get; set; } = [];
    public List<string> CopyDestinations { get; set; } = [];
    public List<string> Masks { get; set; } = [];
    public List<string> SearchNames { get; set; } = [];
    public List<string> SearchTexts { get; set; } = [];
    /// <summary>Where Find searched (its Look in field).</summary>
    public List<string> SearchFolders { get; set; } = [];
    /// <summary>Command ids run from the command search, the palette, or the menus, most recent first (plan §4.4).</summary>
    public List<string> RecentCommands { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(AppearanceCustomization))]
[JsonSerializable(typeof(WorkspaceState))]
[JsonSerializable(typeof(HistoryState))]
[JsonSerializable(typeof(Search.WorkingSetState))]
public sealed partial class StateJsonContext : JsonSerializerContext;
