using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Terminal;

/// <summary>
/// Keyboard discovery of the actions the current provider exposes through the reviewed panel routes. The menu is a command
/// palette (I-08): typing filters it fuzzily, the best match first and chosen; Up/Down choose, Enter runs, Esc closes. In vi
/// mode : opens it too, and it holds what vi's keys took from the panels (M-47).
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>One entry of the menu or of a page's palette.</summary>
    /// <param name="KeyText">
    /// The key that its row shows: a chord as FileCat stores it ("Ctrl+L"), or a sign as it is typed ("/", vi's n); empty where
    /// the entry has none.
    /// </param>
    /// <param name="Key">The key that is sent to the panels where the entry runs nothing itself.</param>
    private sealed record PanelAction([Technical] string KeyText, LocalizedText Title, KeyChord Key, Action? Run = null)
    {
        /// <summary>The chord by its name, or the sign as it is typed.</summary>
        internal LocalizedText ShownKey { get; init; } = NamedKey(KeyText);
    }

    /// <summary>
    /// One Actions overlay's palette, kept on the overlay's own entry: a palette opened above another (vi's : over job
    /// details, over the panels' C menu) never changes the one below it.
    /// </summary>
    private sealed class Palette
    {
        internal List<PanelAction> Actions { get; } = [];

        /// <summary>The entries the typed filter keeps, best first; all of them, in order, while nothing is typed.</summary>
        internal List<PanelAction> View { get; set; } = [];

        /// <summary>The chosen entry, a row of <see cref="View"/>; below zero, none is.</summary>
        internal int Index { get; set; }

        /// <summary>The title of a page's palette or of its F-key actions.</summary>
        internal LocalizedText Title { get; init; } = SessionMsg.PageActionsText;

        /// <summary>An entry made from what is typed (a line number in the viewer's palette), shown first; null where none is.</summary>
        internal Func<string, PanelAction?>? Typed { get; init; }

        /// <summary>A page's own keys (Ctrl+G, or vi's : on a page) rather than the panels' Actions menu.</summary>
        internal bool ForPage { get; init; }

        /// <summary>Opened with vi's :, so its filter reads as a : command line; C and Ctrl+G show "Filter >".</summary>
        internal bool Colon { get; init; }
    }

    /// <summary>The palette of the Actions overlay shown; an empty one elsewhere.</summary>
    private Palette ShownPalette => _entries[^1].Palette ?? new Palette();

    /// <summary>The open menu's entries as they are listed: the key each one shows and its title.</summary>
    internal IReadOnlyList<(string Key, string Title)> ActionsForTests =>
        [.. _actionView.Select(action => (action.ShownKey.ToString(), action.Title.ToString()))];

#pragma warning disable IDE1006 // The palette's parts under the names the menu's code always used.
    private List<PanelAction> _actions => ShownPalette.Actions;
    private List<PanelAction> _actionView { get => ShownPalette.View; set => ShownPalette.View = value; }
    private int _actionIndex { get => ShownPalette.Index; set => ShownPalette.Index = value; }
    private LocalizedText _actionsTitle => ShownPalette.Title;
    private Func<string, PanelAction?>? _actionsTyped => ShownPalette.Typed;
    private bool _actionsForPage => ShownPalette.ForPage;
