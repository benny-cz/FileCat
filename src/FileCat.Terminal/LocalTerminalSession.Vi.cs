using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// Vi keys and the movement keys of terminal-keys.json (M-47). One translation in front of every page: on a page that takes
/// no typed text, a movement chord becomes the key that page already handles (j Down, k Up, h and l the parent and the open
/// folder on the panels and in disk usage, gg Home, G End, Ctrl+D and Ctrl+U half a page), so the pages keep their own
/// handlers. With <c>"navigation": "vi"</c> vi's own keys act too: / finds a name on the panels and n and N repeat it, q
/// closes a viewer, a list, Help or a dialog, and : opens the command palette. Where a page takes typed text, every letter
/// is text. Letters match the character typed: g is the top and G the end, n the next match and N the previous.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>Whether the key file turned vi's keys on (<c>"navigation": "vi"</c>).</summary>
    private readonly bool _viKeys;

    /// <summary>The movement chords: vi's in vi mode, and those the key file gave.</summary>
    private readonly TerminalMoves _moves = TerminalMoves.None;

    /// <summary>The first of two keys (g of gg), waiting on the page it was pressed on.</summary>
    private (KeyChord Key, Page Page)? _movePending;

    /// <summary>Why a vi key did nothing on the Decision page, until the next key.</summary>
    private LocalizedText? _decisionViNote;

    /// <summary>What vi keys and movement chords do on a page.</summary>
    [Flags]
    private enum ViActs
    {
        None = 0,
        /// <summary>Up, Down, PgUp and PgDn.</summary>
        Lines = 1,
        /// <summary>Left and right as the arrows.</summary>
        Sides = 2,
        /// <summary>Left and right as the parent and the open folder (Backspace and Enter).</summary>
        Folders = 4,
        /// <summary>The top and the end (Home and End).</summary>
        Ends = 8,
        /// <summary>Half a page.</summary>
        HalfPages = 16,
        /// <summary>q closes, as Esc does (vi mode).</summary>
        Close = 32,
        /// <summary>/ finds a name, n and N repeat it (vi mode, the panels).</summary>
        Find = 64,
        /// <summary>: opens the command palette (vi mode).</summary>
        Palette = 128,
        /// <summary>The page's letters answer a question: j and k, vi's motions, answer nothing (vi mode).</summary>
        Answers = 256,
    }

    /// <summary>
    /// What vi keys and movement chords do on <paramref name="page"/>; nothing on a page that takes typed text, so there
    /// every letter is text. The viewer's j, k, g, G, n, N, / and ? are its own (less's, M-35).
    /// </summary>
    private ViActs ViActsOn(Page page) => page switch
    {
        Page.Panels => ViActs.Lines | ViActs.Folders | ViActs.Ends | ViActs.HalfPages | ViActs.Find | ViActs.Palette,
        Page.Viewer when _viewerInspectMode => ViActs.Lines | ViActs.Sides | ViActs.Ends | ViActs.Close,
        Page.Viewer => ViActs.Lines | ViActs.Sides | ViActs.Ends | ViActs.HalfPages | ViActs.Palette,
        Page.DiskUsage => ViActs.Lines | ViActs.Folders | ViActs.Ends | ViActs.HalfPages | ViActs.Close | ViActs.Palette,
        Page.Help when !_helpSearching => ViActs.Lines | ViActs.Sides | ViActs.Ends | ViActs.HalfPages | ViActs.Close,
        Page.Operations => ViActs.Lines | ViActs.Ends | ViActs.Close,
        Page.OperationDetail =>
            ViActs.Lines | ViActs.Sides | ViActs.Ends | ViActs.HalfPages | ViActs.Close | ViActs.Palette,
        Page.Interrupted => ViActs.Lines | ViActs.Sides | ViActs.Close,
        Page.SearchResults or Page.RetainedEdits or Page.HexRecoveryList =>
            ViActs.Lines | ViActs.Ends | ViActs.HalfPages | ViActs.Close,
        Page.WorkingSets when _workingSetMode is WorkingSetMode.List or WorkingSetMode.Items =>
            ViActs.Lines | ViActs.Ends | ViActs.HalfPages | ViActs.Close,
        // File diff steps hunks with its own J and K.
        Page.FileDiff => ViActs.Sides | ViActs.Ends | ViActs.Close,
        Page.HexRecoveryDetail when _hexRecovery is { Word: null } => ViActs.Lines | ViActs.Close,
        Page.Properties or Page.HiddenData or Page.PermissionInspect or Page.PosixAclInspect or Page.DarwinAclInspect or
            Page.RegistryEvidence or Page.RecoveryEvidence or Page.RecoverySearch or Page.FullNames => ViActs.Lines | ViActs.Close,
        Page.Quit or Page.Sort => ViActs.Close,
        // The hotlist (I-07) is a list: its A, D and 1-9 stay its own.
        Page.Hotlist => ViActs.Lines | ViActs.Ends | ViActs.HalfPages | ViActs.Close,
        Page.Decision when !_decisionAsking => ViActs.Close | ViActs.Answers,
        _ => ViActs.None,
    };

    /// <summary>
    /// The translation in front of the page's own keys. True when it took the key (the first of two keys, a vi key with
    /// nothing to do here, or the palette it opened); otherwise <paramref name="key"/> is what the page gets, as many
    /// times as <paramref name="repeat"/> says.
    /// </summary>
    private bool TakeViKey(ref KeyChord key, ref string? text, out int repeat)
    {
        repeat = 1;
        Page page = VisiblePage;
        var pending = _movePending;
        _movePending = null;
        _decisionViNote = null;
        ViActs acts = ViActsOn(page);
        if (acts == ViActs.None) return false;
        var chord = TerminalMoves.Normalize(key, text);
        bool Moves(TerminalMove move) => HasMove(acts, move);
        TerminalMove? found = null;
        if (pending is { } first && first.Page == page && _moves.Pair(first.Key, chord) is { } pair && Moves(pair)) found = pair;
        // The first of two keys waits, except in the viewer, whose letters act at once as in less (g is its top).
        else if (page != Page.Viewer && _moves.Starts(chord, Moves))
        {
            _movePending = (chord, page);
            return true;
        }
        else if (_moves.Single(chord) is { } single && Moves(single)) found = single;
        if (found is { } move)
        {
            (key, repeat) = MoveKey(page, acts, move);
            text = null;
            return false;
        }
        return _viKeys && ViOwnKey(page, acts, ref key, ref text);
    }

    /// <summary>Whether a page whose keys act as <paramref name="acts"/> says has this movement.</summary>
    private static bool HasMove(ViActs acts, TerminalMove move) => move switch
    {
        TerminalMove.Up or TerminalMove.Down or TerminalMove.PageUp or TerminalMove.PageDown => acts.HasFlag(ViActs.Lines),
        TerminalMove.Left or TerminalMove.Right => (acts & (ViActs.Sides | ViActs.Folders)) != 0,
        TerminalMove.Top or TerminalMove.Bottom => acts.HasFlag(ViActs.Ends),
        _ => acts.HasFlag(ViActs.HalfPages),
    };

    /// <summary>
    /// Whether a letter, in the case it is typed in, is one of vi's keys or a movement on this page. The key that types it does
    /// nothing under a layout of another script: the page's own command of that letter is not what a person means who has vi
    /// keys (K keeps both files, and vi's k answers no question).
    /// </summary>
    private bool IsViLetter(Page page, char letter)
    {
        ViActs acts = ViActsOn(page);
        if (acts == ViActs.None) return false;
        var chord = TerminalMoves.Normalize(Plain(char.ToUpperInvariant(letter).ToString()), letter.ToString());
        if (_moves.Single(chord) is { } move && HasMove(acts, move) || _moves.Starts(chord, start => HasMove(acts, start))) return true;
        return _viKeys && letter switch
        {
            'q' => acts.HasFlag(ViActs.Close),
            'n' or 'N' or 'H' => acts.HasFlag(ViActs.Find),
            'j' or 'k' => acts.HasFlag(ViActs.Answers),
            _ => false,
        };
    }

    /// <summary>The key a movement is on this page, and how many times it is pressed (half a page is the line key repeated).</summary>
    private (KeyChord Key, int Repeat) MoveKey(Page page, ViActs acts, TerminalMove move)
    {
        bool folders = acts.HasFlag(ViActs.Folders);
        return move switch
        {
            TerminalMove.Up => (Plain("Up"), 1),
            TerminalMove.Down => (Plain("Down"), 1),
            TerminalMove.Left => (Plain(folders ? "Back" : "Left"), 1),
            TerminalMove.Right => (Plain(folders ? "Enter" : "Right"), 1),
            TerminalMove.Top => (Plain("Home"), 1),
            TerminalMove.Bottom => (Plain("End"), 1),
            TerminalMove.PageUp => (Plain("PageUp"), 1),
            TerminalMove.PageDown => (Plain("PageDown"), 1),
            // The viewer has less's half pages, d and u.
            TerminalMove.HalfPageUp when page == Page.Viewer => (Plain("U"), 1),
            TerminalMove.HalfPageDown when page == Page.Viewer => (Plain("D"), 1),
            TerminalMove.HalfPageUp => (Plain("Up"), HalfPageRows(page)),
            _ => (Plain("Down"), HalfPageRows(page)),
        };
    }

    /// <summary>Half of the rows a page moves by on PgDn, at least one.</summary>
    private int HalfPageRows(Page page) => Math.Max(1, page switch
    {
        Page.Panels => EntryRows(Active),
        Page.DiskUsage => _usage is { ShowProblems: true } ? Math.Max(1, _height - 5) : UsagePageRows,
        Page.Help => Math.Max(1, _height - 7),
        Page.OperationDetail => Math.Max(1, _height - 12),
        Page.SearchResults => Math.Max(1, _height - 6),
        Page.WorkingSets or Page.HexRecoveryList => Math.Max(1, _height - 7),
        Page.RetainedEdits => Math.Max(1, _height - 13),
        Page.Hotlist => Math.Max(1, _height - 7),
        _ => 2,
    } / 2);

    /// <summary>Vi's own keys (vi mode): q, / n N on the panels, : and the letters it keeps from answering a question.</summary>
    private bool ViOwnKey(Page page, ViActs acts, ref KeyChord key, ref string? text)
    {
        // q closes a viewer, a list, Help or a dialog, as Esc does, as in less and vim.
        if (acts.HasFlag(ViActs.Close) && TerminalInput.TypesLetter(key, text, 'q'))
        {
            key = new KeyChord("Escape", KeyMods.None);
            text = null;
            return false;
        }
        if (acts.HasFlag(ViActs.Find))
        {
            // / is vi's search: the S prompt, which jumps to a name as it is typed (M-48); n repeats it, N goes back.
            KeyChord? find = TerminalInput.Produces(key, text, "/") ? new KeyChord("S", KeyMods.None)
                : TerminalInput.TypesLetter(key, text, 'n') ? new KeyChord("N", KeyMods.None)
                : TerminalInput.TypesLetter(key, text, 'N') ? new KeyChord("P", KeyMods.None) : null;
            if (find is { } replaced)
            {
                key = replaced;
                text = null;
                return false;
            }
            // H was Checksums; h goes up a folder now, and Checksums are in the palette.
            if (TerminalInput.TypesLetter(key, text, 'H'))
            {
                _status = ViewersMsg.ViKeysHGoesUpFolderText;
                return true;
            }
        }
        // j and k never answer a question (K keeps both, J makes a junction): a vi motion pressed out of habit answers nothing.
        if (acts.HasFlag(ViActs.Answers) && (TerminalInput.TypesLetter(key, text, 'j') || TerminalInput.TypesLetter(key, text, 'k')))
        {
            _decisionViNote = ViewersMsg.ViKeysJKAnswerNothingText();
            return true;
        }
        // : opens the command palette, once the terminal is large enough for it; the viewer's : is its go-to prompt below that.
        if (acts.HasFlag(ViActs.Palette) && TerminalInput.Produces(key, text, ":") && CanAccept)
        {
            if (page == Page.Panels)
            {
                // The panels' palette is the Actions menu, opened as C opens it; its filter reads as a : line.
                key = new KeyChord("C", KeyMods.None);
                text = ":";
                return false;
            }
            return OpenPalette(page);
        }
        return false;
    }

    /// <summary>The command palette of a page other than the panels (vi's :), with what vi's keys took from it.</summary>
    private bool OpenPalette(Page page)
    {
        switch (page)
        {
            case Page.Viewer when _viewer is { } viewer:
                OpenViewerPalette(viewer);
                return true;
            case Page.DiskUsage when _usage is { } run:
                var usage = new List<PanelAction>
                {
                    new("l", ViewersMsg.OpenFocusedFolderText, Plain("Enter")),
                    new("h", ViewersMsg.GoUpFolderText, Plain("Back")),
                    // G is the end in vi mode: going to the item is here.
                    new("", ViewersMsg.GoToThisItemPanelGText(), Plain("G")),
                    new("M", ViewersMsg.SwitchMeasureText, Plain("M")),
                    // The table's orders and groups, its removal review and the kept analyses (I-04, I-05).
                    new("N", ViewersMsg.OrderByNameAgainReversesText, Plain("N")),
                    new("S", ViewersMsg.OrderBySizeAgainReversesText, Plain("S")),
                    new("F", ViewersMsg.OrderByFileCountAgainReversesText, Plain("F")),
                    new("T", ViewersMsg.OrderByModificationTimeAgainReversesText, Plain("T")),
                    new("P", ViewersMsg.GroupFilesByExtensionTypeAgeText, Plain("P")),
                };
                if (run.Group == UsageGroup.None) usage.Add(new("D", ViewersMsg.ReviewMovingFocusedItemToBinText, Plain("D")));
                if (_keptUsages.Count > 0)
                {
                    usage.Add(new("]", ViewersMsg.NextKeptAnalysisText, Plain("]")));
                    usage.Add(new("[", ViewersMsg.PreviousKeptAnalysisText, Plain("[")));
                }
                if (run.Finished) usage.Add(new("R", ViewersMsg.ReadFolderShownAgainText, Plain("R")));
                else usage.Add(new("C", ViewersMsg.StopScanKeepingWhatItReadText, Plain("C")));
                usage.Add(new("I", ViewersMsg.UnreadBoundaryItemsText, Plain("I")));
                usage.Add(new("E", ViewersMsg.ExportReportText, Plain("E")));
                usage.Add(new("X", ViewersMsg.DiscardAnalysisText, Plain("X")));
                usage.Add(new("q", ViewersMsg.BackToPanelsKeepingAnalysisText, Plain("Escape")));
                OpenCommandPalette(ViewersMsg.DiskUsageCommandsText, [.. usage.Select(SentToPage)], colon: true);
                return true;
            case Page.OperationDetail when _operationDetailJob is not null:
                var detail = new List<PanelAction>();
                if (_operationIssues) detail.Add(new("", ViewersMsg.GoToThisIssuesItemPanelText(), Plain("G")));
                detail.Add(new("R", ViewersMsg.ShowRootsText, Plain("R")));
                detail.Add(new("I", ViewersMsg.ShowIssuesText, Plain("I")));
                detail.Add(new("q", ViewersMsg.BackToOperationsText, Plain("Escape")));
                OpenCommandPalette(ViewersMsg.JobDetailsCommandsText, [.. detail.Select(SentToPage)], colon: true);
                return true;
        }
        return false;
    }

    /// <summary>A key without a modifier.</summary>
    private static KeyChord Plain([Technical] string name) => new(name, KeyMods.None);

    /// <summary>An entry whose Enter sends its own key to the page under the palette, with the page's checks.</summary>
    private PanelAction SentToPage(PanelAction entry) => entry with { Run = () => SendPageKey(entry.Key) };

    /// <summary>
    /// The viewer's palette (vi's :): its keys by name, and a line or byte typed in it goes there, as :120 does in vim.
    /// Each entry sends the viewer's own key, so the viewer's own checks apply.
    /// </summary>
    private void OpenViewerPalette(TerminalContentViewer viewer)
    {
        PanelAction Send([Technical] string keyText, LocalizedText title, params (KeyChord Key, string? Text)[] keys) =>
            new(keyText, title, keys[0].Key, () => { foreach (var (key, text) in keys) DispatchPageKey(key, text); });
        var entries = new List<PanelAction>
        {
            new(":", ViewersMsg.GoToLineByteOffsetText, Plain("Escape"), () => { _field.Set("", 64); _page = Page.ViewerGoTo; }),
            new("/", ViewersMsg.SearchForwardText, Plain("Escape"), () => { _viewerPromptBackward = false; _field.Set("", 256); _page = Page.ViewerSearch; }),
            new("?", ViewersMsg.SearchBackwardText, Plain("Escape"), () => { _viewerPromptBackward = true; _field.Set("", 256); _page = Page.ViewerSearch; }),
            Send("n", ViewersMsg.RepeatSearchText, (new("N", KeyMods.None), "n")),
            Send("N", ViewersMsg.RepeatSearchOtherWayText, (new("N", KeyMods.Shift), "N")),
            Send("g", ViewersMsg.GoToTopText, (new("G", KeyMods.None), "g")),
            Send("G", ViewersMsg.GoToEndText, (new("G", KeyMods.Shift), "G")),
            Send("F", ViewersMsg.FollowEndGrowingFileText, (new("F", KeyMods.Shift), "F")),
        };
        if (!viewer.Hex)
        {
            entries.Add(Send("-S", ViewersMsg.WrapPanLongLinesText, (new("-", KeyMods.None), "-"), (new("S", KeyMods.Shift), "S")));
            entries.Add(Send("-N", ViewersMsg.ShowHideLineNumbersText, (new("-", KeyMods.None), "-"), (new("N", KeyMods.Shift), "N")));
            entries.Add(Send("-x", ViewersMsg.ChangeTabStopsText, (new("-", KeyMods.None), "-"), (new("X", KeyMods.None), "x")));
            entries.Add(Send("C", ViewersMsg.MarkTabsStopMarkingThemText, (new("C", KeyMods.None), null)));
        }
        entries.Add(Send("-M", ViewersMsg.MinimalViewOneStatusRowBackText, (new("-", KeyMods.None), "-"), (new("M", KeyMods.Shift), "M")));
        entries.Add(Send("Tab", viewer.Hex ? ViewersMsg.ShowAsTextText : ViewersMsg.ShowAsHexText, (new("Tab", KeyMods.None), null)));
        entries.Add(Send("F8", ViewersMsg.ChangeTextEncodingText, (new("F8", KeyMods.None), null)));
        entries.Add(Send("I", ViewersMsg.StaticFactsAboutHeldFileText, (new("I", KeyMods.None), null)));
        entries.Add(Send("R", ViewersMsg.CheckHeldFileAgainText, (new("R", KeyMods.None), null)));
        entries.Add(Send("q", ViewersMsg.CloseViewerText, (new("Q", KeyMods.None), "q")));
        OpenCommandPalette(ViewersMsg.ViewerCommandsText, entries, typed =>
            ViewerTarget(typed, viewer.Hex) is { } target && ReferenceEquals(_viewer, viewer)
                ? new PanelAction("Enter", target.ByteOffset ? ViewersMsg.GoToByteTargetText(target.Value) : ViewersMsg.GoToLineCountText(target.Value),
                    Plain("Enter"), () => GoToViewerTarget(viewer, target))
                : null, colon: true);
    }

    /// <summary>
    /// A place typed in the viewer's go-to prompt or palette: a line (120), a decimal byte (@4096) or a hex byte (0x1000);
    /// in hex view every number is a byte. Null when the text is none of these.
    /// </summary>
    private static (long Value, bool ByteOffset)? ViewerTarget(string typed, bool hex)
    {
        string value = typed.Trim();
        bool prefixedHex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        bool byteOffset = prefixedHex || value.StartsWith('@') || hex;
        string number = prefixedHex ? value[2..] : value.StartsWith('@') ? value[1..] : value;
        if (number.Length == 0 || !long.TryParse(number, prefixedHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out long target) || target < (byteOffset ? 0 : 1))
            return null;
        return (target, byteOffset);
    }

    /// <summary>Go to a line or byte in the viewer, as the go-to prompt's Enter does.</summary>
    private void GoToViewerTarget(TerminalContentViewer viewer, (long Value, bool ByteOffset) target)
    {
        if (!ReferenceEquals(_viewer, viewer)) return;
        if (target.ByteOffset)
        {
            if (target.Value > viewer.Length) _viewerMessage = SessionMsg.ByteBeyondEndOfViewedText(_viewerSubject);
            else { viewer.Jump(target.Value); _viewerMessage = ViewersMsg.ByteOffsetTargetText(target.Value); }
        }
        else StartViewerLineGoTo(viewer, target.Value);
    }

    /// <summary>The palette of a page (vi's :) or its F-key actions (Ctrl+G): the Actions overlay with this page's entries.</summary>
    private void OpenCommandPalette(LocalizedText title, IReadOnlyList<PanelAction> entries, Func<string, PanelAction?>? typed = null,
        bool colon = false)
    {
        PushPalette(new Palette { Title = title, Typed = typed, ForPage = true, Colon = colon }).Actions.AddRange(entries);
        RefilterActions();
    }

    /// <summary>vi's keys, for Help to name while none are bound.</summary>
    private static readonly TerminalMoves ViDefaultMoves = new(vi: true, overrides: null, keymap: null);

    /// <summary>
    /// Help's VI KEYS table (M-47): the movement keys as they are bound now, or vi's while none is, then vi's own keys.
    /// Without vi keys it starts with the entry that turns them on.
    /// </summary>
    private List<HelpParagraph> ViHelpRows()
    {
        var moves = _viKeys || _moves.Any ? _moves : ViDefaultMoves;
        var rows = new List<HelpParagraph>();
        if (!_viKeys) rows.Add(HelpRow(TerminalText.Code("\"navigation\""), ViewersMsg.ViTerminalKeysjsonTurnsViKeysText("\"vi\"")));
        void Pair(TerminalMove one, TerminalMove other, LocalizedText both, LocalizedText first, LocalizedText second)
        {
            LocalizedText? a = moves.Keys(one), b = moves.Keys(other);
            if (a is not null && b is not null) rows.Add(HelpRow(KeyCell([a, b]), both));
            else if (a is not null) rows.Add(HelpRow(a, first));
            else if (b is not null) rows.Add(HelpRow(b, second));
        }
        Pair(TerminalMove.Down, TerminalMove.Up, ViewersMsg.RowDownUpText, ViewersMsg.RowDownText, ViewersMsg.RowUpText);
        Pair(TerminalMove.Left, TerminalMove.Right, ViewersMsg.UpFolderOpenItLeftRightText,
            ViewersMsg.UpFolderLeftElsewhereText, ViewersMsg.OpenFolderRightElsewhereText);
        Pair(TerminalMove.Top, TerminalMove.Bottom, ViewersMsg.TopEndText, ViewersMsg.TheTopText, ViewersMsg.TheEndText);
        Pair(TerminalMove.HalfPageDown, TerminalMove.HalfPageUp, ViewersMsg.HalfPageDownUpText, ViewersMsg.HalfPageDownText, ViewersMsg.HalfPageUpText);
        Pair(TerminalMove.PageDown, TerminalMove.PageUp, ViewersMsg.PageDownUpText, ViewersMsg.PageDownText, ViewersMsg.PageUpText);
        rows.Add(HelpRow("/", ViewersMsg.FindsNamePanelsAsYouTypeText));
        rows.Add(HelpRow("n/N", ViewersMsg.NextPreviousNameFoundText));
        rows.Add(HelpRow("q", ViewersMsg.ClosesViewerListHelpDialogText));
        rows.Add(HelpRow(":", ViewersMsg.CommandPalette120ViewerLine120Text));
        rows.Add(HelpRow("?", ViewersMsg.OpensHelpSearchesBackwardViewerHelpText));
        return rows;
    }

    /// <summary>Help's VI KEYS prose, after its table (M-47).</summary>
    private IEnumerable<HelpParagraph> ViHelpParagraphs()
    {
        yield return (_viKeys
            ? ViewersMsg.ViKeysTerminalKeysjsonSettingsFolderText("\"navigation\": \"vi\"")
            : ViewersMsg.ViKeysOffNavigationViTerminalText("{ \"navigation\": \"vi\" }"), FrameTone.Target);
        if (_viKeys && CommandLineOn)
            yield return (ViewersMsg.CommandLineStaysOpenUnderPanelsText,
                FrameTone.Target);
        yield return (ViewersMsg.LettersMatchCharacterTypedGThenText(), FrameTone.Default);
        yield return (ViewersMsg.ColonOpensPaletteText(), FrameTone.Default);
        yield return (ViewersMsg.HelpsKKeyCaptureTakesCapitalText(), FrameTone.Default);
        yield return (ViewersMsg.MovementsCanRemappedTerminalKeysjsonWithText(
            Fmt.List(TerminalMoves.Definitions.Select(move => TerminalText.Code(move.Id)), ListKind.And),
            "{ \"move.down\": [\"J\", \"Ctrl+N\"], \"move.top\": [\"g g\", \"Home\"] }", "Shift+G"), FrameTone.Muted);
    }

    /// <summary>The words that name the panels' find keys: n and N in vi mode, N and P otherwise.</summary>
    private LocalizedText FindAgainKeys => CommandLineOn ? SessionMsg.FindNextOrPreviousMenuKeysText(MenuChord)
        : _viKeys ? SessionMsg.FindAgainForwardKeys()[0] : SessionMsg.FindNextOrPreviousKeysText();

    /// <summary>The key that opens the panels' name search: / in vi mode, S otherwise, through the menu while letters type.</summary>
    private LocalizedText FindKey => CommandLineOn ? PanelKeyText(new KeyChord("S", KeyMods.None)) : NamedKey(_viKeys ? "/" : "S");
}
