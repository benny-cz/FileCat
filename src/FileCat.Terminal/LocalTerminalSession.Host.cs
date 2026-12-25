using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Search;

namespace FileCat.Terminal;

/// <summary>
/// Keys that reach FileCat on every host (H-14). Help, the key rows and the menus advertise only chords the detected host
/// passes on, and show a plain route where it takes one; Help and Quit work without F-keys (? and the C menu, Ctrl+Q
/// twice); Alt+1…Alt+0 act as F1…F10 where Alt arrives; on macOS Terminal, Shift sends Home, End, PgUp and PgDn; and
/// the panels' Actions menu opens with Ctrl+G too, and pages whose actions sit on F-keys or Alt chords beside a text field
/// list them on it.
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
    private static HelpSection HelpSectionFor(Page page) => page switch
    {
        Page.DiskUsage or Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.DiskUsageExporting => HelpSection.DiskUsage,
        Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo => HelpSection.Viewer,
        Page.SearchForm or Page.SearchResults => HelpSection.FindFiles,
        Page.BulkRename => HelpSection.BulkRename,
        Page.LinkReview => HelpSection.QuickViewAndLinks,
        Page.CompareForm or Page.Comparing or Page.SyncReview => HelpSection.CompareDirectories,
        Page.FileDiff => HelpSection.CompareFiles,
        Page.Checksums => HelpSection.Checksums,
        Page.Review or Page.Capturing or Page.PackReview or Page.ExtractReview or Page.RemoteTransferReview => HelpSection.ReviewedTransfers,
        Page.DeleteReview => HelpSection.Delete,
        Page.CreateItem => HelpSection.CreateItems,
        Page.UndoReview => HelpSection.Undo,
        Page.Operations or Page.OperationDetail or Page.Decision or Page.Interrupted or Page.CleanupConfirm => HelpSection.OperationsAndRecovery,
        Page.ArchiveOpening or Page.ArchivePassword or Page.ArchiveRecovery => HelpSection.Archives,
        Page.ArchiveEdit or Page.ArchiveFolder or Page.ArchiveDelete or Page.ArchiveAdd => HelpSection.Archives,
        Page.RecoveryEvidence or Page.RecoverySearch or Page.DeviceScanReview => HelpSection.DiskImageRecovery,
        Page.RemotePrompt or Page.RemoteMutationReview or Page.RemoteEdit or Page.WorkingSets => HelpSection.RemoteFolders,
        Page.RetainedEdits => HelpSection.EditorAndShell,
        Page.Filter or Page.MarkMask or Page.PanelFind or Page.Location => HelpSection.Prompts,
        Page.Properties or Page.HiddenData or Page.PermissionInspect or Page.PosixAclInspect or Page.DarwinAclInspect or
            Page.Actions or Page.HexEdit or Page.HexRecoveryList => HelpSection.InspectAndAct,
        _ => HelpSection.Panels,
    };

    /// <summary>
    /// Finds the text sought in Help, ignoring case as the viewer does (M-49): forward from the line at the top (or the
    /// one after it, for n after /), or backward from the line above it (? and N), wrapping around; the matching line comes
    /// to the top and is marked.
    /// </summary>
    private void FindInHelp(bool forward, bool inclusive)
    {
        if (_helpPattern is not { Length: > 0 } pattern) { _helpMessage = SessionMsg.PressToFindTextThisHelpText; return; }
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
            var sought = TerminalEvidence.OutsideText(pattern);
            _helpMessage = Fmt.Gap(wrapped ? SessionMsg.FoundInHelpFromOtherEndText(sought) : SessionMsg.FoundInHelpText(sought),
                (_helpSearchBackward ? SessionMsg.FindAgainBackwardKeys() : SessionMsg.FindAgainForwardKeys())[^1]);
            return;
        }
        _helpFoundLine = -1;
        _helpMessage = SessionMsg.NotInThisHelpText(TerminalEvidence.OutsideText(pattern));
    }

    /// <summary>A key as this host shows it: by its route where the host takes the key itself.</summary>
    private LocalizedText HostKey(KeyChord key) =>
        (Host.IsTaken(key) ? Host.Route(key, CommandLineOn ? MenuChord : null) : null) ?? LocalizedText.Of(MessageArg.Key(key));

    /// <summary>Text for Help and key rows as the host should show it.</summary>
    private TextSegments HostText(LocalizedText text) => HostText(text.ToSegments());

    private TextSegments HostText(TextSegments text) => Host.Advertise(text, CommandLineOn ? MenuChord : null);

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
    private IReadOnlyList<(KeyChord Key, LocalizedText Title)>? PageActions(Page page) => page switch
    {
        Page.Review => ReviewPageActions(),
        Page.RemoteTransferReview => RemoteTransferPageActions(),
        Page.Viewer when HelpReadabilityEnabled && !_viewerInspectMode && !_viewerDash &&
            _viewerSearchStop is null && _viewerGoStop is null && !Host.IsTaken("Ctrl+G") =>
        [
            (new("H", KeyMods.Shift), SessionMsg.ReadViewerHelpText),
            (new("/", KeyMods.None), SessionMsg.SearchForwardText),
            (new("?", KeyMods.None), SessionMsg.SearchBackwardText),
            (Plain("Escape"), SessionMsg.CloseViewerText),
        ],
        Page.RemoteEdit or Page.ArchiveEdit =>
        [
            (Plain("Enter"), SessionMsg.EditOrReviewCommitText),
            (Plain("F4"), SessionMsg.OpenEditorText),
            (Plain("F5"), SessionMsg.SaveSeparateCopyText),
            (Plain("F8"), SessionMsg.ReviewDiscardingPrivateCopyText),
            (Plain("Escape"), SessionMsg.KeepEditLeaveText),
        ],
        _ => null,
    };

    /// <summary>
    /// The copy, move, rename and duplicate review's keys, as <see cref="ReviewKey"/> takes them: the destination modes,
    /// hidden marks and root mappings only where the review maps roots into a destination (not a rename or a duplicate),
    /// the result folders only for a copy out of a result set, and verification and the rate limit only for a copy.
    /// </summary>
    private List<(KeyChord Key, LocalizedText Title)> ReviewPageActions()
    {
        bool maps = !_duplicateReview && !_renameReview;
        bool copy = _transferKind == JobKind.Copy;
        var actions = new List<(KeyChord Key, LocalizedText Title)>();
        if (maps)
        {
            actions.Add((Plain("F2"), SessionMsg.DestinationModeIntoFolderChooseText));
            actions.Add((Plain("F3"), SessionMsg.UseExactNameTypedText));
            actions.Add((Plain("F4"), SessionMsg.IncludeHiddenMarksLeaveThemOutText));
            if (copy && _draft is { SourceLocation: var source } && ResultSetProvider.IsResultSet(source))
                actions.Add((Plain("F5"), SessionMsg.ResultFoldersFlatNamesRelativePathsText));
        }
        if (copy)
        {
            actions.Add((Plain("F6"), SessionMsg.VerificationAfterCopyingText));
            actions.Add((Plain("F7"), SessionMsg.RateLimitText));
        }
        if (maps)
        {
            actions.Add((new("Left", KeyMods.Alt), SessionMsg.PreviousRootsMappingText));
            actions.Add((new("Right", KeyMods.Alt), SessionMsg.NextRootsMappingText));
        }
        actions.Add((Plain("Enter"), SessionMsg.StartReviewedText));
        actions.Add((Plain("F9"), SessionMsg.QueueText));
        actions.Add((Plain("Escape"), SessionMsg.CancelReviewText));
        return actions;
    }

    /// <summary>The server transfer review's keys, as <see cref="RemoteTransferKey"/> takes them (a move has no conflict rule or verification).</summary>
    private List<(KeyChord Key, LocalizedText Title)> RemoteTransferPageActions()
    {
        bool copy = _remoteTransfer is not { Kind: not JobKind.Copy };
        var actions = new List<(KeyChord Key, LocalizedText Title)>();
        if (copy) actions.Add((Plain("F2"), SessionMsg.ConflictRuleText));
        actions.Add((Plain("F3"), SessionMsg.EveryRootsSourceDestinationText));
        if (_remoteTransfer is { } review && review.Roots.Length > review.VisibleRoots)
            actions.Add((Plain("F4"), SessionMsg.IncludeHiddenMarksLeaveThemOutText));
        if (copy) actions.Add((Plain("F6"), SessionMsg.VerificationAfterTransferText));
        actions.Add((Plain("Enter"), SessionMsg.StartReviewedText));
        actions.Add((Plain("F9"), SessionMsg.QueueText));
        actions.Add((Plain("Escape"), SessionMsg.CancelReviewText));
        return actions;
    }

    private void OpenPageActions(IReadOnlyList<(KeyChord Key, LocalizedText Title)> actions) =>
        OpenCommandPalette(SessionMsg.PageActionsText,
        [
            .. actions.Select(action => new PanelAction(action.Key.ToInvariantString(), action.Title, action.Key, () => SendPageKey(action.Key))),
            new PanelAction("F12", SessionMsg.OperationsText, new KeyChord("F12", KeyMods.None), OperationsFromPage),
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
    private IEnumerable<HelpParagraph> HostHelpParagraphs()
    {
        yield return HelpSection.ThisTerminal;
        // Ctrl+G only where the host leaves it (Zellij keeps it): a row with no key read "lists a review's F-key actions",
        // and the sentence "list them on ." (review round 2).
        bool pageActions = !Host.IsTaken("Ctrl+G");
        KeyChord menu = Plain(CommandLineOn ? ":" : "C");
        yield return HelpRow("?", SessionMsg.OpensThisHelpPanelsListsText);
        yield return HelpRow(KeyCell(menu), SessionMsg.OpensActionsMenuText);
        yield return HelpRow("Ctrl+J", SessionMsg.OpensOperationsText);
        yield return HelpRow(SessionMsg.KeyThatQuitsText(Host.QuitRoutes), SessionMsg.QuitsText);
        if (pageActions) yield return HelpRow("Ctrl+G", SessionMsg.OpensActionsMenuTooReviewItsText);
        yield return (Fmt.Sentences(SessionMsg.WithoutFKeysText(Host.QuitRoutes, menu),
            pageActions ? SessionMsg.CtrlGOpensMenuListsFKeysText() : null), FrameTone.Default);
        if (!Host.IsTaken("Alt+1"))
            yield return (SessionMsg.AltDigit1AltDigit0ActAsF1F10Text(), FrameTone.Default);
        yield return (Host.Known ? SessionMsg.DetectedTerminalKeepsKeysText(Host.Name)
            : CommandLineOn ? SessionMsg.NoTerminalIdentifiedLineOpenText(Host.QuitRoutes)
            : SessionMsg.NoTerminalIdentifiedText(Host.QuitRoutes), FrameTone.Muted);
        if (Host.OptionTypesCharacters && !Host.AltArrived)
            yield return (SessionMsg.ThisTerminalSendsCharactersOptionSoText(), FrameTone.Warning);
        if (Host.IsTaken("Home"))
            yield return (SessionMsg.ShiftHomeShiftEndShiftPgUpShiftPgDnReachFileCatText(), FrameTone.Default);
    }
}
