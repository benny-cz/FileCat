using System.Text;

namespace FileCat.Terminal;

/// <summary>
/// How a run is drawn. <see cref="Escape"/> is FileCat's own escape inside file content (H-08): underlined in the secondary
/// color, so an ESC byte's escape stays distinguishable from the literal text "\u{1B}" in a file. The frame maps each tone to
/// a role of spec §3.3 (<see cref="TerminalRole"/>); a page that needs a role no tone names passes it explicitly.
/// </summary>
internal enum FrameTone { Default, Accent, Target, Muted, Mark, Success, Warning, Escape }

internal sealed partial class TerminalFrame(int width, int height)
{
    /// <summary>
    /// One drawing command. <see cref="Role"/> overrides the role the frame would give the tone; <see cref="Ls"/> is an
    /// <c>LS_COLORS</c> entry for a name (0 for none, else the entry's index plus one); <see cref="Extent"/> is how many cells the
    /// run may occupy (a title's rule runs to its end); <see cref="Bar"/> is a bar's filled share.
    /// </summary>
    internal readonly record struct Run(int X, int Y, string Text, bool Emphasis, FrameTone Tone)
    {
        internal TerminalRole? Role { get; init; }
        internal int Ls { get; init; }
        internal int Extent { get; init; }
        internal double? Bar { get; init; }
        /// <summary>FileCat's own line glyphs (<see cref="PutStructure"/>): the only runs whose glyphs follow the tier.</summary>
        internal bool Structure { get; init; }
    }

    private readonly List<Run> _runs = [];
    internal IReadOnlyList<Run> Runs => _runs;

    internal int Width => width;
    internal int Height => height;

    /// <summary>Where the terminal's own cursor belongs (an active text field), or null to keep it hidden.</summary>
    internal (int X, int Y)? Cursor { get; set; }

    /// <summary>
    /// Where the focused row or item starts (M-65). Without an active text field the terminal's cursor rests here, hidden
    /// unless the person asks to see it, so screen readers, braille displays and magnifiers that follow the cursor follow
    /// the focus.
    /// </summary>
    internal (int X, int Y)? Focus { get; set; }

    /// <summary>How the key row (the last) reads on this host: a chord the host takes shows as its plain route (H-14).</summary>
    internal Func<string, string>? KeyRowText { get; init; }

    /// <summary>The inactive (target) panel's cells, drawn on its own page in painted themes.</summary>
    internal (int X, int Width, int Top, int Bottom)? TargetRegion { get; set; }

    private readonly HashSet<int> _promptRows = [];

    /// <summary>Marks a row as a prompt or status row: its background is the theme's status background.</summary>
    internal void MarkPromptRow(int row) => _promptRows.Add(row);

    internal void Put(int y, int x, string text, bool emphasis = false, int? limit = null, FrameTone tone = FrameTone.Default,
        TerminalRole? role = null, int ls = 0, bool typed = false)
    {
        if (y < 0 || y >= height || x < 0 || x >= width) return;
        text = GuardControls(text);
        int available = Math.Min(width - x, limit ?? width);
        // A route can change the row's length: the row is routed as written, before it is fitted and cut (review round 2).
        // Typed text (a field's runs) is drawn as typed: a chord name typed there is no key hint to route, and a selected
        // trailing space keeps its cell (review round 4, #15).
        bool routed = y == height - 1 && KeyRowText is not null && !typed;
        if (routed) text = GuardControls(KeyRowText!.Invoke(text.TrimEnd()));
        // The last row holds a page's key hints: when it is too narrow, keep the way out (Esc) and drop middle hints.
        if (y == height - 1 && x == 0 && !typed && text.Contains("Esc", StringComparison.Ordinal))
            text = TerminalText.PadCell(TerminalText.FitHints(text, available), available);
        // A routed key row that starts the line is padded to its end, padded before or not, so no tail of a row it covers
        // stays (review round 3, L7).
        else if (routed && x == 0) text = TerminalText.PadCell(text, available);
        _runs.Add(new(x, y, TerminalText.Cell(text, available), emphasis, tone) { Role = role, Ls = ls, Extent = available });
    }

