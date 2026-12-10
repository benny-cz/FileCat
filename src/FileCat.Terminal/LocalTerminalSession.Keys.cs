using FileCat.Core.Commands;

namespace FileCat.Terminal;

/// <summary>
/// The key-capture diagnostic (K in the key atlas): each chord the terminal delivers, its text and what it resolves to
/// on panels and globally, so SSH, tmux or a terminal emulator that consumes or rewrites a modifier is visible. Every key
/// is shown and nothing runs; Esc twice in a row returns to the atlas. Paste shows only its length.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int CapturedKeyLimit = 12;
    private readonly string? _keyProblem;
    private readonly bool _keyOverridesLoaded;
    private readonly List<string> _capturedKeys = [];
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
        string panel = _keymap.Resolve(key, CommandContext.Panel) ?? "none";
        string global = _keymap.Resolve(key, CommandContext.Global) ?? "none";
        string typed = text is { Length: > 0 } ? "  text " + TerminalText.Evidence(text) : "";
        // A movement chord of the key file or of vi mode moves first, where a page takes no typed text (M-47).
        var chord = TerminalMoves.Normalize(key, text);
        string move = _moves.Single(chord) is { } moved ? "  move: " + TerminalMoves.IdOf(moved)
            : _moves.Starts(chord, _ => true) ? "  move: first of two keys" : "";
        Record($"{key.ToDisplayString(),-18}{typed}  panel: {panel}  global: {global}{move}");
    }

    /// <summary>The shared commands' binding conflicts, then the movement chords' (M-47).</summary>
    private IReadOnlyList<string> KeyConflicts => [.. _keymap.Conflicts, .. _moves.Conflicts];

    private void RecordCapturedPaste(string value) =>
        Record($"paste {UiCount(value.Length)} characters, framed and inert");

    private void Record(string line)
    {
        _capturedKeys.Insert(0, line);
        if (_capturedKeys.Count > CapturedKeyLimit) _capturedKeys.RemoveAt(_capturedKeys.Count - 1);
    }

    private void DrawKeyCapture(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  KEY CAPTURE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, FitKeys(_width, "Press keys to see what arrives. Nothing runs here. Esc twice returns.",
                "Press keys to see what arrives; nothing runs here."), limit: _width, tone: FrameTone.Muted);
        string overrides = _keyProblem ?? (_keyOverridesLoaded ? "Key overrides loaded from " + TerminalKeyOverrides.FileName + "." +
                (_viKeys ? " Vi keys are on." : "")
            : FitKeys(_width, "Default keys (" + TerminalKeyOverrides.FileName + " in the settings folder overrides them).",
                "Default keys; " + TerminalKeyOverrides.FileName + " in settings overrides them."));
        // Evidence already: a key file's problem escapes its outside parts where it is made (H-17).
        frame.Put(2, 0, overrides, limit: _width, tone: _keyProblem is null ? FrameTone.Target : FrameTone.Warning);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));
        // The wire note takes a second row where one cannot hold it whole; the captured keys give that row up.
        const string same = "Tab and Ctrl+I send the same key, as do Esc and Ctrl+[.", drop = "SSH and tmux may drop modifiers.";
        // The detected host and the keys it keeps for itself, which Help shows as their plain routes (H-14).
        string host = "Host: " + Host.Name + (Host.Takes.Count == 0 ? "." :
            ". It keeps " + string.Join(", ", Host.Takes.Order(StringComparer.Ordinal)) + ".");
        // The color depth and the step that decided it, and the theme (M-40, M-39).
        string[] look = [.. LookLines().SelectMany(line => TerminalText.WordWrap(TerminalText.Evidence(line), Math.Max(20, _width - 1)))
            .Take(_height >= 24 ? 4 : 2)];
        string[] wire = [.. look, .. TerminalText.WordWrap(host, Math.Max(20, _width - 1)).Take(3),
            .. TerminalText.Width(same + " " + drop) <= _width ? [same + " " + drop] : new[] { same, drop }];
        int noteTop = _height - 1 - wire.Length;
        for (int i = 0; i < _capturedKeys.Count && 4 + i < noteTop - 1; i++)
            frame.Put(4 + i, 0, TerminalText.Evidence(_capturedKeys[i]), limit: _width, tone: i == 0 ? FrameTone.Default : FrameTone.Muted);
        var conflicts = KeyConflicts;
        if (conflicts.Count > 0)
            frame.Put(noteTop - 1, 0, TerminalText.Evidence(conflicts[0]) +
                (conflicts.Count > 1 ? $" (+{UiCount(conflicts.Count - 1)} more)" : ""), limit: _width, tone: FrameTone.Warning);
        for (int i = 0; i < wire.Length; i++) frame.Put(noteTop + i, 0, wire[i], limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Any key Inspect   Esc Esc Back to the key atlas", limit: _width, tone: FrameTone.Accent);
    }
}
