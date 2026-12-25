using FileCat.App.Messages;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>
/// The main menu's commands (plan §4.4): the window builds its menus from this, and the command search shows where in
/// the menus each command is.
/// </summary>
public static class MainMenuModel
{
    /// <summary>A menu's own submenu (the Registry's commands, dimmed everywhere else, stay out of the File menu's way).</summary>
    public sealed record Submenu(LocalizedText Header, string[] Items);
    public sealed record ToolbarSection(LocalizedText Header, string[] Commands);

    public static readonly (LocalizedText Header, object[] Items)[] Layout =
    [
        (MainMenuMsg.FileText, [CommandIds.Open, CommandIds.View, CommandIds.ViewAlternate, CommandIds.Edit, CommandIds.EditNew, CommandIds.HexEdit, CommandIds.EditSessions, "-", CommandIds.Copy, CommandIds.Duplicate,
            CommandIds.Move, CommandIds.Rename, CommandIds.MakeDirectory, CommandIds.Delete, CommandIds.DeletePermanent, "-",
            new Submenu(MainMenuMsg.ArchivesText, [CommandIds.Pack, CommandIds.Unpack, CommandIds.TestArchive]), "-",
            new Submenu(MainMenuMsg.InspectText, [CommandIds.PermissionsOwnership, CommandIds.Checksum, CommandIds.VerifyChecksums, CommandIds.Attributes, CommandIds.StorageAttributes,
                CommandIds.EfsProtection, CommandIds.EfsFileBackup,
                CommandIds.HiddenData, CommandIds.FileRecord]),
            CommandIds.CreateLink, CommandIds.BulkRename, CommandIds.ApplyCommand,
            new Submenu(MainMenuMsg.WorkingSetsText, [CommandIds.AddToWorkingSet, CommandIds.RemoveFromSet]),
            new Submenu(MainMenuMsg.RegistryText, [CommandIds.RegistryExport, CommandIds.RegistryImport, CommandIds.RegistrySaveData, CommandIds.RegistryLoadData,
                CommandIds.RegistryWritable, CommandIds.RegistryView]), "-",
            CommandIds.Undo, CommandIds.Properties, CommandIds.Reveal, CommandIds.OpenWithSystem, CommandIds.OpenWith, CommandIds.ContextMenu, "-", CommandIds.Exit]),
        (MainMenuMsg.MarkText, [CommandIds.MarkToggleDown, CommandIds.MarkToggle, CommandIds.CountFolderSizes, CommandIds.MarkSelectMask, CommandIds.MarkUnselectMask, CommandIds.MarkAllComplete,
            CommandIds.MarkInvert, CommandIds.MarkInvertAll, CommandIds.MarkAll, CommandIds.MarkNone, "-", CommandIds.MarkSameExt,
            CommandIds.UnmarkSameExt, CommandIds.MarkSameName, CommandIds.UnmarkSameName, "-", CommandIds.MarkRestore, CommandIds.UnmarkHidden, CommandIds.ReviewMarks, "-",
            CommandIds.CopyNames, CommandIds.CopyPaths, CommandIds.CopyUncPaths]),
        (MainMenuMsg.NavigateText, [CommandIds.Parent, CommandIds.Enter, CommandIds.Root, CommandIds.Back, CommandIds.Forward, CommandIds.Home, "-",
            CommandIds.GoTo, CommandIds.AncestorMenu, CommandIds.LocationMenuSource, CommandIds.LocationMenuTarget, CommandIds.FindFolder, CommandIds.FolderHistory,
            CommandIds.FileHistory, CommandIds.Bookmarks, CommandIds.WorkingSets, "-", CommandIds.Refresh, CommandIds.ToggleHidden]),
        (MainMenuMsg.CommandsText, [CommandIds.FindFiles, CommandIds.CompareDirectories, CommandIds.CompareFiles, CommandIds.FlatView, CommandIds.QuickFilter,
            CommandIds.FocusPanelFilter, CommandIds.CreateFileList, "-",
            CommandIds.CommandLineFocus, CommandIds.CommandHistory, CommandIds.InsertName, CommandIds.InsertPath, CommandIds.OpenTerminal, CommandIds.UserMenu, "-",
            CommandIds.CopyToClipboard, CommandIds.CutToClipboard, CommandIds.PasteFromClipboard, "-",
            CommandIds.ConnectNetworkDrive, CommandIds.DisconnectNetworkDrive, "-", CommandIds.SftpConnect, CommandIds.SftpDisconnect]),
        (MainMenuMsg.PanelsText, [CommandIds.SwitchPanel, CommandIds.SwitchPanelBack, CommandIds.SwapPanels, CommandIds.OpenInTarget, CommandIds.TargetToSource,
            CommandIds.QuickView, "-", CommandIds.AddPanel, CommandIds.AddPanelBelow, CommandIds.ClosePanel, CommandIds.FocusPanelPicker,
            CommandIds.ChooseTarget, CommandIds.MaximizePanel,
            new Submenu(MainMenuMsg.ArrangeText, [CommandIds.PanelMoveLeft, CommandIds.PanelMoveRight, CommandIds.PanelMoveUp, CommandIds.PanelMoveDown, "-",
                CommandIds.PanelSwapPlaces, CommandIds.RotatePanels, CommandIds.EqualizePanels, CommandIds.ResizePanel]), "-", CommandIds.NewTab, CommandIds.CloseTab, CommandIds.NextTab, CommandIds.PreviousTab, CommandIds.MoveTabLeft, CommandIds.MoveTabRight, CommandIds.ReopenTab,
            CommandIds.TabList, CommandIds.RenameTab, CommandIds.DuplicateTab, CommandIds.CopyTabToTarget, CommandIds.LockTab, CommandIds.OpenInNewTab,
            CommandIds.OpenInNewTargetTab]),
        (MainMenuMsg.ViewText, [CommandIds.PictureView, "-", CommandIds.SortName, CommandIds.SortExtension, CommandIds.SortTime, CommandIds.SortSize, CommandIds.SortNone, "-",
            CommandIds.ColumnProfilePrefix + "0", CommandIds.ColumnProfilePrefix + "1", CommandIds.ColumnProfilePrefix + "2", "-",
            CommandIds.AnalyzeFolder, CommandIds.ColumnProfilePrefix + "3", CommandIds.ColumnProfilePrefix + "4",
            CommandIds.ColumnProfilePrefix + "5", CommandIds.ColumnProfilePrefix + "6", CommandIds.ColumnProfilePrefix + "7",
            CommandIds.ColumnProfilePrefix + "8", CommandIds.ColumnProfilePrefix + "9", "-", CommandIds.ThemePick, CommandIds.ThemeCycle, CommandIds.ThemePrevious, "-",
            CommandIds.ToggleToolbar, CommandIds.ToggleDriveButtons]),
        (MainMenuMsg.ToolsText, [CommandIds.DiskSpace, CommandIds.FindDeleted, CommandIds.ChangeJournal, CommandIds.OpenAdministratorWindow, "-", CommandIds.Operations, CommandIds.RecentNotifications,
            CommandIds.ViewerWindows, CommandIds.ClearHistory, CommandIds.Palette, CommandIds.Settings, "-", CommandIds.SaveWorkspace, CommandIds.LoadWorkspace, CommandIds.RestorePreviousWorkspace, "-",
            CommandIds.DiagnosticsExport, CommandIds.HexRecovery]),
        (MainMenuMsg.HelpText, [CommandIds.Help, CommandIds.ChangeShortcut, CommandIds.CheckUpdates, CommandIds.About]),
    ];

