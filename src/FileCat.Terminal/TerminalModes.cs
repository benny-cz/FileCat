using System.Globalization;
using System.Text.RegularExpressions;

namespace FileCat.Terminal;

/// <summary>How names with right-to-left letters show (M-66).</summary>
internal enum RightToLeftNames
{
    /// <summary>FileCat puts each name in visual order; the terminal draws cells left to right.</summary>
    Reorder,
    /// <summary>Right-to-left letters show as escapes: the terminal may reorder them a second time.</summary>
    Escape,
}

/// <summary>What mode 2027 (grapheme clusters, DECRPM) said at the first start.</summary>
internal enum GraphemeMode { Unknown, Unsupported, AlreadyOn, SetByFileCat }

/// <summary>
/// The terminal modes FileCat sets at every start and resume and restores at every exit, suspend and handoff (M-66, spec
/// §3.9): explicit bidi (<c>CSI 8 l</c>, so a VTE terminal does not reorder the names FileCat ordered), autowrap off
/// (<c>CSI ? 7 l</c>, so a row that overflows is cut, never wrapped onto the next row or scrolling the screen) and, where
/// the terminal offers it switched off, grapheme clusters (mode 2027). The first start asks, before the first frame, how
/// autowrap and mode 2027 are set (DECRQM; their replies end in <c>y</c>, which no request of Terminal.Gui's takes), and
/// asks once how wide an East Asian Ambiguous character draws (the width probe). The answers last for the process.
/// </summary>
internal static partial class TerminalModes
{
    private const string Esc = "\u001b";

    internal static readonly string AutowrapQuery = Esc + "[?7$p";
    internal static readonly string GraphemeQuery = Esc + "[?2027$p";
    internal static readonly string ExplicitBidi = Esc + "[8l";
    internal static readonly string ImplicitBidi = Esc + "[8h";
    internal static readonly string AutowrapOff = Esc + "[?7l";
    internal static readonly string AutowrapOn = Esc + "[?7h";
    internal static readonly string GraphemesOn = Esc + "[?2027h";
    internal static readonly string GraphemesOff = Esc + "[?2027l";

    /// <summary>
    /// The width probe: save the cursor, print one East Asian Ambiguous character at row 2, column 1, ask where the cursor
    /// is, restore the cursor. Row 2, because on row 1 the reply <c>CSI 1;2R</c> reads as Shift+F3.
    /// </summary>
    internal static readonly string WidthProbe = Esc + "7" + Esc + "[2;1H" + (char)0xE9 + Esc + "[6n" + Esc + "8";

    private static readonly object Gate = new();
    private static bool _queriesSent;
    private static long _queriesSentAt;

    /// <summary>Autowrap as the terminal had it at the first start: true set, false reset, null when it did not say.</summary>
    internal static bool? AutowrapFound { get; private set; }

    internal static GraphemeMode Graphemes { get; private set; }

    /// <summary>Whether the width probe went out (once per process).</summary>
    internal static bool ProbeSent { get; set; }

    /// <summary>How long FileCat accepts an answer to one of its own queries, after which a late reply is dropped.</summary>
    internal const int AnswerMilliseconds = 2000;

    /// <summary>
    /// What to write right after the toolkit starts, before the first frame: at the first start the two questions, then
    /// at every start explicit bidi, autowrap off and, where FileCat turned it on, grapheme clusters.
    /// </summary>
    internal static string StartSequence(long now)
    {
        lock (Gate)
        {
            string queries = "";
            if (!_queriesSent)
            {
                _queriesSent = true;
                _queriesSentAt = now;
                queries = AutowrapQuery + GraphemeQuery;
            }
            return queries + ExplicitBidi + AutowrapOff + (Graphemes == GraphemeMode.SetByFileCat ? GraphemesOn : "");
        }
    }

    /// <summary>What to write before an exit, a suspend or a handoff: the terminal's own modes back as found.</summary>
    internal static string EndSequence()
    {
        lock (Gate)
            return ImplicitBidi + (AutowrapFound == false ? "" : AutowrapOn) + (Graphemes == GraphemeMode.SetByFileCat ? GraphemesOff : "");
    }