#pragma warning restore IDE1006

    /// <summary>Opens an Actions overlay with a palette of its own, for its entries to be added.</summary>
    private Palette PushPalette(Palette palette)
    {
        PushOverlay(Page.Actions);
        _entries[^1].Palette = palette;
        return palette;
    }

    private void OpenActions(bool colon = false)
    {
        PushPalette(new Palette { Colon = colon });
        // Vi's keys, like every letter, type into a command line that stays open: the entries show FileCat's own letters.
        bool vi = _viKeys && !CommandLineShown;
        // A letter that vi mode gives a motion is reached here, without its key (M-47).
        void Add(string chord, LocalizedText title, string key, KeyMods mods = KeyMods.None) =>
            _actions.Add(new PanelAction(vi && chord is "H" ? "" : chord, title, new KeyChord(key, mods)));

        bool selected = Active.MarkedCount > 0 || Active.TryGetFocused(out var focus) && focus.Kind != EntryKind.Parent;
        bool focusedFile = Active.TryGetFocused(out var file) && file.Kind == EntryKind.File;
        bool recovery = Active.Location is { Scheme: Schemes.Recovery };
        bool archive = InArchive(Active);
        bool remote = IsRemote(Active);
        bool results = ResultSetProvider.IsResultSet(Active.Location);
        bool fileTarget = Target.Location is not { Scheme: Schemes.Registry or Schemes.Mtp };
        void AddQuickView() => _actions.Add(new PanelAction("Q",
            _quickView ? SessionMsg.CloseQuickViewText : SessionMsg.QuickViewFocusedItemTARGETsPlaceText, new KeyChord("Q", KeyMods.None), ToggleQuickView));

        if (Active.Location is { Scheme: Schemes.Registry })
        {
            if (Active.TryGetFocused(out var registryEntry) && registryEntry.Tag is FileCat.Platform.Windows.RegistryRowInfo)
                Add("Enter", SessionMsg.InspectThisRegistryEntrysBoundedPreviewText, "Enter");
            if (RegistryHkcuWritable(Active.Location))
                Add("F7", SessionMsg.ReviewOneNewEmptyHkcuKeyText, "F7");
            if (RegistryHkcuWritable(Active.Location))
                Add("T", SessionMsg.ReviewNewTypedHkcuValueText, "T");
            if (RegistryHkcuWritable(Active.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var registryKey) && registryKey.Kind == EntryKind.RegistryKey &&
                !registryKey.Has(EntryFlags.Link | EntryFlags.Unavailable))
            {
                Add("F2", SessionMsg.ReviewGuardedRenameThisHkcuKeyText, "F2");
                Add("F8", SessionMsg.ReviewPermanentDeletionThisHkcuKeyText, "F8");
            }
            if (RegistryHkcuWritable(Active.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var registryValue) && registryValue.Kind == EntryKind.RegistryValue)
            {
                Add("F2", SessionMsg.ReviewRenameThisExactHkcuValueText, "F2");
                Add("F4", SessionMsg.ReviewExactEditThisHkcuValueText, "F4");
                Add("F8", SessionMsg.ReviewPermanentDeletionThisExactHkcuText, "F8");
            }
            if (RegistryHkcuWritable(Target.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var copyValue) && copyValue.Kind == EntryKind.RegistryValue)
                Add("F5", SessionMsg.ReviewCopyingThisValueToHkcuText, "F5");
            if (RegistryHkcuWritable(Target.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var copyKey) && copyKey.Kind == EntryKind.RegistryKey &&
                !copyKey.Has(EntryFlags.Link | EntryFlags.Unavailable))
                Add("F5", SessionMsg.ReviewCopyingThisKeySubtreeToText, "F5");
            Add("R", SessionMsg.ReadThisRegistryKeyAgainText, "R");
            Add("Ctrl+L", SessionMsg.OpenRegistryKeyPathText, "L", KeyMods.Ctrl);
        }
        else if (Active.Location is { Scheme: Schemes.Mtp })
        {
            if (Active.TryGetFocused(out var deviceEntry) && deviceEntry.IsContainer &&
                !deviceEntry.Has(EntryFlags.Unavailable))
                Add("Enter", SessionMsg.OpenFocusedDeviceFolderText, "Enter");
            if (focusedFile && !file.Has(EntryFlags.Unavailable | EntryFlags.Protected))
                Add("F3", SessionMsg.ViewThisDeviceFileReadOnlyText, "F3");
            if (selected && Active.Location.Session is not null && Target.Location is { IsFileSystem: true })
                Add("F5", SessionMsg.ReviewCopyingStorageFilesFoldersToText, "F5");
            if (CanMtpCreateFolder)
                Add("F7", SessionMsg.ReviewNewFolderThisDeviceStorageText, "F7");
            if (CanMtpRename)
                Add("F2", SessionMsg.ReviewRenameThisExactDeviceItemText, "F2");
            if (CanMtpDelete)
                Add("F8", SessionMsg.ReviewPermanentDeletionThisExactDeviceText, "F8");
            Add("R", SessionMsg.ReadThisDeviceListingAgainText, "R");
            Add("Ctrl+L", SessionMsg.EnterMtpAbsoluteLocalPathText, "L", KeyMods.Ctrl);
        }
        else if (recovery)
        {
            if (focusedFile) Add("F3", SessionMsg.ViewSurvivingFileBytesText, "F3");
            if (selected && fileTarget) Add("F5", SessionMsg.ReviewRecoveryToTargetText, "F5");
            // G is the end in vi mode: the deeper search is here (M-47).
            Add(vi ? "" : "G", SessionMsg.SearchDeeperFreeSpaceSpaceNoText, "G");
            Add("R", SessionMsg.ScanDeletedItemsAgainText, "R");
            Add("W", SessionMsg.OpenWorkingSetsText, "W");
        }
        else if (archive)
        {
            if (focusedFile)
            {
                Add("F3", SessionMsg.ViewArchiveMemberText, "F3");
                Add("F4", SessionMsg.EditPrivateCopyReviewCommitText, "F4");
            }
            if (selected)
            {
                if (fileTarget) Add("F5", SessionMsg.ReviewExtractionToTargetText, "F5");
                if (_archives?.IsStandaloneTarget(Active.Location!) != true)
                    Add("F8", SessionMsg.ReviewPermanentMemberRemovalText, "F8");
            }
            if (_archives?.IsStandaloneTarget(Active.Location!) != true)
                Add("F7", SessionMsg.ReviewNewArchiveFolderText, "F7");
            if (focusedFile) Add("I", SessionMsg.CompareWithTargetAnotherMarkText, "I");
            Add("F", SessionMsg.FindNamesThisArchiveText, "F");
            Add("W", SessionMsg.OpenWorkingSetsText, "W");
        }
        else if (remote)
        {
            if (focusedFile)
            {
                Add("F3", SessionMsg.ViewServerFileText, "F3");
                Add("F4", SessionMsg.EditPrivateServerCopyText, "F4");
            }
            if (selected)
            {
                if (fileTarget)
                {
                    Add("F5", SessionMsg.ReviewCopyToTargetText, "F5");
                    Add("F6", SessionMsg.ReviewMoveToTargetText, "F6");
                }
                Add("F8", SessionMsg.ReviewServerDeletionText, "F8");
                Add("F2", SessionMsg.ReviewRenameText, "F2");
            }
            Add("F7", SessionMsg.CreateServerFolderText, "F7");
            if (focusedFile) Add("I", SessionMsg.CompareWithTargetAnotherMarkText, "I");
            Add("W", SessionMsg.OpenWorkingSetsText, "W");
        }
        else if (results)
        {
            if (focusedFile) Add("F3", SessionMsg.ViewOriginalText, "F3");
            if (selected)
            {
                if (fileTarget)
                {
                    Add("F5", SessionMsg.ReviewCopyOriginalsText, "F5");
                    Add("F6", SessionMsg.ReviewMoveOriginalsText, "F6");
                }
                Add("F8", SessionMsg.RemoveReferencesOnlyText, "F8");
            }
            Add("W", SessionMsg.OpenWorkingSetsText, "W");
        }
        else if (Active.Location is { IsFileSystem: true })
        {
            if (focusedFile)
            {
                Add("F3", SessionMsg.ViewFileText, "F3");
                Add("F4", SessionMsg.OpenTerminalEditorText, "F4");
                Add("X", SessionMsg.EditFixedLengthBytesText, "X");
                Add("H", SessionMsg.CalculateChecksumsText, "H");
                Add("I", SessionMsg.CompareWithTargetAnotherMarkText, "I");
                if (FocusedManifest(out _)) Add("V", SessionMsg.VerifyFilesThisChecksumFileListsText, "V");
                if (FocusedDiskDevice(out _)) Add("R", SessionMsg.ReviewScanThisDiskDeletedItemsText, "R");
                else if (FocusedDiskImage(out _)) Add("R", SessionMsg.ScanThisDiskImageDeletedItemsText, "R");
            }
            // Checksums of marked files when the focus is elsewhere (the vi palette's only route to them, M-47).
            else if (Active.MarkedCount > 0) Add("H", SessionMsg.CalculateChecksumsMarkedFilesText, "H");
            if (selected)
            {
                // What A opens on this system: mode and ACLs on Linux and macOS, access rules on Windows (L-64).
                if (Active.MarkedCount <= 1)
                    Add("A", OperatingSystem.IsWindows() ? SessionMsg.ReadLocalEntryAccessRulesText : SessionMsg.ReadLocalEntryModeAndAclsText, "A");
                Add("Ctrl+C", SessionMsg.CopySelectionToInternalBufferText, "C", KeyMods.Ctrl);
                Add("Ctrl+X", SessionMsg.CutSelectionToInternalBufferText, "X", KeyMods.Ctrl);
                if (fileTarget)
                {
                    Add("F5", InArchive(Target) ? SessionMsg.ReviewAddToTargetArchiveText : SessionMsg.ReviewCopyToTargetText, "F5");
                    Add("F6", SessionMsg.ReviewMoveToTargetText, "F6");
                }
                else if (CanMtpUploadTarget)
                    Add("F5", SessionMsg.ReviewCopyingLocalFilesFoldersToText, "F5");
                Add("F2", SessionMsg.ReviewRenameText, "F2");
                Add("M", SessionMsg.RenameSelectionByRulesText, "M");
                Add("F8", SessionMsg.ReviewMoveToTrashText, "F8");
                Add("Shift+F8", SessionMsg.ReviewPermanentDeletionText, "F8", KeyMods.Shift);
            }
            Add("F7", SessionMsg.ReviewNewFolderText, "F7");
            Add("T", SessionMsg.ReviewNewEmptyFileText, "T");
            if (_clipboardRoots is { } held)
                Add("B", SessionMsg.ReviewPasteOfItemsText(held.Count), "B");
            Add("D", SessionMsg.AnalyzeFolderDiskUsageText, "D");
            if (Target.Location is { IsFileSystem: true })
                _actions.Add(new PanelAction("=", SessionMsg.CompareActiveTargetFoldersText, default, OpenCompareForm));
            Add("Ctrl+Space", SessionMsg.CountMarkedFocusedFoldersSizesText, "Space", KeyMods.Ctrl);
            Add("Alt+T", SessionMsg.ChangeListingFullLongModeOwnerText, "T", KeyMods.Alt);
            Add("F", SessionMsg.FindFilesText, "F");
            Add("W", SessionMsg.OpenWorkingSetsText, "W");
            Add("Ctrl+O", SessionMsg.OpenShellThisFolderText, "O", KeyMods.Ctrl);
            if (!CommandLineShown) _actions.Add(new PanelAction(";", SessionMsg.FocusInlineCommandLineText, default, () => OpenCommandLine()));
            _actions.Add(new PanelAction("!", SessionMsg.ReviewOneShellCommandText, default, () => OpenCommandLine(oneShot: true)));
            if (FocusedCommandName() is { } focusedName)
                _actions.Add(new PanelAction("", SessionMsg.InsertFocusedNameText, default, () =>
                {
                    if (!CommandLineShown) OpenCommandLine(insertName: true);
                    else _status = _line.InsertName(focusedName) ?? LocalizedText.Empty;
                }));
            // The chords' own actions, for hosts that keep the chord (H-14).
            Add("Ctrl+T", SessionMsg.OpenThisFolderNewTabText, "T", KeyMods.Ctrl);
            if (Active.TryGetFocused(out var folder) && folder.IsContainer && folder.Kind != EntryKind.Parent)
                Add("Ctrl+Up", SessionMsg.OpenFocusedFolderNewTabText, "Up", KeyMods.Ctrl);
            Add("Ctrl+W", SessionMsg.CloseThisTabOneStaysPerText, "W", KeyMods.Ctrl);
            if (focusedFile && !remote && !archive) Add("Alt+F3", SessionMsg.ViewFocusedFileAsHexText, "F3", KeyMods.Alt);
            if (selected && !remote && !archive && fileTarget) Add("Alt+F5", SessionMsg.ReviewNewArchiveTargetText, "F5", KeyMods.Alt);
            // Links to the selection in TARGET, and the quick view in TARGET's place (L-68), with routes of their own.
            if (selected && Target.Location is { IsFileSystem: true } && !InArchive(Target))
                _actions.Add(new PanelAction("Alt+F6", SessionMsg.ReviewLinkInTargetText, new KeyChord("F6", KeyMods.Alt), OpenLinkReview));
            AddQuickView();
            if (selected) Add("Alt+W", SessionMsg.AddSelectionToWorkingSetText, "W", KeyMods.Alt);
        }
        // Every plain key of the panels has an entry where it works, so the menu reaches the commands whose letters type
        // while the command line stays open, and those a keyboard layout has no plain key for.
        bool registry = Active.Location is { Scheme: Schemes.Registry }, device = Active.Location is { Scheme: Schemes.Mtp };
        if (Active.Location is not { IsFileSystem: true } && (_quickView || !registry && !device)) AddQuickView();
        Add("O", SessionMsg.SortByNameExtensionTimeSizeText, "O");
        if (_tabs[_active].Count > 1)
        {
            _actions.Add(new PanelAction(".", SessionMsg.NextTabThisPanelText, default, () => StepTab(1)));
            _actions.Add(new PanelAction(",", SessionMsg.PreviousTabThisPanelText, default, () => StepTab(-1)));
        }
        if (_back[_active].Count > 0)
            _actions.Add(new PanelAction("[", SessionMsg.BackThisPanelsHistoryText, default, () => StepHistory(forward: false)));
        if (_forward[_active].Count > 0)
            _actions.Add(new PanelAction("]", SessionMsg.ForwardThisPanelsHistoryText, default, () => StepHistory(forward: true)));
        // The hotlist and the hidden-files toggle (I-07), whose chords many terminals keep.
        _actions.Add(new PanelAction("'", SessionMsg.HotlistBookmarkedFoldersText, new KeyChord("'", KeyMods.None), OpenHotlist));
        _actions.Add(new PanelAction("~", SessionMsg.GoToHomeFolderText, new KeyChord("~", KeyMods.None), GoHome));
        _actions.Add(new PanelAction("Alt+.", _showHidden ? SessionMsg.HideHiddenFilesText : SessionMsg.ShowHiddenFilesText,
            new KeyChord(".", KeyMods.Alt), ToggleHidden) { ShownKey = NamedKey("Alt+OemPeriod") });
        // The panel's filter and its name search, each with its key in this mode: in vi mode / is the search (M-47, M-48).
        if (Active.Location is not null)
        {
            _actions.Add(new PanelAction(vi ? "" : "/", SessionMsg.FilterPanelByNameMaskText, new KeyChord("S", KeyMods.None),
                OpenPanelFilter));
            var find = new PanelAction("S", SessionMsg.FindNameAsYouTypeText, new KeyChord("S", KeyMods.None));
            _actions.Add(vi ? find with { ShownKey = SessionMsg.SlashOrSText() } : find);
            if (_panelFindPattern is { Length: > 0 } pattern)
            {
                _actions.Add(new PanelAction(vi ? "n" : "N", SessionMsg.FindNextNameWithText(TerminalEvidence.Name(pattern)),
                    new KeyChord("N", KeyMods.None)));
                _actions.Add(new PanelAction(vi ? "N" : "P", SessionMsg.FindPreviousNameWithText(TerminalEvidence.Name(pattern)),
                    new KeyChord("P", KeyMods.None)));
            }
        }
        // Marks by a mask, turned around and cleared; a phone's items are not marked (its F5 takes the focused one).
        if (Active.Location is not null && !device)
        {
            _actions.Add(new PanelAction("+", SessionMsg.MarkFilesByNameMaskText, default, () => OpenMarkMask(select: true)));
            _actions.Add(new PanelAction("-", SessionMsg.UnmarkFilesByNameMaskText, default, () => OpenMarkMask(select: false)));
            _actions.Add(new PanelAction("*", SessionMsg.InvertMarksFilesText, default, InvertFileMarks));
            if (_panels[0].MarkedCount + _panels[1].MarkedCount > 0) Add("U", SessionMsg.UnmarkEverythingBothPanelsText, "U");
        }
        // Copy path and Copy name (M-50), listed with their chords: Ctrl+Shift+C and N rarely reach a terminal program.
        if (Active.Location is not null)
        {
            _actions.Add(new PanelAction(Bound(CommandIds.CopyPaths),
                SessionMsg.CopyPathToSystemClipboardText, new KeyChord("C", KeyMods.Ctrl | KeyMods.Shift), () => CopyFocused(path: true)));
            _actions.Add(new PanelAction(Bound(CommandIds.CopyNames),
                SessionMsg.CopyNameToSystemClipboardText, new KeyChord("N", KeyMods.Ctrl | KeyMods.Shift), () => CopyFocused(path: false)));
        }
        if (CommandLineShown && _earlierCommands.Count > 0)
        {
            string Free(KeyChord key) => IsRecallKey(key) ? key.ToInvariantString() : "";
            _actions.Add(new PanelAction(Free(EarlierKey), SessionMsg.CommandLineCommandBeforeText, default, () => RecallCommand(-1)));
            _actions.Add(new PanelAction(Free(LaterKey), SessionMsg.CommandLineCommandAfterText, default, () => RecallCommand(1)));
        }
        _actions.Add(new PanelAction("", _commandLineOpen ? SessionMsg.CommandLineOpensWithText : SessionMsg.CommandLineAlwaysOpenText, default, ToggleCommandLine));
        // Help, Key capture, Operations and Quit without F-keys (H-14).
        _actions.Add(new PanelAction("F12", SessionMsg.InspectOperationsRecoveryText, new KeyChord("F12", KeyMods.None), OpenOperations));
        if (!registry && !device)
        {
            Add("Y", SessionMsg.ListInterruptedHexSavesText, "Y");
            if (!OperatingSystem.IsWindows()) Add("E", SessionMsg.ListRetainedEditsText, "E");
        }
        _actions.Add(new PanelAction("?", SessionMsg.HelpKeyAtlasText, new KeyChord("F1", KeyMods.None), OpenHelpPage));
        _actions.Add(new PanelAction("", SessionMsg.ThemeText, new KeyChord("T", KeyMods.None), OpenThemePicker));
        if (LanguageRegistry.HasChoice) _actions.Add(new PanelAction("", LanguageMsg.LanguageText, default, OpenLanguagePage));
        // K opens Key capture from Help, not from the panels: the entry is its route here.
        _actions.Add(new PanelAction("", SessionMsg.KeyCaptureWhatEachKeySendsText, new KeyChord("K", KeyMods.None), OpenKeyCapture));
        if (CanSuspend()) _actions.Add(new PanelAction("Z", SessionMsg.SuspendFileCatFgShellResumesItText, default, SuspendSession));
        _actions.Add(new PanelAction("Ctrl+Q", SessionMsg.QuitFileCatText, new KeyChord("Q", KeyMods.Ctrl), OpenQuit));
        RefilterActions();

        string Bound(string commandId) => _keymap.GetChords(commandId) is [var first, ..] ? first.ToInvariantString() : "";
    }

    /// <summary>
    /// Ctrl+G on the panels: the Actions menu, as it lists a review page's keys, where Shift+F10 or the Menu key does not
    /// arrive. Its shared command, Run a command for each item, is the desktop's alone; a key file that gives the chord to a
    /// command of this app keeps that command.
    /// </summary>
    private static bool IsActionsChord(KeyChord key, string? command) =>
        key == new KeyChord("G", KeyMods.Ctrl) && command is null or CommandIds.ApplyCommand;

    /// <summary>The panels' filter prompt, from the active filter selected: typing replaces it, an arrow key keeps it to change it.</summary>
    private void OpenPanelFilter()
    {
        string active = Active.Filter?.Text ?? "";
        _field.Set(active, 1024, 0, active.Length);
        _page = Page.Filter;
    }

    /// <summary>
    /// The entries the menu's typed filter keeps (I-08), matched fuzzily on each entry's key and title and ranked best first;
    /// an entry made from the typed text (a line in the viewer's palette) comes before them. The first is chosen.
    /// <para>
    /// While letters type on the panels, a command there is the menu, its letter and Enter: one letter then chooses the
    /// entry with that key, or none where no command here has it. Its best match in words is another command, and for Q in
    /// an archive that was Quit FileCat.
    /// </para>
    /// </summary>
    private void RefilterActions()
    {
        string typed = VisiblePage == Page.Actions ? _field.Text : "";
        _actionView = TerminalFuzzy.Filter(_actions, typed, action => Fmt.Gap(action.ShownKey, action.Title), action => Fmt.Gap(action.ShownKey, action.Title).ToEnglish(),
            action => action with { Title = Fmt.TitleWithEnglish(action.Title) });
        if (_actionsTyped?.Invoke(typed) is { } made) _actionView.Insert(0, made);
        _actionIndex = 0;
        if (typed.Length != 1 || !CommandLineShown || _actionsForPage) return;
        if (_actionView.Find(action => action.KeyText.Equals(typed, StringComparison.OrdinalIgnoreCase)) is not { } named)
        {
            _actionIndex = -1;
            return;
        }
        _actionView.Remove(named);
        _actionView.Insert(0, named);
    }

    private void ActionsKey(KeyChord key, string? text)
    {
        int last = Math.Max(0, _actionView.Count - 1);
        if (key.Mods == KeyMods.None)
            switch (key.Key)
            {
                // A page's menu (Ctrl+G, vi's :) closes onto its page as it was: no question, no guard, its typed word kept
                // (C-01).
                case "Escape": PopEntry(chosen: _actionsForPage); return;
                case "Up": _actionIndex = Math.Max(0, _actionIndex - 1); return;
                case "Down": _actionIndex = Math.Min(last, _actionIndex + 1); return;
                case "PageUp": _actionIndex = Math.Max(0, _actionIndex - Math.Max(1, _height - 7)); return;
                case "PageDown": _actionIndex = Math.Min(last, _actionIndex + Math.Max(1, _height - 7)); return;
                case "Home": _actionIndex = 0; return;
                case "End": _actionIndex = last; return;
                case "Enter":
                    if (_actionView.Count == 0 || _actionIndex < 0) return;
                    PanelAction action = _actionView[Math.Min(_actionIndex, last)];
                    if (_actionsForPage)
                    {
                        // The chosen key goes to the page the menu lists, as if pressed there; a page that gave way to
                        // another while the menu was open (its model gone) takes nothing.
                        var under = _entries[^2];
                        Page listed = under.Page;
                        PopEntry(chosen: true);
                        if (ReferenceEquals(_entries[^1], under) && under.Page == listed) action.Run?.Invoke();
                        return;
                    }
                    PopEntry();
                    if (action.Run is { } run) { run(); return; }
                    _status = null;
                    PanelKey(action.Key, null); // The panel route rechecks the current selection and authority.
                    return;
            }
        // Everything else edits the filter (I-08): typed text, Backspace, Ctrl+U, Ctrl+W, Left and Right.
        string before = _field.Text;
        _field.Edit(key, text);
        if (_field.Text != before) RefilterActions();
    }

    private void DrawActionRows(TerminalFrame frame)
    {
        int rows = Math.Max(1, _height - 6);
        int top = Math.Clamp(_actionIndex - rows / 2, 0, Math.Max(0, _actionView.Count - rows));
        if (_actionView.Count == 0)
            frame.Put(4, 0, SessionMsg.NothingMatchesFilterText(TerminalEvidence.Typed(_field.Text)),
                limit: _width, tone: FrameTone.Muted);
        for (int i = 0; i < rows && i + top < _actionView.Count; i++)
        {
            var action = _actionView[i + top];
            bool selected = i + top == _actionIndex;
            // A click chooses the entry; a double click invokes it, as Enter does (L-66).
            int clicked = i + top;
            ClickRow(4 + i, () => _actionIndex = clicked, () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
            // A chord the host keeps is not shown: the entry itself is its route (H-14).
            TerminalLine key = Host.TakenChordsIn(action.ShownKey.ToSegments()).Any() ? new TerminalLine("") : action.ShownKey;
            int keyWidth = Math.Max(11, TerminalText.Width(key.Text) + 1);
            // The chosen action is the panels' focus bar: in a secondary grey it looked disabled (the twelfth review).
            if (selected) frame.Focus = (0, 4 + i); // Where screen readers follow the focus (M-65).
            frame.Put(4 + i, 0, TerminalText.Row(new(selected ? "> " : "  ", 2), new(key, keyWidth), new(action.Title, Math.Max(1, _width - keyWidth - 2))),
                selected, _width);
        }
    }

    /// <summary>
    /// The filter's row under the heading (I-08): a hint while nothing is typed, so the cursor still rests on the chosen
    /// entry (M-65); the field with the real cursor once something is.
    /// </summary>
    private void DrawActionFilter(TerminalFrame frame)
    {
        if (_field.Text.Length > 0)
        {
            PutField(frame, 3, ShownPalette.Colon ? ":" : Prompt(SessionMsg.FilterPromptText));
            return;
        }
        var hint = _actionsTyped is not null ? SessionMsg.TypeToFilterOrLineText
            : CommandLineShown && !_actionsForPage ? SessionMsg.TypeKeyOrWordsToFilterText : SessionMsg.TypeToFilterText;
        // The rule around the hint is FileCat's own: ASCII where its glyphs are (M-66), so it is measured as drawn.
        string rule = TerminalGlyphs.Rule;
        string rest = string.Concat(Enumerable.Repeat(rule, Math.Max(1, _width - 4 - TerminalText.Width(hint))));
        frame.Put(3, 0, TerminalText.InRow(1, rule, hint, rest), limit: _width, tone: FrameTone.Muted);
    }

    private void DrawActions(TerminalFrame frame)
    {
        if (_actionsForPage)
        {
            // Ctrl+G: the page's own keys (H-14); vi's :, a page's palette (M-47).
            frame.PutTitle(_actionsTitle);
            frame.Put(1, 0, FitKeys(_width, SessionMsg.ThisPagesKeysEnterSendsChosen()), limit: _width, tone: FrameTone.Muted);
            DrawActionFilter(frame);
            DrawActionRows(frame);
            frame.Put(_height - 1, 0, FitKeys(_width, SessionMsg.PageActionKeys()), tone: FrameTone.Accent);
            return;
        }
        frame.PutTitle(SessionMsg.ActionsTitleText);
        frame.Put(1, 0, Fmt.Gap(SessionMsg.ActiveMarkText, TerminalEvidence.Path(DisplayPath(Active))), tone: FrameTone.Target);
        var name = Active.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent ? TerminalEvidence.Name(entry.Name) : null;
        var on = Fmt.Gap(SessionMsg.ActionsOnText, Active.MarkedCount > 0
            ? Fmt.Parts(SessionMsg.MarkedItemsText(Active.MarkedCount), name is null ? null : SessionMsg.FocusOnNameText(name))
            : name ?? SessionMsg.FolderActionsText);
        frame.Put(2, 0, FitKeys(_width, [Fmt.Parts(on, SessionMsg.ActionsUseUsualReviewText), Fmt.Parts(on, SessionMsg.EachActionKeepsReviewText), on]),
            limit: _width, tone: FrameTone.Muted);
        DrawActionFilter(frame);
        DrawActionRows(frame);
        bool filtered = _field.Text.Length > 0;
        if (_actionView.Count > 0 && _actionIndex < 0)
        {
            var noKey = SessionMsg.NoCommandHasKeyText(TerminalEvidence.Typed(_field.Text));
            frame.Put(_height - 2, 0, FitKeys(_width, [Fmt.Sentences(noKey, SessionMsg.MatchInWordsText(_actionView.Count, _actions.Count)),
                Fmt.Sentences(noKey, SessionMsg.DownChoosesMatchInWordsText()), noKey]), tone: FrameTone.Warning);
            frame.Put(_height - 1, 0, FitKeys(_width, SessionMsg.NoActionChosenKeys()), tone: FrameTone.Accent);
            return;
        }
        frame.Put(_height - 2, 0, _actionView.Count == 0 ? SessionMsg.NoneOfActionsMatchesText(_actions.Count)
            : filtered ? Fmt.Parts(SessionMsg.ActionOfMatchingText(_actionIndex + 1, _actionView.Count), SessionMsg.ActionsInAllText(_actions.Count))
            : Fmt.Parts(SessionMsg.ActionOfText(_actionIndex + 1, _actionView.Count), SessionMsg.CurrentProviderAndSelectionText), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, SessionMsg.ActionKeys()), tone: FrameTone.Accent);
    }
}
