using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// How a run is drawn. <see cref="Escape"/> is FileCat's own escape inside file content (H-08): underlined in the secondary
/// color, so an ESC byte's escape stays distinguishable from the literal text "\u{1B}" in a file. The frame maps each tone to
/// a role of spec §3.3 (<see cref="TerminalRole"/>); a page that needs a role no tone names passes it explicitly.
/// </summary>
internal enum FrameTone { Default, Accent, Target, Muted, Mark, Success, Warning, Escape }

/// <summary>A text as a page hands it to the frame, before the frame guards it, routes its keys, fits it and cuts it.</summary>
internal readonly record struct TerminalPutRecord(int Row, int Column, string Text)
{
    /// <summary>The texts of FileCat's that are in it; none in data.</summary>
    internal required IReadOnlyList<LocalizedText> Sources { get; init; }

    internal bool IsLocalizedText => Sources.Count > 0;

    /// <summary>What the row shows of it, in the order in which it is read.</summary>
    internal required string Shown { get; init; }

    internal TextCut Cut { get; init; }

    /// <summary>Which line of a wrapped text it is, and how many that text has (<see cref="TerminalLine.Wrapped"/>).</summary>
    internal (int Index, int Count) Wrapped { get; init; }

    /// <summary>A row of a list, which is cut at its end (<see cref="TerminalLine.InList"/>).</summary>
    internal bool IsListRow { get; init; }

    /// <summary>A row of keys was too wide, and its way out is cut.</summary>
    internal bool LosesTheWayOut { get; init; }
}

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
        /// <summary>Where the keys are in one of FileCat's texts on the key row; null for a text that does not say.</summary>
        internal IReadOnlyList<(int Start, int Length)>? Keys { get; init; }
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

    /// <summary>How the key row (the last) reads on this host: a key that the host takes shows as its plain route (H-14).</summary>
    internal Func<TextSegments, TextSegments>? KeyRow { get; init; }

    /// <summary>The inactive (target) panel's cells, drawn on its own page in painted themes.</summary>
    internal (int X, int Width, int Top, int Bottom)? TargetRegion { get; set; }

    // Only tests make one, so that no frame of FileCat's pays for it.
    private static AsyncLocal<Action<TerminalPutRecord>?>? s_putObserver;

    /// <summary>
    /// For tests: sees every text that lands inside a frame, once the page is complete (<see cref="MakeRoom()"/>). It belongs to
    /// the asynchronous flow that sets it, so tests that run at the same time do not see each other's frames, and it is null in
    /// the product.
    /// </summary>
    internal static Action<TerminalPutRecord>? PutObserver
    {
        get => s_putObserver?.Value;
        set => LazyInitializer.EnsureInitialized(ref s_putObserver, () => new AsyncLocal<Action<TerminalPutRecord>?>()).Value = value;
    }

    private readonly HashSet<int> _promptRows = [];

    /// <summary>Marks a row as a prompt or status row: its background is the theme's status background.</summary>
    internal void MarkPromptRow(int row) => _promptRows.Add(row);

    /// <summary>One of FileCat's texts in its place, in the language of the interface.</summary>
    internal void Put(int y, int x, LocalizedText text, bool emphasis = false, int? limit = null, FrameTone tone = FrameTone.Default,
        TerminalRole? role = null, int ls = 0) => Put(y, x, text.ToSegments(), emphasis, limit, tone, role, ls);

    /// <summary>
    /// The parts of one of FileCat's texts, in the order in which they are read. On the last row, which holds a page's keys, a
    /// key that the host takes gives way to its route (H-14), and a row that is too wide keeps the way out and drops items from
    /// its middle (<see cref="HintRow.Fit"/>).
    /// </summary>
    internal void Put(int y, int x, TextSegments text, bool emphasis = false, int? limit = null, FrameTone tone = FrameTone.Default,
        TerminalRole? role = null, int ls = 0)
    {
        if (y < 0 || y >= height || x < 0 || x >= width) return;
        int available = Math.Min(width - x, limit ?? width);
        bool isKeyRow = y == height - 1, keepsTheWayOut = true, isRightToLeft = Loc.Language.IsRightToLeft;
        var handed = text;
        if (isKeyRow && KeyRow is not null) text = KeyRow(text);
        if (isKeyRow && x == 0 && TerminalText.Width(text) > available) text = text.With(HintRow.Fit(HintRow.Split(text), available, out keepsTheWayOut));
        text = Drawable(TerminalText.ShownParts(text));
        var drawn = text;
        string whole = text.ToString(), mark = isRightToLeft ? TerminalText.CutMark : "...", shown = TerminalText.Cell(whole, available);
        bool isCut = shown != whole;
        if (isCut && isRightToLeft)
        {
            text = RightToLeftRow.Cut([new TerminalPiece(whole, text)], available)[0].Parts!.Value;
            shown = text.ToString();
        }
        var observed = Observe(new TerminalPutRecord(y, x, handed.ToString())
        {
            Sources = handed.Sources, Shown = shown, LosesTheWayOut = !keepsTheWayOut,
            Cut = !isCut ? TextCut.None : available > TerminalText.Width(mark) ? TextCut.Marked : TextCut.Unmarked,
        });
        if (isCut && !isKeyRow) NoteLongRow(drawn, 0, drawn, available, default, observed);
        IReadOnlyList<(int Start, int Length)>? keys = null;
        if (isKeyRow)
        {
            // A row that is cut keeps its beginning; the mark of the cut is no key.
            int kept = isCut ? Math.Max(0, shown.Length - mark.Length) : whole.Length;
            keys = [.. HintRow.KeySpans(text).Where(key => key.Start < kept).Select(key => (key.Start, Math.Min(key.Length, kept - key.Start)))];
        }
        if (isRightToLeft)
        {
            var cells = RightToLeftRow.Cells(text, keys ?? [], isKeyRow || text.IsKeyRow);
            shown = cells.Text;
            if (isKeyRow) keys = cells.Keys;
        }
        // A key row that starts the line is padded to its end, so no tail of a row it covers stays.
        if (isKeyRow && x == 0) shown = TerminalText.PadCell(shown, available);
        _runs.Add(new(x, y, shown, emphasis, tone) { Role = role, Ls = ls, Extent = available, Keys = keys });
    }

    /// <summary>A line that is wrapped or measured already, or data. It stands on the last row without keys.</summary>
    internal void Put(int y, int x, TerminalLine line, bool emphasis = false, int? limit = null, FrameTone tone = FrameTone.Default,
        TerminalRole? role = null, int ls = 0)
    {
        if (y < 0 || y >= height || x < 0 || x >= width) return;
        int available = Math.Min(width - x, limit ?? width);
        var shown = line.Drawn(Drawable).Cut(available);
        var observed = Observe(new TerminalPutRecord(y, x, line.Text) { Sources = line.Sources, Shown = shown.Text, Cut = shown.IsCut, Wrapped = line.Wrapped, IsListRow = line.IsListRow });
        if (shown.End is { } end && !line.IsListRow) NoteLongRow(end.Row.Drawn(Drawable), end.Column, null, available, line.Wrapped, observed);
        _runs.Add(new(x, y, shown.Cells, emphasis, tone) { Role = role, Ls = ls, Extent = available, Keys = y == height - 1 ? [] : null });
    }

    [Technical]
    internal const string TitleMark = "=^.^=";

    /// <summary>A page's title on the first row, behind FileCat's mark.</summary>
    internal void PutTitle(LocalizedText title, FrameTone tone = FrameTone.Accent) =>
        Put(0, 0, TerminalText.InRow(2, TitleMark, title), true, tone: tone);

    [Technical]
    private const string CatEars = "  /\\_/\\";

    /// <summary>The cat's ears, and beside them what a page is about.</summary>
    internal void PutCat(int y, LocalizedText text, FrameTone tone = FrameTone.Target)
    {
        Put(y, 0, TerminalText.Code(CatEars), tone: tone);
        Put(y, 10, text, tone: tone);
    }

    /// <summary>
    /// A row of a list that a cursor moves in: the cursor's sign, then the text. The row under the cursor covers all of its
    /// <paramref name="cells"/>.
    /// </summary>
    internal void PutChoice(int y, LocalizedText text, bool selected, int cells, FrameTone tone = FrameTone.Default, TerminalRole? role = null)
    {
        TerminalLine row = (TerminalLine)(selected ? "> " : "  ") + text;
        Put(y, 0, selected ? row.Cut(cells).Pad(cells) : row, selected, cells, tone, role);
    }

    /// <summary>
    /// Data: a path, a name, what a file holds, what a person types, a sign. It is drawn as it is in every place, on the last
    /// row too: a key's name in it is no key.
    /// </summary>
    internal void Put(int y, int x, string text, bool emphasis = false, int? limit = null, FrameTone tone = FrameTone.Default,
        TerminalRole? role = null, int ls = 0) => Put(y, x, new TerminalLine(text), emphasis, limit, tone, role, ls);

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
    /// A text as the terminal can draw it: without controls (<see cref="GuardControls"/>), and where the terminal's locale is
    /// not UTF-8 with ASCII forms of the characters that stand between the digits of a number in many regions
    /// (<see cref="TerminalText.AsciiSeparators"/>), which change neither its length nor its cells.
    /// </summary>
    private static string Drawable(string text) => TerminalText.AsciiSeparators(GuardControls(text));

    private static TextSegments Drawable(TextSegments text) => text.With([.. text.Select(part => RightToLeftRow.Changed(part, Drawable))]);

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
            if (IsUnsafe(c)) guarded.Append(TerminalText.CodePointEscape(c));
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
