using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>Which keys that quit reach FileCat on this host: F10, which quits at once, and Ctrl+Q, which is pressed twice.</summary>
internal enum QuitRoutes
{
    Both,
    F10Taken,

    /// <summary>Zellij keeps Ctrl+Q for itself.</summary>
    CtrlQTaken,

    /// <summary>Quit is reached through the Actions menu alone.</summary>
    BothTaken,
}

/// <summary>
/// The terminal, multiplexer and desktop FileCat runs in, read from their environment variables, and the default key
/// bindings each of them takes before FileCat sees a key (H-14). Help and the key rows advertise only chords that arrive:
/// a chord the host takes, or that the terminal's key encoding cannot carry, shows as its plain route instead.
/// Every entry of the table is to be checked in its host, with default settings, before a release (the spec's Check).
/// </summary>
internal sealed class TerminalHost
{
    private TerminalHost(LocalizedText name, IReadOnlySet<string> takes, bool known, bool optionTypesCharacters, bool kittyKeyboard)
    {
        Name = name;
        Takes = takes;
        _taken = [.. takes.Select(KeyChord.Parse)];
        Known = known;
        OptionTypesCharacters = optionTypesCharacters;
        _kittyKeyboard = kittyKeyboard;
    }

    private readonly bool _kittyKeyboard;
    private readonly HashSet<KeyChord> _taken;

    /// <summary>What Key capture calls the host: the terminal, then any multiplexer and desktop.</summary>
    internal LocalizedText Name { get; }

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
    internal bool IsTaken(KeyChord chord) =>
        _taken.Contains(chord) || !_kittyKeyboard && chord is { Mods: KeyMods.Ctrl | KeyMods.Shift, Key: [>= 'A' and <= 'Z'] } ||
        OptionTypesCharacters && !AltArrived && (chord.Mods & (KeyMods.Ctrl | KeyMods.Alt)) == KeyMods.Alt;

    /// <param name="chord">The chord as FileCat writes it ("Ctrl+Shift+W").</param>
    internal bool IsTaken([Technical] string chord) => IsTaken(KeyChord.Parse(chord));

    private static readonly KeyChord F10 = new("F10", KeyMods.None), CtrlQ = new("Q", KeyMods.Ctrl);

    /// <summary>Which wording a sentence about quitting has here.</summary>
    internal QuitRoutes QuitRoutes => (IsTaken(F10), IsTaken(CtrlQ)) switch
    {
        (false, false) => QuitRoutes.Both,
        (true, false) => QuitRoutes.F10Taken,
        (false, true) => QuitRoutes.CtrlQTaken,
        _ => QuitRoutes.BothTaken,
    };

    /// <summary>The host of the current process.</summary>
    internal static TerminalHost Current(bool kittyKeyboard) =>
        Detect(Environment.GetEnvironmentVariable, kittyKeyboard, OperatingSystem.IsMacOS());

    [Technical]
    private static readonly string[] AltDigits = ["Alt+1", "Alt+2", "Alt+3", "Alt+4", "Alt+5", "Alt+6", "Alt+7", "Alt+8", "Alt+9"];
    [Technical]
    private static readonly string[] CtrlFunctionKeys =
        ["Ctrl+F1", "Ctrl+F2", "Ctrl+F3", "Ctrl+F4", "Ctrl+F5", "Ctrl+F6", "Ctrl+F7", "Ctrl+F8", "Ctrl+F9", "Ctrl+F10", "Ctrl+F11", "Ctrl+F12"];
    [Technical]
    private static readonly string[] AltArrows = ["Alt+Left", "Alt+Right", "Alt+Up", "Alt+Down"];
    [Technical]
    private static readonly string[] TabCycle = ["Ctrl+Tab", "Ctrl+Shift+Tab"];
    [Technical]
    private static readonly string[] TabPages = ["Ctrl+PgUp", "Ctrl+PgDn"];
    /// <summary>Copy and New window, which the terminals of the table keep by default (M-50's Copy path and Copy name).</summary>
    [Technical]
    private static readonly string[] CopyAndNewWindow = ["Ctrl+Shift+C", "Ctrl+Shift+N"];
    [Technical]
    private static readonly string[] Gnome = ["F1", "F10", "Shift+F10", .. TabPages, .. AltDigits, "Ctrl+Shift+W", .. CopyAndNewWindow];
    [Technical]
    private static readonly string[] Terminator = ["Ctrl+Shift+W", .. AltArrows, .. TabPages, .. CopyAndNewWindow];
    [Technical]
    private static readonly string[] Tilix = [.. AltArrows, .. TabPages, "Ctrl+Shift+W", .. CopyAndNewWindow];