    /// <summary>
    /// Focused toolbar actions keep a stable order; the More menu retains every other classic toolbar command.
    /// This presentation model does not affect command IDs, admission, gestures or user key bindings.
    /// </summary>
    public static readonly string[] PrimaryToolbar =
    [
        CommandIds.Back, CommandIds.Forward, CommandIds.Parent, CommandIds.Refresh,
        CommandIds.Copy, CommandIds.Move, CommandIds.MakeDirectory, CommandIds.Delete,
        CommandIds.FindFiles, CommandIds.Operations,
    ];

    public static readonly ToolbarSection[] SecondaryToolbar =
    [
        new(MainMenuMsg.NavigateSectionText, [CommandIds.Root, CommandIds.LocationMenuSource, CommandIds.LocationMenuTarget,
            CommandIds.SwapPanels, CommandIds.NewTab]),
        new(MainMenuMsg.ClipboardSectionText, [CommandIds.CutToClipboard, CommandIds.CopyToClipboard, CommandIds.PasteFromClipboard]),
        new(MainMenuMsg.FileAndArchiveSectionText, [CommandIds.Rename, CommandIds.Properties, CommandIds.Pack, CommandIds.Unpack]),
        new(MainMenuMsg.MarkSectionText, [CommandIds.MarkSelectMask, CommandIds.MarkUnselectMask, CommandIds.MarkInvert, CommandIds.MarkAll]),
        new(MainMenuMsg.CompareAndInspectSectionText, [CommandIds.CompareDirectories, CommandIds.CompareFiles, CommandIds.QuickView,
            CommandIds.OpenTerminal]),
        new(MainMenuMsg.ViewAndSettingsSectionText, [CommandIds.ToggleHidden, CommandIds.Settings, CommandIds.Help]),
    ];

