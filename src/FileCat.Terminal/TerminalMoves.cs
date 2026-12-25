using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>A movement the pages already have keys for (M-47): what a movement chord becomes on the page shown.</summary>
internal enum TerminalMove { Up, Down, Left, Right, Top, Bottom, PageUp, PageDown, HalfPageUp, HalfPageDown }

/// <summary>
/// The movement actions of terminal-keys.json (M-47): terminal-local ids, kept out of the command registry the desktop
/// shares, each with its chords. Vi mode (<c>"navigation": "vi"</c>) gives them vi's keys; an entry in the file replaces a
/// movement's chords, as an entry for a shared command replaces its chords. A binding is one chord, or two chords pressed in
/// turn and written with a space ("g g"). Letters name keys, as everywhere in the file: J is the j key, Shift+G a capital G.
/// </summary>
internal sealed class TerminalMoves
{
    /// <summary>The ids, what each moves, and its keys in vi mode.</summary>
    [FormatIdentifiers]
    internal static readonly IReadOnlyList<(string Id, TerminalMove Move, string[] Vi)> Definitions =
    [
        ("move.up", TerminalMove.Up, ["K"]),
        ("move.down", TerminalMove.Down, ["J"]),
        ("move.left", TerminalMove.Left, ["H"]),
        ("move.right", TerminalMove.Right, ["L"]),
        ("move.top", TerminalMove.Top, ["G G"]),
        ("move.bottom", TerminalMove.Bottom, ["Shift+G"]),
        ("move.pageUp", TerminalMove.PageUp, []),
        ("move.pageDown", TerminalMove.PageDown, []),
        ("move.halfPageUp", TerminalMove.HalfPageUp, ["Ctrl+U"]),
        ("move.halfPageDown", TerminalMove.HalfPageDown, ["Ctrl+D"]),
    ];

    internal static readonly TerminalMoves None = new(vi: false, overrides: null, keymap: null);

    private readonly Dictionary<KeyChord, TerminalMove> _single = [];
    private readonly Dictionary<(KeyChord First, KeyChord Second), TerminalMove> _pairs = [];
    private readonly Dictionary<TerminalMove, List<LocalizedText>> _shown = [];
    private readonly List<LocalizedText> _conflicts = [];

    /// <param name="vi">Whether vi's keys are the defaults.</param>
    /// <param name="overrides">The movement entries of the key file: each replaces that movement's chords.</param>
    /// <param name="keymap">The shared commands' bindings: a chord from the file that one of them uses is reported.</param>
    internal TerminalMoves(bool vi, IReadOnlyDictionary<string, string[]>? overrides, Keymap? keymap)
    {
        foreach (var (id, move, viChords) in Definitions)
        {
            bool fromFile = overrides is not null && overrides.ContainsKey(id);
            string[] bindings = fromFile ? overrides![id] : vi ? viChords : [];
            foreach (string binding in bindings)
            {
                if (!TryParse(binding, out var first, out var second))
                {
                    _conflicts.Add(TerminalMsg.InvalidMoveBindingText(TerminalEvidence.OutsideText(binding), id));
                    continue;
                }
                if (second is { } then)
                {
                    if (_pairs.TryGetValue((first, then), out var takenPair))
                    {
                        _conflicts.Add(TerminalMsg.MoveKeyTakenText(Describe(first, then), IdOf(takenPair), id));
                        continue;
                    }
                    _pairs[(first, then)] = move;
                }
                else
                {
                    if (_single.TryGetValue(first, out var taken))
                    {
                        _conflicts.Add(TerminalMsg.MoveKeyTakenText(Describe(first), IdOf(taken), id));
                        continue;
                    }
                    _single[first] = move;
                }
                if (fromFile && keymap?.Resolve(first, CommandContext.Panel) is { } command)
                    _conflicts.Add(TerminalMsg.MoveKeyTakenByCommandText(Describe(first), command, id));
                if (!_shown.TryGetValue(move, out var shown)) _shown[move] = shown = [];
                shown.Add(second is { } next ? Describe(first, next) : Describe(first));
            }
        }
        // A key that starts two keys waits for the second wherever that pair moves, so its own binding never acts there.
        foreach (var (first, _) in _pairs.Keys)
            if (_single.TryGetValue(first, out var alone))
                _conflicts.Add(TerminalMsg.MoveKeyStartsTwoKeysText(Describe(first), IdOf(alone)));
    }

