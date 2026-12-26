using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// The key-capture diagnostic (K in the key atlas): each chord the terminal delivers, its text and what it resolves to
/// on panels and globally, so SSH, tmux or a terminal emulator that consumes or rewrites a modifier is visible. Every key
/// is shown and nothing runs; Esc twice in a row returns to the atlas. Paste shows only its length.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int CapturedKeyLimit = 12;

    /// <summary>Where the text of a captured key begins; a longer name of a key moves it.</summary>
    private const int CapturedKeyCells = 20;

    private readonly LocalizedText? _keyProblem;
    private readonly bool _keyOverridesLoaded;
    private readonly List<(LocalizedText Key, LocalizedText? Said)> _capturedKeys = [];
    private bool _captureEscape;

    private void OpenKeyCapture()
    {
        _capturedKeys.Clear();
        _captureEscape = false;
        PushOverlay(Page.KeyCapture);
    }

    private void KeyCaptureKey(KeyChord key, string? text)
    {
        bool escape = key == new KeyChord("Escape", KeyMods.None);
        if (escape && _captureEscape)
        {
            // Back to the key atlas (or wherever Key capture was opened from).
            PopEntry();
            return;
        }
        _captureEscape = escape;
        string? command = _keymap.Resolve(key, CommandContext.Panel);
        // What types on the panels, where the command line stays open.
        bool types = CommandLineOn && LineText(key, text) is { } character && (LineHasText || !PanelSign(character));
        var panel = types ? SessionMsg.CapturedCommandLineText : Command(IsActionsChord(key, command) ? CommandIds.ContextMenu : command);
        var typed = text is { Length: > 0 } ? SessionMsg.CapturedTextText(TerminalEvidence.OutsideText(text)) : null;
        // A movement chord of the key file or of vi mode moves first, where a page takes no typed text (M-47).
        var chord = TerminalMoves.Normalize(key, text);
        var move = _moves.Single(chord) is { } moved ? TerminalText.Code(TerminalMoves.IdOf(moved))
            : _moves.Starts(chord, _ => true) ? SessionMsg.CapturedFirstOfTwoKeysText : null;
        var bindings = Fmt.Gap(SessionMsg.CapturedPanelText(panel),
            SessionMsg.CapturedGlobalText(Command(_keymap.Resolve(key, CommandContext.Global))));
        Record(LocalizedText.Of(MessageArg.Key(key)),
            Fmt.Gap(Fmt.Gap(typed, bindings), move is null ? null : SessionMsg.CapturedMoveText(move)));
        static LocalizedText Command(string? id) => id is null ? SessionMsg.CapturedNothingText : TerminalText.Code(id);
    }

    /// <summary>What texts that name a command's key ask, once the session is the front end's.</summary>
    internal ICommandKeySource CommandKeys => new LiveCommandKeys(() => _keymap);

    /// <summary>The shared commands' binding conflicts, then the movement chords' (M-47).</summary>
    private IReadOnlyList<LocalizedText> KeyConflicts => [.. _keymap.Conflicts, .. _moves.Conflicts];

    private void RecordCapturedPaste(string value) =>
        Record(SessionMsg.CapturedPasteText(value.Length), null);

    private void Record(LocalizedText key, LocalizedText? said)
    {
        _capturedKeys.Insert(0, (key, said));
        if (_capturedKeys.Count > CapturedKeyLimit) _capturedKeys.RemoveAt(_capturedKeys.Count - 1);
    }

    private void DrawKeyCapture(TerminalFrame frame)
    {
        frame.PutTitle(SessionMsg.KeyCaptureTitleText);
        frame.Put(1, 0, FitKeys(_width, SessionMsg.PressKeysToSeeWhatArrives()), limit: _width, tone: FrameTone.Muted);
        var overrides = _keyProblem ?? (_keyOverridesLoaded
            ? Fmt.Sentences(SessionMsg.KeyOverridesLoadedFromText(TerminalKeyOverrides.FileName), _viKeys ? SessionMsg.ViKeysAreOnText : null)
            : FitKeys(_width, SessionMsg.DefaultKeys(TerminalKeyOverrides.FileName)));
        frame.Put(2, 0, overrides, limit: _width, tone: _keyProblem is null ? FrameTone.Target : FrameTone.Warning);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));
        // The wire note takes a second row where one cannot hold it whole; the captured keys give that row up.
        LocalizedText same = SessionMsg.TabAndCtrlISendSameKeyText(), drop = SessionMsg.SshAndTmuxMayDropModifiersText, both = Fmt.Sentences(same, drop);
        // The detected host and the keys it keeps for itself, which Help shows as their plain routes (H-14).
        var host = Host.Takes.Count == 0 ? SessionMsg.KeyCaptureHostText(Host.Name) : SessionMsg.KeyCaptureHostKeepsText(Host.Name,
            Fmt.List(Host.Takes.Order(StringComparer.Ordinal).Select(taken => LocalizedText.Of(MessageArg.Key(KeyChord.Parse(taken)))), ListKind.Plain));
        // The color depth and the step that decided it, and the theme (M-40, M-39).
        var look = new List<TerminalLine>();
        int lookRows = _height >= 24 ? 7 : 2;
        foreach (var line in LookLines())
            if (look.Count < lookRows) look.AddRange(TerminalText.WordWrap(line, Math.Max(20, _width - 1), lookRows - look.Count));
        TerminalLine[] wire = [.. look, .. TerminalText.WordWrap(host, Math.Max(20, _width - 1), 3),
            .. TerminalText.Width(both) <= _width ? [both] : new TerminalLine[] { same, drop }];
        int noteTop = _height - 1 - wire.Length;
        for (int i = 0; i < _capturedKeys.Count && 4 + i < noteTop - 1; i++)
        {
            var (key, said) = _capturedKeys[i];
            var tone = i == 0 ? FrameTone.Default : FrameTone.Muted;
            frame.Put(4 + i, 0, key, limit: _width, tone: tone);
            if (said is not null) frame.Put(4 + i, Math.Max(CapturedKeyCells, TerminalText.Width(key) + 2), said, tone: tone);
        }
        var conflicts = KeyConflicts;
        if (conflicts.Count > 0)
            frame.Put(noteTop - 1, 0, conflicts.Count > 1 ? SessionMsg.ConflictAndMoreText(conflicts[0], conflicts.Count - 1) : conflicts[0],
                limit: _width, tone: FrameTone.Warning);
        for (int i = 0; i < wire.Length; i++) frame.Put(noteTop + i, 0, wire[i], limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, SessionMsg.KeyCaptureKeysText(), limit: _width, tone: FrameTone.Accent);
    }
}
