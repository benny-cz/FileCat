using FileCat.Core.Commands;

namespace FileCat.Terminal;

/// <summary>
/// The reply guard of spec §3.9 (M-66). Terminal.Gui swallows a reply that arrives whole, but one that arrives in parts
/// more than 50 ms apart reaches the screen as its first part, swallowed, then the rest as typed keys (<c>?</c>, <c>7</c>,
/// <c>;</c>, <c>y</c>...), or as an Esc key and then the rest. For a while after the terminal is asked something (the
/// toolkit's own questions at every start, FileCat's at the first), the guard reads input events as one byte stream: a
/// lone Esc (or Alt+Shift+P, which starts a DCS reply) is held until the next event; a swallowed part or a held key that
/// starts a reply begins a reply in progress, and every event that fits the rest of that reply is dropped, up to its
/// terminator. The first event that does not fit is delivered, as is a held key that began nothing. An answer counts only
/// when it arrived as one swallowed sequence; one put together from parts is dropped, unread.
/// </summary>
internal sealed class TerminalReplyGuard(Func<long> clock)
{
    /// <summary>One input event: a key as the screen got it, or a sequence the toolkit swallowed.</summary>
    internal abstract record Input;

    internal sealed record KeyInput(KeyChord Chord, string? Text) : Input;

    internal sealed record SwallowedInput(string Text) : Input;

    /// <summary>How long after a question the guard reads input as a byte stream.</summary>
    internal const int WindowMilliseconds = 3000;

    private readonly List<Input> _held = [];
    private string _progress = "";
    private bool _dropping;
    private long _until;
    /// <summary>A lone Esc key that came while a reply was being dropped: typed, or the start of something new.</summary>
    private KeyInput? _escBeside;

    /// <summary>A reply that arrived whole, as one swallowed sequence.</summary>
    internal event Action<string>? Answered;

    /// <summary>The terminal was just asked something: guard the input for <see cref="WindowMilliseconds"/>.</summary>
    internal void Open(int milliseconds = WindowMilliseconds) => _until = Math.Max(_until, clock() + milliseconds);

    internal bool Active => clock() < _until;

    /// <summary>When the guard ends, on <paramref name="clock"/>'s scale.</summary>
    internal long Until => _until;

    /// <summary>
    /// The events to deliver now, in order, for <paramref name="input"/>: none while it is held or dropped as part of a
    /// reply, the input itself otherwise, after any held key it showed was no reply.
    /// </summary>
    internal IReadOnlyList<Input> Feed(Input input)
    {
        var deliver = new List<Input>();
        if (!Active)
        {
            deliver.AddRange(Release());
            deliver.Add(input);
            return deliver;
        }
        string? text = StreamText(input);
        if (_progress.Length > 0)
        {
            string candidate = text is null ? "" : _progress + text;
            if (text is not null && IsReply(candidate))
            {
                // The whole reply came in parts: dropped, and not read as an answer. An Esc held beside it was typed: it
                // acts now.
                var typed = _escBeside;
                Reset();
                if (typed is not null) deliver.Add(typed);
                return deliver;
            }
            if (text is not null && IsReplyPrefix(candidate))
            {
                _progress = candidate;
                _dropping = true;
                _held.Clear();
                return deliver;
            }
            if (!_dropping)
            {
                // A held key that began nothing is delivered first; this event is then read afresh.
                deliver.AddRange(_held);
                Reset();
            }
            else if (_escBeside is { } heldEsc)
            {
                // After an Esc beside a reply in progress, an event that continues "ESC" begins a new reply (the old one,
                // cut short, is given up); anything else shows the Esc was typed, and both act now.
                _escBeside = null;
                string fresh = "\u001b" + (text ?? "");
                if (text is not null && IsReplyPrefix(fresh))
                {
                    _progress = fresh;
                    _held.Clear();
                    if (IsReply(fresh)) Reset();
                    return deliver;
                }
                // The Esc was typed: it acts now, and the event is read afresh, as where nothing was dropped. A whole reply
                // is an answer, which the Esc beside the cut one had made a lost keystroke (review round 3, L8); anything
                // else acts after the Esc.
                deliver.Add(heldEsc);
                Reset();
            }
            else if (input is KeyInput typedEsc && text == "\u001b")
            {
                // A lone Esc while a reply is being dropped (review round 2): it waits beside the reply, whose real tail is
                // still dropped when it comes, and acts once the reply ends or the next event shows what it began. Read
                // as the start of a new reply, the tail delivered as keys and a "y" could act.
                _escBeside = typedEsc;
                return deliver;
            }
            else if (!(text is { Length: > 0 } && text[0] == '\u001b' && IsReplyPrefix(text)))
            {
                // A reply in progress stays so until its terminator or the guard's end, so its real tail is still dropped
                // when it comes; an event that is not part of it acts now.
                deliver.Add(input);
                return deliver;
            }
            else Reset();
        }
        if (input is SwallowedInput whole && IsReply(whole.Text))
        {
            Answered?.Invoke(whole.Text);
            return deliver;
        }
        if (text is { Length: > 0 } && text[0] == '\u001b' && IsReplyPrefix(text))
        {
            _progress = text;
            if (input is KeyInput) _held.Add(input);
            else _dropping = true;
            return deliver;
        }
        deliver.Add(input);
        return deliver;
    }

