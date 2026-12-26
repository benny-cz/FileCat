using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Commands;

/// <summary>Where a binding is active. Resolution walks from the most specific context outwards.</summary>
public enum CommandContext
{
    Global,
    Panel,
    QuickSearch,
    CommandLine,
    Viewer,
    Find,
    FindCriteria,
    FindResults,
    DiskSpace,
    DiskSpaceReview,
}

public static class CommandContextText
{
    /// <summary>Where the shortcut works, in words.</summary>
    public static LocalizedText DisplayName(this CommandContext context) => NamesMsg.CommandContextNameText(context);
}

/// <summary>
/// One stable command intent (plan §4.4). Menus, toolbar, palette, key bar, and shortcuts all dispatch
/// the same id. Ids are persistent and never localized.
/// </summary>
public sealed record CommandDefinition(string Id, LocalizedText Title, CommandCategory Category)
{
    public string[] DefaultGestures { get; init; } = [];
    public CommandContext Context { get; init; } = CommandContext.Panel;
    /// <summary>Short label for the function-key bar.</summary>
    public LocalizedText? KeyBarLabel { get; init; }
    public LocalizedText? Description { get; init; }
    /// <summary>Words people search for that the title does not use ("recovery", "undelete"): the command search finds them.
    /// <see cref="Loc.Keywords"/> takes them apart.</summary>
    public LocalizedText? Keywords { get; init; }

    /// <summary>A person's own title and label (<see cref="CommandRegistry.ShowLabels"/>).</summary>
    public LocalizedText? OwnTitle { get; init; }
    public LocalizedText? OwnKeyBarLabel { get; init; }

    /// <summary>What menus, lists and messages call the command.</summary>
    public LocalizedText ShownTitle => OwnTitle ?? Title;
    /// <summary>What stands on the command's function key, or null.</summary>
    public LocalizedText? ShownKeyBarLabel => OwnKeyBarLabel ?? KeyBarLabel;

    public string EnglishTitle => Title.ToEnglish();
    public IReadOnlyList<string> EnglishKeywords => Loc.Keywords(Keywords, english: true);
}

[Tokens]
public static class CommandIds
{
    public const string DiskSpace = "tools.diskSpace";
    public const string DiskSpaceFilter = "diskSpace.filter";
    public const string DiskSpaceMark = "diskSpace.mark";
    public const string DiskSpaceEnter = "diskSpace.enter";
    public const string DiskSpaceParent = "diskSpace.parent";
    public const string DiskSpaceBack = "diskSpace.back";
    public const string DiskSpaceForward = "diskSpace.forward";
    public const string DiskSpacePreview = "diskSpace.preview";
    public const string DiskSpaceCopy = "diskSpace.copy";
    public const string DiskSpaceMove = "diskSpace.move";
    public const string DiskSpaceReview = "diskSpace.review";
    public const string DiskSpaceClose = "diskSpace.close";
    public const string DiskSpaceReviewCancel = "diskSpace.reviewCancel";
    public const string View = "file.view";
    public const string ViewAlternate = "file.viewAlternate";
    public const string Edit = "file.edit";
    public const string EditNew = "file.editNew";
    public const string Copy = "file.copy";
    public const string Duplicate = "file.duplicate";
    public const string Move = "file.move";
    public const string Rename = "file.rename";
    public const string MakeDirectory = "file.mkdir";
    public const string Delete = "file.delete";
    public const string DeletePermanent = "file.deletePermanent";
    public const string Open = "file.open";
    public const string OpenWithSystem = "file.openWithSystem";
    public const string OpenWith = "file.openWith";
    public const string Properties = "file.properties";
    public const string PermissionsOwnership = "file.permissionsOwnership";
    /// <summary>The focused item's alternate data streams and extended attributes (D-55).</summary>
    public const string HiddenData = "file.hiddenData";
    public const string FileRecord = "file.fileRecord";
    public const string ContextMenu = "file.contextMenu";
    public const string Reveal = "file.reveal";
    public const string Checksum = "file.checksum";
    public const string VerifyChecksums = "file.verifyChecksums";
    public const string Pack = "file.pack";
    public const string Unpack = "file.unpack";
    public const string TestArchive = "file.testarchive";
    public const string EditSessions = "file.editsessions";
    public const string Undo = "file.undo";
    public const string Attributes = "file.attributes";
    public const string StorageAttributes = "file.storageAttributes";
    public const string EfsProtection = "file.efsProtection";
    public const string EfsFileBackup = "file.efsFileBackup";
    public const string CreateLink = "file.createLink";
    public const string BulkRename = "file.bulkRename";
    public const string ApplyCommand = "file.applyCommand";
    public const string RemoveFromSet = "file.removeFromSet";
    public const string AddToWorkingSet = "file.addToWorkingSet";
    public const string WorkingSets = "navigate.workingSets";

    public const string MarkToggleDown = "mark.toggleDown";
    public const string MarkToggle = "mark.toggle";
    public const string CountFolderSizes = "mark.countFolderSizes";
    public const string MarkSelectMask = "mark.select";
    public const string MarkUnselectMask = "mark.unselect";
    public const string MarkInvert = "mark.invert";
    public const string MarkInvertAll = "mark.invertAll";
    public const string MarkAll = "mark.all";
    public const string MarkAllComplete = "mark.allComplete";
    public const string MarkNone = "mark.none";
    public const string MarkSameExt = "mark.sameExt";
    public const string UnmarkSameExt = "mark.sameExtUnselect";
    public const string MarkSameName = "mark.sameName";
    public const string UnmarkSameName = "mark.sameNameUnselect";
    public const string MarkRestore = "mark.restore";
    public const string UnmarkHidden = "mark.unmarkHidden";
    public const string ReviewMarks = "mark.review";

    public const string Parent = "nav.parent";
    public const string Enter = "nav.enter";
    public const string Root = "nav.root";
    public const string Back = "nav.back";
    public const string Forward = "nav.forward";
    public const string GoTo = "nav.goto";
    public const string AncestorMenu = "nav.ancestors";
    public const string Refresh = "nav.refresh";
    /// <summary>Alt+F1: the source panel's location menu (the id keeps its first name, for saved key bindings).</summary>
    public const string LocationMenuSource = "nav.locationLeft";
    /// <summary>Alt+F2: the target panel's location menu.</summary>
    public const string LocationMenuTarget = "nav.locationRight";
    public const string FindFolder = "nav.findFolder";
    public const string FileHistory = "nav.fileHistory";
    public const string FolderHistory = "nav.folderHistory";
    public const string Bookmarks = "nav.bookmarks";
    public const string BookmarkSetPrefix = "nav.bookmarkSet";
    public const string BookmarkGoPrefix = "nav.bookmarkGo";
    /// <summary>Distinct from <see cref="BookmarkGoPrefix"/>, which would prefix-match a longer id.</summary>
    public const string BookmarkTargetPrefix = "nav.targetBookmark";
    public const string ToggleHidden = "nav.toggleHidden";
    public const string ToggleToolbar = "view.toolbar";
    public const string ToggleDriveButtons = "view.driveButtons";
    public const string Home = "nav.home";

    public const string SwitchPanel = "panel.switch";
    public const string SwitchPanelBack = "panel.switchBack";
    public const string SwapPanels = "panel.swap";
    public const string OpenInTarget = "panel.openInTarget";
    public const string TargetToSource = "panel.targetToSource";
    public const string QuickView = "panel.quickView";
    public const string AddPanel = "panel.add";
    public const string ClosePanel = "panel.close";
    public const string FocusPanelPicker = "panel.focusPicker";
    public const string ChooseTarget = "panel.chooseTarget";
    public const string MaximizePanel = "panel.maximize";
    public const string PanelMoveLeft = "panel.moveLeft";
    public const string PanelMoveRight = "panel.moveRight";
    public const string PanelMoveUp = "panel.moveUp";
    public const string PanelMoveDown = "panel.moveDown";
    public const string PanelSwapPlaces = "panel.swapPlaces";
    public const string AddPanelBelow = "panel.addBelow";
    public const string EqualizePanels = "panel.equalize";
    public const string ResizePanel = "panel.resize";
    public const string RotatePanels = "panel.rotate";

