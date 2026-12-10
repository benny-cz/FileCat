using System.Globalization;
using FileCat.Core.Commands;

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
    private string? _decisionViNote;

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
        bool Moves(TerminalMove move) => move switch
        {
            TerminalMove.Up or TerminalMove.Down or TerminalMove.PageUp or TerminalMove.PageDown => acts.HasFlag(ViActs.Lines),
            TerminalMove.Left or TerminalMove.Right => (acts & (ViActs.Sides | ViActs.Folders)) != 0,
            TerminalMove.Top or TerminalMove.Bottom => acts.HasFlag(ViActs.Ends),
            _ => acts.HasFlag(ViActs.HalfPages),
        };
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

    /// <summary>The key a movement is on this page, and how many times it is pressed (half a page is the line key repeated).</summary>
    private (KeyChord Key, int Repeat) MoveKey(Page page, ViActs acts, TerminalMove move)
    {
        static KeyChord Plain(string name) => new(name, KeyMods.None);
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
                _status = "Vi keys: h goes up a folder; : then checksum opens Checksums.";
                return true;
            }
        }
        // j and k never answer a question (K keeps both, J makes a junction): a vi motion pressed out of habit answers nothing.
        if (acts.HasFlag(ViActs.Answers) && (TerminalInput.TypesLetter(key, text, 'j') || TerminalInput.TypesLetter(key, text, 'k')))
        {
            _decisionViNote = "Vi keys: j and k answer nothing here; Shift+K and Shift+J do.";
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
                    new("l", "Open the focused folder", Plain("Enter")),
                    new("h", "Go up a folder", Plain("Back")),
                    // G is the end in vi mode: going to the item is here.
                    new("", "Go to this item in the panel (G without vi keys)", Plain("G")),
                    new("M", "Switch the measure", Plain("M")),
                    // The table's orders and groups, its removal review and the kept analyses (I-04, I-05).
                    new("N", "Order by name; again reverses", Plain("N")),
                    new("S", "Order by size; again reverses", Plain("S")),
                    new("F", "Order by file count; again reverses", Plain("F")),
                    new("T", "Order by modification time; again reverses", Plain("T")),
                    new("P", "Group the files by extension, type or age", Plain("P")),
                };
                if (run.Group == UsageGroup.None) usage.Add(new("D", "Review moving the focused item to the bin", Plain("D")));
                if (_keptUsages.Count > 0)
                {
                    usage.Add(new("]", "The next kept analysis", Plain("]")));
                    usage.Add(new("[", "The previous kept analysis", Plain("[")));
                }
                if (run.Finished) usage.Add(new("R", "Read the folder shown again", Plain("R")));
                else usage.Add(new("C", "Stop the scan, keeping what it read", Plain("C")));
                usage.Add(new("I", "Unread and boundary items", Plain("I")));
                usage.Add(new("E", "Export a report", Plain("E")));
                usage.Add(new("X", "Discard the analysis", Plain("X")));
                usage.Add(new("q", "Back to the panels, keeping the analysis", Plain("Escape")));
                OpenCommandPalette("DISK USAGE / COMMANDS", [.. usage.Select(SentToPage)], colon: true);
                return true;
            case Page.OperationDetail when _operationDetailJob is not null:
                var detail = new List<PanelAction>();
                if (_operationIssues) detail.Add(new("", "Go to this issue's item in the panel (G without vi keys)", Plain("G")));
                detail.Add(new("R", "Show the roots", Plain("R")));
                detail.Add(new("I", "Show the issues", Plain("I")));
                detail.Add(new("q", "Back to Operations", Plain("Escape")));
                OpenCommandPalette("JOB DETAILS / COMMANDS", [.. detail.Select(SentToPage)], colon: true);
                return true;
        }
        return false;
    }

    private static KeyChord Plain(string name) => new(name, KeyMods.None);

    /// <summary>An entry whose Enter sends its own key to the page under the palette, with the page's checks.</summary>
    private PanelAction SentToPage(PanelAction entry) => entry with { Run = () => SendPageKey(entry.Key) };

    /// <summary>
    /// The viewer's palette (vi's :): its keys by name, and a line or byte typed in it goes there, as :120 does in vim.
    /// Each entry sends the viewer's own key, so the viewer's own checks apply.
    /// </summary>
    private void OpenViewerPalette(TerminalContentViewer viewer)
    {
        PanelAction Send(string keyText, string title, params (KeyChord Key, string? Text)[] keys) =>
            new(keyText, title, keys[0].Key, () => { foreach (var (key, text) in keys) DispatchPageKey(key, text); });
        var entries = new List<PanelAction>
        {
            new(":", "Go to a line or byte offset", Plain("Escape"), () => { _field.Set("", 64); _page = Page.ViewerGoTo; }),
            new("/", "Search forward", Plain("Escape"), () => { _viewerPromptBackward = false; _field.Set("", 256); _page = Page.ViewerSearch; }),
            new("?", "Search backward", Plain("Escape"), () => { _viewerPromptBackward = true; _field.Set("", 256); _page = Page.ViewerSearch; }),
            Send("n", "Repeat the search", (new("N", KeyMods.None), "n")),
            Send("N", "Repeat the search the other way", (new("N", KeyMods.Shift), "N")),
            Send("g", "Go to the top", (new("G", KeyMods.None), "g")),
            Send("G", "Go to the end", (new("G", KeyMods.Shift), "G")),
            Send("F", "Follow the end of a growing file", (new("F", KeyMods.Shift), "F")),
        };
        if (!viewer.Hex)
        {
            entries.Add(Send("-S", "Wrap or pan long lines", (new("-", KeyMods.None), "-"), (new("S", KeyMods.Shift), "S")));
            entries.Add(Send("-N", "Show or hide line numbers", (new("-", KeyMods.None), "-"), (new("N", KeyMods.Shift), "N")));
            entries.Add(Send("-x", "Change the tab stops", (new("-", KeyMods.None), "-"), (new("X", KeyMods.None), "x")));
            entries.Add(Send("C", "Mark tabs, or stop marking them", (new("C", KeyMods.None), null)));
        }
        entries.Add(Send("-M", "Minimal view: one status row, or back", (new("-", KeyMods.None), "-"), (new("M", KeyMods.Shift), "M")));
        entries.Add(Send("Tab", viewer.Hex ? "Show as text" : "Show as hex", (new("Tab", KeyMods.None), null)));
        entries.Add(Send("F8", "Change the text encoding", (new("F8", KeyMods.None), null)));
        entries.Add(Send("I", "Static facts about the held file", (new("I", KeyMods.None), null)));
        entries.Add(Send("R", "Check the held file again", (new("R", KeyMods.None), null)));
        entries.Add(Send("q", "Close the viewer", (new("Q", KeyMods.None), "q")));
        OpenCommandPalette("VIEWER / COMMANDS", entries, typed =>
            ViewerTarget(typed, viewer.Hex) is { } target && ReferenceEquals(_viewer, viewer)
                ? new PanelAction("Enter", target.ByteOffset ? $"Go to byte 0x{target.Value:X}" : "Go to line " + UiCount(target.Value),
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
            if (target.Value > viewer.Length) _viewerMessage = $"Byte offset is past the end of this {_viewerSubject}.";
            else { viewer.Jump(target.Value); _viewerMessage = $"Byte offset 0x{target.Value:X}"; }
        }
        else StartViewerLineGoTo(viewer, target.Value);
    }

    /// <summary>The palette of a page (vi's :) or its F-key actions (Ctrl+G): the Actions overlay with this page's entries.</summary>
    private void OpenCommandPalette(string title, IReadOnlyList<PanelAction> entries, Func<string, PanelAction?>? typed = null,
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
    private (string Key, string Action)[] ViHelpRows()
    {
        var moves = _viKeys || _moves.Any ? _moves : ViDefaultMoves;
        var rows = new List<(string Key, string Action)>();
        if (!_viKeys) rows.Add(("\"navigation\"", "\"vi\" in terminal-keys.json turns vi keys on"));
        void Pair(TerminalMove one, TerminalMove other, string both, string first, string second)
        {
            string? a = moves.Keys(one), b = moves.Keys(other);
            if (a is not null && b is not null) rows.Add((a + "/" + b, both));
            else if (a is not null) rows.Add((a, first));
            else if (b is not null) rows.Add((b, second));
        }
        Pair(TerminalMove.Down, TerminalMove.Up, "a row down / up", "a row down", "a row up");
        Pair(TerminalMove.Left, TerminalMove.Right, "up a folder / open it; left / right elsewhere",
            "up a folder; left elsewhere", "open a folder; right elsewhere");
        Pair(TerminalMove.Top, TerminalMove.Bottom, "the top / the end", "the top", "the end");
        Pair(TerminalMove.HalfPageDown, TerminalMove.HalfPageUp, "half a page down / up", "half a page down", "half a page up");
        Pair(TerminalMove.PageDown, TerminalMove.PageUp, "a page down / up", "a page down", "a page up");
        rows.Add(("/", "finds a name on the panels as you type it"));
        rows.Add(("n/N", "the next / the previous name found"));
        rows.Add(("q", "closes a viewer, a list, Help or a dialog"));
        rows.Add((":", "the command palette; :120 in the viewer is line 120"));
        rows.Add(("?", "opens Help; searches backward in the viewer, Help"));
        return [.. rows];
    }

    /// <summary>Help's VI KEYS prose, after its table (M-47).</summary>
    private IEnumerable<(string Text, FrameTone Tone)> ViHelpParagraphs()
    {
        yield return (_viKeys
            ? "Vi keys are on: terminal-keys.json in the settings folder sets \"navigation\": \"vi\"."
            : "Vi keys are off: { \"navigation\": \"vi\" } in terminal-keys.json in the settings folder turns them on. Without " +
              "them the panels gain only ?, which opens Help, as on every list.", FrameTone.Target);
        yield return ("Letters match the character typed: g then g goes to the top and G to the end, n finds the next match " +
            "and N the previous. Where a page takes typed text (a prompt, a field, the palette's filter) every letter is text. " +
            "h and l go up a folder and open one on the panels and in disk usage, and move left and right in the viewer, Help, " +
            "a job's details, the Interrupted page and file diff. q closes the viewer, Help, a list or a dialog; a review keeps " +
            "Esc.", FrameTone.Default);
        yield return (": opens the command palette: the Actions menu on the panels, and their own commands in the viewer, " +
            "disk usage and a job's details. Type to filter it, Up/Down choose, Enter runs, Esc closes. It holds what vi's keys " +
            "take: Checksums (H), the panel filter (/), a disk image's deeper search and Go to in disk usage and a job's details " +
            "(G). Ctrl+D and Ctrl+U are half pages here: the hotlist, which the shared Bookmarks command opens on Ctrl+D, opens " +
            "with ' or from the palette, and Swap panels, on Ctrl+U, is not in the terminal.", FrameTone.Default);
        yield return ("Help's K (Key capture) takes a capital, as k moves up. On a decision j and k answer nothing; Shift+K " +
            "and Shift+J answer.", FrameTone.Default);
        yield return ("The movements can be remapped in terminal-keys.json, with or without vi keys: move.up, move.down, " +
            "move.left, move.right, move.top, move.bottom, move.pageUp, move.pageDown, move.halfPageUp and move.halfPageDown, " +
            "each with its whole list of chords, as the shared commands are: { \"move.down\": [\"J\", \"Ctrl+N\"], " +
            "\"move.top\": [\"g g\", \"Home\"] }. A letter names its key (J is j, Shift+G is G); two keys pressed in turn are " +
            "written with a space. A movement acts only where a page takes no typed text.", FrameTone.Muted);
    }

    /// <summary>The words that name the panels' find keys: n and N in vi mode, N and P otherwise.</summary>
    private string FindAgainKeys => _viKeys ? "n next   N previous" : "N next   P previous";

    /// <summary>The key that opens the panels' name search: / in vi mode, S otherwise.</summary>
    private string FindKey => _viKeys ? "/" : "S";
}