    /// <summary>Called on every pass of the screen's loop: once the guard ends, a key it still holds is delivered.</summary>
    internal IReadOnlyList<Input> Tick() => Active || _progress.Length == 0 ? [] : Release();

    private List<Input> Release()
    {
        var released = _dropping ? [] : new List<Input>(_held);
        if (_escBeside is { } typed) released.Add(typed);
        Reset();
        return released;
    }

    private void Reset()
    {
        _held.Clear();
        _progress = "";
        _dropping = false;
        _escBeside = null;
    }

    /// <summary>
    /// What an event adds to the byte stream: a swallowed sequence its text, Esc an ESC, Alt+Shift+P "ESC P" (the start of
    /// a DCS reply), Ctrl+G a BEL (an OSC reply's end), a typed character itself; null for a key no reply holds.
    /// </summary>
    internal static string? StreamText(Input input)
    {
        if (input is SwallowedInput swallowed) return swallowed.Text;
        var (chord, text) = (KeyInput)input;
        if (chord.Key == "Escape" && chord.Mods == KeyMods.None) return "\u001b";
        if (chord.Key == "P" && chord.Mods == (KeyMods.Alt | KeyMods.Shift)) return "\u001bP";
        if (chord.Key == "G" && chord.Mods == KeyMods.Ctrl) return "\u0007";
        if ((chord.Mods & (KeyMods.Ctrl | KeyMods.Alt)) != 0) return null;
        return text is { Length: 1 } && text[0] is >= ' ' and <= '~' ? text : null;
    }

    /// <summary>
    /// Whether a text is a whole terminal reply: CSI (<c>ESC [</c>, an optional <c>?</c>, <c>&gt;</c> or <c>=</c>,
    /// parameters, an optional <c>$</c> or space, and the final of a reply the terminal is asked for: R, c, n, t, u or y),
    /// OSC (<c>ESC ]</c> up to BEL or <c>ESC \</c>) or DCS (<c>ESC P</c> up to <c>ESC \</c>).
    /// </summary>
    internal static bool IsReply(string text) => Scan(text) == ScanResult.Whole;

    /// <summary>Whether a text is the start of a terminal reply (or a whole one).</summary>
    internal static bool IsReplyPrefix(string text) => Scan(text) != ScanResult.No;

    private enum ScanResult { No, Prefix, Whole }

    /// <summary>The finals of the CSI replies asked for: cursor position, device attributes, status, window, kitty flags, DECRPM.</summary>
    private const string ReplyFinals = "Rcntuy";

    private static ScanResult Scan(string text)
    {
        if (text.Length == 0 || text[0] != '\u001b') return ScanResult.No;
        if (text.Length == 1) return ScanResult.Prefix;
        switch (text[1])
        {
            case '[':
            {
                int i = 2;
                if (i < text.Length && text[i] is '?' or '>' or '=') i++;
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is ';' or ':')) i++;
                if (i < text.Length && text[i] is '$' or ' ') i++;
                if (i == text.Length) return ScanResult.Prefix;
                return i == text.Length - 1 && ReplyFinals.Contains(text[i]) ? ScanResult.Whole : ScanResult.No;
            }
            case ']':
            case 'P':
            {
                bool osc = text[1] == ']';
                for (int i = 2; i < text.Length; i++)
                {
                    char c = text[i];
                    if (osc && c == '\u0007') return i == text.Length - 1 ? ScanResult.Whole : ScanResult.No;
                    if (c == '\u001b')
                    {
                        if (i == text.Length - 1) return ScanResult.Prefix;
                        return text[i + 1] == '\\' && i + 1 == text.Length - 1 ? ScanResult.Whole : ScanResult.No;
                    }
                    if (c < ' ' || c == '\u007f') return ScanResult.No;
                }
                return ScanResult.Prefix;
            }
            default:
                return ScanResult.No;
        }
    }
}