    public const string NewTab = "tab.new";
    public const string CloseTab = "tab.close";
    public const string NextTab = "tab.next";
    public const string PreviousTab = "tab.prev";
    public const string MoveTabLeft = "tab.moveLeft";
    public const string MoveTabRight = "tab.moveRight";
    public const string ReopenTab = "tab.reopen";
    public const string TabList = "tab.list";
    public const string DuplicateTab = "tab.duplicate";
    public const string RenameTab = "tab.rename";
    public const string CopyTabToTarget = "tab.copyToTarget";
    public const string LockTab = "tab.lock";
    public const string OpenInNewTab = "tab.openFolderInNewTab";
    public const string OpenInNewTargetTab = "tab.openFolderInNewTargetTab";

    public const string SortName = "sort.name";
    public const string SortExtension = "sort.ext";
    public const string SortTime = "sort.time";
    public const string SortSize = "sort.size";
    public const string SortNone = "sort.none";
    public const string ColumnProfilePrefix = "view.columns";
    public const string QuickFilter = "view.filter";
    public const string FocusPanelFilter = "view.focusFilter";
    public const string FlatView = "view.flat";
    public const string AnalyzeFolder = "view.analyze";
    public const string PictureView = "view.pictures";

    public const string FindFiles = "search.find";
    public const string FindRun = "find.search";
    public const string FindIntersect = "find.keepAgain";
    public const string FindSubtract = "find.removeAgain";
    public const string FindAppend = "find.addNew";
    public const string FindAdvanced = "find.advanced";
    public const string FindHideSelected = "find.hideSelected";
    public const string FindOpen = "find.open";
    public const string FindShowInPanel = "find.showInPanel";
    public const string FindStopOrClose = "find.stopOrClose";
    public const string FindSkipCurrent = "find.skipCurrent";
    public const string RegistryExport = "registry.export";
    public const string RegistryImport = "registry.import";
    public const string RegistryWritable = "registry.writable";
    public const string RegistryView = "registry.view";
    public const string RegistrySaveData = "registry.savedata";
    public const string RegistryLoadData = "registry.loaddata";
    public const string HexEdit = "hex.edit";
    public const string HexRecovery = "hex.recovery";
    public const string CompareDirectories = "compare.dirs";
    public const string CompareFiles = "compare.files";
    /// <summary>Deleted items of a disk image, read-only (P10).</summary>
    public const string FindDeleted = "tools.findDeleted";
    public const string ChangeJournal = "tools.changeJournal";
    public const string OpenAdministratorWindow = "tools.openAdministratorWindow";
    public const string CommandLineFocus = "cmdline.focus";
    public const string CommandHistory = "cmdline.history";
    public const string InsertName = "cmdline.insertName";
    public const string InsertPath = "cmdline.insertPath";
    public const string OpenTerminal = "terminal.open";

    public const string CopyToClipboard = "clipboard.copy";
    public const string CutToClipboard = "clipboard.cut";
    public const string PasteFromClipboard = "clipboard.paste";
    public const string CopyNames = "clipboard.copyNames";
    public const string CopyPaths = "clipboard.copyPaths";
    public const string CopyUncPaths = "clipboard.copyUnc";
    public const string CreateFileList = "file.createList";

    public const string ConnectNetworkDrive = "net.connect";
    public const string DisconnectNetworkDrive = "net.disconnect";
    public const string SftpConnect = "net.sftpConnect";
    public const string SftpDisconnect = "net.sftpDisconnect";

    public const string Palette = "app.palette";
    public const string Operations = "app.operations";
    public const string RecentNotifications = "app.recentNotifications";
    public const string UserMenu = "app.userMenu";
    public const string Menu = "app.menu";
    public const string Settings = "app.settings";
    public const string Language = "app.language";
    public const string Help = "app.help";
    public const string ChangeShortcut = "app.changeShortcut";
    public const string Exit = "app.exit";
    public const string About = "app.about";
    public const string CheckUpdates = "app.checkUpdates";
    public const string ClearHistory = "app.clearHistory";
    public const string ViewerWindows = "app.viewerWindows";
    public const string SaveWorkspace = "app.saveWorkspace";
    public const string LoadWorkspace = "app.loadWorkspace";
    public const string RestorePreviousWorkspace = "app.restorePreviousWorkspace";
    public const string DiagnosticsExport = "app.diagnostics";
    public const string ThemeCycle = "app.themeCycle";
    public const string ThemePrevious = "app.themePrevious";
    public const string ThemePick = "app.themePick";
}

