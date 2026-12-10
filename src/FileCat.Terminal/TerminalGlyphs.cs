namespace FileCat.Terminal;

/// <summary>
/// The glyph tiers of spec §3.9. <see cref="Full"/>: box drawing, eighth blocks, shades, arrows and the ellipsis, in hosts
/// whose default fonts have them. <see cref="Safe"/>: full blocks and shades only, light lines, and the WGL4 glyphs conhost's
/// fonts carry. <see cref="Narrow"/>: ASCII for FileCat's structure where East Asian Ambiguous characters draw wide.
/// <see cref="Ascii"/>: a non-UTF-8 locale.
/// </summary>
internal enum GlyphTier { Full, Safe, Narrow, Ascii }

internal static class TerminalGlyphs
{
    /// <summary>The tier the screen draws in; tests keep the default.</summary>
    internal static GlyphTier Tier { get; set; } = GlyphTier.Full;

    /// <summary>
    /// The Linux console (TERM=linux), whose default font lacks the ellipsis and '×' (spec §3.9): FileCat's own take ASCII
    /// forms there in the safe tier, the cut mark ".." and a lone '…' a dot.
    /// </summary>
    internal static bool LinuxConsole { get; set; }

    /// <summary>
    /// The tier for this terminal and why: <c>FILECAT_GLYPHS</c> overrides; a non-UTF-8 locale is ASCII; a host whose default
    /// fonts carry the full set (Windows Terminal, VTE terminals, Konsole, kitty, WezTerm, foot, Alacritty, iTerm2, macOS
    /// Terminal, the VS Code terminal) is full; conhost, the Linux console and unknown hosts are safe. The narrow tier comes
    /// later, from the width probe of §3.9 (M-66), when the terminal draws ambiguous characters wide, or from the override.
    /// </summary>
    internal static (GlyphTier Tier, string Reason) Detect(Func<string, string?> env, bool utf8, bool windows, bool hiddenPseudoConsole)
    {
        string? chosen = env("FILECAT_GLYPHS")?.Trim().ToLowerInvariant();
        GlyphTier? choice = chosen switch
        {
            "full" => GlyphTier.Full, "safe" => GlyphTier.Safe, "narrow" => GlyphTier.Narrow, "ascii" => GlyphTier.Ascii, _ => null,
        };
        if (choice is { } explicitTier) return (explicitTier, "FILECAT_GLYPHS=" + chosen);
        if (!utf8)
            return (GlyphTier.Ascii, TerminalText.CharsetOverride(TerminalText.CharsetOption, env("FILECAT_CHARSET")) == false
                ? "--charset or FILECAT_CHARSET chose ASCII"
                : "the locale is not UTF-8; FILECAT_CHARSET=utf-8 or --charset utf-8 says the terminal is");
        string term = env("TERM") ?? "", program = env("TERM_PROGRAM") ?? "";
        string? host =
            !string.IsNullOrEmpty(env("WT_SESSION")) ? "Windows Terminal" :
            windows && hiddenPseudoConsole ? "a pseudo console (Windows Terminal through the default-terminal setting)" :
            !string.IsNullOrEmpty(env("VTE_VERSION")) ? "a VTE terminal" :
            !string.IsNullOrEmpty(env("KONSOLE_VERSION")) ? "Konsole" :
            !string.IsNullOrEmpty(env("KITTY_WINDOW_ID")) || term == "xterm-kitty" ? "kitty" :
            program.Equals("WezTerm", StringComparison.OrdinalIgnoreCase) ? "WezTerm" :
            term.StartsWith("foot", StringComparison.Ordinal) ? "foot" :
            !string.IsNullOrEmpty(env("ALACRITTY_WINDOW_ID")) || term == "alacritty" ? "Alacritty" :
            program == "iTerm.app" ? "iTerm2" :
            program == "Apple_Terminal" ? "macOS Terminal" :
            program == "vscode" ? "the VS Code terminal" :
            program.Equals("ghostty", StringComparison.OrdinalIgnoreCase) ? "Ghostty" : null;
        if (host is not null) return (GlyphTier.Full, host);
        return (GlyphTier.Safe, term == "linux" ? "the Linux console" : windows ? "conhost" : "an unidentified host");
    }

    /// <summary>
    /// FileCat's own glyphs outside WGL4, which conhost's fonts lack: their ASCII replacement in the safe and narrow tiers
    /// (spec §3.9), drawn where they are drawn so no name is ever rewritten.
    /// </summary>
    internal static string Refreshing => Tier == GlyphTier.Full ? "↻" : "R";
    internal static string MoreBothWays => Tier == GlyphTier.Full ? "⋮" : ":";
    internal static string Continued => Tier == GlyphTier.Full ? "↳" : ">";

    /// <summary>
    /// The line inside a row of fixed columns (the viewer's gutter, the hex rows): '│', or '|' where FileCat's glyphs are
    /// ASCII, so the columns after it, and the marks drawn on them, keep their cells where ambiguous characters draw wide
    /// (M-66).
    /// </summary>
    internal static string VerticalLine => TerminalText.NarrowGlyphs ? "|" : "│";

    /// <summary>
    /// FileCat's own one-cell ellipsis: '…', or '.' where FileCat's glyphs are narrow and on the Linux console, whose font
    /// has none (spec §3.9). A message whose words are escaped as they show writes its ellipsis with this, so it reads as
    /// the console's dot there, while an outside text's '…' is escaped (review round 3, L6).
    /// </summary>
    internal static string Ellipsis => TerminalText.NarrowGlyphs || LinuxConsole ? "." : "…";

    /// <summary>A panel header's sort direction: '↓' or '↑', 'v' or '^' where FileCat's glyphs are ASCII.</summary>
    internal static string SortArrow(bool descending) =>
        TerminalText.NarrowGlyphs ? descending ? "v" : "^" : descending ? "↓" : "↑";

    /// <summary>The rule glyph after titles.</summary>
    internal static string Rule => TerminalText.NarrowGlyphs ? "-" : "─";

    /// <summary>The full block and the light shade of bars, or their ASCII forms.</summary>
    internal static string Block => Tier is GlyphTier.Narrow or GlyphTier.Ascii ? "#" : "█";
    internal static string Shade => Tier is GlyphTier.Narrow or GlyphTier.Ascii ? "-" : "░";

    /// <summary>The eighth blocks for a bar's partial cell (full tier only), index 1-7.</summary>
    internal static readonly string[] Eighths = ["", "▏", "▎", "▍", "▌", "▋", "▊", "▉"];

    /// <summary>
    /// FileCat's own structure glyphs as the tier allows, in a run that holds nothing else: heavy lines become light ones
    /// outside the full tier, and every box-drawing and block glyph becomes ASCII in the narrow tier. Names never pass
    /// through here; a run with any other character is left as it is.
    /// </summary>
    internal static string Structure(string text, GlyphTier tier)
    {
        if (tier == GlyphTier.Full || text.Length == 0 || !text.All(IsStructure)) return text;
        var result = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
            result.Append(tier switch
            {
                GlyphTier.Safe => c switch { '┃' => '│', '━' => '─', _ => c },
                _ => c switch { '│' or '┃' => '|', '─' or '━' => '-', '█' => '#', '░' => '-', _ => c },
            });
        return result.ToString();
    }

    private static bool IsStructure(char c) => c is ' ' or '─' or '━' or '│' or '┃' or '█' or '░';
}
