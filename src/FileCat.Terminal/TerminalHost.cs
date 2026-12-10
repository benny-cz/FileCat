using System.Text.RegularExpressions;

namespace FileCat.Terminal;

/// <summary>
/// The terminal, multiplexer and desktop FileCat runs in, read from their environment variables, and the default key
/// bindings each of them takes before FileCat sees a key (H-14). Help and the key rows advertise only chords that arrive:
/// a chord the host takes, or that the terminal's key encoding cannot carry, shows as its plain route instead.
/// Every entry of the table is to be checked in its host, with default settings, before a release (the spec's Check).
/// </summary>
internal sealed partial class TerminalHost
{
    private TerminalHost(string name, IReadOnlySet<string> takes, bool known, bool optionTypesCharacters, bool kittyKeyboard)
    {
        Name = name;
        Takes = takes;
        Known = known;
        OptionTypesCharacters = optionTypesCharacters;
        _kittyKeyboard = kittyKeyboard;
    }

    private readonly bool _kittyKeyboard;

    /// <summary>What Key capture calls the host: the terminal, then any multiplexer and desktop.</summary>
    internal string Name { get; }

    /// <summary>The chords the host takes or the key encoding cannot carry, as FileCat writes them ("Ctrl+Shift+W").</summary>
    internal IReadOnlySet<string> Takes { get; }

    /// <summary>False when no variable named the terminal (as over SSH): Help then lists every plain route.</summary>
    internal bool Known { get; }

    /// <summary>
    /// macOS Terminal and iTerm2 send characters for Option by default, so no Alt chord arrives until the person sets
    /// Option as Meta (Terminal) or Esc+ (iTerm2); Alt chords stop counting as taken once one arrived.
    /// </summary>
    internal bool OptionTypesCharacters { get; }

    /// <summary>Set once a real Alt chord arrived in this session.</summary>
    internal bool AltArrived { get; set; }

    /// <summary>
    /// Whether this host takes <paramref name="chord"/>, or its key encoding cannot carry it: without the kitty protocol
    /// Ctrl+Shift with any letter sends the byte of Ctrl with that letter (Ctrl+Shift+C arrives as Ctrl+C).
    /// </summary>
    internal bool IsTaken(string chord) =>
        Takes.Contains(chord) || !_kittyKeyboard && IsCtrlShiftLetter(chord) ||
        OptionTypesCharacters && !AltArrived && chord.StartsWith("Alt+", StringComparison.Ordinal);

    private static bool IsCtrlShiftLetter(string chord) =>
        chord.Length == CtrlShift.Length + 1 && chord.StartsWith(CtrlShift, StringComparison.Ordinal) && char.IsAsciiLetterUpper(chord[^1]);

    private const string CtrlShift = "Ctrl+Shift+";

    /// <summary>The host of the current process.</summary>
    internal static TerminalHost Current(bool kittyKeyboard) =>
        Detect(Environment.GetEnvironmentVariable, kittyKeyboard, OperatingSystem.IsMacOS());

    private static readonly string[] AltDigits = ["Alt+1", "Alt+2", "Alt+3", "Alt+4", "Alt+5", "Alt+6", "Alt+7", "Alt+8", "Alt+9"];
    private static readonly string[] AltArrows = ["Alt+Left", "Alt+Right", "Alt+Up", "Alt+Down"];
    private static readonly string[] TabCycle = ["Ctrl+Tab", "Ctrl+Shift+Tab"];
    private static readonly string[] TabPages = ["Ctrl+PgUp", "Ctrl+PgDn"];
    /// <summary>Copy and New window, which the terminals of the table keep by default (M-50's Copy path and Copy name).</summary>
    private static readonly string[] CopyAndNewWindow = ["Ctrl+Shift+C", "Ctrl+Shift+N"];
    private static readonly string[] Gnome = ["F1", "F10", "Shift+F10", .. TabPages, .. AltDigits, "Ctrl+Shift+W", .. CopyAndNewWindow];
    private static readonly string[] Terminator = ["Ctrl+Shift+W", .. AltArrows, .. TabPages, .. CopyAndNewWindow];
    private static readonly string[] Tilix = [.. AltArrows, .. TabPages, "Ctrl+Shift+W", .. CopyAndNewWindow];

