using FileCat.Core.Commands;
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
    private sealed record PanelAction(string KeyText, string Title, KeyChord Key, Action? Run = null);

    /// <summary>
    /// One Actions overlay's palette, kept on the overlay's own entry: a palette opened above another (vi's : over job
    /// details, over the panels' C menu) never changes the one below it.
    /// </summary>
    private sealed class Palette
    {
        internal List<PanelAction> Actions { get; } = [];

        /// <summary>The entries the typed filter keeps, best first; all of them, in order, while nothing is typed.</summary>
        internal List<PanelAction> View { get; set; } = [];

        /// <summary>The chosen entry, a row of <see cref="View"/>.</summary>
        internal int Index { get; set; }

        /// <summary>The title of a page's palette or of its F-key actions.</summary>
        internal string Title { get; init; } = "PAGE / ACTIONS";

        /// <summary>An entry made from what is typed (a line number in the viewer's palette), shown first; null where none is.</summary>
        internal Func<string, PanelAction?>? Typed { get; init; }

        /// <summary>A page's own keys (Ctrl+G, or vi's : on a page) rather than the panels' Actions menu.</summary>
        internal bool ForPage { get; init; }

        /// <summary>Opened with vi's :, so its filter reads as a : command line; C and Ctrl+G show "Filter >".</summary>
        internal bool Colon { get; init; }
    }

    /// <summary>The palette of the Actions overlay shown; an empty one elsewhere.</summary>
    private Palette ShownPalette => _entries[^1].Palette ?? new Palette();