public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandDefinition> _byId = new(StringComparer.Ordinal);
    private readonly List<CommandDefinition> _all = [];

    public IReadOnlyList<CommandDefinition> All => _all;

    public CommandDefinition? Get(string id) => _byId.GetValueOrDefault(id);

    public void Add(CommandDefinition definition)
    {
        if (!_byId.TryAdd(definition.Id, definition)) throw Fault.New<InvalidOperationException>(CommandsMsg.DuplicateCommandIdText(definition.Id));
        _all.Add(definition);
    }

    /// <summary>Gives a command its one-line description (the command search and the keyboard reference show it).</summary>
    public void Describe(string id, LocalizedText description)
    {
        if (!_byId.TryGetValue(id, out var definition)) return;
        var updated = definition with { Description = description };
        _byId[id] = updated;
        _all[_all.IndexOf(definition)] = updated;
    }

    /// <summary>Gives a command its search words (plan §4.4), one text with semicolons between them; unknown ids are ignored.</summary>
    public void AddKeywords(string id, LocalizedText keywords)
    {
        if (!_byId.TryGetValue(id, out var definition)) return;
        var updated = definition with { Keywords = keywords };
        _byId[id] = updated;
        _all[_all.IndexOf(definition)] = updated;
    }

    /// <summary>
    /// Shows a person's own titles and key-bar labels (<see cref="CommandLabelFile"/>). FileCat's own texts stay beside them:
    /// the search finds a command by either, and logs and records take its English. IDs and keys stay as they are.
    /// </summary>
    public void ShowLabels(IReadOnlyDictionary<string, string> labels)
    {
        if (labels.Count == 0) return;
        for (int i = 0; i < _all.Count; i++)
        {
            var definition = _all[i];
            string? title = labels.GetValueOrDefault(definition.Id), keyBar = labels.GetValueOrDefault(definition.Id + CommandLabelFile.KeyBarEnding);
            if (title is null && keyBar is null) continue;
            _byId[definition.Id] = _all[i] = definition with
            {
                OwnTitle = title is null ? null : LocalizedText.Renamed(title, definition.Title),
                OwnKeyBarLabel = keyBar is null ? null : LocalizedText.Renamed(keyBar, definition.KeyBarLabel ?? definition.Title),
            };
        }
    }

    /// <summary>
    /// Default commands and bindings: agreement-first across Salamander, Total Commander, and FAR,
    /// with the conflicts resolved as recorded in ADR-16 (plan §4.5). Ctrl+Alt+letter chords are avoided
    /// because they are AltGr characters on many European layouts.
    /// </summary>
    public static CommandRegistry CreateDefault() => CreateDefault(LanguageRegistry.HasChoice);

    /// <param name="hasLanguageChoice">Whether the build has another language than English; without one there is nothing to choose.</param>
    internal static CommandRegistry CreateDefault(bool hasLanguageChoice)
    {
        var r = new CommandRegistry();
        void Add(string id, LocalizedText title, CommandCategory category, LocalizedText? keyBar = null, CommandContext ctx = CommandContext.Panel, params string[] gestures) =>
            r.Add(new CommandDefinition(id, title, category) { DefaultGestures = gestures, KeyBarLabel = keyBar, Context = ctx });

        const CommandCategory F = CommandCategory.File, M = CommandCategory.Mark, N = CommandCategory.Navigate, P = CommandCategory.Panels,
            T = CommandCategory.Tabs, V = CommandCategory.View, C = CommandCategory.Commands, A = CommandCategory.Application;

        Add(CommandIds.View, CommandTitlesMsg.ViewText, F, CommandKeyBarMsg.ViewText, CommandContext.Panel, "F3");
        Add(CommandIds.ViewAlternate, CommandTitlesMsg.ViewAlternateText, F, CommandKeyBarMsg.ViewAlternateText, CommandContext.Panel, "Alt+F3");
        Add(CommandIds.Edit, CommandTitlesMsg.EditText, F, CommandKeyBarMsg.EditText, CommandContext.Panel, "F4");
        Add(CommandIds.EditNew, CommandTitlesMsg.EditNewText, F, CommandKeyBarMsg.EditNewText, CommandContext.Panel, "Shift+F4");
        Add(CommandIds.Copy, CommandTitlesMsg.CopyText, F, CommandKeyBarMsg.CopyText, CommandContext.Panel, "F5");
        Add(CommandIds.Duplicate, CommandTitlesMsg.DuplicateText, F, CommandKeyBarMsg.DuplicateText, CommandContext.Panel, "Shift+F5");
        Add(CommandIds.Move, CommandTitlesMsg.MoveText, F, CommandKeyBarMsg.MoveText, CommandContext.Panel, "F6");
        Add(CommandIds.Rename, CommandTitlesMsg.RenameText, F, CommandKeyBarMsg.RenameText, CommandContext.Panel, "F2", "Shift+F6");
        Add(CommandIds.MakeDirectory, CommandTitlesMsg.MakeDirectoryText, F, CommandKeyBarMsg.MakeDirectoryText, CommandContext.Panel, "F7");
        Add(CommandIds.Delete, CommandTitlesMsg.DeleteText, F, CommandKeyBarMsg.DeleteText, CommandContext.Panel, "F8", "Delete");
        Add(CommandIds.DeletePermanent, CommandTitlesMsg.DeletePermanentText, F, CommandKeyBarMsg.DeletePermanentText, CommandContext.Panel, "Shift+F8", "Shift+Delete");
        Add(CommandIds.Open, CommandTitlesMsg.OpenText, F, null, CommandContext.Panel, "Enter");
        Add(CommandIds.OpenWithSystem, CommandTitlesMsg.OpenWithSystemText, F, null, CommandContext.Panel, "Shift+Enter");
        Add(CommandIds.OpenWith, CommandTitlesMsg.OpenWithText, F, null, CommandContext.Panel);
        Add(CommandIds.Properties, CommandTitlesMsg.PropertiesText, F, null, CommandContext.Panel, "Alt+Enter");
        Add(CommandIds.PermissionsOwnership, CommandTitlesMsg.PermissionsOwnershipText, F);
        Add(CommandIds.HiddenData, CommandTitlesMsg.HiddenDataText(Loc.Host), F, null, CommandContext.Panel, "Alt+Shift+Enter");
        Add(CommandIds.FileRecord, CommandTitlesMsg.FileRecordText, F, null, CommandContext.Panel, "Ctrl+Alt+Enter");
        Add(CommandIds.ContextMenu, CommandTitlesMsg.ContextMenuText, F, CommandKeyBarMsg.ContextMenuText, CommandContext.Panel, "Shift+F10", "Apps");
        Add(CommandIds.Reveal, CommandTitlesMsg.RevealText(Loc.Host), F, CommandKeyBarMsg.RevealText, CommandContext.Panel, "Shift+F3");
        Add(CommandIds.Checksum, CommandTitlesMsg.ChecksumText, F);
        Add(CommandIds.VerifyChecksums, CommandTitlesMsg.VerifyChecksumsText, F);
        Add(CommandIds.Pack, CommandTitlesMsg.PackText, F, CommandKeyBarMsg.PackText, CommandContext.Panel, "Alt+F5");
        Add(CommandIds.Unpack, CommandTitlesMsg.UnpackText, F, CommandKeyBarMsg.UnpackText, CommandContext.Panel, "Alt+F6", "Alt+F9");
        Add(CommandIds.TestArchive, CommandTitlesMsg.TestArchiveText, F);
        Add(CommandIds.EditSessions, CommandTitlesMsg.EditSessionsText, F);
        Add(CommandIds.Undo, CommandTitlesMsg.UndoText, F, null, CommandContext.Panel, "Ctrl+Z");
        Add(CommandIds.Attributes, CommandTitlesMsg.AttributesText, F);
        Add(CommandIds.StorageAttributes, CommandTitlesMsg.StorageAttributesText, F);
        Add(CommandIds.EfsProtection, CommandTitlesMsg.EfsProtectionText, F);
        Add(CommandIds.EfsFileBackup, CommandTitlesMsg.EfsFileBackupText, F);
        Add(CommandIds.CreateLink, CommandTitlesMsg.CreateLinkText, F);
        Add(CommandIds.BulkRename, CommandTitlesMsg.BulkRenameText, F, null, CommandContext.Panel, "Ctrl+M");
        Add(CommandIds.ApplyCommand, CommandTitlesMsg.ApplyCommandText, F, null, CommandContext.Panel, "Ctrl+G");
        Add(CommandIds.AddToWorkingSet, CommandTitlesMsg.AddToWorkingSetText, F, null, CommandContext.Panel, "Ctrl+Shift+W");
        Add(CommandIds.RemoveFromSet, CommandTitlesMsg.RemoveFromSetText, F, null, CommandContext.Panel, "Ctrl+Delete");

        Add(CommandIds.MarkToggleDown, CommandTitlesMsg.MarkToggleDownText, M, null, CommandContext.Panel, "Insert");
        Add(CommandIds.MarkToggle, CommandTitlesMsg.MarkToggleText, M, null, CommandContext.Panel, "Space");
        Add(CommandIds.CountFolderSizes, CommandTitlesMsg.CountFolderSizesText, M, null, CommandContext.Panel);
        Add(CommandIds.MarkSelectMask, CommandTitlesMsg.MarkSelectMaskText, M, null, CommandContext.Panel, "Num+");
        Add(CommandIds.MarkUnselectMask, CommandTitlesMsg.MarkUnselectMaskText, M, null, CommandContext.Panel, "Num-");
        Add(CommandIds.MarkInvert, CommandTitlesMsg.MarkInvertText, M, null, CommandContext.Panel, "Num*");
        Add(CommandIds.MarkInvertAll, CommandTitlesMsg.MarkInvertAllText, M, null, CommandContext.Panel, "Shift+Num*");
        Add(CommandIds.MarkAll, CommandTitlesMsg.MarkAllText, M, null, CommandContext.Panel, "Ctrl+A", "Ctrl+Num+");
        Add(CommandIds.MarkAllComplete, CommandTitlesMsg.MarkAllCompleteText, M, null, CommandContext.Panel, "Ctrl+Shift+A");
        Add(CommandIds.MarkNone, CommandTitlesMsg.MarkNoneText, M, null, CommandContext.Panel, "Ctrl+Num-");
        Add(CommandIds.MarkSameExt, CommandTitlesMsg.MarkSameExtText, M, null, CommandContext.Panel, "Shift+Num+");
        Add(CommandIds.UnmarkSameExt, CommandTitlesMsg.UnmarkSameExtText, M, null, CommandContext.Panel, "Shift+Num-");
        Add(CommandIds.MarkSameName, CommandTitlesMsg.MarkSameNameText, M, null, CommandContext.Panel, "Alt+Num+");
        Add(CommandIds.UnmarkSameName, CommandTitlesMsg.UnmarkSameNameText, M, null, CommandContext.Panel, "Alt+Num-");
        Add(CommandIds.MarkRestore, CommandTitlesMsg.MarkRestoreText, M, null, CommandContext.Panel, "Ctrl+Num/");
        Add(CommandIds.ReviewMarks, CommandTitlesMsg.ReviewMarksText, M, null, CommandContext.Panel, "Ctrl+Shift+M");
        Add(CommandIds.UnmarkHidden, CommandTitlesMsg.UnmarkHiddenText, M);

        Add(CommandIds.Parent, CommandTitlesMsg.ParentText, N, null, CommandContext.Panel, "Ctrl+PgUp", "Backspace");
        Add(CommandIds.Enter, CommandTitlesMsg.EnterText, N, null, CommandContext.Panel, "Ctrl+PgDn");
        Add(CommandIds.Root, CommandTitlesMsg.RootText, N, null, CommandContext.Panel, "Ctrl+\\");
        Add(CommandIds.Back, CommandTitlesMsg.BackText, N, null, CommandContext.Panel, "Alt+Left");
        Add(CommandIds.Forward, CommandTitlesMsg.ForwardText, N, null, CommandContext.Panel, "Alt+Right");
        Add(CommandIds.GoTo, CommandTitlesMsg.GoToText, N, CommandKeyBarMsg.GoToText, CommandContext.Panel, "Shift+F7", "Ctrl+L");
        Add(CommandIds.AncestorMenu, CommandTitlesMsg.AncestorMenuText, N, null, CommandContext.Panel, "Alt+Up");
        Add(CommandIds.Refresh, CommandTitlesMsg.RefreshText, N, null, CommandContext.Panel, "Ctrl+R");
        Add(CommandIds.LocationMenuSource, CommandTitlesMsg.LocationMenuSourceText, N, CommandKeyBarMsg.LocationMenuSourceText, CommandContext.Panel, "Alt+F1");
        Add(CommandIds.LocationMenuTarget, CommandTitlesMsg.LocationMenuTargetText, N, CommandKeyBarMsg.LocationMenuTargetText, CommandContext.Panel, "Alt+F2");
        Add(CommandIds.FindFolder, CommandTitlesMsg.FindFolderText, N, CommandKeyBarMsg.FindFolderText, CommandContext.Panel, "Alt+F10");
        Add(CommandIds.FileHistory, CommandTitlesMsg.FileHistoryText, N, CommandKeyBarMsg.FileHistoryText, CommandContext.Panel, "Alt+F11");
        Add(CommandIds.FolderHistory, CommandTitlesMsg.FolderHistoryText, N, CommandKeyBarMsg.FolderHistoryText, CommandContext.Panel, "Alt+F12");
        Add(CommandIds.Bookmarks, CommandTitlesMsg.BookmarksText, N, null, CommandContext.Panel, "Ctrl+D");
        for (int i = 0; i <= 9; i++)
        {
            Add(CommandIds.BookmarkSetPrefix + i, CommandTitlesMsg.BookmarkSetText(i), N, null, CommandContext.Panel, $"Ctrl+Shift+{i}");
            Add(CommandIds.BookmarkGoPrefix + i, CommandTitlesMsg.BookmarkGoText(i), N, null, CommandContext.Panel, $"Ctrl+{i}");
            Add(CommandIds.BookmarkTargetPrefix + i, CommandTitlesMsg.BookmarkTargetText(i), N, null, CommandContext.Panel, $"Alt+Shift+{i}");
        }
        Add(CommandIds.ToggleHidden, CommandTitlesMsg.ToggleHiddenText, N, null, CommandContext.Panel, "Ctrl+.", "Ctrl+H");
        Add(CommandIds.Home, CommandTitlesMsg.HomeText, N, null, CommandContext.Panel, "~");
        Add(CommandIds.WorkingSets, CommandTitlesMsg.WorkingSetsText, N);

        Add(CommandIds.SwitchPanel, CommandTitlesMsg.SwitchPanelText, P, null, CommandContext.Panel, "Tab");
        Add(CommandIds.SwitchPanelBack, CommandTitlesMsg.SwitchPanelBackText, P, null, CommandContext.Panel, "Shift+Tab");
        Add(CommandIds.SwapPanels, CommandTitlesMsg.SwapPanelsText, P, null, CommandContext.Panel, "Ctrl+U");
        Add(CommandIds.OpenInTarget, CommandTitlesMsg.OpenInTargetText, P, null, CommandContext.Panel,
            "Ctrl+Left", "Ctrl+Right", "Ctrl+Shift+Left", "Ctrl+Shift+Right");
        Add(CommandIds.TargetToSource, CommandTitlesMsg.TargetToSourceText, P, null, CommandContext.Panel, "Ctrl+Shift+Down");
        Add(CommandIds.QuickView, CommandTitlesMsg.QuickViewText, P, null, CommandContext.Panel, "Ctrl+Q");
        Add(CommandIds.AddPanel, CommandTitlesMsg.AddPanelText, P);
        Add(CommandIds.AddPanelBelow, CommandTitlesMsg.AddPanelBelowText, P);
        Add(CommandIds.ClosePanel, CommandTitlesMsg.ClosePanelText, P);
        Add(CommandIds.FocusPanelPicker, CommandTitlesMsg.FocusPanelPickerText, P, CommandKeyBarMsg.FocusPanelPickerText, CommandContext.Panel, "F12");
        Add(CommandIds.ChooseTarget, CommandTitlesMsg.ChooseTargetText, P, CommandKeyBarMsg.ChooseTargetText, CommandContext.Panel, "Shift+F12");
        Add(CommandIds.MaximizePanel, CommandTitlesMsg.MaximizePanelText, P, CommandKeyBarMsg.MaximizePanelText, CommandContext.Panel, "F11");
        // Arranging panels (ADR-18): the keyboard's way to do what dragging a panel's number does.
        Add(CommandIds.PanelMoveLeft, CommandTitlesMsg.PanelMoveLeftText, P, null, CommandContext.Panel, "Alt+Shift+Left");
        Add(CommandIds.PanelMoveRight, CommandTitlesMsg.PanelMoveRightText, P, null, CommandContext.Panel, "Alt+Shift+Right");
        Add(CommandIds.PanelMoveUp, CommandTitlesMsg.PanelMoveUpText, P, null, CommandContext.Panel, "Alt+Shift+Up");
        Add(CommandIds.PanelMoveDown, CommandTitlesMsg.PanelMoveDownText, P, null, CommandContext.Panel, "Alt+Shift+Down");
        Add(CommandIds.PanelSwapPlaces, CommandTitlesMsg.PanelSwapPlacesText, P);
        Add(CommandIds.RotatePanels, CommandTitlesMsg.RotatePanelsText, P);
        Add(CommandIds.EqualizePanels, CommandTitlesMsg.EqualizePanelsText, P);
        Add(CommandIds.ResizePanel, CommandTitlesMsg.ResizePanelText, P);

        Add(CommandIds.NewTab, CommandTitlesMsg.NewTabText, T, null, CommandContext.Panel, "Ctrl+T");
        Add(CommandIds.CloseTab, CommandTitlesMsg.CloseTabText, T, null, CommandContext.Panel, "Ctrl+W");
        Add(CommandIds.NextTab, CommandTitlesMsg.NextTabText, T, null, CommandContext.Panel, "Ctrl+Tab");
        Add(CommandIds.PreviousTab, CommandTitlesMsg.PreviousTabText, T, null, CommandContext.Panel, "Ctrl+Shift+Tab");
        // As browsers, VS Code, and Windows Terminal move theirs; dragging a tab moves it too.
        Add(CommandIds.MoveTabLeft, CommandTitlesMsg.MoveTabLeftText, T, null, CommandContext.Panel, "Ctrl+Shift+PageUp");
        Add(CommandIds.MoveTabRight, CommandTitlesMsg.MoveTabRightText, T, null, CommandContext.Panel, "Ctrl+Shift+PageDown");
        Add(CommandIds.ReopenTab, CommandTitlesMsg.ReopenTabText, T, null, CommandContext.Panel, "Ctrl+Shift+T");
        Add(CommandIds.TabList, CommandTitlesMsg.TabListText, T, null, CommandContext.Panel, "Ctrl+Shift+L");
        Add(CommandIds.DuplicateTab, CommandTitlesMsg.DuplicateTabText, T);
        Add(CommandIds.RenameTab, CommandTitlesMsg.RenameTabText, T);
        Add(CommandIds.CopyTabToTarget, CommandTitlesMsg.CopyTabToTargetText, T);
        Add(CommandIds.LockTab, CommandTitlesMsg.LockTabText, T);
        Add(CommandIds.OpenInNewTab, CommandTitlesMsg.OpenInNewTabText, T, null, CommandContext.Panel, "Ctrl+Up");
        Add(CommandIds.OpenInNewTargetTab, CommandTitlesMsg.OpenInNewTargetTabText, T, null, CommandContext.Panel, "Ctrl+Shift+Up");

        Add(CommandIds.SortName, CommandTitlesMsg.SortNameText, V, CommandKeyBarMsg.SortNameText, CommandContext.Panel, "Ctrl+F3");
        Add(CommandIds.ToggleToolbar, CommandTitlesMsg.ToggleToolbarText, V);
        Add(CommandIds.ToggleDriveButtons, CommandTitlesMsg.ToggleDriveButtonsText, V);
        Add(CommandIds.SortExtension, CommandTitlesMsg.SortExtensionText, V, CommandKeyBarMsg.SortExtensionText, CommandContext.Panel, "Ctrl+F4");
        Add(CommandIds.SortTime, CommandTitlesMsg.SortTimeText, V, CommandKeyBarMsg.SortTimeText, CommandContext.Panel, "Ctrl+F5");
        Add(CommandIds.SortSize, CommandTitlesMsg.SortSizeText, V, CommandKeyBarMsg.SortSizeText, CommandContext.Panel, "Ctrl+F6");
        Add(CommandIds.SortNone, CommandTitlesMsg.SortNoneText, V, CommandKeyBarMsg.SortNoneText, CommandContext.Panel, "Ctrl+F7");
        for (int i = 0; i <= 9; i++)
            Add(CommandIds.ColumnProfilePrefix + i, CommandTitlesMsg.ColumnProfileText(i), V, null, CommandContext.Panel, $"Alt+{i}");
        Add(CommandIds.QuickFilter, CommandTitlesMsg.QuickFilterText, V, null, CommandContext.Panel, "Ctrl+S");
        Add(CommandIds.FocusPanelFilter, CommandTitlesMsg.FocusPanelFilterText, V, null, CommandContext.Panel, "Ctrl+Shift+F");
        Add(CommandIds.FlatView, CommandTitlesMsg.FlatViewText, V, null, CommandContext.Panel, "Ctrl+B");
        Add(CommandIds.AnalyzeFolder, CommandTitlesMsg.AnalyzeFolderText, V);
        Add(CommandIds.PictureView, CommandTitlesMsg.PictureViewText, V, null, CommandContext.Panel);

        Add(CommandIds.FindFiles, CommandTitlesMsg.FindFilesText, C, CommandKeyBarMsg.FindFilesText, CommandContext.Panel, "Alt+F7");
        Add(CommandIds.FindRun, CommandTitlesMsg.FindRunText, CommandCategory.Find, null, CommandContext.FindCriteria, "Enter");
        Add(CommandIds.FindIntersect, CommandTitlesMsg.FindIntersectText, CommandCategory.Find, null, CommandContext.Find, "Ctrl+I");
        Add(CommandIds.FindSubtract, CommandTitlesMsg.FindSubtractText, CommandCategory.Find, null, CommandContext.Find, "Ctrl+S");
        Add(CommandIds.FindAppend, CommandTitlesMsg.FindAppendText, CommandCategory.Find, null, CommandContext.Find, "Ctrl+W");
        Add(CommandIds.FindAdvanced, CommandTitlesMsg.FindAdvancedText, CommandCategory.Find, null, CommandContext.Find, "Ctrl+D");
        Add(CommandIds.FindHideSelected, CommandTitlesMsg.FindHideSelectedText, CommandCategory.Find, null, CommandContext.FindResults, "Ctrl+H");
        Add(CommandIds.FindOpen, CommandTitlesMsg.FindOpenText, CommandCategory.Find, null, CommandContext.FindResults, "Enter");
        Add(CommandIds.FindShowInPanel, CommandTitlesMsg.FindShowInPanelText, CommandCategory.Find, null, CommandContext.FindResults, "Space");
        Add(CommandIds.FindStopOrClose, CommandTitlesMsg.FindStopOrCloseText, CommandCategory.Find, null, CommandContext.Find, "Escape");
        Add(CommandIds.FindSkipCurrent, CommandTitlesMsg.FindSkipCurrentText, CommandCategory.Find, null, CommandContext.Find);
        // L-07: one name for the feature: the command, the window, its shortcuts and the terminal say "Disk usage".
        const CommandCategory DiskCategory = CommandCategory.DiskUsage;
        Add(CommandIds.DiskSpaceFilter, CommandTitlesMsg.DiskSpaceFilterText, DiskCategory, null, CommandContext.DiskSpace, "Ctrl+F");
        Add(CommandIds.DiskSpaceMark, CommandTitlesMsg.DiskSpaceMarkText, DiskCategory, null, CommandContext.DiskSpace, "Space");
        Add(CommandIds.DiskSpaceEnter, CommandTitlesMsg.DiskSpaceEnterText, DiskCategory, null, CommandContext.DiskSpace, "Enter");
        Add(CommandIds.DiskSpaceParent, CommandTitlesMsg.DiskSpaceParentText, DiskCategory, null, CommandContext.DiskSpace, "Back");
        Add(CommandIds.DiskSpaceBack, CommandTitlesMsg.DiskSpaceBackText, DiskCategory, null, CommandContext.DiskSpace, "Alt+Left");
        Add(CommandIds.DiskSpaceForward, CommandTitlesMsg.DiskSpaceForwardText, DiskCategory, null, CommandContext.DiskSpace, "Alt+Right");
        Add(CommandIds.DiskSpacePreview, CommandTitlesMsg.DiskSpacePreviewText, DiskCategory, null, CommandContext.DiskSpace, "F3");
        Add(CommandIds.DiskSpaceCopy, CommandTitlesMsg.DiskSpaceCopyText, DiskCategory, null, CommandContext.DiskSpace, "F5");
        Add(CommandIds.DiskSpaceMove, CommandTitlesMsg.DiskSpaceMoveText, DiskCategory, null, CommandContext.DiskSpace, "F6");
        Add(CommandIds.DiskSpaceReview, CommandTitlesMsg.DiskSpaceReviewText, DiskCategory, null, CommandContext.DiskSpace, "F8", "Delete");
        Add(CommandIds.DiskSpaceClose, CommandTitlesMsg.DiskSpaceCloseText, DiskCategory, null, CommandContext.DiskSpace, "Escape");
        Add(CommandIds.DiskSpaceReviewCancel, CommandTitlesMsg.DiskSpaceReviewCancelText, DiskCategory, null, CommandContext.DiskSpaceReview, "Escape");
        Add(CommandIds.RegistryExport, CommandTitlesMsg.RegistryExportText, F);
        Add(CommandIds.RegistryImport, CommandTitlesMsg.RegistryImportText, F);
        Add(CommandIds.RegistryWritable, CommandTitlesMsg.RegistryWritableText, F);
        Add(CommandIds.RegistryView, CommandTitlesMsg.RegistryViewText, F);
        Add(CommandIds.RegistrySaveData, CommandTitlesMsg.RegistrySaveDataText, F);
        Add(CommandIds.RegistryLoadData, CommandTitlesMsg.RegistryLoadDataText, F);
        Add(CommandIds.HexEdit, CommandTitlesMsg.HexEditText, F);
        Add(CommandIds.HexRecovery, CommandTitlesMsg.HexRecoveryText, F, null, CommandContext.Global);
        Add(CommandIds.CompareDirectories, CommandTitlesMsg.CompareDirectoriesText, C, CommandKeyBarMsg.CompareDirectoriesText, CommandContext.Panel, "Ctrl+F10");
        Add(CommandIds.CompareFiles, CommandTitlesMsg.CompareFilesText, C, null, CommandContext.Panel, "Ctrl+I");
        // L-06: Disk usage has a default chord, shown in the menu. Alt+Shift+D is bound in no other context; the terminal's
        // plain key for it stays D.
        Add(CommandIds.DiskSpace, CommandTitlesMsg.DiskSpaceText, C, null, CommandContext.Panel, "Alt+Shift+D");
        Add(CommandIds.FindDeleted, CommandTitlesMsg.FindDeletedText, C);
        Add(CommandIds.ChangeJournal, CommandTitlesMsg.ChangeJournalText, C);
        Add(CommandIds.OpenAdministratorWindow, CommandTitlesMsg.OpenAdministratorWindowText, C);
        Add(CommandIds.CommandLineFocus, CommandTitlesMsg.CommandLineFocusText, C, null, CommandContext.Panel, "Ctrl+E");
        Add(CommandIds.CommandHistory, CommandTitlesMsg.CommandHistoryText, C, CommandKeyBarMsg.CommandHistoryText, CommandContext.Panel, "Alt+F8");
        Add(CommandIds.InsertName, CommandTitlesMsg.InsertNameText, C, null, CommandContext.Panel, "Ctrl+Enter");
        Add(CommandIds.InsertPath, CommandTitlesMsg.InsertPathText, C, null, CommandContext.Panel, "Ctrl+Shift+Enter");
        // Num/ as in Altap Salamander.
        Add(CommandIds.OpenTerminal, CommandTitlesMsg.OpenTerminalText, C, null, CommandContext.Panel, "Num/", "Ctrl+`");
        Add(CommandIds.CopyToClipboard, CommandTitlesMsg.CopyToClipboardText, C, null, CommandContext.Panel, "Ctrl+C");
        Add(CommandIds.CutToClipboard, CommandTitlesMsg.CutToClipboardText, C, null, CommandContext.Panel, "Ctrl+X");
        Add(CommandIds.PasteFromClipboard, CommandTitlesMsg.PasteFromClipboardText, C, null, CommandContext.Panel, "Ctrl+V");
        Add(CommandIds.CopyNames, CommandTitlesMsg.CopyNamesText, C, null, CommandContext.Panel, "Ctrl+Shift+N");
        Add(CommandIds.CopyPaths, CommandTitlesMsg.CopyPathsText, C, null, CommandContext.Panel, "Ctrl+Shift+C");
        Add(CommandIds.CopyUncPaths, CommandTitlesMsg.CopyUncPathsText, C, null, CommandContext.Panel, "Ctrl+Shift+U");
        Add(CommandIds.CreateFileList, CommandTitlesMsg.CreateFileListText, C, null, CommandContext.Panel);
        Add(CommandIds.ConnectNetworkDrive, CommandTitlesMsg.ConnectNetworkDriveText, C);
        Add(CommandIds.DisconnectNetworkDrive, CommandTitlesMsg.DisconnectNetworkDriveText, C);
        Add(CommandIds.SftpConnect, CommandTitlesMsg.SftpConnectText, C);
        Add(CommandIds.SftpDisconnect, CommandTitlesMsg.SftpDisconnectText, C);

        Add(CommandIds.Palette, CommandTitlesMsg.PaletteText, A, null, CommandContext.Global, "Ctrl+Shift+P");
        Add(CommandIds.Operations, CommandTitlesMsg.OperationsText, A, null, CommandContext.Global, "Ctrl+J");
        Add(CommandIds.RecentNotifications, CommandTitlesMsg.RecentNotificationsText, A, null, CommandContext.Global);
        Add(CommandIds.UserMenu, CommandTitlesMsg.UserMenuText, A, CommandKeyBarMsg.UserMenuText, CommandContext.Panel, "F9");
        Add(CommandIds.Menu, CommandTitlesMsg.MenuText, A, CommandKeyBarMsg.MenuText, CommandContext.Global, "F10");
        Add(CommandIds.Settings, CommandTitlesMsg.SettingsText, A, null, CommandContext.Global, "Ctrl+Comma");
        if (hasLanguageChoice) Add(CommandIds.Language, CommandTitlesMsg.LanguageText, A, null, CommandContext.Global);
        Add(CommandIds.Help, CommandTitlesMsg.HelpText, A, CommandKeyBarMsg.HelpText, CommandContext.Global, "F1");
        Add(CommandIds.ChangeShortcut, CommandTitlesMsg.ChangeShortcutText, A, null, CommandContext.Global);
        Add(CommandIds.Exit, CommandTitlesMsg.ExitText, A, CommandKeyBarMsg.ExitText, CommandContext.Global, "Alt+F4");
        Add(CommandIds.About, CommandTitlesMsg.AboutText, A);
        Add(CommandIds.CheckUpdates, CommandTitlesMsg.CheckUpdatesText, A);
        Add(CommandIds.ClearHistory, CommandTitlesMsg.ClearHistoryText, A);
        Add(CommandIds.ViewerWindows, CommandTitlesMsg.ViewerWindowsText, A, null, CommandContext.Global);
        Add(CommandIds.SaveWorkspace, CommandTitlesMsg.SaveWorkspaceText, A);
        Add(CommandIds.LoadWorkspace, CommandTitlesMsg.LoadWorkspaceText, A);
        Add(CommandIds.RestorePreviousWorkspace, CommandTitlesMsg.RestorePreviousWorkspaceText, A);
        Add(CommandIds.DiagnosticsExport, CommandTitlesMsg.DiagnosticsExportText, A);
        Add(CommandIds.ThemePick, CommandTitlesMsg.ThemePickText, A);
        Add(CommandIds.ThemeCycle, CommandTitlesMsg.ThemeCycleText, A);
        Add(CommandIds.ThemePrevious, CommandTitlesMsg.ThemePreviousText, A);
        AddSearchWords(r);
        r.Describe(CommandIds.Enter, CommandDescriptionsMsg.EnterText);
        r.AddKeywords(CommandIds.Enter, CommandKeywordsMsg.EnterText);
        r.Describe(CommandIds.CreateFileList, CommandDescriptionsMsg.CreateFileListText);
        r.AddKeywords(CommandIds.CreateFileList, CommandKeywordsMsg.CreateFileListText);
        return r;
    }

    /// <summary>
    /// The words people type for commands whose titles say it differently (plan §4.4, UX-010): the command search
    /// finds "Recover deleted files" for "undelete", "unerase", or "restore deleted".
    /// </summary>
    private static void AddSearchWords(CommandRegistry r)
    {
        void K(string id, LocalizedText words) => r.AddKeywords(id, words);
        K(CommandIds.FileRecord, CommandKeywordsMsg.FileRecordText);
        // What a title cannot say: which items a command takes, and where its result goes.
        r.Describe(CommandIds.CompareFiles, CommandDescriptionsMsg.CompareFilesText);
        r.Describe(CommandIds.ChangeJournal, CommandDescriptionsMsg.ChangeJournalText());
        r.Describe(CommandIds.OpenAdministratorWindow, CommandDescriptionsMsg.OpenAdministratorWindowText);
        r.Describe(CommandIds.DiskSpace, CommandDescriptionsMsg.DiskSpaceText);
        r.Describe(CommandIds.FindDeleted, CommandDescriptionsMsg.FindDeletedText());
        r.Describe(CommandIds.ChooseTarget, CommandDescriptionsMsg.ChooseTargetText());
        r.Describe(CommandIds.AnalyzeFolder, CommandDescriptionsMsg.AnalyzeFolderText);
        r.Describe(CommandIds.PictureView, CommandDescriptionsMsg.PictureViewText);
        r.Describe(CommandIds.CompareDirectories, CommandDescriptionsMsg.CompareDirectoriesText);
        // The toolbar's commands (D-49): their tooltips say this under the title and key.
        r.Describe(CommandIds.Back, CommandDescriptionsMsg.BackText);
        r.Describe(CommandIds.Forward, CommandDescriptionsMsg.ForwardText);
        r.Describe(CommandIds.Parent, CommandDescriptionsMsg.ParentText());
        r.Describe(CommandIds.Root, CommandDescriptionsMsg.RootText);
        r.Describe(CommandIds.Refresh, CommandDescriptionsMsg.RefreshText);
        r.Describe(CommandIds.LocationMenuSource, CommandDescriptionsMsg.LocationMenuSourceText);
        r.Describe(CommandIds.LocationMenuTarget, CommandDescriptionsMsg.LocationMenuTargetText());
        r.Describe(CommandIds.SwapPanels, CommandDescriptionsMsg.SwapPanelsText);
        r.Describe(CommandIds.NewTab, CommandDescriptionsMsg.NewTabText);
        r.Describe(CommandIds.CutToClipboard, CommandDescriptionsMsg.CutToClipboardText);
        r.Describe(CommandIds.CopyToClipboard, CommandDescriptionsMsg.CopyToClipboardText);
        r.Describe(CommandIds.PasteFromClipboard, CommandDescriptionsMsg.PasteFromClipboardText);
        r.Describe(CommandIds.Copy, CommandDescriptionsMsg.CopyText);
        r.Describe(CommandIds.Move, CommandDescriptionsMsg.MoveText);
        r.Describe(CommandIds.Rename, CommandDescriptionsMsg.RenameText);
        r.Describe(CommandIds.MakeDirectory, CommandDescriptionsMsg.MakeDirectoryText);
        r.Describe(CommandIds.Delete, CommandDescriptionsMsg.DeleteText(RecycleText.Kind));
        r.Describe(CommandIds.Properties, CommandDescriptionsMsg.PropertiesText);
        r.Describe(CommandIds.PermissionsOwnership, CommandDescriptionsMsg.PermissionsOwnershipText);
        r.Describe(CommandIds.FileRecord, CommandDescriptionsMsg.FileRecordText);
        r.Describe(CommandIds.HiddenData, CommandDescriptionsMsg.HiddenDataText());
        r.Describe(CommandIds.Pack, CommandDescriptionsMsg.PackText);
        r.Describe(CommandIds.Unpack, CommandDescriptionsMsg.UnpackText);
        r.Describe(CommandIds.TestArchive, CommandDescriptionsMsg.TestArchiveText);
        r.Describe(CommandIds.MarkSelectMask, CommandDescriptionsMsg.MarkSelectMaskText);
        r.Describe(CommandIds.ReviewMarks, CommandDescriptionsMsg.ReviewMarksText);
        r.Describe(CommandIds.MarkUnselectMask, CommandDescriptionsMsg.MarkUnselectMaskText);
        r.Describe(CommandIds.MarkInvert, CommandDescriptionsMsg.MarkInvertText);
        r.Describe(CommandIds.MarkAll, CommandDescriptionsMsg.MarkAllText);
        r.Describe(CommandIds.FindFiles, CommandDescriptionsMsg.FindFilesText);
        r.Describe(CommandIds.FindRun, CommandDescriptionsMsg.FindRunText);
        r.Describe(CommandIds.FindIntersect, CommandDescriptionsMsg.FindIntersectText);
        r.Describe(CommandIds.FindSubtract, CommandDescriptionsMsg.FindSubtractText);
        r.Describe(CommandIds.FindAppend, CommandDescriptionsMsg.FindAppendText);
        r.Describe(CommandIds.FindAdvanced, CommandDescriptionsMsg.FindAdvancedText);
        r.Describe(CommandIds.FindHideSelected, CommandDescriptionsMsg.FindHideSelectedText);
        r.Describe(CommandIds.FindOpen, CommandDescriptionsMsg.FindOpenText);
        r.Describe(CommandIds.FindShowInPanel, CommandDescriptionsMsg.FindShowInPanelText);
        r.Describe(CommandIds.FindStopOrClose, CommandDescriptionsMsg.FindStopOrCloseText());
        r.Describe(CommandIds.FindSkipCurrent, CommandDescriptionsMsg.FindSkipCurrentText);
        r.Describe(CommandIds.QuickView, CommandDescriptionsMsg.QuickViewText);
        r.Describe(CommandIds.OpenTerminal, CommandDescriptionsMsg.OpenTerminalText);
        r.Describe(CommandIds.ToggleHidden, CommandDescriptionsMsg.ToggleHiddenText);
        r.Describe(CommandIds.ToggleToolbar, CommandDescriptionsMsg.ToggleToolbarText);
        r.Describe(CommandIds.ToggleDriveButtons, CommandDescriptionsMsg.ToggleDriveButtonsText());
        r.Describe(CommandIds.Settings, CommandDescriptionsMsg.SettingsText);
        if (r.Get(CommandIds.Language) is not null) r.Describe(CommandIds.Language, CommandDescriptionsMsg.LanguageText);
        r.Describe(CommandIds.Help, CommandDescriptionsMsg.HelpText());
        r.Describe(CommandIds.ChangeShortcut, CommandDescriptionsMsg.ChangeShortcutText);
        K(CommandIds.ChangeJournal, CommandKeywordsMsg.ChangeJournalText);
        K(CommandIds.OpenAdministratorWindow, CommandKeywordsMsg.OpenAdministratorWindowText);
        K(CommandIds.DiskSpace, CommandKeywordsMsg.DiskSpaceText);
        K(CommandIds.FindDeleted, CommandKeywordsMsg.FindDeletedText);
        K(CommandIds.FindFiles, CommandKeywordsMsg.FindFilesText);
        K(CommandIds.Settings, CommandKeywordsMsg.SettingsText);
        if (r.Get(CommandIds.Language) is not null) K(CommandIds.Language, CommandKeywordsMsg.LanguageText);
        K(CommandIds.BulkRename, CommandKeywordsMsg.BulkRenameText);
        // The panels, status line and help speak of marks; the selection commands keep their classic titles.
        K(CommandIds.MarkNone, CommandKeywordsMsg.MarkNoneText);
        K(CommandIds.MarkAll, CommandKeywordsMsg.MarkAllText);
        K(CommandIds.MarkInvert, CommandKeywordsMsg.MarkInvertText);
        K(CommandIds.MarkSelectMask, CommandKeywordsMsg.MarkSelectMaskText);
        K(CommandIds.MarkUnselectMask, CommandKeywordsMsg.MarkUnselectMaskText);
        K(CommandIds.CompareDirectories, CommandKeywordsMsg.CompareDirectoriesText);
        K(CommandIds.CompareFiles, CommandKeywordsMsg.CompareFilesText);
        K(CommandIds.Checksum, CommandKeywordsMsg.ChecksumText);
        K(CommandIds.VerifyChecksums, CommandKeywordsMsg.VerifyChecksumsText);
        K(CommandIds.Pack, CommandKeywordsMsg.PackText);
        K(CommandIds.Unpack, CommandKeywordsMsg.UnpackText);
        K(CommandIds.TestArchive, CommandKeywordsMsg.TestArchiveText);
        K(CommandIds.Attributes, CommandKeywordsMsg.AttributesText);
        K(CommandIds.StorageAttributes, CommandKeywordsMsg.StorageAttributesText);
        r.Describe(CommandIds.StorageAttributes, CommandDescriptionsMsg.StorageAttributesText);
        K(CommandIds.EfsProtection, CommandKeywordsMsg.EfsProtectionText);
        r.Describe(CommandIds.EfsProtection, CommandDescriptionsMsg.EfsProtectionText);
        K(CommandIds.EfsFileBackup, CommandKeywordsMsg.EfsFileBackupText);
        r.Describe(CommandIds.EfsFileBackup, CommandDescriptionsMsg.EfsFileBackupText);
        K(CommandIds.CreateLink, CommandKeywordsMsg.CreateLinkText);
        K(CommandIds.ApplyCommand, CommandKeywordsMsg.ApplyCommandText);
        K(CommandIds.HexEdit, CommandKeywordsMsg.HexEditText);
        K(CommandIds.ViewAlternate, CommandKeywordsMsg.ViewAlternateText);
        K(CommandIds.View, CommandKeywordsMsg.ViewText);
        K(CommandIds.Edit, CommandKeywordsMsg.EditText);
        K(CommandIds.Delete, CommandKeywordsMsg.DeleteText);
        K(CommandIds.DeletePermanent, CommandKeywordsMsg.DeletePermanentText);
        K(CommandIds.MakeDirectory, CommandKeywordsMsg.MakeDirectoryText);
        K(CommandIds.EditNew, CommandKeywordsMsg.EditNewText);
        K(CommandIds.Move, CommandKeywordsMsg.MoveText);
        K(CommandIds.Rename, CommandKeywordsMsg.RenameText);
        K(CommandIds.Properties, CommandKeywordsMsg.PropertiesText);
        K(CommandIds.PermissionsOwnership, CommandKeywordsMsg.PermissionsOwnershipText);
        K(CommandIds.HiddenData, CommandKeywordsMsg.HiddenDataText);
        K(CommandIds.Reveal, CommandKeywordsMsg.RevealText);
        K(CommandIds.OpenWithSystem, CommandKeywordsMsg.OpenWithSystemText);
        K(CommandIds.OpenWith, CommandKeywordsMsg.OpenWithText);
        K(CommandIds.OpenTerminal, CommandKeywordsMsg.OpenTerminalText);
        K(CommandIds.QuickFilter, CommandKeywordsMsg.QuickFilterText);
        K(CommandIds.FocusPanelFilter, CommandKeywordsMsg.FocusPanelFilterText);
        K(CommandIds.FlatView, CommandKeywordsMsg.FlatViewText);
        K(CommandIds.ToggleHidden, CommandKeywordsMsg.ToggleHiddenText);
        K(CommandIds.ToggleDriveButtons, CommandKeywordsMsg.ToggleDriveButtonsText);
        K(CommandIds.ThemePick, CommandKeywordsMsg.ThemePickText);
        K(CommandIds.ThemeCycle, CommandKeywordsMsg.ThemeCycleText);
        K(CommandIds.ThemePrevious, CommandKeywordsMsg.ThemePreviousText);
        K(CommandIds.SwapPanels, CommandKeywordsMsg.SwapPanelsText);
        K(CommandIds.MaximizePanel, CommandKeywordsMsg.MaximizePanelText);
        K(CommandIds.AddPanel, CommandKeywordsMsg.AddPanelText);
        K(CommandIds.AddPanelBelow, CommandKeywordsMsg.AddPanelBelowText);
        foreach (var move in new[] { CommandIds.PanelMoveLeft, CommandIds.PanelMoveRight, CommandIds.PanelMoveUp, CommandIds.PanelMoveDown })
            K(move, CommandKeywordsMsg.PanelMoveText);
        K(CommandIds.PanelSwapPlaces, CommandKeywordsMsg.PanelSwapPlacesText);
        K(CommandIds.RotatePanels, CommandKeywordsMsg.RotatePanelsText);
        K(CommandIds.EqualizePanels, CommandKeywordsMsg.EqualizePanelsText);
        K(CommandIds.ResizePanel, CommandKeywordsMsg.ResizePanelText);
        K(CommandIds.ClosePanel, CommandKeywordsMsg.ClosePanelText);
        K(CommandIds.QuickView, CommandKeywordsMsg.QuickViewText);
        K(CommandIds.Operations, CommandKeywordsMsg.OperationsText);
        K(CommandIds.Palette, CommandKeywordsMsg.PaletteText);
        K(CommandIds.Help, CommandKeywordsMsg.HelpText);
        K(CommandIds.ChangeShortcut, CommandKeywordsMsg.ChangeShortcutText);
        K(CommandIds.About, CommandKeywordsMsg.AboutText);
        K(CommandIds.CheckUpdates, CommandKeywordsMsg.CheckUpdatesText);
        K(CommandIds.DiagnosticsExport, CommandKeywordsMsg.DiagnosticsExportText);
        K(CommandIds.ConnectNetworkDrive, CommandKeywordsMsg.ConnectNetworkDriveText);
        K(CommandIds.DisconnectNetworkDrive, CommandKeywordsMsg.DisconnectNetworkDriveText);
        K(CommandIds.SftpConnect, CommandKeywordsMsg.SftpConnectText);
        K(CommandIds.SftpDisconnect, CommandKeywordsMsg.SftpDisconnectText);
        K(CommandIds.CopyPaths, CommandKeywordsMsg.CopyPathsText);
        K(CommandIds.CopyNames, CommandKeywordsMsg.CopyNamesText);
        K(CommandIds.Bookmarks, CommandKeywordsMsg.BookmarksText);
        K(CommandIds.FolderHistory, CommandKeywordsMsg.FolderHistoryText);
        K(CommandIds.FileHistory, CommandKeywordsMsg.FileHistoryText);
        K(CommandIds.WorkingSets, CommandKeywordsMsg.WorkingSetsText);
        K(CommandIds.Undo, CommandKeywordsMsg.UndoText);
        K(CommandIds.AnalyzeFolder, CommandKeywordsMsg.AnalyzeFolderText);
        K(CommandIds.PictureView, CommandKeywordsMsg.PictureViewText);
        K(CommandIds.MarkToggle, CommandKeywordsMsg.MarkToggleText);
        K(CommandIds.MoveTabLeft, CommandKeywordsMsg.MoveTabLeftText);
        K(CommandIds.MoveTabRight, CommandKeywordsMsg.MoveTabRightText);
        r.Describe(CommandIds.MoveTabLeft, CommandDescriptionsMsg.MoveTabLeftText);
        r.Describe(CommandIds.MoveTabRight, CommandDescriptionsMsg.MoveTabRightText);
        K(CommandIds.CountFolderSizes, CommandKeywordsMsg.CountFolderSizesText);
        r.Describe(CommandIds.CountFolderSizes, CommandDescriptionsMsg.CountFolderSizesText());
        K(CommandIds.SortSize, CommandKeywordsMsg.SortSizeText);
        K(CommandIds.UserMenu, CommandKeywordsMsg.UserMenuText);
        K(CommandIds.SaveWorkspace, CommandKeywordsMsg.SaveWorkspaceText);
        K(CommandIds.LoadWorkspace, CommandKeywordsMsg.LoadWorkspaceText);
        K(CommandIds.RestorePreviousWorkspace, CommandKeywordsMsg.RestorePreviousWorkspaceText);
        K(CommandIds.EditSessions, CommandKeywordsMsg.EditSessionsText);
        K(CommandIds.CommandLineFocus, CommandKeywordsMsg.CommandLineFocusText);
        K(CommandIds.LocationMenuSource, CommandKeywordsMsg.LocationMenuSourceText);
        K(CommandIds.LocationMenuTarget, CommandKeywordsMsg.LocationMenuTargetText);
        K(CommandIds.FindFolder, CommandKeywordsMsg.FindFolderText);
        K(CommandIds.GoTo, CommandKeywordsMsg.GoToText);
        K(CommandIds.AncestorMenu, CommandKeywordsMsg.AncestorMenuText);
        K(CommandIds.Refresh, CommandKeywordsMsg.RefreshText);
        K(CommandIds.RegistryExport, CommandKeywordsMsg.RegistryExportText);
        K(CommandIds.RegistryImport, CommandKeywordsMsg.RegistryImportText);
        K(CommandIds.HexRecovery, CommandKeywordsMsg.HexRecoveryText);
    }
}

