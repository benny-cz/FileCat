using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// The command line that stays open under the panels (commandLineAlwaysOpen in terminal-commands.json). What is typed goes
/// into it, and once it has text the editing keys edit it; every other key acts on the panels as it always does. The
/// commands whose keys type now are in the Actions menu. While the setting is off, nothing here takes a key or a row.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>
    /// How long a key that finished its work on the line does nothing if it is still held: longer than a keyboard's longest
    /// delay before the first repeat (a second), then longer than its slowest repeat (half a second).
    /// </summary>
    private const int HeldKeyFirstMilliseconds = 1200, HeldKeyNextMilliseconds = 600;

    /// <summary>How many commands Ctrl+P and Ctrl+N bring back. They can hold passwords, so they are never saved.</summary>
    private const int EarlierCommandLimit = 100;

    private static readonly KeyChord EarlierKey = new("P", KeyMods.Ctrl), LaterKey = new("N", KeyMods.Ctrl);

    /// <summary>The setting; <see cref="CommandLineShown"/> says whether the line is there now.</summary>
    private bool _commandLineOpen;

    /// <summary>What is typed. It stays through a change of panel or folder, and while another page is open.</summary>
    private readonly TerminalCommandLine _line = new();

    /// <summary>The line's command or cd, from Enter until it ended or was given up.</summary>
    private CommandDraft? _lineRun;

    /// <summary>Earlier commands, the latest last, and the one shown; their count stands for <see cref="_lineTyped"/>.</summary>
    private readonly List<TerminalCommandLine.Saved> _earlierCommands = [];
    private int _earlierShown;
    private TerminalCommandLine.Saved _lineTyped = new("", []);

    private readonly HashSet<KeyChord> _heldKeys = [];
    private long _heldUntil;

    /// <summary>Letters type on the panels: the setting is on, and this session runs commands (an elevated one does not).</summary>
    private bool CommandLineOn => _commandLineOpen && !_elevatedReadOnly;

    /// <summary>The line is on the panels: a small terminal has no room for it.</summary>
    private bool CommandLineShown => CommandLineOn && CanAccept;

    private bool LineHasText => _line.Field.Text.Length > 0;

    /// <summary>The always-open line's text for tests; null while there is no line.</summary>
    internal string? CommandLineForTests => CommandLineShown ? _line.Field.Text : null;

    /// <summary>
    /// Whether the line takes a key pressed on the panels. Asked before vi keys and the letter commands, so no key that
    /// types acts there.
    /// </summary>
    private bool CommandLineTakes(KeyChord key, string? text)
    {
        if (IsHeldKey(key)) return true;
        if (_lineRun is { } run)
        {
            // Enter again waits with the first one; another key gives up a check that is still running, never a command.
            if (run.Running || key == EnterKey && run.Check == _pathCheck) return true;
            _lineRun = null;
        }
        bool recall = (key == EarlierKey || key == LaterKey) && IsRecallKey(key);
        string? typed = LineText(key, text);
        // The panels' own signs act while nothing is typed.
        if (!LineHasText && !recall && (typed is null || PanelSign(typed) && typed is not (";" or ":"))) return false;
        // Without the text of an earlier key's message (L-29); one that is left to the panels ends it there.
        void Take() { if (_statusSerial != _inputSerial) _status = null; }
        if (recall) { Take(); RecallCommand(key == EarlierKey ? -1 : 1); return true; }
        // ; opened the line before it stayed open: it does nothing. : is the menu's key that every host passes on.
        if (!LineHasText && typed == ";") { Take(); return true; }
        if (!LineHasText && typed == ":") { Take(); OpenActions(colon: true); return true; }
        if (LineHasText && key == EnterKey) { Take(); RunLine(); return true; }
        if (LineHasText && key == EscapeKey) { Take(); ClearLine(); HoldKeys(key); return true; }
        // The kitty protocol tells Ctrl+Backspace apart: here it erases the word before the cursor, as Ctrl+W does.
        var edit = key == new KeyChord("Back", KeyMods.Ctrl) ? new KeyChord("W", KeyMods.Ctrl) : key;
        if (_line.Field.Edit(edit, typed ?? text) == TerminalTextField.Result.Unhandled) return false;
        Take();
        if (!LineHasText) HoldKeys(key);
        return true;
    }

    /// <summary>The signs that keep a meaning of their own on the panels while nothing is typed.</summary>
    private static bool PanelSign(string typed) => typed is " " or "+" or "-" or "*" or "?" or "!" or ";" or ":";

    /// <summary>
    /// What a key types into the line: its text, or the character of a plain chord that came without text (a remapped key,
    /// a test's). Null for a key that types nothing.
    /// </summary>
    private static string? LineText(KeyChord key, string? text)
    {
        if (TerminalInput.IsTypedText(key, text)) return text;
        if (!string.IsNullOrEmpty(text) || key.Mods is not (KeyMods.None or KeyMods.Shift)) return null;
        return key.Key switch
        {
            "Space" => " ",
            ['D', >= '0' and <= '9'] => key.Key[1..],
            { Length: 1 } => key.Mods == KeyMods.Shift ? key.Key : key.Key.ToLowerInvariant(),
            _ => null,
        };
    }

    private void ClearLine()
    {
        _line.Restore(new("", []));
        _earlierShown = _earlierCommands.Count;
    }

    /// <summary>
    /// These keys do nothing until they are let go: held past the end of their work on the line they would act on the
    /// panels, Backspace leaving the folder and Enter opening the focused item.
    /// </summary>
    private void HoldKeys(params ReadOnlySpan<KeyChord> keys)
    {
        _heldKeys.Clear();
        foreach (var key in keys) _heldKeys.Add(key);
        _heldUntil = Clock() + HeldKeyFirstMilliseconds;
    }

    private bool IsHeldKey(KeyChord key)
    {
        if (_heldKeys.Count == 0) return false;
        if (!_heldKeys.Contains(key) || Clock() >= _heldUntil) { _heldKeys.Clear(); return false; }
        _heldUntil = Math.Max(_heldUntil, Clock() + HeldKeyNextMilliseconds);
        // A command's own result stays shown.
        if (_status is null) _status = SessionMsg.LetGoOfHeldKeyText(key);
        return true;
    }

    /// <summary>Enter on the line: a cd moves the active panel, anything else runs in its folder as ; does.</summary>
    private void RunLine()
    {
        if (string.IsNullOrWhiteSpace(_line.Field.Text)) { ClearLine(); HoldKeys(EnterKey); return; }
        var typed = _line.Save();
        if (FolderOfCd(_line) is { } change)
        {
            var folder = _lineRun = new CommandDraft(Active, "", oneShot: false, _line) { Check = _pathCheck + 1 };
            void Settled() { if (ReferenceEquals(_lineRun, folder)) _lineRun = null; }
            var shown = PanelAsNow();
            var problem = ChangeFolder(change, new FolderMove(() => ReferenceEquals(_lineRun, folder) && shown(),
                () => { Settled(); FinishLine(typed); }, Settled));
            if (problem is not null) _status = problem;
            // Nothing is being checked: the panel went there at once, or it stays.
            if (problem is not null || folder.Check != _pathCheck) Settled();
            return;
        }
        if (!CanHandOff(out var refusal)) { _status = refusal; return; }
        if (CommandFolder() is not { } here) { _status = CommandFolderRequired; return; }
        var listing = Active;
        if (WaitForListing(() =>
        {
            // For the folder Enter was pressed in: a click can choose the other panel meanwhile.
            if (ReferenceEquals(Active, listing) && CommandFolder() == here) RunLine();
            else _status = Dropped;
        })) return;
        var draft = _lineRun = new CommandDraft(Active, here, oneShot: false, _line) { Check = _pathCheck + 1 };
        int generation = _checkingShownBy = draft.Check;
        var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(here));
        _status = checking;
        var asNow = PanelAsNow();
        void Refuse(LocalizedText? why)
        {
            _lineRun = null;
            _status = why;
        }
        CheckOffLoop(here, () => CommandFolderBinding(here), () => ReferenceEquals(_lineRun, draft) && asNow(), answer =>
        {
            if (_checkingShownBy == generation && _status == checking) _status = null;
            draft.Checking = false;
            (draft.FolderIdentity, draft.Problem) = answer;
            PrepareCommand(draft);
            if (!draft.Running) Refuse(draft.ProblemShown);
        }, late: late => Refuse(late.Shown), dropped: () =>
        {
            if (ReferenceEquals(_lineRun, draft)) _lineRun = null;
            DroppedFromStatus(generation, checking);
        });
    }

    /// <summary>The line's work is done: it empties, and Ctrl+P brings back what it did.</summary>
    private void FinishLine(TerminalCommandLine.Saved typed)
    {
        RememberCommand(typed);
        ClearLine();
        HoldKeys(EnterKey);
    }

    /// <summary>The line's command ended, or never started; true keeps FileCat's panels as they were, with why.</summary>
    private bool FinishLineCommand(CommandDraft run, LocalizedText? failure)
    {
        _lineRun = null;
        if (failure is null) FinishLine(run.Input.Save());
        else _status = failure;
        // Whichever key answered the command's last question, or was held to its end.
        HoldKeys(EnterKey, EscapeKey, new("Back", KeyMods.None), new("Delete", KeyMods.None), new("Space", KeyMods.None));
        return failure is not null;
    }

    private void RememberCommand(TerminalCommandLine.Saved typed)
    {
        _earlierCommands.RemoveAll(typed.Same);
        _earlierCommands.Add(typed);
        if (_earlierCommands.Count > EarlierCommandLimit) _earlierCommands.RemoveAt(0);
        _earlierShown = _earlierCommands.Count;
    }

    /// <summary>Whether Ctrl+P or Ctrl+N is free to recall commands: a key file can give it to a command or a movement.</summary>
    private bool IsRecallKey(KeyChord key) => _keymap.Resolve(key, CommandContext.Panel) is null &&
        _moves.Single(key) is null && !_moves.Starts(key, _ => true);

    private void RecallCommand(int step)
    {
        var shown = _line.Save();
        // What was typed or changed since is a line of its own: earlier commands count from it, and it comes back after them.
        if (_earlierShown >= _earlierCommands.Count || !_earlierCommands[_earlierShown].Same(shown))
        {
            _lineTyped = shown;
            _earlierShown = _earlierCommands.Count;
        }
        int next = _earlierShown + step;
        if (_earlierCommands.Count == 0) _status = SessionMsg.NoEarlierCommandYetFileCatKeepsText;
        else if (next < 0) _status = SessionMsg.ThisEarliestCommandFileCatStillHasText;
        else if (next > _earlierCommands.Count) _status = SessionMsg.ThereNoLaterCommandText;
        else
        {
            _earlierShown = next;
            _line.Restore(next == _earlierCommands.Count ? _lineTyped : _earlierCommands[next]);
        }
    }

    private void PasteIntoLine(string value)
    {
        // A command that waits for its folder never runs with text pasted after its Enter.
        _openWhenListed = null;
        if (_lineRun is { Running: true }) return;
        _lineRun = null;
        _heldKeys.Clear();
        _status = PasteCommandText(_line, value);
    }

    /// <summary>The Actions menu's switch: it applies at once and is saved, or says why it could not be.</summary>
    private void ToggleCommandLine()
    {
        _commandLineOpen = !_commandLineOpen;
        _lineRun = null;
        ClearLine();
        TerminalCommandSettings.SaveCommandLineAlwaysOpen(_commandSettingsPath, _commandLineOpen, out var problem);
        _status = Fmt.Sentences(_commandLineOpen ? SessionMsg.CommandLineStaysOpenNowText(MenuChord) : SessionMsg.CommandLineOpensWithSemicolonNowText,
            problem is null ? null : SessionMsg.NotSavedText(problem));
    }

    /// <summary>
    /// The key that opens the Actions menu while letters type: Ctrl+G or Shift+F10, where this host passes it on and the key
    /// file left it to the menu, else :, which every terminal sends (it opens the menu while nothing is typed).
    /// </summary>
    private KeyChord MenuChord
    {
        get
        {
            KeyChord ctrlG = new("G", KeyMods.Ctrl), shiftF10 = new("F10", KeyMods.Shift);
            return IsActionsChord(ctrlG, _keymap.Resolve(ctrlG, CommandContext.Panel)) && !Host.IsTaken(ctrlG) ? ctrlG
                : _keymap.Resolve(shiftF10, CommandContext.Panel) == CommandIds.ContextMenu && !Host.IsTaken(shiftF10) ? shiftF10
                : new KeyChord(":", KeyMods.None);
        }
    }

    /// <summary>How the panels' command on a plain key is reached now: that key, or while keys type, the menu and that key.</summary>
    private LocalizedText PanelKeyText(KeyChord key) =>
        CommandLineOn ? SessionMsg.KeyThroughTheMenuText(MenuChord, key) : LocalizedText.Of(MessageArg.Key(key));

    /// <summary>The key that reads a Registry key or a device folder again: R, or while letters type Ctrl+R, which does it too.</summary>
    private KeyChord ReadAgainChord => new("R", CommandLineOn ? KeyMods.Ctrl : KeyMods.None);

    /// <summary>A cd's part in going to a folder: whether its key still means it, and what follows either way.</summary>
    /// <param name="Current">Whether what the key acted on is still shown when a check answers.</param>
    /// <param name="Opened">Runs just before the panel opens the folder.</param>
    /// <param name="Settled">Runs as a check ends, however it ends.</param>
    /// <param name="Problem">Where a refusal shows on a page with a line of its own for it; the status otherwise.</param>
    private sealed record FolderMove(Func<bool> Current, Action Opened, Action Settled, ProblemLine? Problem = null);

    /// <summary>The folder of a cd on a command line, or null when the line is another command.</summary>
    private TerminalCommandLine.FolderChange? FolderOfCd(TerminalCommandLine line) => line.FolderOfCd(FocusedCommandName(),
        OperatingSystem.IsWindows(), name =>
            // The shell's own name for the folder it runs in, which is the active panel's.
            CommandFolder() is { } here && (OperatingSystem.IsWindows() ? name.Equals("CD", StringComparison.OrdinalIgnoreCase) : name == "PWD")
                ? here : Environment.GetEnvironmentVariable(name));

    /// <summary>The ACTIVE panel goes where a cd says. Returns why it cannot, when that needs no check of the folder.</summary>
    private LocalizedText? ChangeFolder(TerminalCommandLine.FolderChange change, FolderMove move)
    {
        if (change.Problem is { } unreadable) return unreadable;
        string folder = change.Folder;
        try
        {
            if (folder.Length == 0 && OperatingSystem.IsWindows())
            {
                // cmd.exe shows where it is.
                move.Opened();
                _status = ShownPathText(Active);
                return null;
            }
            if (!change.Literal && Path.TrimEndingDirectorySeparator(folder) == "..") return GoToParent(move);
            if (change.Literal && !Path.IsPathFullyQualified(folder))
                folder = CommandFolder() is { } here ? Path.Join(here, folder) : throw Fault.New<IOException>(TypedPathRequired);
            GoToTyped(folder.Length == 0 ? "~" : folder, move);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ErrorText.ForPeople(ex); }
    }

    /// <summary>
    /// The line's row: the active folder as its prompt, then what is typed. The terminal's cursor is in it only once it has
    /// text, so until then screen readers follow the focused file.
    /// </summary>
    private void DrawCommandLineRow(TerminalFrame frame, int row)
    {
        var prompt = ShownPath(Active).Tail(Math.Max(12, _width / 3)) + "> ";
        if (LineHasText) { PutField(frame, row, prompt, field: _line.Field); return; }
        frame.MarkPromptRow(row);
        frame.Put(row, 0, prompt, limit: _width, role: TerminalRole.PromptLabel);
    }

    /// <summary>
    /// The panels' key rows while keys type: the menu that has the letters' commands, and no hint whose key would type. The
    /// first row that fits with the menu, else the first that fits.
    /// </summary>
    /// <param name="steps">The row while no key types, the widest first.</param>
    private TextSegments FitPanelKeys(int width, IReadOnlyList<LocalizedText> steps) => CommandLineShown
        ? FitPanelKeys(width, [.. steps.Select(step => step.ToSegments())], refreshes: false) : FitKeys(width, steps).ToSegments();

    /// <summary>The same for a row that is put together from the keys that act now.</summary>
    /// <param name="refreshes">Whether R lists a device's folder again, which Ctrl+R does too.</param>
    private TextSegments FitPanelKeys(int width, IReadOnlyList<TextSegments> steps, bool refreshes)
    {
        if (!CommandLineShown)
        {
            foreach (var step in steps)
                if (TerminalText.Width(HostText(step).ToString()) <= width) return step;
            return steps[^1];
        }
        var menu = MenuChord;
        if (LineHasText)
            return FitKeys(width, _earlierCommands.Count > 0 && IsRecallKey(EarlierKey) && !Host.IsTaken(EarlierKey)
                ? SessionMsg.CommandLineKeysWithEarlier(menu) : SessionMsg.CommandLineKeys(menu)).ToSegments();
        KeyChord c = new("C", KeyMods.None), r = new("R", KeyMods.None), tab = new("Tab", KeyMods.None), f10 = new("F10", KeyMods.None);
        (TextSegments Step, List<HintPair> Pairs)[] plain = [.. steps.Select(step => (step, WithoutLetters(HintRow.Pairs(step))))];
        TextSegments row = default;
        foreach (var (step, pairs) in plain.Select(item => (item.Step, WithMenu(item.Pairs)))
            .Concat(plain.Select(item => (item.Step, WithMenu([.. item.Pairs.Where(pair => pair.Key != tab)])))).Concat(plain))
        {
            row = HintRow.Row(step, pairs);
            if (TerminalText.Width(HostText(row).ToString()) <= width) break;
        }
        return row;

        List<HintPair> WithoutLetters(List<HintPair> pairs)
        {
            var kept = new List<HintPair>();
            foreach (var pair in pairs)
                if (pair.Key == c) kept.Add(pair with { Key = menu, Segments = MenuHint() });
                else if (pair.Key == r && refreshes)
                {
                    var again = LocalizedText.Of(MessageArg.Key(ReadAgainChord)).ToSegments();
                    kept.Add(pair with { Key = ReadAgainChord, Segments = [.. again, .. pair.Segments.Skip(1)] });
                }
                else if (pair.Key is not { Mods: KeyMods.None, Key.Length: 1 }) kept.Add(pair);
            return kept;
        }
        List<HintPair> WithMenu(List<HintPair> pairs)
        {
            int quit = pairs.FindLastIndex(pair => pair.Key == f10);
            if (quit < 0 || pairs.Exists(pair => pair.Key == menu)) return pairs;
            return [.. pairs[..quit], new HintPair(pairs[quit].Gap, menu, MenuHint()), pairs[quit] with { Gap = " " }, .. pairs[(quit + 1)..]];
        }
        IReadOnlyList<TextSegment> MenuHint() => [.. SessionMsg.MenuKeyText(menu).ToSegments()];
    }
}
