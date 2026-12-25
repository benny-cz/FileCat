using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.State;
using FileCat.Platform.Windows;

namespace FileCat.App.ViewModels;

/// <summary>Whether a command can run now, and why it cannot.</summary>
public readonly record struct CommandAvailability(bool Enabled, LocalizedText? Reason = null)
{
    public static readonly CommandAvailability Yes = new(true);
    public static CommandAvailability No(LocalizedText reason) => new(false, reason);
}

/// <summary>What an open window of FileCat shows a file in.</summary>
internal enum FileWindowKind { Viewer, HexEditor, Comparison }

/// <summary>
/// Command dispatch: every surface (keys, menus, key bar, palette) executes command ids through here.
/// Availability is computed from cached context without blocking I/O; execution revalidates (§4.4).
/// </summary>
public sealed partial class MainViewModel
{
    private StorageProblem? EfsProblem(string id) => id switch
    {
        CommandIds.EfsProtection => Services.Jobs.EfsSelectionUnavailable,
        CommandIds.EfsFileBackup => Services.Jobs.EfsFileBackupUnavailable,
        _ => null,
    };

    /// <summary>
    /// Whether the menus and the command search list a command: all but the EFS ones, which stay out where this build or
    /// system has no EFS. Where Windows has it and FileCat does not change it there, they are listed, dimmed, with the
    /// reason (O22): another Windows edition or version, an administrator window, an emulated copy on Windows on Arm.
    /// </summary>
    internal bool AdvertisesEfsCommand(string id) => EfsProblem(id) is null || EfsSaysWhyNot(id);

    internal bool EfsSaysWhyNot(string id) => EfsProblem(id) is { } problem && problem.Code != StorageProblem.NoEfsCode;

    /// <summary>Why a command is off in FileCat's Flatpak, with what to do instead; null for one that works, and in every other package.</summary>
    internal static LocalizedText? NotInFlatpak(string id) => !FlatpakSandbox.IsActive ? null : id switch
    {
        CommandIds.OpenTerminal => FlatpakSandbox.NoHostPrograms(HostProgramUse.Terminals),
        CommandIds.CommandLineFocus or CommandIds.CommandHistory or CommandIds.InsertName or CommandIds.InsertPath =>
            FlatpakSandbox.NoHostPrograms(HostProgramUse.CommandLine),
        CommandIds.ApplyCommand => FlatpakSandbox.NoHostPrograms(HostProgramUse.MarkedItemCommands),
        CommandIds.UserMenu => FlatpakSandbox.NoHostPrograms(HostProgramUse.OwnTools),
        CommandIds.Edit or CommandIds.EditNew => Fmt.Sentences(
            FlatpakSandbox.NoHostPrograms(HostProgramUse.Editors), CommandsMsg.FlatpakOpenWithDesktopText),
        CommandIds.PermissionsOwnership => CommandsMsg.FlatpakNoPermissionsText,
        _ => null,
    };