/// <summary>Resolved bindings with per-context lookup and conflict detection.</summary>
public sealed class Keymap
{
    private readonly Dictionary<(CommandContext, KeyChord), string> _map = new();
    private readonly Dictionary<string, List<KeyChord>> _byCommand = new(StringComparer.Ordinal);
    private readonly List<LocalizedText> _conflicts = [];

    public Keymap(CommandRegistry registry, IReadOnlyDictionary<string, string[]>? overrides = null)
    {
        Registry = registry;
        foreach (var def in registry.All)
        {
            var gestures = overrides is not null && overrides.TryGetValue(def.Id, out var o) ? o : def.DefaultGestures;
            foreach (var g in gestures)
            {
                if (!KeyChord.TryParse(g, out var chord))
                {
                    _conflicts.Add(CommandsMsg.InvalidBindingText(g, def.Id));
                    continue;
                }
                if (_map.TryGetValue((def.Context, chord), out var existing))
                {
                    _conflicts.Add(CommandsMsg.BindingIsTakenText(chord, existing, def.Id));
                    continue;
                }
                _map[(def.Context, chord)] = def.Id;
                if (!_byCommand.TryGetValue(def.Id, out var list)) _byCommand[def.Id] = list = [];
                list.Add(chord);
            }
        }
    }