    /// <summary>
    /// Reads the host from <paramref name="env"/>. <paramref name="kittyKeyboard"/> says whether Terminal.Gui turned the
    /// kitty keyboard protocol on; without it Ctrl+Shift with a letter, Ctrl+Tab, Ctrl+I and Ctrl+M cannot be told from
    /// the keys whose bytes they send (Ctrl+Shift+W arrives as Ctrl+W, FileCat's Close tab).
    /// </summary>
    internal static TerminalHost Detect(Func<string, string?> env, bool kittyKeyboard, bool macOS)
    {
        var takes = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        bool known = false, option = false;
        string term = env("TERM") ?? "";
        string program = env("TERM_PROGRAM") ?? "";
        void Add(string name, IEnumerable<string> chords) { names.Add(name); takes.UnionWith(chords); known = true; }

        if (Has(env, "WT_SESSION"))
            Add("Windows Terminal", ["Ctrl+Shift+W", .. TabCycle, "Alt+Enter", "F11", .. AltArrows, .. CopyAndNewWindow]);
        else if (Has(env, "GNOME_TERMINAL_SCREEN"))
            Add("GNOME Terminal", Gnome);
        else if (Has(env, "TERMINATOR_UUID"))
            Add("Terminator", Terminator);
        else if (Has(env, "TILIX_ID"))
            Add("Tilix", Tilix);
        else if (Has(env, "KONSOLE_VERSION"))
            Add("Konsole", ["Ctrl+Shift+W", .. TabPages, .. AltDigits, .. CopyAndNewWindow]);
        else if (Has(env, "KITTY_WINDOW_ID"))
            Add("kitty", ["Ctrl+Shift+W", .. TabCycle, .. CopyAndNewWindow]);
        else if (program.Equals("WezTerm", StringComparison.OrdinalIgnoreCase))
            Add("WezTerm", ["Ctrl+Shift+W", .. TabCycle, .. TabPages, .. CopyAndNewWindow]);
        else if (program.Equals("ghostty", StringComparison.OrdinalIgnoreCase))
            Add("Ghostty", ["Ctrl+Shift+W", .. TabCycle, .. TabPages, .. (macOS ? [] : AltDigits), .. CopyAndNewWindow]);
        else if (program.Equals("Apple_Terminal", StringComparison.Ordinal))
        {
            // Terminal keeps Home, End, PgUp and PgDn for its scrollback; FileCat accepts them with Shift.
            Add("macOS Terminal", [.. TabCycle, "Home", "End", "PgUp", "PgDn"]);
            option = true;
        }
        else if (program.Equals("iTerm.app", StringComparison.Ordinal))
        {
            Add("iTerm2", []);
            option = true;
        }
        else if (term.StartsWith("rxvt-unicode", StringComparison.Ordinal))
            // Alt arrives as an Esc prefix: Alt+Left reads as Esc, which cancels a review, then Left.
            Add("urxvt", ["Alt+Left", "Alt+Right"]);
        else if (term.StartsWith("foot", StringComparison.Ordinal))
            Add("foot", CopyAndNewWindow);
        else if (Has(env, "ALACRITTY_WINDOW_ID") || term.Equals("alacritty", StringComparison.Ordinal))
            Add("Alacritty", CopyAndNewWindow);
        else if (Has(env, "VTE_VERSION"))
            // A VTE terminal that names only the library (xfce4-terminal among them): every VTE terminal's entries.
            Add("a VTE terminal", [.. Gnome, .. Terminator, .. Tilix]);

        if (Has(env, "TMUX")) { names.Add("tmux"); takes.Add("Ctrl+B"); }
        if (Has(env, "STY") || term.StartsWith("screen", StringComparison.Ordinal)) { names.Add("GNU screen"); takes.Add("Ctrl+A"); }
        if (Has(env, "ZELLIJ"))
        {
            names.Add("Zellij");
            takes.UnionWith(["Ctrl+G", "Ctrl+P", "Ctrl+T", "Ctrl+N", "Ctrl+H", "Ctrl+S", "Ctrl+O", "Ctrl+Q", .. AltArrows]);
        }

        string desktop = env("XDG_CURRENT_DESKTOP") ?? "";
        if (desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase))
        { names.Add("GNOME"); takes.UnionWith(["Alt+F5", "Alt+F6", "Alt+F7", "Alt+F8"]); }
        else if (desktop.Contains("XFCE", StringComparison.OrdinalIgnoreCase))
        { names.Add("Xfce"); takes.UnionWith(["Alt+F3", "Alt+F6", "Alt+F7", "Alt+F8", .. Enumerable.Range(1, 12).Select(n => "Ctrl+F" + n)]); }
        else if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
        { names.Add("KDE Plasma"); takes.UnionWith(["Alt+F3", "Ctrl+F1", "Ctrl+F2", "Ctrl+F3", "Ctrl+F4", "Ctrl+F7", "Ctrl+F9", "Ctrl+F10"]); }
        if (macOS)
        {
            // Mission Control and Spaces, and keyboard navigation.
            names.Add("macOS");
            takes.UnionWith(["Ctrl+Up", "Ctrl+Left", "Ctrl+Right", "Ctrl+F2", "Ctrl+F3", "Ctrl+F4", "Ctrl+F5", "Ctrl+F6", "Ctrl+F7"]);
        }
        if (!kittyKeyboard)
            takes.UnionWith(["Ctrl+Shift+W", "Ctrl+Shift+Tab", "Ctrl+Tab", "Ctrl+I", "Ctrl+M"]);
        string name = names.Count == 0 ? "an unidentified terminal" : string.Join(", ", names);
        return new TerminalHost(name, takes, known, option, kittyKeyboard);
    }

    private static bool Has(Func<string, string?> env, string name) => !string.IsNullOrEmpty(env(name));

    /// <summary>
    /// The plain route for a chord the host takes: what Help and the key rows show instead. Several chords have one route
    /// for the whole group as Help writes it ("Alt+Left/Right"); an empty route drops the chord.
    /// </summary>
    private static readonly Dictionary<string, string> Routes = new(StringComparer.Ordinal)
    {
        ["Alt+Left/Right"] = "[ and ]", ["Ctrl+PgUp/PgDn"] = "Backspace", ["Ctrl+Left/Right"] = "Alt+B/F",
        ["Ctrl+F3/F4/F5/F6/F7"] = "O", ["PgUp/PgDn"] = "Shift+PgUp/PgDn", ["Alt+B/F"] = "",
        ["Ctrl+Tab"] = ".", ["Ctrl+Shift+Tab"] = ",", ["Ctrl+PgUp"] = "Backspace", ["Ctrl+PgDn"] = "",
        ["F1"] = "?", ["F10"] = "Ctrl+Q", ["F11"] = "", ["F12"] = "Ctrl+J", ["Shift+F10"] = "C",
        ["Alt+Left"] = "[", ["Alt+Right"] = "]", ["Alt+Up"] = "", ["Alt+Down"] = "", ["Alt+Enter"] = "A",
        ["Alt+F7"] = "F", ["Alt+F3"] = "the C menu", ["Alt+F5"] = "the C menu", ["Alt+F6"] = "the C menu", ["Alt+F8"] = "the C menu",
        ["Ctrl+Up"] = "the C menu", ["Ctrl+T"] = "the C menu", ["Ctrl+W"] = "the C menu", ["Ctrl+A"] = "Home",
        ["Ctrl+Left"] = "", ["Ctrl+Right"] = "", ["Ctrl+G"] = "", ["Ctrl+O"] = "the C menu", ["Ctrl+Q"] = "F10",
        ["Home"] = "Shift+Home", ["End"] = "Shift+End", ["PgUp"] = "Shift+PgUp", ["PgDn"] = "Shift+PgDn",
        ["Ctrl+Shift+W"] = "Alt+W", ["Alt+W"] = "the C menu", ["Alt+B"] = "", ["Alt+F"] = "",
        ["Ctrl+Shift+C"] = "the C menu", ["Ctrl+Shift+N"] = "the C menu", ["Alt+."] = "the C menu",
        ["Ctrl+I"] = "I", ["Ctrl+M"] = "Enter", ["Ctrl+B"] = "", ["Ctrl+H"] = "Backspace",
    };

    // A modifier with punctuation is a chord too (Alt+., I-07); / is left out, as it joins a group's keys.
    [GeneratedRegex(@"(?<![\w+/])(?:(?:(?:Ctrl|Alt|Shift)\+)*(?:F\d{1,2}|PgUp|PgDn|Left|Right|Up|Down|Tab|Enter|Home|End|[A-Z0-9])(?:/(?:F\d{1,2}|PgUp|PgDn|Left|Right|Up|Down|[A-Z0-9]))*|(?:(?:Ctrl|Alt|Shift)\+)+[.,;'=`\[\]\-])(?![\w+])")]
    private static partial Regex ChordPattern();

    [GeneratedRegex(@"(?<![\w+/])(\S+) or \1(?![\w+])")]
    private static partial Regex RepeatedRoute();

    /// <summary>The chords a token names: "Ctrl+F3/F4" is Ctrl+F3 and Ctrl+F4.</summary>
    internal static IEnumerable<string> Chords(string token)
    {
        string[] parts = token.Split('/');
        int plus = parts[0].LastIndexOf('+');
        string prefix = plus >= 0 ? parts[0][..(plus + 1)] : "";
        yield return parts[0];
        foreach (string part in parts.Skip(1)) yield return prefix + part;
    }

    /// <summary>Whether <paramref name="token"/> names a chord: a modifier, an F-key, or a named key the host takes alone.</summary>
    private bool IsChordToken(string token) =>
        token.Contains('+') || token.StartsWith('F') && token.Length > 1 && char.IsAsciiDigit(token[1]) || Takes.Contains(token);

    private bool TokenTaken(string token) => IsChordToken(token) && Chords(token).Any(IsTaken);

    /// <summary>The chords the host takes that <paramref name="text"/> still names, for tests and Key capture.</summary>
    internal IEnumerable<string> TakenChordsIn(string text) =>
        ChordPattern().Matches(text).Select(match => match.Value).Where(IsChordToken)
            .SelectMany(Chords).Where(IsTaken).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="text"/> as this host should show it: each chord it takes replaced by its plain route, or dropped
    /// with its joining "or" when it has none.
    /// </summary>
    internal string Advertise(string text)
    {
        if (Takes.Count == 0 && !OptionTypesCharacters) return text;
        // Ctrl+Q quits only when pressed twice; F10, its route, quits at once: the phrase gives way as a whole (Zellij keeps
        // Ctrl+Q), so Help never says "F10 twice".
        if (IsTaken("Ctrl+Q"))
            text = text.Replace("Ctrl+Q twice", IsTaken("F10") ? "the C menu" : "F10", StringComparison.Ordinal)
                .Replace(" (Ctrl+Q too, pressed twice)", "", StringComparison.Ordinal);
        // Where the host keeps F10 (GNOME, VTE), "F10 quits at once" has nothing to offer: the key row of Ctrl+Q's first
        // press said "(Ctrl+Q quits at once)" through F10's route, which is false (review round 2).
        if (IsTaken("F10"))
            text = text.Replace(" (F10 quits at once).", ".", StringComparison.Ordinal)
                .Replace("; F10 quits at once.", ".", StringComparison.Ordinal)
                // F10's route says "Ctrl+Q twice" itself: Help's "(Ctrl+Q too, pressed twice)" would say it again (review
                // round 3, nit 14).
                .Replace(" (Ctrl+Q too, pressed twice)", "", StringComparison.Ordinal);
        // Twice: a route may itself be a chord the host takes (Ctrl+Shift+W's Alt+W, where Option types characters).
        for (int pass = 0; pass < 2; pass++)
            text = Tidy(ChordPattern().Replace(text, match =>
            {
                string token = match.Value;
                if (!TokenTaken(token)) return token;
                // F10 quits at once, its route only when pressed twice: "Ctrl+Q twice", or the C menu where the host keeps both.
                if (token == "F10") return IsTaken("Ctrl+Q") ? "the C menu" : "Ctrl+Q twice";
                if (Routes.TryGetValue(token, out string? whole)) return whole;
                string first = Chords(token).First(IsTaken);
                return Routes.TryGetValue(first, out string? route) ? route : "the C menu";
            }));
        return text;
    }

    /// <summary>Joins left by a dropped chord or a route named twice: "Alt+W or " stays "Alt+W", "X or X" is "X".</summary>
    private static string Tidy(string text)
    {
        string tidy = text.Replace(" or  ", " ", StringComparison.Ordinal).Replace("  or ", " ", StringComparison.Ordinal)
            .Replace(" or .", ".", StringComparison.Ordinal).Replace(" or ,", ",", StringComparison.Ordinal)
            .Replace(" or ;", ";", StringComparison.Ordinal);
        return RepeatedRoute().Replace(tidy, "$1");
    }
}
