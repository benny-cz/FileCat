using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Search;

namespace FileCat.Terminal;

/// <summary>
/// Keys that reach FileCat on every host (H-14). Help, the key rows and the menus advertise only chords the detected host
/// passes on, and show a plain route where it takes one; Help and Quit work without F-keys (? and the C menu, Ctrl+Q
/// twice); Alt+1…Alt+0 act as F1…F10 where Alt arrives; on macOS Terminal, Shift sends Home, End, PgUp and PgDn; and
/// pages whose actions sit on F-keys or Alt chords beside a text field list them on Ctrl+G.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    internal static bool HelpReadabilityEnabled =>
#if FILECAT_TERMINAL_HELP_READABILITY
        true;
#else
        false;
#endif

    private TerminalHost? _host;
    private bool _hostSet, _hostKitty;

    /// <summary>The host the session runs in, read again once Terminal.Gui reports the kitty protocol; tests set one.</summary>
    internal TerminalHost Host
    {
        get
        {
            if (!_hostSet && (_host is null || _hostKitty != TerminalInput.KittyKeyboard))
            {
                _hostKitty = TerminalInput.KittyKeyboard;
                _host = TerminalHost.Current(_hostKitty);
            }
            return _host!;
        }
        set
        {
            _host = value;
            _hostSet = true;
        }
    }

    /// <summary>Help as an overlay, from ? or the Actions menu as from F1.</summary>
    private void OpenHelpPage()
    {
        if (VisiblePage == Page.Help) return;
        ShowHelpOverlay();
    }

    /// <summary>Help as an overlay, open at the section about the page it covers (M-49), with no search running.</summary>
    private void ShowHelpOverlay()
    {
        _helpOffset = 0;
        _helpOpenAt = HelpSectionFor(VisiblePage);
        _helpSearching = false;
        _helpMessage = null;
        _helpFoundLine = -1;
        PushOverlay(Page.Help);
    }

    /// <summary>The Help section about a page (M-49): F1 in disk usage opens at DISK USAGE, in the viewer at VIEWER.</summary>
    private static string HelpSectionFor(Page page) => page switch
    {
        Page.DiskUsage or Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.DiskUsageExporting => "DISK USAGE",
        Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo => "VIEWER",
        Page.SearchForm or Page.SearchResults => "FIND FILES",
        Page.BulkRename => "BULK RENAME",
        Page.LinkReview => "QUICK VIEW AND LINKS",
        Page.CompareForm or Page.Comparing or Page.SyncReview => "COMPARE DIRECTORIES",
        Page.FileDiff => "COMPARE FILES",
        Page.Checksums => "CHECKSUMS",
        Page.Review or Page.Capturing or Page.PackReview or Page.ExtractReview or Page.RemoteTransferReview => "REVIEWED TRANSFERS",
        Page.DeleteReview => OperatingSystem.IsWindows() ? "RECYCLE BIN / DELETE" : "TRASH / DELETE",
        Page.CreateItem => "CREATE FOLDER / EMPTY FILE",
        Page.UndoReview => "UNDO",
        Page.Operations or Page.OperationDetail or Page.Decision or Page.Interrupted or Page.CleanupConfirm => "OPERATIONS & RECOVERY",
        Page.ArchiveOpening or Page.ArchivePassword or Page.ArchiveRecovery => "ARCHIVES",
        Page.ArchiveEdit or Page.ArchiveFolder or Page.ArchiveDelete or Page.ArchiveAdd => "ARCHIVES",
        Page.RecoveryEvidence or Page.RecoverySearch or Page.DeviceScanReview => "DISK-IMAGE RECOVERY",
        Page.RemotePrompt or Page.RemoteMutationReview or Page.RemoteEdit or Page.WorkingSets => "REMOTE FOLDERS",
        Page.RetainedEdits => "EDITOR & SHELL",
        Page.Filter or Page.MarkMask or Page.PanelFind or Page.Location => "PROMPTS",
        Page.Properties or Page.HiddenData or Page.PermissionInspect or Page.PosixAclInspect or Page.DarwinAclInspect or
            Page.Actions or Page.HexEdit or Page.HexRecoveryList => "INSPECT & ACT",
        _ => "PANELS",
    };

    /// <summary>
    /// Finds the text sought in Help, ignoring case as the viewer does (M-49): forward from the line at the top (or the
    /// one after it, for n after /), or backward from the line above it (? and N), wrapping around; the matching line comes
    /// to the top and is marked.
    /// </summary>
    private void FindInHelp(bool forward, bool inclusive)
    {
        if (_helpPattern is not { Length: > 0 } pattern) { _helpMessage = "Press / to find text in this Help."; return; }
        var paragraphs = _helpParagraphs;
        bool Matches(int index) => paragraphs[index].Text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        int start = forward
            ? Array.FindIndex(paragraphs, paragraph => inclusive ? paragraph.Offset >= _helpOffset : paragraph.Offset > _helpOffset)
            : Array.FindLastIndex(paragraphs, paragraph => paragraph.Offset < _helpOffset);
        if (start < 0) start = forward ? 0 : paragraphs.Length - 1;
        for (int step = 0; step < paragraphs.Length; step++)
        {
            int index = forward ? (start + step) % paragraphs.Length : (start - step + paragraphs.Length) % paragraphs.Length;
            if (!Matches(index)) continue;
            bool wrapped = forward ? index < start : index > start;
            _helpOffset = _helpFoundLine = paragraphs[index].Offset;
            // After ? n goes on backward and N forward, as in the viewer (M-47).
            _helpMessage = $"Found {TerminalText.Evidence(pattern)}{(wrapped ? ", from the other end" : "")}." +
                (_helpSearchBackward ? "  n previous  N next" : "  n next  N previous");
            return;
        }
        _helpFoundLine = -1;
        _helpMessage = "Not in this Help: " + TerminalText.Evidence(pattern);
    }

    /// <summary>Text for Help and key rows as the host should show it.</summary>
    private string HostText(string text) => Host.Advertise(text);

    /// <summary>A key as the host delivered it, made into the key FileCat means, before any page sees it.</summary>
    private KeyChord FromHost(KeyChord key, ref string? text)
    {
        // The host names a digit key D0…D9 (TerminalKeyTranslation); a key file may name the digit alone.
        char? digit = key.Key.Length == 1 && char.IsAsciiDigit(key.Key[0]) ? key.Key[0]
            : key.Key.Length == 2 && key.Key[0] == 'D' && char.IsAsciiDigit(key.Key[1]) ? key.Key[1] : null;
        if ((key.Mods & KeyMods.Alt) != 0 && (digit is not null || key.Key.Length == 1 && char.IsAsciiLetter(key.Key[0])))
            Host.AltArrived = true;
        // Alt+1…Alt+0 act as F1…F10 where Alt arrives (as an Esc prefix or through the kitty protocol).
        if (key.Mods == KeyMods.Alt && digit is { } number)
        {
            text = null;
            return new KeyChord(number == '0' ? "F10" : "F" + number, KeyMods.None);
        }
        // Where macOS Terminal keeps Home, End, PgUp and PgDn for its scrollback, they reach FileCat with Shift.
        if (Host.IsTaken("Home") && key.Mods == KeyMods.Shift && key.Key is "Home" or "End" or "PageUp" or "PageDown")
            return new KeyChord(key.Key, KeyMods.None);
        return key;
    }

    /// <summary>
    /// The pages where ? opens Help: the panels and the list pages, none of which types text there. The viewer keeps ? for
    /// less's backward search (M-35); working sets take it as text while they ask for a set's name or the exact name that
    /// removes one; the Actions menu's filter takes it as text, and lists Help as an entry (core review round 2, #9).
    /// </summary>
    private bool QuestionMarkOpensHelp(Page page) => page is Page.Panels or Page.Operations or Page.OperationDetail or
        Page.Interrupted or Page.SearchResults or Page.RetainedEdits or Page.HexRecoveryList or
        Page.Sort or Page.DiskUsage or Page.FileDiff or Page.Checksums ||
        page == Page.WorkingSets && _workingSetMode is WorkingSetMode.List or WorkingSetMode.Items;

    /// <summary>
    /// The page-actions menu (Ctrl+G) of a page whose actions sit on F-keys or Alt chords beside a text field that rules
    /// out plain letters: each action with its key, and Enter sends that key to the page, so its own readiness checks, the
    /// question of C-01 and the typed words of M-44 still apply.
    /// </summary>
    private IReadOnlyList<(string Key, string Title, KeyChord Chord)>? PageActions(Page page) => page switch
    {
        Page.Review => ReviewPageActions(),
        Page.RemoteTransferReview => RemoteTransferPageActions(),
        Page.Viewer when HelpReadabilityEnabled && !_viewerInspectMode && !_viewerDash &&
            _viewerSearchStop is null && _viewerGoStop is null && !Host.IsTaken("Ctrl+G") =>
        [
            ("Shift+H", "Read viewer Help", new("H", KeyMods.Shift)),
            ("/", "Search forward", new("/", KeyMods.None)),
            ("?", "Search backward", new("?", KeyMods.None)),
            ("Esc", "Close the viewer", new("Escape", KeyMods.None)),
        ],
        Page.RemoteEdit or Page.ArchiveEdit =>
        [
            ("Enter", "Edit, or review the commit", new("Enter", KeyMods.None)),
            ("F4", "Open the editor", new("F4", KeyMods.None)),
            ("F5", "Save a separate copy", new("F5", KeyMods.None)),
            ("F8", "Review discarding the private copy", new("F8", KeyMods.None)),
            ("Esc", "Keep the edit and leave", new("Escape", KeyMods.None)),
        ],
        _ => null,
    };

    /// <summary>
    /// The copy, move, rename and duplicate review's keys, as <see cref="ReviewKey"/> takes them: the destination modes,
    /// hidden marks and root mappings only where the review maps roots into a destination (not a rename or a duplicate),
    /// the result folders only for a copy out of a result set, and verification and the rate limit only for a copy.
    /// </summary>
    private List<(string Key, string Title, KeyChord Chord)> ReviewPageActions()
    {
        static KeyChord Plain(string name) => new(name, KeyMods.None);
        bool maps = !_duplicateReview && !_renameReview;
        bool copy = _transferKind == JobKind.Copy;
        var actions = new List<(string Key, string Title, KeyChord Chord)>();
        if (maps)
        {
            actions.Add(("F2", "Destination mode: into folder or choose", Plain("F2")));
            actions.Add(("F3", "Use the exact name typed", Plain("F3")));
            actions.Add(("F4", "Include hidden marks or leave them out", Plain("F4")));
            if (copy && _draft is { SourceLocation: var source } && ResultSetProvider.IsResultSet(source))
                actions.Add(("F5", "Result folders: flat names or relative paths", Plain("F5")));
        }
        if (copy)
        {
            actions.Add(("F6", "Verification after copying", Plain("F6")));
            actions.Add(("F7", "Rate limit", Plain("F7")));
        }
        if (maps)
        {
            actions.Add(("Alt+Left", "The previous root's mapping", new("Left", KeyMods.Alt)));
            actions.Add(("Alt+Right", "The next root's mapping", new("Right", KeyMods.Alt)));
        }
        actions.Add(("Enter", "Start", Plain("Enter")));
        actions.Add(("F9", "Queue", Plain("F9")));
        actions.Add(("Esc", "Cancel", Plain("Escape")));
        return actions;
    }

    /// <summary>The server transfer review's keys, as <see cref="RemoteTransferKey"/> takes them (a move has no conflict rule or verification).</summary>
    private List<(string Key, string Title, KeyChord Chord)> RemoteTransferPageActions()
    {
        static KeyChord Plain(string name) => new(name, KeyMods.None);
        bool copy = _remoteTransfer is not { Kind: not JobKind.Copy };
        var actions = new List<(string Key, string Title, KeyChord Chord)>();
        if (copy) actions.Add(("F2", "Conflict rule", Plain("F2")));
        actions.Add(("F3", "Every root's source and destination", Plain("F3")));
        if (_remoteTransfer is { } review && review.Roots.Length > review.VisibleRoots)
            actions.Add(("F4", "Include hidden marks or leave them out", Plain("F4")));
        if (copy) actions.Add(("F6", "Verification after the transfer", Plain("F6")));
        actions.Add(("Enter", "Start", Plain("Enter")));
        actions.Add(("F9", "Queue", Plain("F9")));
        actions.Add(("Esc", "Cancel", Plain("Escape")));
        return actions;
    }

    private void OpenPageActions(IReadOnlyList<(string Key, string Title, KeyChord Chord)> actions) =>
        OpenCommandPalette("PAGE / ACTIONS",
        [
            .. actions.Select(action => new PanelAction(action.Key, action.Title, action.Chord, () => SendPageKey(action.Chord))),
            new PanelAction("F12", "Operations", new KeyChord("F12", KeyMods.None), OperationsFromPage),
        ]);

    /// <summary>
    /// Operations from a page's menu, as F12 pressed on the page: an overlay where F12 opens one, otherwise the page's own
    /// F12 (remote and archive edits close themselves first, and wait while they save a copy or discard, H-18).
    /// </summary>
    private void OperationsFromPage()
    {
        if (OperationsOverlayAllowed()) OpenOperations();
        else SendPageKey(new KeyChord("F12", KeyMods.None));
    }

    /// <summary>
    /// A key chosen in the page-actions menu, as if pressed on the page under it once the menu closed. It is the person's
    /// own choice, so it skips the 250 ms start; the page's readiness checks, its question and its typed words still apply
    /// (C-01).
    /// </summary>
    private void SendPageKey(KeyChord key)
    {
        NoteReadiness();
        _entries[^1].GuardUntil = 0;
        if (!GuardSubmittingKey(key)) DispatchPageKey(key, null);
    }

    /// <summary>Help's paragraphs about the keys of this host, before the key atlas.</summary>
    private IEnumerable<(string Text, FrameTone Tone)> HostHelpParagraphs()
    {
        yield return ("THIS TERMINAL", FrameTone.Accent);
        // Ctrl+G only where the host leaves it (Zellij keeps it): a row with no key read "lists a review's F-key actions",
        // and the sentence "list them on ." (review round 2).
        bool pageActions = !Host.IsTaken("Ctrl+G");
        foreach (var row in HelpTable([("?", "opens this Help on the panels and on lists"), ("C", "opens the Actions menu"),
            ("Ctrl+J", "opens Operations"), ("Ctrl+Q twice", "quits"), .. pageActions ? [("Ctrl+G", "lists a review's F-key actions")] : Array.Empty<(string, string)>()]))
            yield return row;
        yield return ("Without F-keys: ? opens this Help on the panels and on lists; C opens the Actions menu, which also " +
            "holds Help, Key capture, Operations and Quit; Ctrl+J opens Operations; Ctrl+Q twice quits." +
            (pageActions ? " Review pages whose actions sit on F-keys list them on Ctrl+G." : ""), FrameTone.Default);
        if (!Host.IsTaken("Alt+1"))
            yield return ("Alt+1…Alt+0 act as F1…F10 where your terminal sends Alt.", FrameTone.Default);
        yield return (Host.Known
            ? $"Detected: {Host.Name}. Keys it keeps for itself show here as their plain routes; K in Help (Key capture) lists them."
            : "No terminal was identified (as over SSH): if a key named here does not arrive, its plain route works everywhere: " +
              "? Help, Ctrl+Q twice Quit, Ctrl+J Operations, C the Actions menu, . and , tabs, [ and ] Back/Forward, O sort, " +
              "F Find, Backspace Parent.", FrameTone.Muted);
        if (Host.OptionTypesCharacters && !Host.AltArrived)
            yield return ("This terminal sends characters for Option, so Alt chords do not arrive: set \"Use Option as Meta key\" " +
                "(Terminal) or Option as \"Esc+\" (iTerm2), or use the plain routes shown.", FrameTone.Warning);
        if (Host.IsTaken("Home"))
            yield return ("Shift+Home, Shift+End, Shift+PgUp and Shift+PgDn reach FileCat where macOS Terminal keeps those keys " +
                "for its scrollback: press them with Shift.", FrameTone.Default);
    }
}