    public CommandRegistry Registry { get; }

    public IReadOnlyList<LocalizedText> Conflicts => _conflicts;

    /// <summary>Resolves a chord through the given contexts (most specific first); Global is always last.</summary>
    public string? Resolve(KeyChord chord, params CommandContext[] contexts)
    {
        foreach (var c in contexts)
        {
            if (_map.TryGetValue((c, chord), out var id)) return id;
        }
        return _map.TryGetValue((CommandContext.Global, chord), out var g) ? g : null;
    }

    public IReadOnlyList<KeyChord> GetChords(string commandId) =>
        _byCommand.TryGetValue(commandId, out var l) ? l : [];

    /// <summary>The names of the command's first shortcut, or null when it has none.</summary>
    [DisplayText]
    public string? GetGestureText(string commandId) =>
        _byCommand.TryGetValue(commandId, out var l) && l.Count > 0 ? KeyNames.Display(l[0]) : null;

    /// <summary>Effective owners of one chord in each context, including contextual overlaps that are intentional.</summary>
    public IReadOnlyList<CommandDefinition> Uses(KeyChord chord) => _map
        .Where(entry => entry.Key.Item2 == chord)
        .Select(entry => Registry.Get(entry.Value)!)
        .ToArray();

    /// <summary>Function-key bar labels for one modifier combination (FAR-style per-modifier sets).</summary>
    public IReadOnlyList<(int Number, string? CommandId, string Label)> GetFunctionKeyBar(KeyMods mods, CommandContext context)
    {
        var result = new List<(int, string?, string)>(12);
        for (int i = 1; i <= 12; i++)
        {
            var id = Resolve(new KeyChord("F" + i, mods), context);
            var def = id is null ? null : Registry.Get(id);
            result.Add((i, id, (def?.ShownKeyBarLabel ?? def?.ShownTitle)?.ToString() ?? string.Empty));
        }
        return result;
    }
}