    /// <summary>A rule of FileCat's own across <paramref name="cells"/> cells, as <see cref="PutStructure"/> draws it.</summary>
    internal void PutRule(int y, int x, int cells) => PutStructure(y, x, new string('─', Math.Max(1, cells)));

    /// <summary>
    /// FileCat's own line glyphs (a rule, a panel divider), in the separator role and the glyph tier's form, taken before
    /// they are measured: ASCII where FileCat's glyphs are (M-66), light lines in the safe tier. Only these runs change
    /// glyphs with the tier; a name or file content made of the same characters never does (spec §3.9).
    /// </summary>
    internal void PutStructure(int y, int x, string glyphs)
    {
        if (y < 0 || y >= height || x < 0 || x >= width || glyphs.Length == 0) return;
        string text = TerminalGlyphs.Structure(glyphs, TerminalText.NarrowGlyphs ? GlyphTier.Narrow : TerminalGlyphs.Tier);
        int available = width - x;
        _runs.Add(new(x, y, TerminalText.SliceCells(text, 0, available), false, FrameTone.Muted)
        {
            Role = TerminalRole.Separator, Extent = available, Structure = true,
        });
    }

    /// <summary>
    /// A bar of <paramref name="cells"/> cells filled to <paramref name="share"/> (0 to 1). The look draws it: blocks on a
    /// track in UTF-8, eighth blocks for the last cell in painted themes, and # on - in ASCII and on the cursor row of the
    /// ANSI and monochrome looks (spec §3.3).
    /// </summary>
    internal void PutBar(int y, int x, int cells, double share)
    {
        if (y < 0 || y >= height || x < 0 || x >= width || cells <= 0) return;
        cells = Math.Min(cells, width - x);
        share = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        int filled = (int)Math.Round(share * cells);
        _runs.Add(new(x, y, new string('#', filled) + new string('-', cells - filled), false, FrameTone.Default)
        {
            Role = TerminalRole.BarFill, Extent = cells, Bar = share,
        });
    }

    /// <summary>
    /// The last guard before the terminal (H-13): any C0 control, DEL or C1 control, and the bidi controls U+061C,
    /// U+200E to U+200F, U+202A to U+202E and U+2066 to U+2069, becomes FileCat's visible escape (<c>\u{1B}</c>), as
    /// <see cref="TerminalText.Evidence"/> writes it, so no text a page forgot to escape can reorder or drive the screen.
    /// Terminal.Gui's own filter turns lone C0 controls into control pictures and lets bidi controls through; this keeps one
    /// escaped, distinguishable form. Debug builds report each catch, so a missed Evidence call is found.
    /// </summary>
    internal static string GuardControls(string text)
    {
        int first = -1;
        for (int i = 0; i < text.Length; i++)
            if (IsUnsafe(text[i])) { first = i; break; }
        if (first < 0) return text;
        var guarded = new StringBuilder(text.Length + 16).Append(text, 0, first);
        for (int i = first; i < text.Length; i++)
        {
            char c = text[i];
            if (IsUnsafe(c)) guarded.Append(@"\u{").Append(((int)c).ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
            else guarded.Append(c);
        }
        System.Diagnostics.Debug.WriteLine("TerminalFrame escaped a control or bidi character a page did not: " + guarded);
        return guarded.ToString();
    }

    /// <summary>A character the terminal would act on, or that reorders what is shown, rather than draw as itself.</summary>
    internal static bool IsUnsafe(char c) => c < 0x20 || c is >= (char)0x7f and <= (char)0x9f || c == (char)0x061c ||
        c is >= (char)0x200e and <= (char)0x200f || c is >= (char)0x202a and <= (char)0x202e ||
        c is >= (char)0x2066 and <= (char)0x2069;

    /// <summary>The frame's text as the screen shows it, with the current look's decorations (title rules, bars).</summary>
    internal string AsMonospaceText() => Compose(TerminalLook.Current).Text();
}