    [GeneratedRegex(@"^\u001b\[\?(\d{1,5});(\d)\$y$", RegexOptions.CultureInvariant)]
    private static partial Regex ModeReport();

    [GeneratedRegex(@"^\u001b\[(\d{1,4});(\d{1,4})R$", RegexOptions.CultureInvariant)]
    private static partial Regex CursorReport();

    /// <summary>
    /// A whole reply to one of FileCat's mode questions (DECRPM: <c>CSI ? mode ; value $ y</c>), within two seconds of the
    /// question. Returns the sequence to write in answer (<c>CSI ? 2027 h</c> when the terminal has the mode switched off),
    /// or null; <paramref name="changed"/> says whether the screen must be drawn again.
    /// </summary>
    internal static string? Answered(string reply, long now, out bool changed)
    {
        changed = false;
        if (ModeReport().Match(reply) is not { Success: true } match) return null;
        lock (Gate)
        {
            if (!_queriesSent || now - _queriesSentAt > AnswerMilliseconds) return null;
            int mode = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int value = match.Groups[2].Value[0] - '0';
            if (mode == 7 && AutowrapFound is null)
            {
                // 1 and 3 are set (3 permanently), 2 and 4 reset; 0 says the mode is unknown.
                AutowrapFound = value is 1 or 3 ? true : value is 2 or 4 ? false : null;
                return null;
            }
            if (mode == 2027 && Graphemes == GraphemeMode.Unknown)
            {
                Graphemes = value switch { 1 or 3 => GraphemeMode.AlreadyOn, 2 => GraphemeMode.SetByFileCat, _ => GraphemeMode.Unsupported };
                changed = Graphemes is GraphemeMode.AlreadyOn or GraphemeMode.SetByFileCat;
                TerminalText.GraphemeClusters = changed;
                return Graphemes == GraphemeMode.SetByFileCat ? GraphemesOn : null;
            }
            return null;
        }
    }

    /// <summary>
    /// The width probe's answer: true when the ambiguous character took two cells (the cursor at column 3), false for one
    /// (column 2), null for any other reply, which is not the probe's.
    /// </summary>
    internal static bool? ProbeAnswer(string? reply)
    {
        if (reply is null || CursorReport().Match(reply) is not { Success: true } match || match.Groups[1].Value != "2") return null;
        return match.Groups[2].Value switch { "2" => false, "3" => true, _ => null };
    }

    /// <summary>
    /// Where right-to-left names are reordered by FileCat, and where they show escaped: inside a multiplexer (tmux, GNU
    /// screen, Zellij), which does not pass the bidi mode on to the terminal outside, and in Konsole, mintty, macOS
    /// Terminal and iTerm2, which may reorder text whatever the mode says (not checked live).
    /// </summary>
    internal static (RightToLeftNames Names, string Reason) DetectRightToLeft(Func<string, string?> env)
    {
        static bool Has(Func<string, string?> env, string name) => !string.IsNullOrEmpty(env(name));
        string program = env("TERM_PROGRAM") ?? "";
        if (ColorDepthDetector.InsideMultiplexer(env) || Has(env, "ZELLIJ"))
            return (RightToLeftNames.Escape, "a terminal multiplexer, which does not pass the bidi mode on");
        if (Has(env, "KONSOLE_VERSION")) return (RightToLeftNames.Escape, "Konsole, which may reorder text in any mode");
        if (program.Equals("mintty", StringComparison.OrdinalIgnoreCase))
            return (RightToLeftNames.Escape, "mintty, which may reorder text in any mode");
        if (program is "Apple_Terminal" or "iTerm.app")
            return (RightToLeftNames.Escape, program == "iTerm.app" ? "iTerm2, not checked" : "macOS Terminal, not checked");
        return (RightToLeftNames.Reorder, "the terminal draws cells in order once bidi is explicit");
    }

    /// <summary>For tests: forget the first start's questions and answers.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _queriesSent = false;
            _queriesSentAt = 0;
            AutowrapFound = null;
            Graphemes = GraphemeMode.Unknown;
            ProbeSent = false;
        }
    }
}