    public CommandAvailability GetAvailability(string id)
    {
        if (!MainMenuModel.IsPlatformApplicable(id))
            return CommandAvailability.No(id == CommandIds.CopyUncPaths
                ? CommandsMsg.UncPathsOnWindowsText : CommandsMsg.WindowsOnlyText);
        if (NotInFlatpak(id) is { } sandboxed) return CommandAvailability.No(sandboxed);
        if (id == CommandIds.OpenAdministratorWindow)
            return Services.Shell.IsElevated ? CommandAvailability.No(CommandsMsg.AlreadyAdministratorText) : CommandAvailability.Yes;
        if (id == CommandIds.DiskSpace && Environment.IsPrivilegedProcess)
            return CommandAvailability.No(CommandsMsg.AnalyzeUnelevatedText);
        var context = Services.Commands.Get(id)?.Context;
        if (context is CommandContext.Find or CommandContext.FindCriteria or CommandContext.FindResults)
            return CommandAvailability.No(CommandsMsg.OpenFindFirstText);
        if (context is CommandContext.DiskSpace or CommandContext.DiskSpaceReview)
            return CommandAvailability.No(CommandsMsg.OpenDiskUsageFirstText);
        var tab = ActiveTab;
        var loc = tab?.Location;
        if (tab is { Location.Scheme: Schemes.AnalysisFolder })
        {
            if (id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal))
                return CommandAvailability.No(AnalysisPanelFolderProvider.BookmarkRefusal);
            if (AnalysisResultsAvailability(id, tab.Listing) is { } analysisAvailability)
                return analysisAvailability;
        }
        var caps = loc is null ? LocationCapabilities.None : Services.Providers.For(loc).GetCapabilities(loc);
        bool hasItem = tab is not null && tab.Listing.TryGetFocused(out var f) && f.Kind != EntryKind.Parent || tab?.Listing.HasMarks == true;
        bool registryItem = TryGetFocusedRegistryItem(out var focusedRegistry);
        if (LayoutAvailability(id) is { } layout) return layout;
        if (Core.Search.ResultSetProvider.IsWorkingSetList(loc))
        {
            // The list of working sets: file commands act on the sets themselves.
            switch (id)
            {
                case CommandIds.MakeDirectory:
                    return CommandAvailability.Yes;
                case CommandIds.Rename or CommandIds.Delete or CommandIds.DeletePermanent:
                    return hasItem ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NoWorkingSetFocusedText());
            }
        }
        switch (id)
        {
            case CommandIds.Unpack:
            {
                var selection = tab?.Listing.GetSelection();
                try
                {
                    return selection?.Any(IsUnpackArchive) == true
                        ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.FocusArchivesText);
                }
                finally { (selection as SelectionSnapshot)?.Release(); }
            }
            case CommandIds.OpenWith:
                return OpenWithAvailability(OpenWithTarget(tab));
            case CommandIds.PermissionsOwnership:
                if (Scope?.StorageAvailability?.Invoke() is { Enabled: false })
                    return CommandAvailability.No(CommandsMsg.WaitForResultsPermissionsText);
                return tab is not null && hasItem ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.FocusForPermissionsText);
            case CommandIds.StorageAttributes:
                if (Scope?.StorageAvailability?.Invoke() is { Enabled: false } storageGate) return storageGate;
                if (Services.Jobs.CompressionUnavailable is { } storageUnavailable) return CommandAvailability.No(storageUnavailable.Text);
                if (tab is null || loc is null || !hasItem) return CommandAvailability.No(CommandsMsg.FocusForCompressionText);
                return loc.IsFileSystem || loc.Scheme == Schemes.ResultSet
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.CompressionLocalOnlyText);
            case CommandIds.EfsProtection:
            case CommandIds.EfsFileBackup:
                if (Scope?.StorageAvailability?.Invoke() is { Enabled: false })
                    return CommandAvailability.No(CommandsMsg.WaitForResultsEfsText);
                if (EfsProblem(id) is { } efsProblem) return CommandAvailability.No(efsProblem.Text);
                if (WindowsTokenAuthority.IsHighIntegrity) return CommandAvailability.No(CommandsMsg.EfsUsualUserText);
                if (id == CommandIds.EfsFileBackup && _reviewingEfsFileBackup) return CommandAvailability.No(CommandsMsg.EfsBackupOpenText);
                if (tab is null || loc is null || !hasItem) return CommandAvailability.No(CommandsMsg.FocusForEfsText);
                return loc.IsFileSystem || loc.Scheme == Schemes.ResultSet
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.EfsLocalOnlyText);
            case CommandIds.FileRecord:
            case CommandIds.HiddenData:
                if (id == CommandIds.FileRecord && !Services.Platform.FileRecords.IsSupported)
                    return CommandAvailability.No(CommandsMsg.FileRecordUnsupportedText);
                if (id == CommandIds.HiddenData && (!Services.Providers.TryGet(Schemes.HiddenData, out var supplementaryProvider) ||
                    supplementaryProvider is not Core.HiddenData.HiddenDataProvider { Data.IsSupported: true }))
                    return CommandAvailability.No(CommandsMsg.HiddenDataUnsupportedText);
                return tab is not null && tab.Listing.TryGetFocused(out var detailsItem) && detailsItem.Kind != EntryKind.Parent &&
                    tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath is not null
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.FocusFileSystemItemText);
            case CommandIds.RemoveFromSet:
                return (caps & LocationCapabilities.ReferenceContainer) != 0 && hasItem
                    ? CommandAvailability.Yes
                    : CommandAvailability.No(CommandsMsg.RemoveFromSetScopeText);
            case CommandIds.AddToWorkingSet:
                if (loc?.Scheme == Schemes.AnalysisFolder) return CommandAvailability.No(AnalysisPanelFolderProvider.WorkingSetRefusal);
                return hasItem || Core.Search.ResultSetProvider.IsWorkingSetList(loc) ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NothingFocusedOrMarkedText);
            case CommandIds.RegistryExport:
                return registryItem || loc?.Scheme == Schemes.Registry && loc.Path.Length > 0
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.ChooseRegistryItemToExportText);
            case CommandIds.RegistryImport:
                return loc?.Scheme == Schemes.Registry && loc.Path.Length > 0 &&
                    (caps & LocationCapabilities.CreateDirectory) != 0
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.OpenConcreteKeyToImportText);
            case CommandIds.RegistrySaveData:
                return registryItem && focusedRegistry.Kind == EntryKind.RegistryValue ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.FocusRegistryValueToSaveText);
            case CommandIds.RegistryLoadData:
                if (loc?.Scheme != Schemes.Registry || loc.Path.Length == 0) return CommandAvailability.No(CommandsMsg.OpenRegistryKeyToLoadText);
                return Platform.Windows.RegistryAliases.IsAliasPath(loc.Path) ? CommandAvailability.No(Platform.Windows.RegistryAliases.ReadOnlyReason) : CommandAvailability.Yes;
            case CommandIds.RegistryView:
                return loc?.Scheme == Schemes.Registry ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.OpenRegistryFirstText);
            case CommandIds.RegistryWritable:
                return loc?.Scheme == Schemes.Registry && Platform.Windows.RegistryAliases.IsAliasPath(loc.Path)
                    ? CommandAvailability.Yes
                    : CommandAvailability.No(CommandsMsg.OnlyAliasViewsText);
            case CommandIds.Edit or CommandIds.Delete or CommandIds.DeletePermanent or CommandIds.Rename
                when registryItem && Platform.Windows.RegistryAliases.IsAliasPath(focusedRegistry.Parent.Path):
                return CommandAvailability.No(Platform.Windows.RegistryAliases.ReadOnlyReason);
            case CommandIds.HexEdit:
            {
                if (tab is null || !tab.Listing.TryGetFocused(out var hexRow) || hexRow.IsContainer || hexRow.Kind == EntryKind.Parent)
                    return CommandAvailability.No(CommandsMsg.FocusFileForHexText);
                var hexPath = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath;
                if (hexPath is null) return CommandAvailability.No(CommandsMsg.HexNeedsDriveText);
                return PathUtil.IsUncPath(hexPath)
                    ? CommandAvailability.No(CommandsMsg.HexLocalDrivesText)
                    : CommandAvailability.Yes;
            }
            case CommandIds.HexRecovery:
                return CommandAvailability.Yes;
            case CommandIds.Edit when registryItem && focusedRegistry.Kind != EntryKind.RegistryValue:
                return CommandAvailability.No(CommandsMsg.RegistryKeysNotEditableText);
            case CommandIds.Move when registryItem:
                return CommandAvailability.No(CommandsMsg.RegistryNoMoveText);
            case CommandIds.Duplicate when registryItem:
                return CommandAvailability.No(CommandsMsg.RegistryNoDuplicateText);
            case CommandIds.MakeDirectory:
                if ((caps & LocationCapabilities.ReferenceContainer) != 0)
                    return CommandAvailability.No(Core.Search.ResultSetProvider.IsWorkingSet(loc)
                        ? CommandsMsg.WorkingSetNoFoldersText() : CommandsMsg.ResultSetNoFoldersText);
                return (caps & LocationCapabilities.CreateDirectory) != 0 ? CommandAvailability.Yes : CommandAvailability.No(Explain(LocationCapabilities.CreateDirectory));
            case CommandIds.CreateFileList:
                return loc is not null && loc.Scheme is Schemes.FileSystem or Schemes.Zip or Schemes.Archive or Schemes.Ftp or Schemes.Sftp or Schemes.Mtp &&
                       (caps & LocationCapabilities.Enumerate) != 0
                    ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.OpenPlaceForListText);
            case CommandIds.EditNew:
                return (caps & LocationCapabilities.CreateFile) != 0 ? CommandAvailability.Yes : CommandAvailability.No(Explain(LocationCapabilities.CreateFile));
            case CommandIds.OpenInNewTab:
                // Only what opens as a place (a folder, a drive, an archive): a file's own tab would be empty.
                return tab?.Location is { } openLoc && tab.Listing.TryGetFocused(out var openItem) &&
                       Services.Providers.For(openLoc).GetChildLocation(openLoc, openItem) is not null
                    ? CommandAvailability.Yes
                    : CommandAvailability.No(CommandsMsg.NotAFolderText);
            case CommandIds.Delete or CommandIds.DeletePermanent when loc?.Scheme == Schemes.HiddenData &&
                tab?.Listing.SupplementaryInventory is not { CanDelete: true, Identity: not null }:
                return CommandAvailability.No(tab?.Listing.SupplementaryInventory?.Notice ?? CommandsMsg.HiddenDataNotCurrentText);
            // Values this list cannot read are not offered to the viewer or to F5, which would fail without a word (I651).
            case CommandIds.View or CommandIds.ViewAlternate or CommandIds.Copy when loc?.Scheme == Schemes.HiddenData &&
                tab?.Listing.SupplementaryInventory is { CanAct: false, Items.Length: > 0 } unreadable:
                return CommandAvailability.No(unreadable.ActionRefusalText);
            // What the location itself cannot do is dimmed with its reason (the key bar, the palette), not offered and refused.
            case CommandIds.Delete or CommandIds.DeletePermanent when loc is not null && loc.Scheme != Schemes.ResultSet && (caps & LocationCapabilities.Delete) == 0:
                return CommandAvailability.No(Explain(LocationCapabilities.Delete));
            case CommandIds.Move when loc is not null && (caps & LocationCapabilities.MoveSource) == 0:
                return CommandAvailability.No(Fmt.Sentences(Explain(LocationCapabilities.MoveSource), CommandsMsg.CopyInsteadText()));
            // Cutting is moving later: where nothing can be moved from, it is not offered either.
            case CommandIds.CutToClipboard when loc is not null && (caps & LocationCapabilities.MoveSource) == 0:
                return CommandAvailability.No(Fmt.Sentences(Explain(LocationCapabilities.MoveSource), CommandsMsg.CopyToClipboardInsteadText()));
            case CommandIds.Edit when loc?.Scheme == Schemes.Recovery:
                return CommandAvailability.No(Fmt.Sentences(Explain(LocationCapabilities.ExternalEdit), CommandsMsg.ViewInsteadText()));
            case CommandIds.Edit when loc?.Scheme == Schemes.Archive && (caps & LocationCapabilities.ExternalEdit) == 0:
                return CommandAvailability.No(Explain(LocationCapabilities.ExternalEdit));
            case CommandIds.Rename when loc is not null && (caps & LocationCapabilities.Rename) == 0:
                return CommandAvailability.No(Explain(LocationCapabilities.Rename));
            case CommandIds.Copy or CommandIds.Move or CommandIds.Delete or CommandIds.DeletePermanent or CommandIds.View or CommandIds.Edit
                or CommandIds.Rename or CommandIds.Duplicate or CommandIds.CopyNames or CommandIds.CopyPaths:
                return hasItem ? CommandAvailability.Yes : CommandAvailability.No(NothingChosenReason(tab));
            case CommandIds.Back:
                return tab?.CanGoBack == true ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NoEarlierLocationText);
            case CommandIds.Forward:
                return tab?.CanGoForward == true ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NoLaterLocationText);
            case CommandIds.ReopenTab:
                return Workspace.RecentlyClosed.Count > 0 ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NoClosedTabsText);
            case CommandIds.RestorePreviousWorkspace:
                return CanRestorePreviousWorkspace ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.NoPreviousWorkspaceText);
            case CommandIds.ClosePanel:
                return Workspace.Panels.Count > 1 ? CommandAvailability.Yes : CommandAvailability.No(CommandsMsg.LastPanelStaysText);
            case CommandIds.CloseTab:
                return Workspace.ActivePanel is { ActiveTab: { } closing } activePanel && activePanel.CanCloseTab(closing)
                    ? CommandAvailability.Yes : CommandAvailability.No(PanelViewModel.KeepsOneTab);
        }
        return CommandAvailability.Yes;

        LocalizedText Explain(LocationCapabilities c) => loc is null ? CommandsMsg.NoLocationText : Services.Providers.For(loc).ExplainUnavailable(loc, c);
    }

    /// <summary>Executes a command; failures become visible notifications, never silent no-ops.</summary>
    public async void Execute(string id)
    {
        try
        {
            await ExecuteAsync(id);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Command {id} failed", ex);
            Notify(CommandFailed(id, ex), true);
        }
    }

    private LocalizedText CommandFailed(string id, Exception ex) => CommandsMsg.FailedText(TitleOf(id), ErrorText.ForPeople(ex));

    private LocalizedText TitleOf(string commandId) => Services.Commands.Get(commandId)?.ShownTitle ?? LocalizedText.Of(MessageArg.Code(commandId));

    public async Task ExecuteAsync(string id)
    {
        // Native accessibility actions can invoke an obscured toolbar or key-bar button
        // without going through the modal backdrop's pointer and keyboard routing.
        // Keep the active review as the sole owner of main-window commands.
        if (Scope is null && _dialogs is { IsOpen: true }) return;
        QuietConnect = false;
        var availability = GetAvailability(id);
        if (!availability.Enabled)
        {
            Notify(availability.Reason ?? CommandsMsg.NotAvailableHereText);
            return;
        }
        var tab = ActiveTab;
        var panel = Workspace.ActivePanel;
        var listing = tab?.Listing;
        if (tab is { Location.Scheme: Schemes.AnalysisFolder } &&
            (!await VerifyAnalysisPanelCommandAsync(tab, id) || Scope is null && _dialogs is { IsOpen: true })) return;

        if (id.StartsWith(CommandIds.BookmarkGoPrefix, StringComparison.Ordinal))
        {
            GoToBookmark(int.Parse(id[CommandIds.BookmarkGoPrefix.Length..], CultureInfo.InvariantCulture), target: false);
            return;
        }
        if (id.StartsWith(CommandIds.BookmarkTargetPrefix, StringComparison.Ordinal))
        {
            GoToBookmark(int.Parse(id[CommandIds.BookmarkTargetPrefix.Length..], CultureInfo.InvariantCulture), target: true);
            return;
        }
        if (id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal))
        {
            SetBookmark(int.Parse(id[CommandIds.BookmarkSetPrefix.Length..]));
            return;
        }
        if (id.StartsWith(CommandIds.ColumnProfilePrefix, StringComparison.Ordinal))
        {
            int profile = int.Parse(id[CommandIds.ColumnProfilePrefix.Length..], CultureInfo.InvariantCulture);
            if (tab is null) return;
            if (profile >= Services.Columns.Count)
            {
                Notify(CommandsMsg.NoColumnProfileText(profile, Controls.ColumnProfileSet.MaxProfiles));
                return;
            }
            tab.ColumnProfile = profile;
            var profileKey = LocalizedText.Of(MessageArg.Command(CommandIds.ColumnProfilePrefix + profile));
            Notify(tab.UsesColumnProfiles
                ? CommandsMsg.ColumnsShownText(Services.Columns.NameOf(profile), profileKey)
                : CommandsMsg.OwnColumnsText(Services.Columns.NameOf(profile), profileKey));
            return;
        }

        switch (id)
        {
            // ---- Navigation ----------------------------------------------------------------------------
            case CommandIds.Open:
                OpenFocused(withSystem: false);
                break;
            case CommandIds.OpenWithSystem:
                OpenFocused(withSystem: true);
                break;
            case CommandIds.OpenWith:
                await OpenWithAsync(OpenWithTarget(tab));
                break;
            case CommandIds.Parent:
                tab?.GoUp();
                break;
            case CommandIds.Enter:
                if (tab is not null && !tab.TryEnterFocused(out var entered) && !await TryOpenAsArchiveAsync(tab, entered)) Notify(CommandsMsg.CannotBeEnteredText);
                break;
            case CommandIds.Root:
                tab?.GoRoot();
                break;
            case CommandIds.Back:
                tab?.GoBack();
                break;
            case CommandIds.Forward:
                tab?.GoForward();
                break;
            case CommandIds.Refresh:
                Services.PrincipalNames.Invalidate();
                Services.Metadata.Invalidate(); // Reread means every column, permissions and versions too
                // And a fresh scan. Off the UI thread: the provider's lock waits while a scan in another tab runs.
                if (tab?.Location is { Scheme: Schemes.Recovery } scanned) await Task.Run(() => Services.Recovery.Forget(scanned));
                tab?.Refresh();
                break;
            case CommandIds.GoTo:
                View.FocusPathBox();
                break;
            case CommandIds.AncestorMenu:
                if (_view is not IBreadcrumbActions breadcrumbs || !breadcrumbs.OpenAncestorMenu())
                    Notify(CommandsMsg.NoAncestorsText());
                break;
            case CommandIds.Home:
                tab?.Navigate(WorkspaceViewModel.DefaultLocation());
                break;
            case CommandIds.ToggleHidden:
                Services.Settings.ShowHidden = ShowHiddenItems = !Services.Settings.ShowHidden;
                foreach (var p in Workspace.Panels)
                    foreach (var t in p.Tabs) t.Listing.ShowHidden = Services.Settings.ShowHidden;
                Notify(Services.Settings.ShowHidden ? CommandsMsg.HiddenShownText : CommandsMsg.HiddenHiddenText);
                break;
            case CommandIds.LocationMenuSource:
                await ShowLocationMenuAsync(panel);
                break;
            case CommandIds.LocationMenuTarget:
                // Where F5 and F6 go, pointed elsewhere without leaving the source (D-53). One panel is its own target.
                if (Workspace.Panels.Count < 2) await ShowLocationMenuAsync(panel);
                else if (RequireTarget() is { } target) await ShowLocationMenuAsync(target, activate: false);
                break;
            case CommandIds.FolderHistory:
                await ShowFolderHistoryAsync();
                break;
            case CommandIds.FileHistory:
                await ShowFileHistoryAsync();
                break;
            case CommandIds.Bookmarks:
                await ShowBookmarksAsync();
                break;
            case CommandIds.FindFolder:
                await ShowFolderHistoryAsync(findFolder: true);
                break;

            // ---- Panels and tabs -----------------------------------------------------------------------
            case CommandIds.SwitchPanel:
                Workspace.SwitchToTarget();
                View.FocusActivePanel();
                break;
            case CommandIds.SwitchPanelBack:
                Workspace.SwitchBack();
                View.FocusActivePanel();
                break;
            case CommandIds.SwapPanels:
                SwapWithTarget();
                break;
            case CommandIds.OpenInTarget:
                OpenInTarget(newTab: false);
                break;
            case CommandIds.OpenInNewTargetTab:
                OpenInTarget(newTab: true);
                break;
            case CommandIds.TargetToSource:
                if (RequireTarget() is { } tgt && tab?.Location is { } here) tgt.ActiveTab?.Navigate(here);
                break;
            case CommandIds.NewTab:
                if (panel is not null && tab?.Location is { } l) panel.OpenTab(l);
                break;
            case CommandIds.RenameTab:
                if (tab is not null) await RenameTabAsync(tab);
                break;
            case CommandIds.DuplicateTab:
                if (panel is not null && tab?.Location is { } dl)
                {
                    var dup = panel.OpenTab(dl);
                    var state = tab.ToState();
                    state.Locked = false;
                    dup.ApplyState(state);
                }
                break;
            case CommandIds.CopyTabToTarget:
                if (RequireTarget() is { } tp && tab?.Location is { } cl) tp.OpenTab(cl).CustomName = tab.CustomName;
                break;
            case CommandIds.CloseTab:
                if (tab is not null) panel?.CloseTab(tab);
                break;
            case CommandIds.NextTab:
                panel?.CycleTab(1);
                AnnounceTab(panel);
                break;
            case CommandIds.MoveTabLeft:
            case CommandIds.MoveTabRight:
                if (panel?.ActiveTab is { } moving) panel.MoveTab(moving, panel.Tabs.IndexOf(moving) + (id == CommandIds.MoveTabLeft ? -1 : 1));
                break;
            case CommandIds.PreviousTab:
                panel?.CycleTab(-1);
                AnnounceTab(panel);
                break;
            case CommandIds.ReopenTab:
                Workspace.ReopenClosed();
                break;
            case CommandIds.TabList:
                await ShowTabListAsync();
                break;
            case CommandIds.LockTab:
                if (tab is not null)
                {
                    tab.IsLocked = !tab.IsLocked;
                    tab.LockedRoot = tab.IsLocked ? tab.Location : null;
                    Notify(tab.IsLocked ? CommandsMsg.TabLockedText : CommandsMsg.TabUnlockedText);
                }
                break;
            case CommandIds.OpenInNewTab:
                if (panel is not null && tab?.Location is { } ntl && tab.Listing.TryGetFocused(out var nf))
                {
                    var child = Services.Providers.For(ntl).GetChildLocation(ntl, nf);
                    if (child is not null) panel.OpenTab(child, activate: false);
                }
                break;
            case CommandIds.AddPanel:
                // Every panel keeps a usable size: names, sizes, and dates must stay readable (plan §4.2).
                if (panel is not null && !RoomForPanel(panel, Core.State.DockSide.Right)) break;
                Workspace.Activate(Workspace.AddPanel());
                View.FocusActivePanel();
                break;
            case CommandIds.ClosePanel:
                if (panel is not null && await Dialogs.ConfirmAsync(CommandsMsg.ClosePanelTitle, CommandsMsg.ClosePanelQuestion(panel.Number, panel.Tabs.Count), CommandsMsg.ClosePanel))
                    Workspace.RemovePanel(panel);
                break;
            case CommandIds.MaximizePanel:
                Workspace.ToggleMaximize();
                break;
            case CommandIds.FocusPanelPicker:
                await PickPanelAsync(focus: true);
                break;
            case CommandIds.ChooseTarget:
                await PickPanelAsync(focus: false);
                break;

            // ---- Marking -------------------------------------------------------------------------------
            case CommandIds.MarkToggleDown:
                if (listing is not null)
                {
                    int fi = listing.FocusedIndex;
                    if (fi >= 0) listing.ToggleMark(fi);
                    listing.SetFocus(fi + 1);
                }
                break;
            case CommandIds.MarkToggle:
                ToggleMarkAndSize();
                break;
            case CommandIds.CountFolderSizes:
                if (tab is not null) CountFolderSizes(tab);
                break;
            case CommandIds.MarkSelectMask:
                await MarkByMaskAsync(true);
                break;
            case CommandIds.MarkUnselectMask:
                await MarkByMaskAsync(false);
                break;
            case CommandIds.MarkInvert:
                listing?.InvertMarks(includeDirectories: false);
                break;
            case CommandIds.MarkInvertAll:
                listing?.InvertMarks(includeDirectories: true);
                break;
            case CommandIds.MarkAll:
                if (listing is null) break;
                listing.MarkAll(true);
                if (listing.State == ListingState.Loading)
                    Notify(CommandsMsg.SelectedSoFarText(listing.MarkedCount));
                break;
            case CommandIds.MarkAllComplete:
                if (tab is not null) SelectAllWhenComplete(tab);
                break;
            case CommandIds.MarkNone:
                listing?.UnmarkEverything();
                CancelAllSizing();
                break;
            case CommandIds.MarkSameExt:
                listing?.MarkSameExtension(true);
                break;
            case CommandIds.UnmarkSameExt:
                listing?.MarkSameExtension(false);
                break;
            case CommandIds.MarkSameName:
                listing?.MarkSameName(true);
                break;
            case CommandIds.UnmarkSameName:
                listing?.MarkSameName(false);
                break;
            case CommandIds.MarkRestore:
                if (listing is not null)
                {
                    if (!listing.HasLastOperation) Notify(CommandsMsg.NoEarlierSelectionText);
                    else if (!listing.RestoreSelection()) Notify(CommandsMsg.SelectionGoneText);
                }
                break;
            case CommandIds.UnmarkHidden:
                listing?.UnmarkHidden();
                break;
            case CommandIds.ReviewMarks:
                if (tab is not null) await Views.MarkedItemsReview.ShowAsync(tab, Dialogs);
                break;

            // ---- View --------------------------------------------------------------------------------
            case CommandIds.PictureView:
                if (tab is not null)
                {
                    tab.PictureView = !tab.PictureView;
                    // A place without thumbnails (a file's streams and attributes) says why its tiles stay plain (I649).
                    LocalizedText? plain = tab.PictureView && tab.Listing.Location is { } place ? tab.Listing.Provider?.ExplainNoThumbnails(place) : null;
                    Notify(!tab.PictureView ? CommandsMsg.PicturesOffText
                        : Fmt.Sentences(CommandsMsg.PicturesOnText, plain));
                }
                break;
            case CommandIds.SortName:
                tab?.SortBy(SortField.Name);
                break;
            case CommandIds.SortExtension:
                tab?.SortBy(SortField.Extension);
                break;
            case CommandIds.SortTime:
                tab?.SortBy(SortField.Modified);
                break;
            case CommandIds.SortSize:
                tab?.SortBy(SortField.Size);
                break;
            case CommandIds.SortNone:
                tab?.SortBy(SortField.None);
                break;
            case CommandIds.QuickFilter:
                await QuickFilterAsync();
                break;
            case CommandIds.FocusPanelFilter:
                View.FocusPanelFilter();
                break;

            // ---- Clipboard (text) ----------------------------------------------------------------------
            case CommandIds.CopyNames:
                await CopyTextAsync(sel => string.Join(Environment.NewLine, sel.Select(s => s.Name)));
                break;
            case CommandIds.CopyPaths:
                await CopyTextAsync(sel => string.Join(Environment.NewLine, sel.Select(DisplayPathOf)));
                break;
            case CommandIds.CreateFileList:
                await CreateFileListAsync();
                break;

            // ---- Application ---------------------------------------------------------------------------
            case CommandIds.Palette:
                // The search box in the menu bar; the same search in a dialog where there is no box.
                if (!View.FocusCommandSearch()) await ShowPaletteAsync();
                break;
            case CommandIds.RecentNotifications:
                await ShowRecentNotificationsAsync();
                break;
            case CommandIds.Help:
                await ShowKeyboardReferenceAsync();
                break;
            case CommandIds.ChangeShortcut:
                await ShowKeyboardReferenceForSearchAsync(remapOnly: true);
                break;
            case CommandIds.Menu:
                View.OpenMenuBar();
                break;
            case CommandIds.ContextMenu:
                View.ShowContextMenu();
                break;
            case CommandIds.ThemePick:
                await ChooseThemeAsync();
                break;
            case CommandIds.ToggleToolbar:
                Services.Settings.ShowToolbar = ShowToolbar = !ShowToolbar;
                Services.SaveSettings();
                break;
            case CommandIds.ToggleDriveButtons:
                Services.Settings.ShowDriveButtons = ShowDriveButtons = !ShowDriveButtons;
                Services.SaveSettings();
                break;
            case CommandIds.ThemeCycle:
            case CommandIds.ThemePrevious:
                Services.Settings.Theme = ThemeManager.CycleThemeName(Services.Settings.Theme, id == CommandIds.ThemePrevious ? -1 : 1);
                ThemeManager.Apply(Services.Settings.Theme);
                Services.Icons.ClearCache();
                Services.SaveSettings();
                Notify(CommandsMsg.ThemeShownText(ThemeManager.DisplayName(Services.Settings.Theme)));
                break;
            case CommandIds.CommandLineFocus:
                ShowCommandLine = true;
                View.FocusCommandLine();
                break;
            case CommandIds.CommandHistory:
                await ShowCommandHistoryAsync();
                break;
            case CommandIds.InsertName:
            case CommandIds.InsertPath:
                InsertIntoCommandLine(full: id == CommandIds.InsertPath);
                break;
            case CommandIds.Reveal:
                if (FocusedFileSystemPath() is { } rp) Services.Shell.Reveal(rp);
                break;
            case CommandIds.Properties:
            {
                var (count, single) = PropertiesSelection();
                ShowPropertiesForSelection(count, single);
                break;
            }
            case CommandIds.PermissionsOwnership:
                if (tab is { Location: not null }) await InspectPermissionsAsync(CapturePermissionsSelection(tab));
                break;
            case CommandIds.HiddenData:
                OpenHiddenData();
                break;
            case CommandIds.FileRecord:
                ShowFileRecord();
                break;
            case CommandIds.OpenTerminal:
                if (tab?.Location is { IsFileSystem: true } tl) Services.Shell.OpenTerminal(tl.Path, Services.Settings.Terminal.Shell);
                else if (tab?.Location is { Scheme: Schemes.Sftp } remote) OpenSshTerminal(remote);
                else Notify(CommandsMsg.TerminalNeedsFolderText);
                break;
            case CommandIds.CheckUpdates:
                await CheckForUpdatesAsync();
                break;
            case CommandIds.ClearHistory:
                await ClearHistoryAsync();
                break;
            case CommandIds.ViewerWindows:
                await ShowViewerWindowsAsync();
                break;
            case CommandIds.About:
                await Views.AboutDialog.ShowAsync(this);
                break;
            case CommandIds.Exit:
                View.TopLevel?.GetType().GetMethod("Close", Type.EmptyTypes)?.Invoke(View.TopLevel, null);
                break;
            default:
                if (!await ExecuteToolCommandAsync(id) && !await ExecuteOperationCommandAsync(id) && !await ExecuteWorkspaceCommandAsync(id))
                    Notify(CommandsMsg.NotInThisBuildText(TitleOf(id)));
                break;
        }
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    private PanelViewModel? RequireTarget()
    {
        var target = Workspace.ActiveTarget;
        if (target is null) Notify(CommandsMsg.NoTargetPanelText(), true);
        return target;
    }

    private string? FocusedFileSystemPath()
    {
        var tab = ActiveTab;
        if (tab?.Location is null || !tab.Listing.TryGetFocused(out var f)) return null;
        if (f.Kind == EntryKind.Parent) return tab.Location.IsFileSystem ? tab.Location.Path : null;
        return tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).FileSystemPath;
    }

    internal string? PropertiesPathForFocus()
    {
        var tab = ActiveTab;
        if (tab?.Location is null || !tab.Listing.TryGetFocused(out _)) return null;
        return PropertiesPathAt(tab, tab.Listing.FocusedStoreIndex);
    }

    /// <summary>
    /// The path one row's properties are shown for: a drive's root on This PC (Windows), the folder itself at "..", and
    /// otherwise the item's own path on disk; null for an item that has none (in an archive, on a server, virtual).
    /// </summary>
    private static string? PropertiesPathAt(TabViewModel tab, int storeIndex)
    {
        var listing = tab.Listing;
        if (tab.Location is not { } location || listing.IsDisposed || (uint)storeIndex >= (uint)listing.Store.Count) return null;
        var row = listing.Store[storeIndex];
        // This PC is a virtual listing, so its ItemRef has no FileSystemPath. Its drive tag carries the
        // actual root to hand to the Windows property sheet, including mounted and network volumes.
        if (OperatingSystem.IsWindows() && location.Scheme == Schemes.Computer &&
            row.Kind == EntryKind.Drive && row.Tag is DriveTag drive)
            return drive.RootPath;
        if (row.Kind == EntryKind.Parent) return location.IsFileSystem ? location.Path : null;
        return listing.GetItemRef(storeIndex).FileSystemPath;
    }

    /// <summary>
    /// What the Properties command acts on, as Windows' context menu chooses it (I635): the marked items when there are any,
    /// wherever the cursor is (".." is never marked), and otherwise the item under the cursor. Count is how many items that
    /// is; Path is the one item's path, null when it has none or when several are marked.
    /// </summary>
    private (int Count, string? Path) PropertiesSelection()
    {
        var tab = ActiveTab;
        if (tab?.Location is null || tab.Listing.IsDisposed) return (0, null);
        int marked = tab.Listing.MarkedCount;
        if (marked > 1) return (marked, null);
        if (marked == 1)
        {
            Span<int> index = stackalloc int[1];
            return (1, tab.Listing.CopyMarkedStoreIndices(-1, index) == 1 ? PropertiesPathAt(tab, index[0]) : null);
        }
        return PropertiesPathForFocus() is { } focused ? (1, focused) : (0, null);
    }

    /// <summary>
    /// Shows the properties of the items a route chose, by one rule for the Properties command (Alt+Enter) and Windows'
    /// context menu (I635): several items open nothing and say that Properties shows one; a single item shows its own.
    /// </summary>
    /// <param name="count">How many items were chosen: the marked ones when there are any, else the item under the cursor.</param>
    /// <param name="single">The one chosen item's path; null when it has none, or when several were chosen.</param>
    internal void ShowPropertiesForSelection(int count, string? single)
    {
        if (count > 1) Notify(CommandsMsg.SelectOneForPropertiesText); // One item's properties are shown at a time (I601, I635).
        else if (count == 1 && single is not null) ShowPropertiesForPath(single);
        else Notify(CommandsMsg.SelectForPropertiesText);
    }

    internal void ShowPropertiesForPath(string path)
    {
        if (Services.Shell.ShowProperties(path, NativeOwner())) return;
        // Only Windows supplies a native property sheet. On Mac/Linux, use the exact
        // selected or context-menu path for FileCat's mode/owner/metadata report.
        if (!OperatingSystem.IsWindows() && ShowFileRecordForPath(path)) return;
        Notify(CommandsMsg.PropertiesNotOpenedText, true);
    }

    private string DisplayPathOf(ItemRef item) =>
        item.FileSystemPath ?? (item.Parent.Scheme == Schemes.AnalysisFolder ? item.Name :
            Services.Providers.Display(item.Parent).TrimEnd('\\', '/') + "\\" + item.Name);


    /// <summary>Help → Check for updates: an explicit request, so it runs even with the automatic check off.</summary>
    private async Task CheckForUpdatesAsync()
    {
        Notify(CommandsMsg.CheckingForUpdateText);
        var r = await UpdateCheck.CheckAsync();
        ClearNotification();
        if (r.Newer && r.Url is { } url)
        {
            await ShowAvailableUpdateAsync(r, url);
            return;
        }
        await Dialogs.AlertAsync(CommandsMsg.UpdatesTitle, r.Error ?? CommandsMsg.LatestRelease(r.Current));
    }

    /// <summary>The Flatpak's app ID (eng/flatpak).</summary>
    [Technical]
    internal const string FlatpakAppId = "eu.filecat.FileCat";

    private bool _updatePromptShowing;
    private string? _sessionUpdateVersionPresented;

    internal async Task ShowAvailableUpdateAsync(UpdateCheck.Result result, string url)
    {
        if (_updatePromptShowing) return;
        _updatePromptShowing = true;
        _sessionUpdateVersionPresented = result.Latest;
        try
        {
            var answer = await Dialogs.ShowCustomAsync(CommandsMsg.UpdateTitle,
                new Avalonia.Controls.TextBlock
                {
                    Text = DialogText.Paragraphs(CommandsMsg.UpdateAvailableText(result.Latest ?? "", result.Current), Fmt.Sentences(CommandsMsg.UpdateByYourselfText,
                        FlatpakSandbox.IsActive ? CommandsMsg.UpdateFlatpakText("flatpak update " + FlatpakAppId) : null)),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 560,
                },
                [new DialogButton(CommandsMsg.UpdateLater, "later", IsDefault: true, IsCancel: true),
                 new DialogButton(CommandsMsg.UpdateSkip, "skip")
                 {
                     HelpText = CommandsMsg.UpdateSkipHelp(result.Latest ?? ""),
                 },
                 new DialogButton(CommandsMsg.UpdateOpenPage, "open")]);
            if (answer is "skip" && result.Latest is { } latest)
            {
                Services.Settings.SkippedUpdateVersion = latest;
                Services.SaveSettings();
            }
            else if (answer is "open") Services.Shell.Open(url);
        }
        finally { _updatePromptShowing = false; }
    }

    /// <summary>The daily check at startup, only when enabled in Settings → Privacy.</summary>
    public async Task CheckForUpdatesOnStartupAsync(CancellationToken ct = default)
    {
        UpdateCheck.Result? r;
        try { r = await UpdateCheck.RunScheduledAsync(Services.Settings, Services.SaveSettings, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        if (!UpdateCheck.ShouldOfferOnStartup(Services.Settings, r) || r?.Url is not { } url) return;
        try
        {
            // A startup result must not replace a dialog the user is already working in.
            while (Dialogs.IsOpen && !ct.IsCancellationRequested) await Task.Delay(250, ct);
            if (!ct.IsCancellationRequested && UpdateCheck.ShouldOfferOnStartup(Services.Settings, r) &&
                !string.Equals(_sessionUpdateVersionPresented, r.Latest, StringComparison.OrdinalIgnoreCase))
                await ShowAvailableUpdateAsync(r, url);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
    private void OpenFocused(bool withSystem)
    {
        var tab = ActiveTab;
        if (tab is null) return;
        // A share or server that needs credentials tells the user "Press Enter to sign in" (Windows' prompt, NET-004).
        // Its only row is the parent row, so the sign-in comes before that row's escape below: since I572 Enter went up
        // instead, and Windows' prompt could not be reached (I672). Backspace still goes up.
        if (tab.Listing.State == ListingState.Failed && WindowsSignInTarget(tab) is { } signIn)
        {
            _ = SignInThenRefreshAsync(tab, signIn);
            return;
        }
        // The parent row remains available when enumeration is denied. Let it
        // escape the failed location before treating Open as a retry or sign-in.
        if (tab.Listing.TryGetFocused(out var focused) && focused.Kind == EntryKind.Parent)
        {
            tab.GoUp();
            return;
        }
        if (tab.Listing.State == ListingState.Failed)
        {
            // A share that denied access: Enter opens the Windows sign-in prompt, then retries (NET-004).
            if (OperatingSystem.IsWindows() && DeniedShare(tab.Location, tab.Listing.LoadError) is { } share)
            {
                _ = SignInThenRefreshAsync(tab, share);
                return;
            }
            tab.Refresh();
            return;
        }
        if (!withSystem && tab.TryEnterFocused(out _)) return;
        if (!tab.Listing.TryGetFocused(out var e)) return;
        var item = e.Kind == EntryKind.Parent ? null : tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        var path = item?.FileSystemPath ?? (e.Kind == EntryKind.Parent && tab.Location!.IsFileSystem ? tab.Location.Path : null);
        if (path is null)
        {
            if (item is { Kind: EntryKind.RegistryKey } && e.Tag is FileCat.Platform.Windows.RegistryRowInfo { LinkTarget: not null } linkInfo)
            {
                _ = OpenRegistryLinkAsync(linkInfo.LinkTarget, tab);
                return;
            }
            if (item is { Kind: EntryKind.RegistryKey, Flags: var flags } &&
                item.Parent.Scheme == Schemes.Registry && (flags & EntryFlags.Link) != 0)
            {
                _ = OpenRegistryLinkFromResultAsync(item, tab);
                return;
            }
            if (item is { Kind: EntryKind.RegistryValue }) { ViewFocused(hex: false); return; }
            _ = OpenNonFileSystemItemAsync(tab, item);
            return;
        }
        // A shortcut to a folder opens that folder here, as in the references. Its raw target is read without the
        // Shell (nothing is resolved or searched); links to files open through the system as before.
        if (!withSystem && !e.IsContainer && e.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            && Core.FileSystem.ShellLinkReader.TryRead(path, out var link) && link is { IsDirectory: true })
        {
            tab.Navigate(Location.FileSystem(link.Path));
            return;
        }
        if (!withSystem && !e.IsContainer && TryLaunchAssociation(Core.Tools.Associations.Open, path))
        {
            Services.RecordFile(tab.Location!, e.Name);
            return;
        }
        try
        {
            Services.Shell.Open(path);
            if (!e.IsContainer) Services.RecordFile(tab.Location!, e.Name);
        }
        catch (Exception ex)
        {
            Notify(CommandsMsg.CouldNotOpenText(e.Name, ErrorText.ForPeople(ex)), true);
        }
    }

    /// <summary>
    /// The share or server to sign in to when Windows refused to list it for want of credentials (the failure says
    /// "requires credentials … Press Enter to sign in"); otherwise null. Linux and macOS ask for credentials in FileCat's
    /// own dialog while listing, so there the parent row keeps its escape (I572).
    /// </summary>
    internal static string? WindowsSignInTarget(TabViewModel tab) =>
        OperatingSystem.IsWindows() && tab.Listing.LoadError is NetworkAuthenticationRequiredException refused ? DeniedShare(tab.Location, refused) : null;

    /// <summary>The share or server of a location that denied access; null for any other failure and for a folder of this computer.</summary>
    internal static string? DeniedShare(Location? location, Exception? failure)
    {
        if (location is null || failure is null || ErrorText.Classify(failure) != ErrorClass.Access) return null;
        if (location.Scheme == Schemes.Network) return location.Path;
        return location.IsFileSystem && PathUtil.IsUncPath(location.Path) ? ShareRoot(location.Path) : null;
    }

    private static string ShareRoot(string unc)
    {
        var parts = unc.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : unc;
    }

    private async Task SignInThenRefreshAsync(TabViewModel tab, string remote)
    {
        if (await SignInToServerAsync(remote)) tab.Refresh();
    }

    private void SwapWithTarget()
    {
        var src = Workspace.ActivePanel?.ActiveTab;
        var target = RequireTarget()?.ActiveTab;
        if (src?.Location is not { } a || target?.Location is not { } b) return;
        src.Navigate(b);
        target.Navigate(a);
    }

    private void OpenInTarget(bool newTab)
    {
        var tab = ActiveTab;
        var target = RequireTarget();
        if (tab?.Location is null || target is null || !tab.Listing.TryGetFocused(out var f)) return;
        var original = tab.Location.Scheme == Schemes.AnalysisFolder && f.Tag is ItemRef { Kind: EntryKind.File } file ? file : null;
        var loc = f.Kind == EntryKind.Parent
            ? Services.Providers.For(tab.Location).GetParent(tab.Location)
            : Services.Providers.For(tab.Location).GetChildLocation(tab.Location, f) ?? original?.Parent ?? tab.Location;
        if (loc is null) return;
        if (newTab) target.OpenTab(loc, original?.Name);
        else target.ActiveTab?.Navigate(loc, original?.Name);
    }

    private void ToggleMarkAndSize()
    {
        var tab = ActiveTab;
        var listing = tab?.Listing;
        if (tab is null || listing is null) return;
        int fi = listing.FocusedIndex;
        if (fi < 0 || !listing.TryGetFocused(out var e)) return;
        // The next item has the cursor then: holding Space marks, and sizes, everything below.
        listing.SetFocus(fi + 1);
        if (e.Kind == EntryKind.Parent) return;
        listing.ToggleMark(fi);
        bool marked = listing.IsVisibleMarked(fi);
        var key = tab.GetHashCode() + "|" + e.Name;
        if (!marked)
        {
            CancelSizing(key);
            return;
        }
        if (!e.IsContainer || !Services.Settings.SizeFolderOnSpace || e.Has(EntryFlags.Link)) return;
        int storeIndex = listing.GetStoreIndex(fi);
        if (listing.GetItemRef(storeIndex).FileSystemPath is not { } path) return;
        if (!Services.Settings.SizeFolderOnSlowLocations && (e.Has(EntryFlags.Offline) || IsSlowLocation(path)))
        {
            Notify(CommandsMsg.MarkedWithoutSizingText);
            return;
        }
        SizeFolder(tab, listing, e, storeIndex);
    }

    /// <summary>
    /// Counts the sizes of the marked folders not counted yet, or, with none marked, of the folder under the cursor:
    /// what Count in the status line does. Asked for, it counts on network, removable, and cloud locations too (Space
    /// does only if the settings say so); links are never followed.
    /// </summary>
    public void CountFolderSizes(TabViewModel tab)
    {
        var listing = tab.Listing;
        if (tab.Location is not { IsFileSystem: true })
        {
            Notify(CommandsMsg.FolderSizesOnDrivesText);
            return;
        }
        var folders = listing.MarkedCount > 0 ? listing.MarkedUnsizedFolders() : [];
        if (listing.MarkedCount == 0 && listing.TryGetFocused(out var focused) && focused.Kind == EntryKind.Directory && !focused.Has(EntryFlags.Link))
            folders.Add(listing.FocusedStoreIndex);
        if (folders.Count == 0)
        {
            Notify(listing.MarkedCount > 0 ? CommandsMsg.FolderSizesCountedText : CommandsMsg.MarkFoldersToCountText);
            return;
        }
        foreach (int si in folders) SizeFolder(tab, listing, listing.Store[si], si);
    }

    /// <summary>
    /// Counts a folder's size in the background at low priority (Esc stops it). Its row shows the size as it grows, and
    /// the tab's status line says it is counting.
    /// </summary>
    private void SizeFolder(TabViewModel tab, ListingModel listing, EntryData e, int storeIndex)
    {
        if (listing.GetItemRef(storeIndex).FileSystemPath is not { } path || tab.Location is not { } vol) return;
        var key = tab.GetHashCode() + "|" + e.Name;
        var token = BeginSizing(key);
        tab.SizingFolders++;
        tab.UpdateStatus();
        // The count is the tab's until it ends, or until the tab leaves the folder or closes: then it stops at once, as its
        // size could not land, and the next folder's status line must not say it is counting (V12). From then on nothing
        // it posts touches the listing, which a closed tab has disposed (release issue I88).
        bool open = true, left = false, closed = false;
        void Ended()
        {
            if (!open) return;
            open = false;
            listing.Changed -= Moved;
            tab.Closed -= Closed;
            tab.SizingFolders = Math.Max(0, tab.SizingFolders - 1);
        }
        void Moved(object? sender, ListingChange change)
        {
            if (Equals(listing.Location, vol)) return;
            left = true;
            Ended();
            CancelSizing(key, token);
            tab.UpdateStatus();
        }
        void Closed()
        {
            left = closed = true;
            Ended();
            CancelSizing(key, token);
        }
        listing.Changed += Moved;
        tab.Closed += Closed;
        var name = e.Name;
        // Esc (or unmarking it) ends it in the tab at once too, not when a call held by a slow disk returns.
        OnSizingStopped(key, token, () =>
        {
            Ended();
            if (!closed)
            {
                if (!left && listing.Location == vol && listing.FindStoreIndex(name) is var si && si >= 0 && !listing.IsMarked(si))
                    listing.SetComputedSize(name, -1, false);
                tab.UpdateStatus();
            }
        });
        var device = Services.Providers.For(vol).GetDeviceKey(vol);
        var fs = Services.Platform.FileOperations;
        _ = Services.Io.Run(device, Core.Threading.IoPriority.Background, ct =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            // The folder's time as the counting begins: the size stays through refreshes while the folder keeps it (I32).
            long? modified = null;
            try { modified = Directory.GetLastWriteTimeUtc(path).Ticks; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            // Which folder this is, before and after: one deleted and made again, or replaced, under the same name while
            // it was counted is another folder, and the size counted is not its size (V12).
            string? before = fs.GetFileIdentity(path);
            // Sizes land only while the panel still shows that folder's parent: another folder may hold one of the same name.
            var size = DirectorySizer.Compute(path, p => Services.Ui.Post(() =>
            {
                if (open && !token.IsCancellationRequested && !left && listing.Location == vol)
                    listing.SetComputedSize(name, p.Bytes, false);
            }), linked.Token);
            return (Size: size, Modified: modified, Replaced: before is not null && fs.GetFileIdentity(path) != before);
        }, token).ContinueWith(t =>
        {
            Services.Ui.Post(() =>
            {
                // A completed worker may already have posted its result when Esc or a new Count retires it.
                // Cancellation cannot change that completed task: validate its lifetime when applying the post.
                bool acceptResult = open && !token.IsCancellationRequested;
                EndSizing(key, token);
                Ended();
                if (acceptResult && !left && listing.Location == vol)
                {
                    if (t.IsCompletedSuccessfully && t.Result.Replaced)
                    {
                        listing.SetComputedSize(name, -1, false);
                        Notify(CommandsMsg.FolderReplacedText(name));
                    }
                    else if (t.IsCompletedSuccessfully)
                    {
                        listing.SetComputedSize(name, t.Result.Size.Bytes, true, t.Result.Modified, lowerBound: t.Result.Size.Inaccessible > 0);
                        if (t.Result.Size.Inaccessible > 0) Notify(CommandsMsg.FoldersUnreadableText(name, t.Result.Size.Inaccessible));
                    }
                    else if (t.IsCanceled && listing.FindStoreIndex(name) is var si && si >= 0 && !listing.IsMarked(si))
                    {
                        listing.SetComputedSize(name, -1, false);
                    }
                }
                if (!closed) tab.UpdateStatus();
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Network shares (mapped drive letters included), removable and optical media: Space marks without sizing there
    /// unless enabled (plan §4.3). The drive type comes from the mount manager, without touching the device.
    /// </summary>
    private bool IsSlowLocation(string path)
    {
        if (PathUtil.IsUncPath(path)) return true;
        try
        {
            // The drive letter's type on Windows (resolving mount points could reach a dead share); the mount point on Unix.
            var root = OperatingSystem.IsWindows() ? Path.GetPathRoot(path) : Services.Platform.FileOperations.GetVolumeRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).DriveType is DriveType.Network or DriveType.Removable or DriveType.CDRom;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ctrl+Shift+A: selects everything once the listing is complete (a bounded membership pass, then frozen; later
    /// arrivals are never added). Navigating away cancels it.
    /// </summary>
    private void SelectAllWhenComplete(TabViewModel tab)
    {
        var listing = tab.Listing;
        if (listing.State != ListingState.Loading)
        {
            listing.MarkAll(true);
            return;
        }
        var location = listing.Location;
        Notify(CommandsMsg.SelectingWhenListedText);
        void Handler(object? sender, ListingChange change)
        {
            if (!Equals(listing.Location, location))
            {
                listing.Changed -= Handler;
                return;
            }
            if (listing.State == ListingState.Loading) return;
            listing.Changed -= Handler;
            listing.MarkAll(true);
            Notify(Fmt.Sentences(CommandsMsg.SelectedAllText(listing.MarkedCount), listing.Issues.Count > 0 ? CommandsMsg.ListingHadProblemsText : null));
        }
        listing.Changed += Handler;
    }

    /// <summary>Lists open viewer and hex editor windows; Enter brings one to the front.</summary>
    private async Task ShowViewerWindowsAsync()
    {
        var windows = FileCat.App.Views.ViewerWindow.OpenWindows
            .Select(w => (Window: (Avalonia.Controls.Window)w, w.DisplayName, Kind: FileWindowKind.Viewer))
            .Concat(FileCat.App.Views.HexEditorWindow.OpenWindows
                .Select(w => (Window: (Avalonia.Controls.Window)w, w.DisplayName, Kind: FileWindowKind.HexEditor)))
            .Concat(FileCat.App.Views.CompareWindow.OpenWindows
                .Select(w => (Window: (Avalonia.Controls.Window)w, DisplayName: w.Title ?? CommandsMsg.CompareWindow, Kind: FileWindowKind.Comparison))).ToList();
        if (windows.Count == 0)
        {
            Notify(CommandsMsg.NoFileWindowsText());
            return;
        }
        var items = windows.Select(w => new ChoiceItem(Fmt.Parts(LocalizedText.Foreign(Path.GetFileName(w.DisplayName.TrimEnd('\\', '/'))), CommandsMsg.WindowKindText(w.Kind)), w.DisplayName)).ToList();
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(CommandsMsg.FileWindowsTitle, items) { Hint = CommandsMsg.FileWindowsHint() });
        if (r.Index < 0 || r.Index >= windows.Count) return;
        var chosen = windows[r.Index].Window;
        if (chosen.WindowState == Avalonia.Controls.WindowState.Minimized) chosen.WindowState = Avalonia.Controls.WindowState.Normal;
        chosen.Activate();
    }

    private async Task ClearHistoryAsync()
    {
        int pinned = Services.History.Folders.Count(h => h.Pinned) + Services.History.Files.Count(h => h.Pinned);
        var buttons = new List<DialogButton> { new(DialogContractsMsg.Cancel, "cancel", IsCancel: true) };
        if (pinned > 0) buttons.Add(new DialogButton(CommandsMsg.ClearIncludingPinned, "all", IsDanger: true));
        buttons.Add(new DialogButton(CommandsMsg.ClearHistory, "clear", IsDefault: true));
        string text = DialogText.Paragraphs(CommandsMsg.ClearHistoryQuestionText, pinned > 0 ? CommandsMsg.PinnedStayText(pinned) : null);
        var r = await Dialogs.ShowCustomAsync(CommandsMsg.ClearHistoryTitle, new Avalonia.Controls.TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 560 }, buttons);
        if (r is not ("clear" or "all")) return;
        Services.ClearHistory(includePinned: r as string == "all");
        Notify(CommandsMsg.HistoryClearedText);
    }

    private async Task MarkByMaskAsync(bool select)
    {
        var listing = ActiveTab?.Listing;
        if (listing is null) return;
        var r = await Dialogs.PromptAsync(new PromptOptions(select ? CommandsMsg.SelectTitle : CommandsMsg.UnselectTitle, CommandsMsg.MaskPrompt("*.cs;*.axaml|*Test*", @"\"))
        {
            Text = Services.History.Masks.FirstOrDefault() ?? "*.*",
            History = Services.MaskSuggestions(),
            Validate = t => Mask.TryParse(t, out _, out var err) ? null : err,
            CheckboxText = CommandsMsg.IncludeFolders,
            CheckboxValue = true,
        });
        if (r is null) return;
        AppServices.RememberText(Services.History.Masks, r.Text);
        int n = listing.MarkByMask(Mask.Parse(r.Text), select, r.Checked);
        Notify(select ? CommandsMsg.SelectedByMaskText(n, r.Text) : CommandsMsg.UnselectedByMaskText(n, r.Text));
    }

    private async Task QuickFilterAsync()
    {
        var tab = ActiveTab;
        if (tab is null) return;
        // A mask names a folder with either separator; the example uses the platform's.
        var r = await Dialogs.PromptAsync(new PromptOptions(CommandsMsg.QuickFilterTitle, CommandsMsg.QuickFilterPrompt("src" + Path.DirectorySeparatorChar))
        {
            Text = tab.Listing.Filter?.Text ?? string.Empty,
            History = Services.MaskSuggestions(),
            Validate = t => string.IsNullOrWhiteSpace(t) || Mask.TryParse(t, out _, out var err) ? null : err,
        });
        if (r is null) return;
        tab.SetFilter(r.Text);
    }

    private async Task CopyTextAsync(Func<IReadOnlyList<ItemRef>, string> format)
    {
        var sel = ActiveTab?.Listing.GetSelection();
        try
        {
            if (sel is null || sel.Count == 0 || View.Clipboard is not { } cb) return;
            await TextClipboard.SetExactAsync(cb, format(sel));
            Notify(CommandsMsg.CopiedEntriesText(sel.Count));
        }
        finally { ItemSources.Release(sel); }
    }

    /// <summary>Insert at the command-line selection when its editor owns the keyboard.</summary>
    internal int InsertFocusedNameAtCaret(bool full, int selectionStart, int selectionEnd) =>
        InsertIntoCommandLine(full, selectionStart, selectionEnd);

    private int InsertIntoCommandLine(bool full, int? selectionStart = null, int? selectionEnd = null)
    {
        var tab = ActiveTab;
        if (tab is null || !tab.Listing.TryGetFocused(out var f) || f.Kind == EntryKind.Parent)
            return Math.Clamp(selectionStart ?? CommandLineText.Length, 0, CommandLineText.Length);
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        var text = full ? DisplayPathOf(item) : f.Name;
        // Quoted for the terminal setting's shell; a bare name that starts with '-' is written with its folder (H-19).
        var quoted = Core.Tools.ShellQuoting.QuoteForCommandLine(text, Services.Settings.Terminal.Shell, relativeName: !full);
        var current = CommandLineText;
        int start = Math.Clamp(selectionStart ?? current.Length, 0, current.Length);
        int end = Math.Clamp(selectionEnd ?? start, 0, current.Length);
        if (end < start) (start, end) = (end, start);
        string before = current[..start], after = current[end..];
        string prefix = before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "";
        string suffix = after.Length == 0 || !char.IsWhiteSpace(after[0]) ? " " : "";
        CommandLineText = before + prefix + quoted + suffix + after;
        ShowCommandLine = true;
        return before.Length + prefix.Length + quoted.Length + suffix.Length;
    }

    private void SetBookmark(int slot)
    {
        var loc = ActiveTab?.Location;
        if (loc is null) return;
        Services.History.Bookmarks.RemoveAll(b => b.Slot == slot);
        Services.History.Bookmarks.Add(new BookmarkEntry { Slot = slot, Location = loc, Name = Services.Providers.Display(loc) });
        Services.SaveHistory();
        Notify(CommandsMsg.BookmarkSetText(slot, PathValue.Shown(Services.Providers.Display(loc)), LocalizedText.Of(MessageArg.Command(CommandIds.BookmarkGoPrefix + slot))));
    }

    private void GoToBookmark(int slot, bool target)
    {
        var b = Services.History.Bookmarks.FirstOrDefault(x => x.Slot == slot);
        if (b?.Location is null)
        {
            Notify(CommandsMsg.BookmarkNotSetText(slot, LocalizedText.Of(MessageArg.Command(CommandIds.BookmarkSetPrefix + slot))));
            return;
        }
        var panel = target ? RequireTarget() : Workspace.ActivePanel;
        panel?.ActiveTab?.Navigate(b.Location);
    }

    private async Task OpenNonFileSystemItemAsync(TabViewModel tab, ItemRef? item)
    {
        await Task.CompletedTask;
        if (item is { Parent.Scheme: Schemes.HiddenData } && (item.Flags & EntryFlags.Unavailable) != 0)
        {
            Notify(Fmt.Sentences(CommandsMsg.HiddenDataNotViewableText(item.Name), tab.Listing.SupplementaryInventory?.ActionRefusalText ?? CommandsMsg.RefreshListText));
            return;
        }
        Notify(item is null ? CommandsMsg.NothingToOpenText : CommandsMsg.OpenNeedsExtractionText(item.Name));
    }

    /// <summary>File-operation commands are wired by the operations layer (see MainViewModel.Operations.cs).</summary>
    private partial Task<bool> ExecuteOperationCommandAsync(string id);
}