#pragma warning disable IDE1006 // The palette's parts under the names the menu's code always used.
    private List<PanelAction> _actions => ShownPalette.Actions;
    private List<PanelAction> _actionView { get => ShownPalette.View; set => ShownPalette.View = value; }
    private int _actionIndex { get => ShownPalette.Index; set => ShownPalette.Index = value; }
    private string _actionsTitle => ShownPalette.Title;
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
        // A letter that vi mode gives a motion is reached here, without its key (M-47).
        void Add(string chord, string title, string key, KeyMods mods = KeyMods.None) =>
            _actions.Add(new PanelAction(_viKeys && chord is "H" ? "" : chord, title, new KeyChord(key, mods)));

        bool selected = Active.MarkedCount > 0 || Active.TryGetFocused(out var focus) && focus.Kind != EntryKind.Parent;
        bool focusedFile = Active.TryGetFocused(out var file) && file.Kind == EntryKind.File;
        bool recovery = Active.Location is { Scheme: Schemes.Recovery };
        bool archive = InArchive(Active);
        bool remote = IsRemote(Active);
        bool results = ResultSetProvider.IsResultSet(Active.Location);
        bool fileTarget = Target.Location is not { Scheme: Schemes.Registry or Schemes.Mtp };

        if (Active.Location is { Scheme: Schemes.Registry })
        {
            if (Active.TryGetFocused(out var registryEntry) && registryEntry.Tag is FileCat.Platform.Windows.RegistryRowInfo)
                Add("Enter", "Inspect this Registry entry's bounded preview", "Enter");
            if (RegistryHkcuWritable(Active.Location))
                Add("F7", "Review one new empty HKCU key", "F7");
            if (RegistryHkcuWritable(Active.Location))
                Add("T", "Review a new typed HKCU value", "T");
            if (RegistryHkcuWritable(Active.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var registryKey) && registryKey.Kind == EntryKind.RegistryKey &&
                !registryKey.Has(EntryFlags.Link | EntryFlags.Unavailable))
            {
                Add("F2", "Review a guarded rename of this HKCU key", "F2");
                Add("F8", "Review permanent deletion of this HKCU key subtree", "F8");
            }
            if (RegistryHkcuWritable(Active.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var registryValue) && registryValue.Kind == EntryKind.RegistryValue)
            {
                Add("F2", "Review a rename of this exact HKCU value", "F2");
                Add("F4", "Review an exact edit of this HKCU value", "F4");
                Add("F8", "Review permanent deletion of this exact HKCU value", "F8");
            }
            if (RegistryHkcuWritable(Target.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var copyValue) && copyValue.Kind == EntryKind.RegistryValue)
                Add("F5", "Review copying this value to the HKCU TARGET key", "F5");
            if (RegistryHkcuWritable(Target.Location) && Active.MarkedCount == 0 &&
                Active.TryGetFocused(out var copyKey) && copyKey.Kind == EntryKind.RegistryKey &&
                !copyKey.Has(EntryFlags.Link | EntryFlags.Unavailable))
                Add("F5", "Review copying this key subtree to the HKCU TARGET key", "F5");
            Add("Ctrl+L", "Open a Registry key path", "L", KeyMods.Ctrl);
        }
        else if (Active.Location is { Scheme: Schemes.Mtp })
        {
            if (Active.TryGetFocused(out var deviceEntry) && deviceEntry.IsContainer &&
                !deviceEntry.Has(EntryFlags.Unavailable))
                Add("Enter", "Open the focused device or folder", "Enter");
            if (focusedFile && !file.Has(EntryFlags.Unavailable | EntryFlags.Protected))
                Add("F3", "View this device file read-only", "F3");
            if (selected && Active.Location.Session is not null && Target.Location is { IsFileSystem: true })
                Add("F5", "Review copying storage, files or folders to local TARGET", "F5");
            if (CanMtpCreateFolder)
                Add("F7", "Review a new folder in this device storage", "F7");
            if (CanMtpRename)
                Add("F2", "Review rename of this exact device item", "F2");
            if (CanMtpDelete)
                Add("F8", "Review permanent deletion of this exact device file", "F8");
            Add("R", "Read this device listing again", "R");
            Add("Ctrl+L", "Enter mtp: or an absolute local path", "L", KeyMods.Ctrl);
        }
        else if (recovery)
        {
            if (focusedFile) Add("F3", "View surviving file bytes", "F3");
            if (selected && fileTarget) Add("F5", "Review recovery to TARGET", "F5");
            // G is the end in vi mode: the deeper search is here (M-47).
            Add(_viKeys ? "" : "G", "Search deeper: free space, space in no partition", "G");
        }
        else if (archive)
        {
            if (focusedFile)
            {
                Add("F3", "View archive member", "F3");
                Add("F4", "Edit a private copy and review commit", "F4");
            }
            if (selected)
            {
                if (fileTarget) Add("F5", "Review extraction to TARGET", "F5");
                if (_archives?.IsStandaloneTarget(Active.Location!) != true)
                    Add("F8", "Review permanent member removal", "F8");
            }
            if (_archives?.IsStandaloneTarget(Active.Location!) != true)
                Add("F7", "Review a new archive folder", "F7");
        }
        else if (remote)
        {
            if (focusedFile)
            {
                Add("F3", "View server file", "F3");
                Add("F4", "Edit a private server copy", "F4");
            }
            if (selected)
            {
                if (fileTarget)
                {
                    Add("F5", "Review copy to TARGET", "F5");
                    Add("F6", "Review move to TARGET", "F6");
                }
                Add("F8", "Review server deletion", "F8");
                Add("F2", "Review rename", "F2");
            }
            Add("F7", "Create server folder", "F7");
        }
        else if (results)
        {
            if (focusedFile) Add("F3", "View original", "F3");
            if (selected)
            {
                if (fileTarget)
                {
                    Add("F5", "Review copy of originals", "F5");
                    Add("F6", "Review move of originals", "F6");
                }
                Add("F8", "Remove references only", "F8");
            }
            Add("W", "Open working sets", "W");
        }
        else if (Active.Location is { IsFileSystem: true })
        {
            if (focusedFile)
            {
                Add("F3", "View file", "F3");
                Add("F4", "Open in terminal editor", "F4");
                Add("X", "Edit fixed-length bytes", "X");
                Add("H", "Calculate checksums", "H");
                Add("I", "Compare with TARGET or another mark", "I");
            }
            // Checksums of marked files when the focus is elsewhere (the vi palette's only route to them, M-47).
            else if (Active.MarkedCount > 0) Add("H", "Calculate checksums of the marked files", "H");
            if (selected)
            {
                // What A opens on this system: mode and ACLs on Linux and macOS, access rules on Windows (L-64).
                if (Active.MarkedCount <= 1)
                    Add("A", OperatingSystem.IsWindows() ? "Read local entry properties / access rules"
                        : "Read local entry properties / mode and ACLs", "A");
                Add("Ctrl+C", "Copy selection to internal buffer", "C", KeyMods.Ctrl);
                Add("Ctrl+X", "Cut selection to internal buffer", "X", KeyMods.Ctrl);
                if (fileTarget)
                {
                    Add("F5", InArchive(Target) ? "Review add to TARGET archive" : "Review copy to TARGET", "F5");
                    Add("F6", "Review move to TARGET", "F6");
                }
                else if (CanMtpUploadTarget)
                    Add("F5", "Review copying local files or folders to TARGET device", "F5");
                Add("F2", "Review rename", "F2");
                Add("F8", "Review move to Trash", "F8");
                Add("Shift+F8", "Review permanent deletion", "F8", KeyMods.Shift);
            }
            Add("F7", "Review new folder", "F7");
            if (_clipboardRoots is { } held)
                Add("B", $"Review paste of {Many(held.Count, "buffered item")}", "B");
            Add("D", "Analyze folder disk usage", "D");
            Add("Ctrl+Space", "Count the marked or focused folders' sizes", "Space", KeyMods.Ctrl);
            Add("Alt+T", "Change the listing: full, long (mode and owner), brief", "T", KeyMods.Alt);
            Add("F", "Find files", "F");
            Add("W", "Open working sets", "W");
            Add("Ctrl+O", "Open shell in this folder", "O", KeyMods.Ctrl);
            _actions.Add(new PanelAction(";", "Focus inline command line", default, () => OpenCommandLine()));
            _actions.Add(new PanelAction("!", "Review one shell command", default, () => OpenCommandLine(oneShot: true)));
            if (FocusedCommandName() is not null)
                _actions.Add(new PanelAction("", "Insert focused name", default, () => OpenCommandLine(insertName: true)));
            // The chords' own actions, for hosts that keep the chord (H-14).
            Add("Ctrl+T", "Open this folder in a new tab", "T", KeyMods.Ctrl);
            if (Active.TryGetFocused(out var folder) && folder.IsContainer && folder.Kind != EntryKind.Parent)
                Add("Ctrl+Up", "Open the focused folder in a new tab", "Up", KeyMods.Ctrl);
            Add("Ctrl+W", "Close this tab (one stays per panel)", "W", KeyMods.Ctrl);
            if (focusedFile && !remote && !archive) Add("Alt+F3", "View the focused file as hex", "F3", KeyMods.Alt);
            if (selected && !remote && !archive && fileTarget) Add("Alt+F5", "Review a new archive in TARGET", "F5", KeyMods.Alt);
            // Links to the selection in TARGET, and the quick view in TARGET's place (L-68), with routes of their own.
            if (selected && Target.Location is { IsFileSystem: true } && !InArchive(Target))
                _actions.Add(new PanelAction("Alt+F6", "Review a symbolic or hard link in TARGET", new KeyChord("F6", KeyMods.Alt), OpenLinkReview));
            _actions.Add(new PanelAction("Q", _quickView ? "Close the quick view" : "Quick view: the focused item in TARGET's place",
                new KeyChord("Q", KeyMods.None), ToggleQuickView));
            if (selected) Add("Alt+W", "Add the selection to a working set", "W", KeyMods.Alt);
        }
        // The hotlist and the hidden-files toggle (I-07), whose chords many terminals keep.
        _actions.Add(new PanelAction("'", "Hotlist: bookmarked folders", new KeyChord("'", KeyMods.None), OpenHotlist));
        _actions.Add(new PanelAction("~", "Go to the home folder", new KeyChord("~", KeyMods.None), GoHome));
        _actions.Add(new PanelAction("Alt+.", _showHidden ? "Hide hidden files and folders" : "Show hidden files and folders",
            new KeyChord(".", KeyMods.Alt), ToggleHidden));
        // The panel's filter and its name search, each with its key in this mode: in vi mode / is the search (M-47, M-48).
        if (Active.Location is not null)
        {
            _actions.Add(new PanelAction(_viKeys ? "" : "/", "Filter the panel by a name mask", new KeyChord("S", KeyMods.None),
                OpenPanelFilter));
            _actions.Add(new PanelAction(_viKeys ? "/ or S" : "S", "Find a name as you type it", new KeyChord("S", KeyMods.None)));
            if (_panelFindPattern is { Length: > 0 } pattern)
            {
                _actions.Add(new PanelAction(_viKeys ? "n" : "N", "Find the next name with " + TerminalText.NameEvidence(pattern),
                    new KeyChord("N", KeyMods.None)));
                _actions.Add(new PanelAction(_viKeys ? "N" : "P", "Find the previous name with " + TerminalText.NameEvidence(pattern),
                    new KeyChord("P", KeyMods.None)));
            }
        }
        // Copy path and Copy name (M-50), listed with their chords: Ctrl+Shift+C and N rarely reach a terminal program.
        if (Active.Location is not null)
        {
            _actions.Add(new PanelAction(_keymap.GetGestureText(CommandIds.CopyPaths) ?? "",
                "Copy the path to the system clipboard", new KeyChord("C", KeyMods.Ctrl | KeyMods.Shift), () => CopyFocused(path: true)));
            _actions.Add(new PanelAction(_keymap.GetGestureText(CommandIds.CopyNames) ?? "",
                "Copy the name to the system clipboard", new KeyChord("N", KeyMods.Ctrl | KeyMods.Shift), () => CopyFocused(path: false)));
        }
        // Help, Key capture, Operations and Quit without F-keys (H-14).
        _actions.Add(new PanelAction("F12", "Inspect Operations and recovery", new KeyChord("F12", KeyMods.None), OpenOperations));
        _actions.Add(new PanelAction("?", "Help: the key atlas", new KeyChord("F1", KeyMods.None), OpenHelpPage));
        _actions.Add(new PanelAction("", TerminalText.AsciiOnly ? "Theme..." : "Theme…", new KeyChord("T", KeyMods.None), OpenThemePicker));
        // K opens Key capture from Help, not from the panels: the entry is its route here.
        _actions.Add(new PanelAction("", "Key capture: what each key sends here", new KeyChord("K", KeyMods.None), OpenKeyCapture));
        _actions.Add(new PanelAction("Ctrl+Q", "Quit FileCat", new KeyChord("Q", KeyMods.Ctrl), OpenQuit));
        RefilterActions();
    }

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
    /// </summary>
    private void RefilterActions()
    {
        string typed = VisiblePage == Page.Actions ? _field.Text : "";
        _actionView = TerminalFuzzy.Filter(_actions, typed, action => action.KeyText + " " + action.Title);
        if (_actionsTyped?.Invoke(typed) is { } made) _actionView.Insert(0, made);
        _actionIndex = 0;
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
                    if (_actionView.Count == 0) return;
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
                    _status = "";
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
            frame.Put(4, 0, "Nothing here matches " + TerminalText.FieldEvidence(_field.Text) + ". Backspace widens it; Esc closes.",
                limit: _width, tone: FrameTone.Muted);
        for (int i = 0; i < rows && i + top < _actionView.Count; i++)
        {
            var action = _actionView[i + top];
            bool selected = i + top == _actionIndex;
            // A click chooses the entry; a double click invokes it, as Enter does (L-66).
            int clicked = i + top;
            ClickRow(4 + i, () => _actionIndex = clicked, () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
            // A chord the host keeps is not shown: the entry itself is its route (H-14).
            string keyText = Host.TakenChordsIn(action.KeyText).Any() ? "" : action.KeyText;
            // Each title is FileCat's own text or holds its evidence already (the name searched for N and P), so it is not
            // escaped again: a \ in that name showed doubled. The frame still escapes any control character.
            string line = (selected ? "> " : "  ") + keyText.PadRight(Math.Max(11, keyText.Length + 1)) + action.Title;
            // The chosen action is the panels' focus bar: in a secondary grey it looked disabled (the twelfth review).
            if (selected) frame.Focus = (0, 4 + i); // Where screen readers follow the focus (M-65).
            frame.Put(4 + i, 0, selected ? TerminalText.PadCell(TerminalText.Cell(line, _width), _width) : line, selected, _width);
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
            PutField(frame, 3, ShownPalette.Colon ? ":" : "Filter > ");
            return;
        }
        string hint = _actionsTyped is not null ? " Type to filter, or a line number " : " Type to filter ";
        // The rule around the hint is FileCat's own: ASCII where its glyphs are (M-66), so it is measured as drawn.
        string rule = TerminalGlyphs.Rule;
        frame.Put(3, 0, rule + hint + string.Concat(Enumerable.Repeat(rule, Math.Max(1, _width - 2 - TerminalText.Width(hint)))),
            limit: _width, tone: FrameTone.Muted);
    }

    private void DrawActions(TerminalFrame frame)
    {
        if (_actionsForPage)
        {
            // Ctrl+G: the page's own keys (H-14); vi's :, a page's palette (M-47).
            frame.Put(0, 0, "=^.^=  " + _actionsTitle, true, tone: FrameTone.Accent);
            frame.Put(1, 0, FitKeys(_width, "This page's keys. Enter sends the chosen one to the page, with its usual checks.",
                "This page's keys; Enter sends one to it."), limit: _width, tone: FrameTone.Muted);
            DrawActionFilter(frame);
            DrawActionRows(frame);
            frame.Put(_height - 1, 0, FitKeys(_width, "Type Filter   Enter Send to the page   Up/Down Choose   Esc Back",
                "Enter Send to the page   Up/Down Choose   Esc Back", "Enter Send  Up/Down Choose  Esc Back"), tone: FrameTone.Accent);
            return;
        }
        frame.Put(0, 0, "=^.^=  FILECAT / ACTIONS", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "ACTIVE  " + TerminalText.PathEvidence(DisplayPath(Active)), tone: FrameTone.Target);
        string focus = Active.MarkedCount > 0 ? $"{UiCount(Active.MarkedCount)} marked" +
            (Active.TryGetFocused(out var markedFocus) && markedFocus.Kind != EntryKind.Parent
                ? "  ·  focus " + TerminalText.NameEvidence(markedFocus.Name) : "") :
            Active.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent
                ? TerminalText.NameEvidence(entry.Name) : "folder actions";
        frame.Put(2, 0, FitKeys(_width, "On  " + focus + "   ·   Actions use the usual review and safety checks.",
            "On  " + focus + "  ·  Each action keeps its usual review.", "On  " + focus), limit: _width, tone: FrameTone.Muted);
        DrawActionFilter(frame);
        DrawActionRows(frame);
        bool filtered = _field.Text.Length > 0;
        frame.Put(_height - 2, 0, _actionView.Count == 0 ? $"None of {UiCount(_actions.Count)} matches" :
            $"{UiCount(_actionIndex + 1)} of {UiCount(_actionView.Count)}" +
            (filtered ? $" matching  ·  {UiCount(_actions.Count)} in all" : "  ·  Current provider and selection"), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Type Filter   Enter Run selected   Up/Down Choose   PgUp/PgDn Scroll   Esc Panels",
            "Enter Run  Up/Down Choose  PgUp/PgDn Scroll  Esc Panels",
            "Enter Run  Up/Down Choose  Esc Panels"), tone: FrameTone.Accent);
    }
}