    /// <summary>
    /// The original full toolbar, available through the Appearance preference. "-" separates groups.
    /// </summary>
    public static readonly string[] Toolbar =
    [
        CommandIds.Back, CommandIds.Forward, CommandIds.Parent, CommandIds.Root, CommandIds.Refresh, "-",
        CommandIds.LocationMenuSource, CommandIds.LocationMenuTarget, CommandIds.SwapPanels, CommandIds.NewTab, "-",
        CommandIds.CutToClipboard, CommandIds.CopyToClipboard, CommandIds.PasteFromClipboard, "-",
        CommandIds.Copy, CommandIds.Move, CommandIds.Rename, CommandIds.MakeDirectory, CommandIds.Delete, CommandIds.Properties, "-",
        CommandIds.Pack, CommandIds.Unpack, "-",
        CommandIds.MarkSelectMask, CommandIds.MarkUnselectMask, CommandIds.MarkInvert, CommandIds.MarkAll, "-",
        CommandIds.FindFiles, CommandIds.CompareDirectories, CommandIds.CompareFiles, CommandIds.QuickView, CommandIds.OpenTerminal, "-",
        CommandIds.ToggleHidden, CommandIds.Settings, CommandIds.Help,
    ];

    /// <summary>The menu and the submenu of each command. Their headers are rendered where they are shown.</summary>
    private static readonly Lazy<Dictionary<string, (LocalizedText Menu, LocalizedText? Submenu)>> s_paths = new(() =>
    {
        var paths = new Dictionary<string, (LocalizedText, LocalizedText?)>(StringComparer.Ordinal);
        void Walk(LocalizedText menu, LocalizedText? submenu, IEnumerable<object> items)
        {
            foreach (var item in items)
            {
                if (item is Submenu sub) Walk(menu, sub.Header, sub.Items);
                else if (item is string id && id != "-") paths.TryAdd(id, (menu, submenu));
            }
        }
        foreach (var (header, items) in Layout) Walk(header, null, items);
        return paths;
    });

    /// <summary>Where a command is in the menus ("Commands", "File › Registry"), or null when no menu has it.</summary>
    [DisplayText]
    public static string? PathOf(string id) => !s_paths.Value.TryGetValue(id, out var path) ? null
        : path.Submenu is { } submenu ? MainMenuMsg.MenuPath(path.Menu, submenu) : AccessKeys.Strip(path.Menu);

    /// <summary>Hide commands whose platform capabilities are unavailable.</summary>
    public static bool IsPlatformApplicable(string id) => id switch
    {
        CommandIds.CopyUncPaths or CommandIds.ChangeJournal or CommandIds.OpenAdministratorWindow => OperatingSystem.IsWindows(),
        _ => true,
    };
}