    internal IReadOnlyList<LocalizedText> Conflicts => _conflicts;

    /// <summary>Whether any movement has a chord: without one, no key is read here.</summary>
    internal bool Any => _single.Count > 0 || _pairs.Count > 0;

    internal static bool IsId(string id) => Definitions.Any(definition => definition.Id == id);

    internal static string IdOf(TerminalMove move) => Definitions.First(definition => definition.Move == move).Id;

    /// <summary>The movement one chord makes, or null.</summary>
    internal TerminalMove? Single(KeyChord chord) => _single.TryGetValue(chord, out var move) ? move : null;

    /// <summary>The movement two chords in turn make, or null.</summary>
    internal TerminalMove? Pair(KeyChord first, KeyChord second) => _pairs.TryGetValue((first, second), out var move) ? move : null;

    /// <summary>Whether <paramref name="chord"/> starts two keys whose movement <paramref name="moves"/> allows.</summary>
    internal bool Starts(KeyChord chord, Func<TerminalMove, bool> moves)
    {
        foreach (var ((first, _), move) in _pairs)
            if (first == chord && moves(move)) return true;
        return false;
    }

    /// <summary>The keys of a movement as Help names them ("j", "gg", "Ctrl+D"), or null when it has none.</summary>
    internal LocalizedText? Keys(TerminalMove move) =>
        _shown.TryGetValue(move, out var shown) && shown.Count > 0 ? Fmt.List(shown, ListKind.Or) : null;

    /// <summary>
    /// A key as a movement chord: a letter by the character it typed, so a capital (Shift or Caps Lock) is Shift and the
    /// letter, and a small letter is the letter alone (M-47: keys match the character produced).
    /// </summary>
    internal static KeyChord Normalize(KeyChord key, string? text)
    {
        if (text is { Length: 1 } && char.IsAsciiLetter(text[0]) && TerminalInput.IsTypedText(key, text))
            return new KeyChord(char.ToUpperInvariant(text[0]).ToString(),
                (key.Mods & ~KeyMods.Shift) | (char.IsAsciiLetterUpper(text[0]) ? KeyMods.Shift : KeyMods.None));
        return key;
    }

    /// <summary>One chord, or two separated by spaces; false for anything else.</summary>
    internal static bool TryParse(string? text, out KeyChord first, out KeyChord? second)
    {
        first = default;
        second = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || !KeyChord.TryParse(parts[0], out first)) return false;
        if (parts.Length == 1) return true;
        if (!KeyChord.TryParse(parts[1], out var then)) return false;
        second = then;
        return true;
    }

    /// <summary>A chord as it is typed: a letter alone small, with Shift alone a capital, anything else by its name.</summary>
    internal static LocalizedText Describe(KeyChord chord) =>
        TypedLetter(chord) is { } letter ? TerminalText.Code(letter) : LocalizedText.Of(MessageArg.Key(chord));

    private static string? TypedLetter(KeyChord chord) =>
        chord.Key.Length == 1 && char.IsAsciiLetter(chord.Key[0]) && chord.Mods is KeyMods.None or KeyMods.Shift
            ? chord.Mods == KeyMods.Shift ? chord.Key.ToUpperInvariant() : chord.Key.ToLowerInvariant()
            : null;

    /// <summary>Two chords in turn: "gg" for two letters, else with a space between them.</summary>
    internal static LocalizedText Describe(KeyChord first, KeyChord second) =>
        TypedLetter(first) is { } a && TypedLetter(second) is { } b ? TerminalText.Code(a + b)
            : TerminalMsg.TwoKeysInTurnText(Describe(first), Describe(second));
}
