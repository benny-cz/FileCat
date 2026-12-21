using System.Buffers;
using System.Globalization;
using System.Text;
using FileCat.Core.Compare;
using Wcwidth;

namespace FileCat.Terminal;

internal static class TerminalText
{
    /// <summary>Show ordinary Unicode names while making terminal controls and look-alike invisibles explicit.</summary>
    internal static string Evidence(string value) => Evidence(value, readable: false);

    /// <summary>
    /// <see cref="Evidence(string)"/>; with <paramref name="readable"/>, for a text on a row of its own (the detail line, a
    /// field), East Asian Ambiguous characters show as themselves where the terminal draws them wide, counted as two cells,
    /// instead of escaped as in lists (M-66). A text with right-to-left letters shows in the order a left-to-right terminal
    /// must draw it, as one isolated name, or with those letters escaped where the terminal may reorder them itself.
    /// </summary>
    internal static string Evidence(string value, bool readable)
    {
        // The common case, printable ASCII without '\', shows as it is.
        bool plain = true;
        foreach (char c in value)
            if (c is < ' ' or > '~' or '\\') { plain = false; break; }
        if (plain) return value;
        var units = new List<TerminalUnicode.Unit>(value.Length);
        bool rightToLeft = false;
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }
            if (!char.IsSurrogate(value[i])) continue;
            AddEvidenceUnits(units, value[start..i], readable, ref rightToLeft);
            units.Add(new($@"\u{{{(int)value[i]:X}}}", true));
            start = i + 1;
        }
        AddEvidenceUnits(units, value[start..], readable, ref rightToLeft);
        var shown = rightToLeft ? TerminalUnicode.VisualOrder(units) : units;
        var text = new StringBuilder(value.Length + 8);
        foreach (var unit in shown) text.Append(unit.Text);
        return text.ToString();
    }

    private static void AddEvidenceUnits(List<TerminalUnicode.Unit> units, string value, bool readable, ref bool rightToLeft)
    {
        foreach (string element in Graphemes(value))
        {
            if (ShowsAsItself(element, readable))
            {
                units.Add(new(element, false));
                rightToLeft |= IsRightToLeftElement(element);
                continue;
            }
            var escaped = new StringBuilder(element.Length * 6);
            AppendEscaped(escaped, element);
            units.Add(new(escaped.ToString(), true));
        }
    }

    /// <summary>Whether an element of a name shows as itself rather than as its escape.</summary>
    private static bool ShowsAsItself(string element, bool readable) =>
        IsVisibleElement(element) && (!AsciiOnly || element.All(c => c < 0x7f)) && !IsConsoleEllipsis(element) &&
        (readable || !IsAmbiguousWideElement(element)) &&
        (RightToLeft == RightToLeftNames.Reorder || !IsRightToLeftElement(element));

    /// <summary>
    /// On the Linux console FileCat's own '…' is drawn as '.' (spec §3.9, its font has no ellipsis): an outside text's '…'
    /// (a name, file content) shows escaped there instead, so "a…txt" never reads as the look-alike "a.txt" (review round 2).
    /// </summary>
    // Any element that holds one, a '…' with a combining mark too, which the console would draw as a dot with its mark lost
    // (review round 3, L6).
    private static bool IsConsoleEllipsis(string element) => TerminalGlyphs.LinuxConsole && element.Contains('…');

    /// <summary>Whether an element starts with a right-to-left letter or an Arabic number (bidi class R, AL or AN).</summary>
    internal static bool IsRightToLeftElement(string element) =>
        element.Length > 0 && element[0] >= 0x590 &&
        TerminalUnicode.ClassOf(TerminalUnicode.FirstCode(element)) is BidiClass.R or BidiClass.AL or BidiClass.AN;

    /// <summary>
    /// Set when the terminal's locale is not UTF-8 (LANG=C): names and other evidence then show every non-ASCII character
    /// as a \u{…} escape, which such a terminal can display, and the screen maps its own symbols to ASCII.
    /// </summary>
    internal static bool AsciiOnly { get; set; }

    /// <summary>
    /// Set when the width probe found that the terminal draws East Asian Ambiguous characters in two cells (M-66): names
    /// show such characters escaped, other text counts each as two cells, and FileCat's own glyphs are ASCII.
    /// </summary>
    internal static bool AmbiguousWide { get; set; }

    /// <summary>Set when the terminal draws grapheme clusters (mode 2027, M-66): emoji sequences show as themselves.</summary>
    internal static bool GraphemeClusters { get; set; }

    /// <summary>How names with right-to-left letters show (M-66): put in visual order by FileCat, or escaped.</summary>
    internal static RightToLeftNames RightToLeft { get; set; } = RightToLeftNames.Reorder;

    /// <summary>
    /// Whether FileCat's own East Asian Ambiguous glyphs ('→', '…', '↑') take their ASCII forms: in an ASCII screen, in the
    /// narrow glyph tier and where the terminal draws such characters wide (spec §3.9).
    /// </summary>
    internal static bool NarrowGlyphs => AsciiOnly || AmbiguousWide || TerminalGlyphs.Tier is GlyphTier.Narrow or GlyphTier.Ascii;

    /// <summary>Whether the terminal draws without colour (NO_COLOR): emphasis is then the only way to set a cell apart.</summary>
    internal static bool NoColor { get; set; }

    /// <summary>
    /// The arrow between a before and an after: "->" in ASCII, where "→" draws as ">" and "62 > FF" read as a comparison.
    /// A column of arrows (Bulk Rename's) keeps one cell: "→", whose ">" holds it in ASCII, or ">" where the terminal draws
    /// "→" wide.
    /// </summary>
    internal static string Arrow => NarrowGlyphs ? "->" : "→";

    /// <summary>The platform's bin after "to": "the Trash" on Linux and macOS, "the Recycle Bin" on Windows.</summary>
    internal static string TheBin => OperatingSystem.IsWindows() ? "the Recycle Bin" : "the Trash";

    /// <summary>The bin's one-word key label.</summary>
    internal static string BinKey => OperatingSystem.IsWindows() ? "Recycle" : "Trash";

    /// <summary>
    /// A new name with a control character (a pasted line break, a tab, an escape) is refused here: such a name cannot be
    /// typed again or shown without escapes, in this terminal or in others. Null when the name has none.
    /// </summary>
    internal static string? ControlNameProblem(string name)
    {
        for (int i = 0; i < name.Length; i++)
            if (char.IsControl(name[i]))
                return $"Names with control characters are refused (U+{(int)name[i]:X4} at position {i + 1}); they cannot be typed or shown safely.";
        return null;
    }

    /// <summary>The screen's own symbols as one ASCII character each, so the layout keeps its cells.</summary>
    internal static string AsciiSymbols(string text)
    {
        if (text.All(c => c < 0x7f)) return text;
        var ascii = new StringBuilder(text.Length);
        foreach (char c in text)
            ascii.Append(c switch
            {
                < (char)0x7f => c,
                '│' or '┃' => '|', '─' or '━' or '—' or '–' => '-', '↑' or '▲' => '^', '↓' or '▼' => 'v',
                // FileCat's middle dot only ever separates parts ("SOURCE · item", "line 1 · 0x0"): as "." it read as a typo,
                // and as "|" as a pipe beside the viewer's gutter, so it becomes a dash.
                '‹' or '←' => '<', '›' or '→' or '↳' => '>', '↻' => 'R', '█' => '#', '░' => '.', '…' => '.', '·' => '-',
                // A bar's eighth blocks (spec §3.9's full tier) as the block they round toward.
                '▏' or '▎' or '▍' or '▌' or '▋' or '▊' or '▉' => '#',
                // A password mask: "*" as in other terminals, never the "?" of a glyph with no ASCII form.
                '✓' => '+', '×' => 'x', '≈' => '~', '•' => '*', '⋮' => ':',
                _ => '?',
            });
        return ascii.ToString();
    }

    /// <summary>True when the locale that decides the terminal's character set (LC_ALL, LC_CTYPE, then LANG) is UTF-8.</summary>
    internal static bool LocaleIsUtf8()
    {
        if (CharsetOverride(CharsetOption, Environment.GetEnvironmentVariable("FILECAT_CHARSET")) is { } chosen) return chosen;
        if (OperatingSystem.IsWindows()) return true;
        foreach (string name in new[] { "LC_ALL", "LC_CTYPE", "LANG" })
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value)) continue;
            return value.Contains("UTF-8", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("utf8", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>--charset (M-75): utf-8 or ascii, over FILECAT_CHARSET and the locale.</summary>
    internal static string? CharsetOption { get; set; }

    /// <summary>
    /// What --charset, then FILECAT_CHARSET, says of the terminal's character set (M-75): true for UTF-8 (utf-8 or utf8),
    /// false for ASCII, null when neither names one of those. Containers, sudo -i and minimal SSH sessions often have no
    /// locale at all, though their terminal shows UTF-8.
    /// </summary>
    internal static bool? CharsetOverride(string? option, string? environment)
    {
        foreach (string? value in new[] { option, environment })
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "utf-8" or "utf8": return true;
                case "ascii": return false;
            }
        }
        return null;
    }

    /// <summary>
    /// The culture the terminal formats with: the user's, but with invariant numbers ("1,048,576", "1.5"). A Mac's
    /// region grouped counts with no-break spaces that a LANG=C terminal drew as "1?006", and Core's shared messages
    /// mixed them with the terminal's own invariant counts. Names still compare and sort in the user's culture.
    /// </summary>
    internal static CultureInfo WithInvariantNumbers(CultureInfo culture)
    {
        var result = (CultureInfo)culture.Clone();
        result.NumberFormat = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        return result;
    }

    /// <summary>Every number this process formats from now on is invariant, on this thread and on threads it starts.</summary>
    internal static void UseInvariantNumbers()
    {
        CultureInfo culture = WithInvariantNumbers(CultureInfo.CurrentCulture);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
    }

    /// <summary>An exception's message plus the operating system's reason when it carries an errno (strerror's words).</summary>
    internal static string Reason(Exception error)
    {
        string message = error.Message;
        if (!OperatingSystem.IsWindows() && error is IOException { HResult: > 0 and < 4096 } io)
        {
            string reason = System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(io.HResult);
            if (reason.Length > 0 && !message.Contains(reason, StringComparison.OrdinalIgnoreCase))
                message = message.TrimEnd('.') + ": " + reason + ".";
        }
        return message;
    }

    /// <summary>
    /// A name cut in its middle with <see cref="CutMark"/> when it is too wide (M-67), as mc and FAR cut names: its start,
    /// the mark, and its end with the extension and a few characters before it, so "report-…-final.pdf" keeps both what
    /// it is called and what kind of file it is. Neither part gets less than a third of the room.
    /// </summary>
    internal static string NameCell(string shown, int width)
    {
        if (width <= 0) return "";
        int cells = Width(shown);
        if (cells <= width) return shown;
        string mark = CutMark;
        int room = width - Width(mark);
        if (room < 2) return Cell(shown, width);
        int dot = shown.LastIndexOf('.');
        int extension = dot > 0 ? Width(shown[dot..]) : 0;
        int least = Math.Max(1, room / 3);
        int tail = Math.Clamp(Math.Max(room / 2, extension + 3), least, room - least);
        return SliceCells(shown, 0, room - tail) + mark + SliceCells(shown, cells - tail, tail);
    }

    /// <summary>The graphemes of a text that lie wholly within the given cells.</summary>
    internal static string SliceCells(string text, int column, int cells)
    {
        var slice = new StringBuilder();
        int at = 0;
        foreach (string element in Graphemes(text))
        {
            int width = ElementWidth(element);
            if (at >= column && at + width <= column + cells) slice.Append(element);
            at += width;
            if (at >= column + cells) break;
        }
        return slice.ToString();
    }

    internal static string Cell(string text, int width)
    {
        if (width <= 0) return "";
        if (Width(text) <= width) return text;
        int content = width <= 3 ? width : width - 3;
        int used = 0;
        var clipped = new StringBuilder();
        foreach (string element in Graphemes(text))
        {
            int cells = ElementWidth(element);
            if (used + cells > content) break;
            clipped.Append(element);
            used += cells;
        }
        if (width > 3) clipped.Append("...");
        return clipped.ToString();
    }

    /// <summary>
    /// The cells of a line from a pan column, never wrapped: "‹" and "›" ("<" and ">" in ASCII, as vim marks a cut line)
    /// mark text cut off at the left and right edges. Only text hidden left of the pan column counts as cut there: a
    /// marker drawn when just an indent had scrolled off covered a real character (the fourteenth review).
    /// </summary>
    internal static string PanCells(string text, int start, int width)
    {
        int cells = Width(text);
        bool cutLeft = start > 0 && SliceCells(text, 0, Math.Min(start, cells)).Trim().Length > 0;
        bool cutRight = cells > start + width;
        int from = start + (cutLeft ? 1 : 0);
        int room = Math.Max(0, width - (cutLeft ? 1 : 0) - (cutRight ? 1 : 0));
        return (cutLeft ? "‹" : "") + SliceCells(text, from, room) + (cutRight ? "›" : "");
    }

    internal static string PadCell(string text, int width) =>
        text + new string(' ', Math.Max(0, width - Width(text)));

    internal static string TailCell(string text, int width)
    {
        if (width <= 0) return "";
        if (Width(text) <= width) return text;
        if (width <= 3) return Cell(text, width);
        // A quoted path keeps its opening quote: '"...right/long.txt"' reads as one shortened path, where
        // '...right/long.txt"' had lost the quote that opens it (the thirteenth review).
        string lead = text[0] == '"' && width > 4 ? "\"" : "";
        string[] elements = Graphemes(text).ToArray();
        int used = lead.Length + 3, first = elements.Length;
        while (first > 1 && used + ElementWidth(elements[first - 1]) <= width)
            used += ElementWidth(elements[--first]);
        return lead + "..." + string.Concat(elements[first..]);
    }

    internal static int Width(string text)
    {
        int cells = 0;
        foreach (string element in Graphemes(text)) cells += ElementWidth(element);
        return cells;
    }

    /// <summary>A byte count in binary units with one decimal, exact below 1 KiB.</summary>
    internal static string Bytes(long bytes)
    {
        if (bytes < 1024) return bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " B";
        string[] units = ["KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double value = bytes;
        int unit = -1;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(value >= 100 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>How a path separates its names: Unix (and SFTP, FTP, archive members) only by '/', where '\' is a name
    /// character; Windows by '\' and '/'.</summary>
    internal enum PathStyle { Unix, Windows }

    /// <summary>The local file system's style on this machine.</summary>
    internal static PathStyle LocalPathStyle => OperatingSystem.IsWindows() ? PathStyle.Windows : PathStyle.Unix;

    /// <summary>
    /// A local path, quoted, readable and injective (H-17): each separator as itself, each name as evidence. On Windows a
    /// path shows <c>C:\Users\x</c>, not <c>C:\\Users\\x</c>; a '\' that is a name character (Unix names) is escaped as
    /// <c>\\</c>. Inside the quotes a quote is <c>\u{22}</c>, so a root such as <c>C:\</c> never reads as an escaped quote,
    /// and a name's own '…' is <c>\u{2026}</c>, so a cut mark is the only '…' in a path (H-12).
    /// </summary>
    internal static string PathEvidence(string path) => PathEvidence(path, LocalPathStyle);

    /// <param name="twin">Escape every character above ASCII (M-66): the path or one of its names has a twin that differs
    /// only in Unicode normalization, which looks the same on screen.</param>
    internal static string PathEvidence(string path, PathStyle style, bool twin = false) =>
        "\"" + BarePathEvidence(path, style, twin) + "\"";

    /// <summary>A path's evidence without the quotes around it: the panel location row.</summary>
    internal static string BarePathEvidence(string path) => BarePathEvidence(path, LocalPathStyle);

    internal static string BarePathEvidence(string path, PathStyle style, bool twin = false)
    {
        var text = new StringBuilder(path.Length + 8);
        for (int i = 0; i < path.Length;)
        {
            if (IsPathSeparator(path[i], style)) { text.Append(path[i++]); continue; }
            int end = i;
            while (end < path.Length && !IsPathSeparator(path[end], style)) end++;
            AppendNameEvidence(text, path[i..end], style, twin);
            i = end;
        }
        return text.ToString();
    }

    private static bool IsPathSeparator(char c, PathStyle style) => c == '/' || style == PathStyle.Windows && c == '\\';

    /// <summary>
    /// One name inside a path: evidence, with its quotes and '…' escaped. Where '\' separates names, a name that begins with
    /// a literal "u{" shows that 'u' as <c>\u{75}</c>: after a separator, "u{202E}" would read as an escaped right-to-left
    /// override, so <c>C:\x\u{202E}fdp.exe</c> stayed ambiguous between a folder x holding a file "u{202E}fdp.exe" and one
    /// name holding the override.
    /// </summary>
    private static void AppendNameEvidence(StringBuilder text, string name, PathStyle style, bool twin = false,
        bool separatorInName = false, bool readable = false)
    {
        string shown = (twin ? TwinEvidence(name) : Evidence(name, readable)).Replace("\"", @"\u{22}", StringComparison.Ordinal)
            .Replace("\u2026", @"\u{2026}", StringComparison.Ordinal);
        // A name joined by '\' that holds '\' itself (an archive member, an MTP object): "\\" there would read as two
        // separators around an empty name, so its backslash shows as a code point.
        if (separatorInName) shown = shown.Replace(@"\\", @"\u{5C}", StringComparison.Ordinal);
        if (style == PathStyle.Windows && name.StartsWith("u{", StringComparison.Ordinal)) shown = @"\u{75}" + shown[1..];
        // A name's trailing spaces show as code points (M-59): as spaces they vanish at a row's end and where wrapping breaks
        // a line, and Windows' own APIs drop them, so "a.bin " would read as "a.bin".
        int spaces = name.Length - name.TrimEnd(' ').Length;
        if (spaces > 0 && shown.EndsWith(new string(' ', spaces), StringComparison.Ordinal))
            shown = shown[..^spaces] + string.Concat(Enumerable.Repeat(@"\u{20}", spaces));
        text.Append(shown);
    }

    /// <summary>
    /// Names that may hold '\' (archive members, MTP objects), split on '/' and shown joined by <paramref name="separator"/>:
    /// each name escapes its own '\', so a member "a\b" stays one name beside a separator (H-17).
    /// </summary>
    internal static string MemberPathEvidence(string memberPath, char separator)
    {
        var text = new StringBuilder(memberPath.Length + 8);
        var style = separator == '\\' ? PathStyle.Windows : PathStyle.Unix;
        string[] names = memberPath.Split('/');
        for (int i = 0; i < names.Length; i++)
        {
            if (i > 0) text.Append(separator);
            AppendNameEvidence(text, names[i], style, separatorInName: separator == '\\');
        }
        return text.ToString();
    }

    /// <summary>One name without quotes, as it shows inside a path whose separators are <paramref name="style"/>'s.</summary>
    /// <param name="twin">Escape every character above ASCII (M-66), as <see cref="PathEvidence(string, PathStyle, bool)"/>.</param>
    internal static string BareNameEvidence(string name, PathStyle style, bool twin = false)
    {
        var text = new StringBuilder(name.Length + 4);
        AppendNameEvidence(text, name, style, twin, separatorInName: style == PathStyle.Windows);
        return text.ToString();
    }

    /// <summary>
    /// One element of typed text as a field shows it (H-17). On Windows '\' separates a path's names and shows as itself;
    /// a "u{" right after it shows its 'u' as <c>\u{75}</c>, so typed text never reads as an escape. Elsewhere '\' is a
    /// name character and shows as <c>\\</c>, as it does in names.
    /// </summary>
    /// <param name="literalBackslash">A shell command (the <c>;</c> and <c>!</c> lines and their review): <c>'\'</c> is the
    /// shell's escape character there, on every desktop, so it shows as itself under the same injective rule as on
    /// Windows. Doubled, a reviewed <c>printf '%s\n'</c> read as a different command (RC rehearsal, 18 December 2026).</param>
    internal static string FieldElementEvidence(string element, string? previous, string? next, bool literalBackslash = false)
    {
        if (literalBackslash || LocalPathStyle == PathStyle.Windows)
        {
            if (element == "\\") return "\\";
            if (element == "u" && previous == "\\" && next == "{") return @"\u{75}";
        }
        // Typed text reads as typed: ambiguous characters as themselves, counted as two cells where they draw wide (M-66).
        return Evidence(element, readable: true);
    }

    /// <summary>Typed text as a field shows it when it is not being edited: <see cref="FieldElementEvidence"/> per element.</summary>
    internal static string FieldEvidence(string text, bool literalBackslash = false)
    {
        string[] elements = Graphemes(text).ToArray();
        var shown = new StringBuilder(text.Length + 8);
        for (int i = 0; i < elements.Length; i++)
            shown.Append(FieldElementEvidence(elements[i], i > 0 ? elements[i - 1] : null,
                i + 1 < elements.Length ? elements[i + 1] : null, literalBackslash));
        return shown.ToString();
    }

    /// <summary>
    /// File content as the viewer and file diff show it (H-08): every TAB expands to the next stop, counted in displayed
    /// cells from <paramref name="startCell"/> (the cells the file's line already has before this text); '\' is itself;
    /// every other character names escape (controls, bidi controls, default-ignorables) is escaped as in names, and each
    /// escape's span in the result goes to <paramref name="escapes"/>, for drawing it underlined. With
    /// <paramref name="showControls"/>, a tab's start shows its marker ('→', '>' where the screen is ASCII), and a literal
    /// marker character is escaped, so the marker stays unique.
    /// </summary>
    internal static string ContentEvidence(string content, List<(int Start, int Length)>? escapes = null, int tabStop = 8,
        int startCell = 0, bool showControls = false)
    {
        var text = new StringBuilder(content.Length + 8);
        int cells = startCell;
        string marker = NarrowGlyphs ? ">" : ((char)0x2192).ToString();
        tabStop = Math.Max(1, tabStop);
        foreach (string element in Graphemes(content))
        {
            if (element == "\t")
            {
                int next = (cells / tabStop + 1) * tabStop;
                if (showControls) text.Append(marker).Append(' ', next - cells - 1);
                else text.Append(' ', next - cells);
                cells = next;
                continue;
            }
            if (element == "\\") { text.Append('\\'); cells++; continue; }
            bool literalMarker = showControls && element == marker;
            if (!literalMarker && IsVisibleElement(element) && (!AsciiOnly || element.All(c => c < 0x7f)) && !IsConsoleEllipsis(element))
            {
                text.Append(element);
                cells += ElementWidth(element);
                continue;
            }
            int start = text.Length;
            if (literalMarker) text.Append(@"\u{").Append(((int)element[0]).ToString("X", CultureInfo.InvariantCulture)).Append('}');
            else AppendEscaped(text, element);
            escapes?.Add((start, text.Length - start));
            cells += text.Length - start;
        }
        return text.ToString();
    }

    /// <summary>
    /// The hex digits every offset of a file <paramref name="length"/> bytes long is written with: 8, or more past 4 GiB, so
    /// that each hex row's columns (and the cursor, staged bytes and search hits drawn on them) sit where its first row's do
    /// (M-52).
    /// </summary>
    internal static int HexOffsetDigits(long length) =>
        Math.Max(8, (Math.Max(1, length) - 1).ToString("X", CultureInfo.InvariantCulture).Length);

    /// <summary>One name, quoted, as a path's last name shows: a review's item, a Registry value name.</summary>
    /// <param name="readable">For a name on a row of its own (the detail line): see <see cref="Evidence(string, bool)"/>.</param>
    internal static string NameEvidence(string name, bool twin = false, bool readable = false)
    {
        var text = new StringBuilder(name.Length + 4).Append('"');
        AppendNameEvidence(text, name, PathStyle.Unix, twin, readable: readable);
        return text.Append('"').ToString();
    }

    /// <summary>
    /// A path joined from a container's path and one name that may hold its separator (a Registry value name, a member
    /// name): the name's '\' is escaped as a name character, never shown as a separator.
    /// </summary>
    internal static string PathEvidence(string parent, char separator, string name)
    {
        var text = new StringBuilder(parent.Length + name.Length + 8).Append('"')
            .Append(BarePathEvidence(parent, separator == '\\' ? PathStyle.Windows : PathStyle.Unix));
        if (parent.Length > 0 && parent[^1] != separator) text.Append(separator);
        AppendNameEvidence(text, name, PathStyle.Unix);
        return text.Append('"').ToString();
    }

    /// <summary>
    /// A path for a review's row (H-12): whole where it fits, else its tail, cut in the middle with '…' and never at the
    /// end, so the last name and its extension, the part that tells names apart, stay visible. A last name longer than
    /// the row keeps its end and loses its middle.
    /// </summary>
    internal static string ReviewPath(string path, int width) => ReviewCell(PathEvidence(path), width);

    /// <summary>One name for a review's row, cut as <see cref="ReviewPath(string, int)"/> cuts a path.</summary>
    internal static string ReviewName(string name, int width) => ReviewCell(NameEvidence(name), width);

    /// <summary>
    /// The mark where a review cut a name or path: '…', or ".." where the terminal shows only ASCII (M-67), whose screen
    /// would draw '…' as one '.' and make "…tail" read as the dot file ".tail"; '~' would read as an 8.3 name.
    /// </summary>
    internal static string CutMark => NarrowGlyphs || TerminalGlyphs.LinuxConsole ? ".." : "\u2026";

    /// <summary>Evidence, quoted or not, cut in its middle with <see cref="CutMark"/> and never at its end.</summary>
    internal static string ReviewCell(string shown, int width)
    {
        if (width <= 0) return "";
        if (Width(shown) <= width) return shown;
        string[] elements = Graphemes(shown).ToArray();
        string mark = CutMark;
        // The opening quote, the cut mark, then as much of the end as fits.
        string lead = elements[0] == "\"" && width > mark.Length + 1 ? "\"" : "";
        int room = width - lead.Length - mark.Length;
        if (room <= 0) { lead = mark = ""; room = width; }
        int used = 0, first = elements.Length;
        while (first > lead.Length && used + ElementWidth(elements[first - 1]) <= room)
            used += ElementWidth(elements[--first]);
        return lead + mark + string.Concat(elements[first..]);
    }

    /// <summary>
    /// Names that differ only in Unicode normalization look the same on screen, because the terminal normalizes cells to
    /// NFC (M-66): such twins show every code point above ASCII as its escape (<c>caf\u{E9}</c> and <c>cafe\u{301}</c>).
    /// </summary>
    internal static string TwinEvidence(string name)
    {
        var text = new StringBuilder(name.Length * 2);
        foreach (Rune rune in name.EnumerateRunes())
        {
            if (rune.Value == '\\') text.Append(@"\\");
            else if (rune.Value is >= 0x20 and <= 0x7e) text.Append((char)rune.Value);
            else text.Append(@"\u{").Append(rune.Value.ToString("X", CultureInfo.InvariantCulture)).Append('}');
        }
        return text.ToString();
    }

    /// <summary>
    /// The names in <paramref name="names"/> that another name there equals after canonical normalization: C-02's key,
    /// FileCat's own tables pinned to one Unicode version, so the answer is the same on every system and for names .NET
    /// will not normalize (U+FFFE, an unpaired surrogate).
    /// </summary>
    internal static HashSet<string> NormalizationTwins(IEnumerable<string> names)
    {
        var forms = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            string canonical = NameKeys.Canonical(name);
            if (!forms.TryGetValue(canonical, out var raw)) forms[canonical] = raw = new HashSet<string>(StringComparer.Ordinal);
            raw.Add(name);
        }
        var twins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in forms.Values)
            if (raw.Count > 1) twins.UnionWith(raw);
        return twins;
    }

    /// <summary>
    /// Which normalization form a twin is in, for its detail line: "NFD" when it is its own canonical decomposition (C-02's
    /// tables), else "NFC" when .NET finds it composed, else "neither NFC nor NFD".
    /// </summary>
    internal static string NormalizationFormName(string name)
    {
        if (string.Equals(name, NameKeys.Canonical(name), StringComparison.Ordinal) &&
            !string.Equals(name, Composed(name), StringComparison.Ordinal)) return "NFD";
        try { return name.IsNormalized(NormalizationForm.FormC) ? "NFC" : "neither NFC nor NFD"; }
        catch (ArgumentException) { return "neither NFC nor NFD"; }
    }

    /// <summary>NFC as .NET (and so Terminal.Gui, which writes every cell in NFC) composes it, or the text itself.</summary>
    internal static string Composed(string text)
    {
        try { return text.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return text; }
    }

    internal static bool NeedsScalarEvidence(string name) => name.Any(c => c > 0x7e || c < 0x20);

    internal static string ScalarEvidence(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length;)
        {
            OperationStatus status = Rune.DecodeFromUtf16(name.AsSpan(i), out Rune rune, out int consumed);
            if (result.Length > 0) result.Append(' ');
            result.Append("U+");
            result.Append((status == OperationStatus.Done ? rune.Value : name[i]).ToString("X4"));
            i += status == OperationStatus.Done ? consumed : 1;
        }
        return result.ToString();
    }

    internal static IEnumerable<string> Wrap(string text, int width)
    {
        width = Math.Max(1, width);
        int used = 0;
        var line = new StringBuilder();
        foreach (string element in Graphemes(text))
        {
            if (element == "\n")
            {
                yield return line.ToString();
                line.Clear();
                used = 0;
                continue;
            }
            int cells = ElementWidth(element);
            if (used > 0 && used + cells > width)
            {
                yield return line.ToString();
                line.Clear();
                used = 0;
            }
            if (cells > width)
            {
                yield return "?";
                continue;
            }
            line.Append(element);
            used += cells;
        }
        yield return line.ToString();
    }

    /// <summary>
    /// Wrap at spaces and after path separators where possible, so words and names are not split; a longer word is split
    /// by cells. A break retains its separator, including a literal space in a reviewed path.
    /// </summary>
    internal static IEnumerable<string> WordWrap(string text, int width)
    {
        width = Math.Max(1, width);
        var elements = Graphemes(text).ToList();
        bool[] glued = GluedSpaces(elements);
        var line = new List<(string Element, int Cells, bool Glued)>();
        int used = 0;
        for (int index = 0; index < elements.Count; index++)
        {
            string element = elements[index];
            if (element == "\n")
            {
                yield return string.Concat(line.Select(item => item.Element));
                line.Clear();
                used = 0;
                continue;
            }
            int cells = ElementWidth(element);
            string shown = cells > width ? "?" : element;
            if (cells > width) cells = 1;
            line.Add((shown, cells, glued[index]));
            used += cells;
            while (used > width)
            {
                // A glued space (a number and its unit, a key and its verb) breaks only when no other break fits.
                int fitting = 0, preferred = 0, fallback = 0, prefix = 0;
                for (int i = 0; i < line.Count && prefix + line[i].Cells <= width; i++)
                {
                    prefix += line[i].Cells;
                    fitting = i + 1;
                    if (line[i].Element == "/" || line[i].Element == " " && !line[i].Glued) preferred = fitting;
                    else if (line[i].Element == " ") fallback = fitting;
                }
                int take = preferred > 0 ? preferred : fallback > 0 ? fallback : Math.Max(1, fitting);
                yield return string.Concat(line.Take(take).Select(item => item.Element));
                line.RemoveRange(0, take);
                used = line.Sum(item => item.Cells);
            }
        }
        yield return string.Concat(line.Select(item => item.Element));
    }

    private static readonly HashSet<string> Units = new(StringComparer.Ordinal)
    { "B", "KiB", "MiB", "GiB", "TiB", "byte", "bytes", "second", "seconds", "minute", "minutes", "hour", "hours", "ms" };

    private static readonly HashSet<string> KeyNames = new(StringComparer.Ordinal)
    { "Esc", "Enter", "Tab", "Space", "Home", "End", "PgUp", "PgDn", "Up", "Down", "Left", "Right" };

    /// <summary>
    /// Spaces a wrap should not break at: between a number and its unit ("142 KiB", "2 seconds") and after a key's name
    /// before its verb ("G finds", "F5 reviews"). Split across lines they read as stray tokens (the seventh review).
    /// </summary>
    private static bool[] GluedSpaces(List<string> elements)
    {
        var glued = new bool[elements.Count];
        for (int k = 0; k < elements.Count; k++)
        {
            if (elements[k] != " ") continue;
            string before = Token(elements, k - 1, -1), after = Token(elements, k + 1, 1);
            if (before.Length == 0 || after.Length == 0) continue;
            glued[k] = IsNumber(before) && Units.Contains(after.TrimEnd('.', ',', ';', ':', ')')) ||
                IsKeyName(before) && char.IsLower(after[0]);
        }
        return glued;

        static string Token(List<string> elements, int start, int step)
        {
            var token = new StringBuilder();
            for (int k = start; k >= 0 && k < elements.Count && elements[k] is not (" " or "\n"); k += step)
                if (step > 0) token.Append(elements[k]); else token.Insert(0, elements[k]);
            return token.ToString();
        }
        static bool IsNumber(string token) => char.IsAsciiDigit(token[^1]) &&
            token.TrimStart('(').All(c => char.IsAsciiDigit(c) || c is ',' or '.');
        static bool IsKeyName(string token) => KeyNames.Contains(token) || token.Length == 1 && char.IsAsciiLetterUpper(token[0]) ||
            token.Length is 2 or 3 && token[0] == 'F' && token.Skip(1).All(char.IsAsciiDigit);
    }

    /// <summary>
    /// A key-hint footer that is too wide drops hints from the middle and always keeps its Esc hint, so a narrow
    /// terminal still says how to leave. Hints are separated by two or more spaces.
    /// </summary>
    internal static string FitHints(string hints, int width)
    {
        if (Width(hints) <= width) return hints;
        var items = System.Text.RegularExpressions.Regex.Split(hints.Trim(), " {2,}");
        int keep = Array.FindLastIndex(items, item => item.StartsWith("Esc", StringComparison.Ordinal));
        if (keep < 0) return Cell(hints, width);
        string required = string.Join("  ", items[keep..]);
        if (Width(required) >= width) return Cell(required, width);
        string fitted = "";
        foreach (string item in items[..keep])
        {
            string next = fitted.Length == 0 ? item : fitted + "  " + item;
            if (Width(next + "  " + required) > width) break;
            fitted = next;
        }
        return fitted.Length == 0 ? required : fitted + "  " + required;
    }

    internal static string Backspace(string text)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        return starts.Length == 0 ? text : text[..starts[^1]];
    }

    internal static IEnumerable<string> Graphemes(string text)
    {
        var iterator = StringInfo.GetTextElementEnumerator(text);
        while (iterator.MoveNext()) yield return iterator.GetTextElement();
    }

    /// <summary>
    /// The cells an element takes on the terminal: Terminal.Gui's count, except that an East Asian Ambiguous character
    /// takes two where the terminal draws it wide (M-66).
    /// </summary>
    internal static int ElementWidth(string element)
    {
        int cells = ToolkitWidth(element);
        return cells == 1 && IsAmbiguousWideElement(element) ? 2 : cells;
    }

    /// <summary>
    /// The cells Terminal.Gui gives an element in its own buffer: an emoji sequence it draws as one glyph in mode 2027 takes
    /// two, as the toolkit counts a cluster (M-66); an ambiguous character drawn wide is still one there.
    /// </summary>
    internal static int ToolkitWidth(string element)
    {
        if (GraphemeClusters && IsEmojiCluster(element)) return 2;
        int cells = UnicodeCalculator.GetWidth(element);
        return cells < 1 ? 1 : cells;
    }

    /// <summary>The cells Terminal.Gui gives a text in its own buffer, element by element.</summary>
    internal static int ToolkitCells(string text)
    {
        int cells = 0;
        foreach (string element in Graphemes(text)) cells += ToolkitWidth(element);
        return cells;
    }

    /// <summary>
    /// Whether an element is an East Asian Ambiguous character that the terminal draws wide (M-66): only once the width
    /// probe said so, and only for a character Terminal.Gui counts as one cell.
    /// </summary>
    internal static bool IsAmbiguousWideElement(string element)
    {
        if (!AmbiguousWide || element.Length == 0 || element.Length == 1 && element[0] < 0xA1) return false;
        // The toolkit writes every cell in NFC, so the character the terminal draws is the composed one: "e" and U+0301 draw
        // as é, which is ambiguous; "α" and U+0301 as ά (U+03AC), which is not (M-66).
        int code = TerminalUnicode.FirstCode(Composed(element));
        return code >= 0xA1 && TerminalUnicode.IsAmbiguous(code) && UnicodeCalculator.GetWidth(code) == 1;
    }

    /// <summary>
    /// The cells a row's text may take where the screen writes a row of wide ambiguous characters one cell short (M-66):
    /// one fewer than the row has, so the blank the screen then writes past the row's end lands on an empty last cell.
    /// </summary>
    internal static int RowRoom(int cells) => AmbiguousWide ? Math.Max(1, cells - 1) : cells;

    /// <summary>
    /// An emoji sequence that a terminal in mode 2027 draws as one two-cell glyph, the two cells Terminal.Gui counts: wide
    /// pictographs (emoji presentation already, so a U+FE0F after one is redundant and is not accepted), each optionally with
    /// a skin tone, joined by U+200D; two regional indicators (a flag); or a subdivision flag, U+1F3F4 with two to six tag
    /// letters or digits and its cancel tag. Anything else stays escaped, so "😀.txt" and "😀" with a stray selector or loose
    /// tags never look alike; a narrow base with U+FE0F ("❤️") draws two cells where the toolkit counts one.
    /// </summary>
    internal static bool IsEmojiCluster(string element)
    {
        if (element.Length < 3) return false;
        var runes = new List<Rune>(element.Length);
        foreach (Rune rune in element.EnumerateRunes()) runes.Add(rune);
        if (runes.Count < 2) return false;
        static bool Regional(int value) => value is >= 0x1F1E6 and <= 0x1F1FF;
        static bool Pictograph(Rune rune) =>
            Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherSymbol && UnicodeCalculator.GetWidth(rune.Value) == 2;
        static bool SkinTone(int value) => value is >= 0x1F3FB and <= 0x1F3FF;
        if (runes.Count == 2 && Regional(runes[0].Value) && Regional(runes[1].Value)) return true;
        if (runes[0].Value == 0x1F3F4 && runes.Count is >= 4 and <= 8 && runes[^1].Value == 0xE007F)
            return runes.Skip(1).SkipLast(1).All(rune => rune.Value is >= 0xE0030 and <= 0xE0039 or >= 0xE0061 and <= 0xE007A);
        bool expectPictograph = true;
        for (int i = 0; i < runes.Count; i++)
        {
            int value = runes[i].Value;
            if (expectPictograph)
            {
                if (!Pictograph(runes[i])) return false;
                expectPictograph = false;
                if (i + 1 < runes.Count && SkinTone(runes[i + 1].Value)) i++;
                continue;
            }
            if (value != 0x200D) return false;
            expectPictograph = true;
        }
        return !expectPictograph;
    }

    private static bool IsVisibleElement(string element)
    {
        // Mode 2027 (M-66): the terminal draws an emoji sequence as one glyph, in the two cells Terminal.Gui counts.
        if (GraphemeClusters && IsEmojiCluster(element)) return true;
        bool baseSeen = false;
        for (int i = 0; i < element.Length;)
        {
            OperationStatus status = Rune.DecodeFromUtf16(element.AsSpan(i), out Rune rune, out int consumed);
            if (status != OperationStatus.Done) return false;
            i += consumed;
            if (rune.Value == '\\') return false;
            if (rune.Value is >= 0x20 and <= 0x7e) { baseSeen = true; continue; }
            // Drawn as nothing (Default_Ignorable_Code_Point: Hangul fillers, variation selectors, Mongolian and Khmer
            // inherent vowels...), drawn as a blank (U+2800), or drawn as a path separator in a name (H-12, H-17).
            if (TerminalConfusables.IsDefaultIgnorable(rune.Value) || rune.Value == 0x2800 || IsSeparatorLookAlike(rune.Value))
                return false;
            if (rune.Value is <= 0x1f or >= 0x7f and <= 0x9f or 0x034f or 0x200d or 0xfe0e or 0xfe0f ||
                rune.Value is >= 0xe0100 and <= 0xe01ef) return false;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
                UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or
                UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator) return false;
            int cells = UnicodeCalculator.GetWidth(rune.Value);
            if (cells < 0 || cells == 0 && !baseSeen) return false;
            if (cells > 0) baseSeen = true;
        }
        return true;
    }

    /// <summary>
    /// Symbols that Unicode's confusables map to '/' or '\' (letters excluded): in a name they would read as a separator
    /// (<c>C:\Users\u{2216}Public\u{2216}x.exe</c> as three folders), so they show as escapes (H-17).
    /// </summary>
    internal static bool IsSeparatorLookAlike(int code) => code is 0x2044 or 0x2215 or 0x2216 or 0x2571 or 0x2572 or 0x27CB or
        0x27CD or 0x29F5 or 0x29F8 or 0x29F9 or 0x2F03 or 0xFE68 or 0xFF0F or 0xFF3C;

    private static void AppendEscaped(StringBuilder destination, string element)
    {
        for (int i = 0; i < element.Length;)
        {
            OperationStatus status = Rune.DecodeFromUtf16(element.AsSpan(i), out Rune rune, out int consumed);
            int value = status == OperationStatus.Done ? rune.Value : element[i];
            i += status == OperationStatus.Done ? consumed : 1;
            if (value == '\\') destination.Append(@"\\");
            else if (value is >= 0x20 and <= 0x7e) destination.Append((char)value);
            else destination.Append($@"\u{{{value:X}}}");
        }
    }
}