    /// <summary>What a terminal without the kitty keyboard protocol cannot tell from other keys.</summary>
    [Technical]
    private static readonly string[] NotWithoutKitty = ["Ctrl+Shift+W", "Ctrl+Shift+Tab", "Ctrl+Tab", "Ctrl+I", "Ctrl+M"];

    /// <summary>
    /// Reads the host from <paramref name="env"/>. <paramref name="kittyKeyboard"/> says whether Terminal.Gui turned the
    /// kitty keyboard protocol on; without it Ctrl+Shift with a letter, Ctrl+Tab, Ctrl+I and Ctrl+M cannot be told from
    /// the keys whose bytes they send (Ctrl+Shift+W arrives as Ctrl+W, FileCat's Close tab).
    /// </summary>
    internal static TerminalHost Detect(Func<string, string?> env, bool kittyKeyboard, bool macOS)
    {
        var takes = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<LocalizedText>();
        bool known = false, option = false;
        string term = env("TERM") ?? "";
        string program = env("TERM_PROGRAM") ?? "";
        void Take(LocalizedText name, [Technical] IEnumerable<string> chords) { names.Add(name); takes.UnionWith(chords); }
        void Add(LocalizedText name, [Technical] IEnumerable<string> chords) { Take(name, chords); known = true; }
        static LocalizedText Named([Technical] string product) => TerminalText.Code(product);

        if (Has(env, "WT_SESSION"))
            Add(Named("Windows Terminal"), ["Ctrl+Shift+W", .. TabCycle, "Alt+Enter", "F11", .. AltArrows, .. CopyAndNewWindow]);
        else if (Has(env, "GNOME_TERMINAL_SCREEN"))
            Add(Named("GNOME Terminal"), Gnome);
        else if (Has(env, "TERMINATOR_UUID"))
            Add(Named("Terminator"), Terminator);
        else if (Has(env, "TILIX_ID"))
            Add(Named("Tilix"), Tilix);
        else if (Has(env, "KONSOLE_VERSION"))
            Add(Named("Konsole"), ["Ctrl+Shift+W", .. TabPages, .. AltDigits, .. CopyAndNewWindow]);
        else if (Has(env, "KITTY_WINDOW_ID"))
            Add(Named("kitty"), ["Ctrl+Shift+W", .. TabCycle, .. CopyAndNewWindow]);
        else if (program.Equals("WezTerm", StringComparison.OrdinalIgnoreCase))
            Add(Named("WezTerm"), ["Ctrl+Shift+W", .. TabCycle, .. TabPages, .. CopyAndNewWindow]);
        else if (program.Equals("ghostty", StringComparison.OrdinalIgnoreCase))
            Add(Named("Ghostty"), ["Ctrl+Shift+W", .. TabCycle, .. TabPages, .. (macOS ? [] : AltDigits), .. CopyAndNewWindow]);
        else if (program.Equals("Apple_Terminal", StringComparison.Ordinal))
        {
            // Terminal keeps Home, End, PgUp and PgDn for its scrollback; FileCat accepts them with Shift.
            Add(Named("macOS Terminal"), [.. TabCycle, "Home", "End", "PgUp", "PgDn"]);
            option = true;
        }
        else if (program.Equals("iTerm.app", StringComparison.Ordinal))
        {
            Add(Named("iTerm2"), []);
            option = true;
        }
        else if (term.StartsWith("rxvt-unicode", StringComparison.Ordinal))
            // Alt arrives as an Esc prefix: Alt+Left reads as Esc, which cancels a review, then Left.
            Add(Named("urxvt"), ["Alt+Left", "Alt+Right"]);
        else if (term.StartsWith("foot", StringComparison.Ordinal))
            Add(Named("foot"), CopyAndNewWindow);
        else if (Has(env, "ALACRITTY_WINDOW_ID") || term.Equals("alacritty", StringComparison.Ordinal))
            Add(Named("Alacritty"), CopyAndNewWindow);
        else if (Has(env, "VTE_VERSION"))
            // A VTE terminal that names only the library (xfce4-terminal among them): every VTE terminal's entries.
            Add(TerminalMsg.AVteTerminalText, [.. Gnome, .. Terminator, .. Tilix]);

        if (Has(env, "TMUX")) Take(Named("tmux"), ["Ctrl+B"]);
        if (Has(env, "STY") || term.StartsWith("screen", StringComparison.Ordinal)) Take(Named("GNU screen"), ["Ctrl+A"]);
        if (Has(env, "ZELLIJ"))
            Take(Named("Zellij"), ["Ctrl+G", "Ctrl+P", "Ctrl+T", "Ctrl+N", "Ctrl+H", "Ctrl+S", "Ctrl+O", "Ctrl+Q", .. AltArrows]);

        string desktop = env("XDG_CURRENT_DESKTOP") ?? "";
        if (desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase))
            Take(Named("GNOME"), ["Alt+F5", "Alt+F6", "Alt+F7", "Alt+F8"]);
        else if (desktop.Contains("XFCE", StringComparison.OrdinalIgnoreCase))
            Take(Named("Xfce"), ["Alt+F3", "Alt+F6", "Alt+F7", "Alt+F8", .. CtrlFunctionKeys]);
        else if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
            Take(Named("KDE Plasma"), ["Alt+F3", "Ctrl+F1", "Ctrl+F2", "Ctrl+F3", "Ctrl+F4", "Ctrl+F7", "Ctrl+F9", "Ctrl+F10"]);
        if (macOS)
            // Mission Control and Spaces, and keyboard navigation.
            Take(Named("macOS"), ["Ctrl+Up", "Ctrl+Left", "Ctrl+Right", "Ctrl+F2", "Ctrl+F3", "Ctrl+F4", "Ctrl+F5", "Ctrl+F6", "Ctrl+F7"]);
        if (!kittyKeyboard)
            takes.UnionWith(NotWithoutKitty);
        var name = names.Count == 0 ? TerminalMsg.UnidentifiedTerminalText : Fmt.List(names, ListKind.Plain);
        return new TerminalHost(name, takes, known, option, kittyKeyboard);
    }

    private static bool Has(Func<string, string?> env, [Technical] string name) => !string.IsNullOrEmpty(env(name));

    /// <summary>
    /// The plain route for a chord the host takes: what Help and the key rows show instead. Several chords have one route
    /// for the whole group as Help writes it ("Alt+Left/Right"); an empty route drops the chord. A chord that is not here is
    /// reached through the Actions menu.
    /// </summary>
    // l10n: technical (names of keys as KeyChord.Parse reads them)
    private static readonly Dictionary<string, string> Routes = new(StringComparer.Ordinal)
    {
        ["Alt+Left/Right"] = "[ and ]", ["Home/End"] = "Shift+Home/End", ["Ctrl+PgUp/PgDn"] = "Backspace", ["Ctrl+Left/Right"] = "Alt+B/F",
        ["Ctrl+F3/F4/F5/F6/F7"] = "O", ["PgUp/PgDn"] = "Shift+PgUp/PgDn", ["Alt+B/F"] = "",
        ["Ctrl+Tab"] = ".", ["Ctrl+Shift+Tab"] = ",", ["Ctrl+PgUp"] = "Backspace", ["Ctrl+PgDn"] = "",
        ["F1"] = "?", ["F10"] = "Ctrl+Q", ["F11"] = "", ["F12"] = "Ctrl+J", ["Shift+F10"] = "C",
        ["Alt+Left"] = "[", ["Alt+Right"] = "]", ["Alt+Up"] = "", ["Alt+Down"] = "", ["Alt+Enter"] = "A", ["Alt+F7"] = "F",
        ["Ctrl+A"] = "Home", ["Ctrl+Left"] = "", ["Ctrl+Right"] = "", ["Ctrl+G"] = "", ["Ctrl+Q"] = "F10",
        ["Home"] = "Shift+Home", ["End"] = "Shift+End", ["PgUp"] = "Shift+PgUp", ["PgDn"] = "Shift+PgDn",
        ["Ctrl+Shift+W"] = "Alt+W", ["Alt+B"] = "", ["Alt+F"] = "", ["Ctrl+I"] = "I", ["Ctrl+M"] = "Enter", ["Ctrl+B"] = "",
        ["Ctrl+H"] = "Backspace",
        // Tab does the same on Checksums, and no menu does.
        ["Alt+A"] = "",
    };

    private static readonly Dictionary<KeyChord, string> RoutesOfOneKey =
        Routes.Where(entry => !entry.Key.Contains('/')).ToDictionary(entry => KeyChord.Parse(entry.Key), entry => entry.Value);

    /// <summary>The chords a token names: "Ctrl+F3/F4" is Ctrl+F3 and Ctrl+F4.</summary>
    internal static IEnumerable<string> Chords(string token)
    {
        string[] parts = token.Split('/');
        int plus = parts[0].LastIndexOf('+');
        string prefix = plus >= 0 ? parts[0][..(plus + 1)] : "";
        yield return parts[0];
        foreach (string part in parts.Skip(1)) yield return prefix + part;
    }

    /// <summary>The chords the host takes that <paramref name="text"/> still names.</summary>
    internal IEnumerable<KeyChord> TakenChordsIn(TextSegments text)
    {
        for (int i = 0; i < text.Count; i++)
        {
            if (text[i].Key is null) continue;
            foreach (var chord in GroupAt(text, ref i).Chords)
                if (IsTaken(chord)) yield return chord;
        }
    }

    /// <summary>
    /// What stands for a key that this host takes: the key of its plain route, or the Actions menu where no other key does the
    /// same; null for a key that is left out.
    /// </summary>
    /// <param name="menu">The key that opens the Actions menu now.</param>
    internal LocalizedText? Route(KeyChord chord, KeyChord? menu = null)
    {
        // F10 quits at once, its route only when pressed twice.
        if (chord == F10) return IsTaken(CtrlQ) ? Menu() : TerminalMsg.CtrlQTwiceText();
        return !RoutesOfOneKey.TryGetValue(chord, out string? route) ? Menu() : route.Length == 0 ? null : KeyText(route);

        LocalizedText Menu() => TerminalMsg.TheCMenuText(menu ?? new KeyChord("C", KeyMods.None));
    }

    /// <summary>
    /// One of FileCat's texts as this host should show it: a key that it takes gives way to its plain route, and keys that do
    /// the same ("F8 or Del") name each way that is left once.
    /// </summary>
    internal TextSegments Advertise(TextSegments text, KeyChord? menu = null)
    {
        if (Takes.Count == 0 && !OptionTypesCharacters || !text.Any(part => part.Key is not null)) return text;
        // Twice: a route may itself be a chord the host takes (Ctrl+Shift+W's Alt+W, where Option types characters).
        return Routed(Routed(text, menu), menu);
    }

    private TextSegments Routed(TextSegments text, KeyChord? menu)
    {
        var joints = new OrJoints();
        var shown = new List<TextSegment>(text.Count);
        for (int i = 0; i < text.Count; i++)
        {
            if (text[i].Key is null)
            {
                shown.Add(text[i]);
                continue;
            }
            var ways = new List<IReadOnlyList<KeyGroup>> { ChainAt(text, ref i) };
            // The keys that do the same follow with the words of a list between them, as Fmt.OneOf writes it.
            var ends = new List<int> { i };
            var between = new List<string>();
            for (int end = i; end + 2 < text.Count && text[end + 1].Kind == SegmentKind.Literal && text[end + 2].Key is not null && joints.Has(text[end + 1].Text);)
            {
                between.Add(text[end + 1].Text);
                end += 2;
                ways.Add(ChainAt(text, ref end));
                ends.Add(end);
            }
            int count = ways.Count;
            while (count > 1 && !between.Take(count - 1).SequenceEqual(joints.Of(count))) count--;
            i = ends[count - 1];
            var left = ways.Take(count).Select(way => RoutesOf(way, menu)).Where(way => way.Count > 0)
                .DistinctBy(way => string.Concat(way.Select(part => part.Text)), StringComparer.Ordinal).ToList();
            for (int way = 0; way < left.Count; way++)
            {
                if (way > 0) shown.Add(Words(joints.Of(left.Count)[way - 1]));
                shown.AddRange(left[way]);
            }
        }
        return text.With(shown);
    }

    /// <summary>What a list writes between keys that do the same, in the language of the interface.</summary>
    private sealed class OrJoints
    {
        private readonly string[] _two = Between(2), _four = Between(4);

        internal bool Has(string words) => words == _two[0] || _four.Contains(words);

        internal string[] Of(int count) => count < 2 ? [] : count == 2 ? _two : [_four[0], .. Enumerable.Repeat(_four[1], count - 3), _four[2]];

        private static string[] Between(int count) => [.. Fmt.List(Enumerable.Repeat(LocalizedText.Of(MessageArg.Key(F10)), count), ListKind.Or)
            .ToSegments().Where(part => part.Kind == SegmentKind.Literal).Select(part => part.Text)];
    }

    /// <summary>A key, or keys with slashes between them, where a modifier of the first belongs to each: "Alt+Left/Right".</summary>
    private readonly record struct KeyGroup(IReadOnlyList<KeyChord> Chords, IReadOnlyList<TextSegment> Parts);

    /// <param name="index">Where the group begins; then where it ends.</param>
    private static KeyGroup GroupAt(TextSegments text, ref int index)
    {
        var first = text[index].Key!.Value;
        var chords = new List<KeyChord> { first };
        var parts = new List<TextSegment> { text[index] };
        // A key with a modifier of its own is another group: "Ctrl+T/Ctrl+W".
        while (JoinedKey(text, index) is { Mods: KeyMods.None } next)
        {
            chords.Add(next with { Mods = first.Mods });
            parts.AddRange([text[index + 1], text[index + 2]]);
            index += 2;
        }
        return new KeyGroup(chords, parts);
    }

    /// <summary>The key that a slash joins to the one at <paramref name="index"/>.</summary>
    private static KeyChord? JoinedKey(TextSegments text, int index) =>
        index + 2 < text.Count && text[index + 1] is { Kind: SegmentKind.Literal, Text: "/" } ? text[index + 2].Key : null;

    /// <summary>The groups that slashes join: "F3/Alt+F3".</summary>
    /// <param name="index">Where the first begins; then where the last ends.</param>
    private static List<KeyGroup> ChainAt(TextSegments text, ref int index)
    {
        var chain = new List<KeyGroup> { GroupAt(text, ref index) };
        while (JoinedKey(text, index) is not null)
        {
            index += 2;
            chain.Add(GroupAt(text, ref index));
        }
        return chain;
    }

    /// <summary>What the screen shows for groups that slashes join: each different way once.</summary>
    private IReadOnlyList<TextSegment> RoutesOf(IReadOnlyList<KeyGroup> chain, KeyChord? menu)
    {
        var shown = new List<TextSegment>();
        foreach (var way in chain.Select(group => RouteOf(group, menu)).Where(way => way.Count > 0)
            .DistinctBy(way => string.Concat(way.Select(part => part.Text)), StringComparer.Ordinal))
        {
            if (shown.Count > 0) shown.Add(Words("/"));
            shown.AddRange(way);
        }
        return shown;
    }

    /// <summary>What the screen shows for a group: itself, its own route, or that of its first key that the host takes.</summary>
    private IReadOnlyList<TextSegment> RouteOf(KeyGroup group, KeyChord? menu)
    {
        if (!group.Chords.Any(IsTaken)) return group.Parts;
        if (group.Chords.Count > 1)
            foreach (var (keys, route) in Routes)
                if (keys.Contains('/') && Chords(keys).Select(KeyChord.Parse).SequenceEqual(group.Chords)) return PartsOf(route);
        // Keys that share no modifier are named one by one.
        if (group.Chords is [{ Mods: KeyMods.None }, _, ..])
            return RoutesOf([.. group.Chords.Select((chord, i) => new KeyGroup([chord], [group.Parts[2 * i]]))], menu);
        return Route(group.Chords.First(IsTaken), menu) is { } way ? [.. way.ToSegments()] : [];
    }

    private static IReadOnlyList<TextSegment> PartsOf(string route)
    {
        if (route.Length == 0) return [];
        // Two keys that do one thing each, in the words of a list: "[ and ]".
        if (route.Split(" and ") is [var one, var other]) return [.. Fmt.List([KeyText(one), KeyText(other)], ListKind.And).ToSegments()];
        var parts = new List<TextSegment>();
        foreach (string key in route.Split('/'))
        {
            if (parts.Count > 0) parts.Add(Words("/"));
            parts.AddRange(KeyText(key).ToSegments());
        }
        return parts;
    }

    private static LocalizedText KeyText(string key) => LocalizedText.Of(MessageArg.Key(KeyChord.Parse(key)));

    private static TextSegment Words(string text) => new(text, SegmentKind.Literal, null, null);
}
