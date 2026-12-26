using System.Buffers;
using System.Globalization;
using System.Text;
using FileCat.Core.Compare;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using Wcwidth;

namespace FileCat.Terminal;

internal static class TerminalText
{
    /// <summary>Show ordinary Unicode names while making terminal controls and look-alike invisibles explicit.</summary>
    internal static string Evidence(string value) => Evidence(value, readable: false);

    /// <summary>
    /// A text that FileCat has received as a finished string is escaped as it is shown: the title in an older journal, a refusal
    /// that a provider worded. Every other text holds its values escaped and stays as it is.
    /// </summary>
    internal static LocalizedText Evidence(LocalizedText text) =>
        text == LocalizedText.Rendered(text.ToString()) ? TerminalEvidence.Finished(text.ToString()) : text;

    /// <summary>
    /// A part of one of FileCat's texts as the screen takes it. Where the terminal's locale is not UTF-8, a name in it shows each
    /// character above ASCII as <c>\u{…}</c>, as <see cref="Evidence(string)"/> writes names, and the text's own ellipsis is
    /// three periods. The arrow between a before and an after has two cells wherever FileCat's own signs take their ASCII
    /// forms (<see cref="Arrow"/>). Another sign of FileCat's own gets its ASCII form, one cell as well, when the screen is drawn.
    /// </summary>
    internal static string ShownValue(TextSegment part)
    {
        if (!NarrowGlyphs || part.Text.All(char.IsAscii)) return part.Text;
        if (part.PlaceholderType is null)
        {
            string own = part.Text.Replace("→", "->", StringComparison.Ordinal).Replace("←", "<-", StringComparison.Ordinal);
            return AsciiOnly ? own.Replace("…", "...", StringComparison.Ordinal) : own;
        }
        if (!AsciiOnly) return part.Text;
        if (part.PlaceholderType is not ("name" or "path" or "text")) return part.Text;
        var shown = new StringBuilder(part.Text.Length + 16);
        foreach (string element in Graphemes(part.Text))
        {
            if (element.All(char.IsAscii) || element == "…") shown.Append(element);
            else AppendEscaped(shown, element);
        }
        return shown.ToString();
    }

    /// <summary>One of FileCat's texts as the screen takes it, for a place that measures or cuts it (<see cref="ShownValue"/>).</summary>
    internal static string Shown(LocalizedText text) => NarrowGlyphs ? Shown(text.ToSegments()) : text.ToString();

    internal static string Shown(TextSegments text) => NarrowGlyphs ? string.Concat(text.Select(ShownValue)) : text.ToString();

    /// <summary>The same with its parts, for a row whose cells get another order than its words.</summary>
    internal static TextSegments ShownParts(TextSegments text)
    {
        return NarrowGlyphs ? text.With([.. text.Select(Part)]) : text;

        static TextSegment Part(TextSegment part)
        {
            if (part.Parts is not { } inner || !Loc.Language.IsRightToLeft) return part with { Text = ShownValue(part) };
            // The names of a path are shown as the path is.
            TextSegment[] parts = [.. inner.Select(one => Part(part.PlaceholderType is { } type ? one with { PlaceholderType = type } : one))];
            return part with { Text = string.Concat(parts.Select(one => one.Text)), Parts = parts };
        }
    }

    /// <summary>
    /// <see cref="Evidence(string)"/>; with <paramref name="readable"/>, for a text on a row of its own (the detail line, a
    /// field), East Asian Ambiguous characters show as themselves where the terminal draws them wide, counted as two cells,
    /// instead of escaped as in lists (M-66). A text with right-to-left letters shows in the order a left-to-right terminal
    /// must draw it, as one isolated name, or with those letters escaped where the terminal may reorder them itself.
    /// </summary>
    internal static string Evidence(string value, bool readable) => Evidence(value, readable, groupsStay: false);

    /// <summary>
    /// <see cref="Evidence(string)"/> for a finished sentence of FileCat's: the character that groups the digits of a number in
    /// it stays (<see cref="GroupsDigits"/>).
    /// </summary>
    internal static string SentenceEvidence(string sentence) => Evidence(sentence, readable: false, groupsStay: true);

    /// <summary>
    /// <see cref="Evidence(string)"/> in the order in which it is read: for a row that is put together as one string and gets the
    /// order of its cells as a whole.
    /// </summary>
    internal static string EvidenceAsRead(string value) => Evidence(value, readable: false, groupsStay: false, asRead: true);

    private static string Evidence(string value, bool readable, bool groupsStay, bool asRead = false)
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
            AddEvidenceUnits(units, value[start..i], readable, groupsStay, ref rightToLeft);
            units.Add(new(CodePointEscape(value[i]), true));
            start = i + 1;
        }
        AddEvidenceUnits(units, value[start..], readable, groupsStay, ref rightToLeft);
        var shown = rightToLeft && !asRead ? TerminalUnicode.VisualOrder(units) : units;
        var text = new StringBuilder(value.Length + 8);
        foreach (var unit in shown) text.Append(unit.Text);
        return text.ToString();
    }

    private static void AddEvidenceUnits(List<TerminalUnicode.Unit> units, string value, bool readable, bool groupsStay, ref bool rightToLeft)
    {
        int next = 0;
        foreach (string element in Graphemes(value))
        {
            int at = next;
            next += element.Length;
            if (ShowsAsItself(element, readable) || groupsStay && GroupsDigits(value, at))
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

    /// <summary>Whether the character between two digits is one with which regions group them: U+00A0, U+202F or U+2019.</summary>
    private static bool GroupsDigits(string value, int at) => at > 0 && at < value.Length - 1 &&
        value[at] is (char)0x00a0 or (char)0x202f or (char)0x2019 && char.IsAsciiDigit(value[at - 1]) && char.IsAsciiDigit(value[at + 1]);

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
    /// A new name with a control character (a pasted line break, a tab, an escape) is refused here: such a name cannot be
    /// typed again or shown without escapes, in this terminal or in others. Null when the name has none.
    /// </summary>
    internal static LocalizedText? ControlNameProblem(string name)
    {
        for (int i = 0; i < name.Length; i++)
            if (char.IsControl(name[i]))
                return TerminalMsg.NamesWithControlCharactersRefusedText(CodePointName(name[i]), i + 1);
        return null;
    }

    /// <summary>The name that Unicode's tables use for a character: U+000A.</summary>
    [return: Technical]
    private static string CodePointName(int code) => "U+" + code.ToString("X4", CultureInfo.InvariantCulture);

    /// <summary>The name of a program, a variable or a setting as a text of its own: it is the same in every language.</summary>
    internal static LocalizedText Code([Technical] string value) => LocalizedText.Of(MessageArg.Code(value));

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
                // The quotation marks around a name in a sentence.
                '“' or '”' or '„' => '"', '‘' or '’' or '‚' => '\'',
                // The spaces that hold two words or the digits of a number together.
                (char)0x00a0 or (char)0x202f => ' ',
                _ => '?',
            });
        return ascii.ToString();
    }

    /// <summary>
    /// Where the terminal's locale is not UTF-8, the characters that stand between the digits of a number in many regions become
    /// ones that it can show: the no-break spaces U+00A0 and U+202F a space, the apostrophe U+2019 a plain one
    /// (<c>docs/design/localization/FORMATTING.md</c> §2.3). Every text gets them, whatever the character does in it.
    /// </summary>
    internal static string AsciiSeparators(string text) => !AsciiOnly ? text
        : text.Replace((char)0x00a0, ' ').Replace((char)0x202f, ' ').Replace((char)0x2019, '\'');

    /// <summary>True when the locale that decides the terminal's character set (LC_ALL, LC_CTYPE, then LANG) is UTF-8.</summary>
    internal static bool LocaleIsUtf8()
    {
        if (CharsetOverride(CharsetOption, Environment.GetEnvironmentVariable("FILECAT_CHARSET")) is { } chosen) return chosen;
        return OperatingSystem.IsWindows() || ConsoleText.UnixLocaleIsUtf8(Environment.GetEnvironmentVariable);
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

    /// <summary>The same with the text at the end of its cells: a number in its column.</summary>
    internal static string PadCellStart(string text, int width, char fill = ' ') =>
        new string(fill, Math.Max(0, width - Width(text))) + text;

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

    internal static int Width(string text) => CellWidth.Width(text, ElementWidth);

    /// <summary>The cells of one of FileCat's texts as the screen takes it.</summary>
    internal static int Width(LocalizedText text) => Width(Shown(text));

    internal static int Width(TextSegments text) => Width(Shown(text));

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
        string shown = (twin ? TwinEvidence(name) : Evidence(name, readable)).Replace("\"", CodePointEscape('"'), StringComparison.Ordinal)
            .Replace("\u2026", CodePointEscape('\u2026'), StringComparison.Ordinal);
        // A name joined by '\' that holds '\' itself (an archive member, an MTP object): "\\" there would read as two
        // separators around an empty name, so its backslash shows as a code point.
        if (separatorInName) shown = shown.Replace(@"\\", CodePointEscape('\\'), StringComparison.Ordinal);
        if (style == PathStyle.Windows && name.StartsWith("u{", StringComparison.Ordinal)) shown = CodePointEscape('u') + shown[1..];
        // A name's trailing spaces show as code points (M-59): as spaces they vanish at a row's end and where wrapping breaks
        // a line, and Windows' own APIs drop them, so "a.bin " would read as "a.bin".
        int spaces = name.Length - name.TrimEnd(' ').Length;
        if (spaces > 0 && shown.EndsWith(new string(' ', spaces), StringComparison.Ordinal))
            shown = shown[..^spaces] + string.Concat(Enumerable.Repeat(CodePointEscape(' '), spaces));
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
            if (element == "u" && previous == "\\" && next == "{") return CodePointEscape('u');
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
            if (literalMarker) text.Append(CodePointEscape(element[0]));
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

    /// <summary>A hex row's offset, with as many digits as every offset of its file has.</summary>
    [return: Technical]
    internal static string HexOffset(long offset, int digits) => offset.ToString("X" + digits, CultureInfo.InvariantCulture);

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
            else text.Append(CodePointEscape(rune.Value));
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
    internal static LocalizedText NormalizationFormName(string name)
    {
        if (string.Equals(name, NameKeys.Canonical(name), StringComparison.Ordinal) &&
            !string.Equals(name, Composed(name), StringComparison.Ordinal)) return Code("NFD");
        try { return name.IsNormalized(NormalizationForm.FormC) ? Code("NFC") : TerminalMsg.NeitherNfcNorNfdText; }
        catch (ArgumentException) { return TerminalMsg.NeitherNfcNorNfdText; }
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

    /// <summary>Wrap where the cells end, for a name or a path whose every character counts.</summary>
    internal static IEnumerable<string> Wrap(string text, int width) => WrapAt(text, width).Select(line => line.Text);

    /// <summary>The same for a row that holds one of FileCat's texts too.</summary>
    internal static IEnumerable<TerminalLine> Wrap(TerminalLine row, int width)
    {
        (string Text, int Start)[] lines = [.. WrapAt(row.Text, width)];
        return lines.Select((line, index) => row.Line(line.Text, line.Start, index, lines.Length));
    }

    private static IEnumerable<(string Text, int Start)> WrapAt(string text, int width)
    {
        width = Math.Max(1, width);
        int used = 0, start = 0, at = 0;
        var line = new StringBuilder();
        foreach (string element in Graphemes(text))
        {
            if (element == "\n")
            {
                yield return (line.ToString(), start);
                line.Clear();
                used = 0;
                start = at += element.Length;
                continue;
            }
            int cells = ElementWidth(element);
            if (used > 0 && used + cells > width)
            {
                yield return (line.ToString(), start);
                line.Clear();
                used = 0;
                start = at;
            }
            at += element.Length;
            if (cells > width)
            {
                yield return ("?", start);
                start = at;
                continue;
            }
            line.Append(element);
            used += cells;
        }
        yield return (line.ToString(), start);
    }

    /// <summary>The end of one of FileCat's texts that fits the cells, for a place inside another one.</summary>
    internal static LocalizedText TailOf(LocalizedText text, int cells)
    {
        [DisplayText] string Tail() => TailCell(Shown(text), cells);
        return Width(text) <= cells ? text : LocalizedText.Rendered(Tail());
    }

    /// <summary>
    /// Wrap at spaces and after path separators where possible, so words and names are not split; a longer word is split
    /// by cells. A break retains its separator, including a literal space in a reviewed path.
    /// </summary>
    internal static IEnumerable<string> WordWrap(string text, int width)
    {
        var elements = Graphemes(text).ToList();
        return WordWrap(elements, new bool[elements.Count], width).Select(line => line.Text);
    }

    /// <summary>The same for a row that is laid out already.</summary>
    internal static IEnumerable<TerminalLine> WordWrap(TerminalLine row, int width) => WordWrap(row, width, int.MaxValue);

    /// <summary>
    /// The lines of a text that a page has rows for. Where the text goes on, the last of them ends with the mark of a cut, so no
    /// sentence ends early without a sign.
    /// </summary>
    internal static TerminalLine[] WordWrap(TerminalLine row, int width, int rows)
    {
        var elements = Graphemes(row.Text).ToList();
        (string Text, int Start)[] lines = [.. WordWrap(elements, new bool[elements.Count], width)];
        rows = Math.Max(1, rows);
        TerminalLine[] shown = [.. lines.Take(rows).Select((line, index) => row.Line(line.Text, line.Start, index, lines.Length))];
        if (lines.Length > rows) shown[^1] = row.LastLine(lines[rows - 1].Start, rows - 1, lines.Length, width);
        return shown;
    }

    /// <summary>A row of a table: its cells side by side, each cut and padded to its width. A cell without a text is empty.</summary>
    internal static TerminalLine Row(params ReadOnlySpan<TerminalCell> cells)
    {
        TerminalLine row = "";
        foreach (var (content, width, atEnd) in cells)
        {
            var cell = content.Cut(width);
            row += atEnd ? cell.PadStart(width) : cell.Pad(width);
        }
        return row;
    }

    /// <summary>Facts side by side on one row, <paramref name="gap"/> spaces apart. A fact that is missing leaves no gap.</summary>
    internal static TerminalLine InRow(int gap, params ReadOnlySpan<TerminalLine> facts)
    {
        TerminalLine row = "";
        foreach (var fact in facts)
        {
            if (string.IsNullOrEmpty(fact.Text)) continue;
            if (row.Text.Length > 0) row += new string(' ', gap);
            row += fact;
        }
        return row;
    }

    /// <summary>
    /// A line that is read by moving it sideways: what shows of it from <paramref name="offset"/> on, and that offset, kept
    /// inside the text.
    /// </summary>
    internal static (TerminalLine Line, int Offset) ScrolledLine(TerminalLine line, int offset, int width)
    {
        offset = Math.Min(offset, Math.Max(0, line.Text.Length - 1));
        return (line.From(offset).Cut(width).Pad(width), offset);
    }

    /// <summary>One of FileCat's texts, wrapped in the same way: a number stays with its unit, and a key with the word after it.</summary>
    internal static IEnumerable<TerminalLine> WordWrap(LocalizedText text, int width) => WordWrap(text.ToSegments(), width);

    /// <param name="rows">The most lines that the text gets: the last of them holds all the rest, however long that is.</param>
    internal static IEnumerable<TerminalLine> WordWrap(TextSegments text, int width, int rows = int.MaxValue)
    {
        var shown = ShownParts(text);
        var elements = Graphemes(shown.ToString()).ToList();
        (string Text, int Start)[] lines = [.. WordWrap(elements, GluedSpaces(shown, elements), width, rows)];
        TerminalLine row = shown;
        return lines.Select((line, index) => row.Line(line.Text, line.Start, index, lines.Length));
    }

    /// <summary>
    /// The spaces at which a wrap does not break as long as another place is left: those inside a size or a time ("142 KiB") and
    /// the one between a key and its label. Split across lines they read as stray tokens (the seventh review).
    /// </summary>
    private static bool[] GluedSpaces(TextSegments text, List<string> elements)
    {
        var glued = new bool[elements.Count];
        // What each character belongs to, for an element can hold the end of one part and the beginning of the next.
        var parts = new List<TextSegment>();
        var after = new List<bool>();
        bool followsKey = false;
        Add(text);
        for (int i = 0, at = 0; i < elements.Count; at += elements[i].Length, i++)
            glued[i] = elements[i] == " " && (parts[at].PlaceholderType is "size" or "rate" or "duration" or "timeLeft" || after[at]);
        return glued;

        void Add(IReadOnlyList<TextSegment> segments)
        {
            foreach (var part in segments)
            {
                // The texts that lie side by side in a right-to-left session, and a text in English there.
                if (part.Parts is { } inner && part.Kind is SegmentKind.RightToLeft or SegmentKind.LeftToRight)
                {
                    Add(inner);
                    continue;
                }
                for (int i = part.Text.Length; i > 0; i--)
                {
                    parts.Add(part);
                    after.Add(followsKey);
                    followsKey = false;
                }
                followsKey = HintRow.IsKey(part);
            }
        }
    }

    /// <returns>The lines, and where each of them begins in the text.</returns>
    /// <param name="glued">The spaces at which a line ends only when nothing else fits.</param>
    private static IEnumerable<(string Text, int Start)> WordWrap(List<string> elements, bool[] glued, int width, int rows = int.MaxValue)
    {
        width = Math.Max(1, width);
        int more = Math.Max(1, rows) - 1;
        var line = new List<(string Element, int Cells, bool Glued, int Length)>();
        int used = 0, start = 0;
        for (int index = 0; index < elements.Count; index++)
        {
            string element = elements[index];
            if (element == "\n" && more == 0) element = " ";
            if (element == "\n")
            {
                more--;
                yield return (string.Concat(line.Select(item => item.Element)), start);
                start += line.Sum(item => item.Length) + element.Length;
                line.Clear();
                used = 0;
                continue;
            }
            int cells = ElementWidth(element);
            string shown = cells > width ? "?" : element;
            if (cells > width) cells = 1;
            line.Add((shown, cells, glued[index], elements[index].Length));
            used += cells;
            while (used > width && more > 0)
            {
                more--;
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
                yield return (string.Concat(line.Take(take).Select(item => item.Element)), start);
                start += line.Take(take).Sum(item => item.Length);
                line.RemoveRange(0, take);
                used = line.Sum(item => item.Cells);
            }
        }
        yield return (string.Concat(line.Select(item => item.Element)), start);
    }

    internal static string Backspace(string text)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        return starts.Length == 0 ? text : text[..starts[^1]];
    }

    internal static IEnumerable<string> Graphemes(string text) => CellWidth.Graphemes(text);

    /// <summary>
    /// The cells an element takes on the terminal: Terminal.Gui's count, except that an East Asian Ambiguous character
    /// takes two where the terminal draws it wide (M-66).
    /// </summary>
    internal static int ElementWidth(string element) =>
        IsClusterOfTwoCells(element) ? 2 : CellWidth.ElementWidth(element, IsAmbiguousWideElement(element));

    /// <summary>
    /// The cells Terminal.Gui gives an element in its own buffer: an emoji sequence it draws as one glyph in mode 2027 takes
    /// two, as the toolkit counts a cluster (M-66); an ambiguous character drawn wide is still one there.
    /// </summary>
    internal static int ToolkitWidth(string element) => IsClusterOfTwoCells(element) ? 2 : CellWidth.ElementWidth(element);

    private static bool IsClusterOfTwoCells(string element) => GraphemeClusters && IsEmojiCluster(element);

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
        if (IsClusterOfTwoCells(element)) return true;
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

    /// <summary>A character that cannot be shown, as its code point: <c>\u{202E}</c>.</summary>
    [return: Technical]
    internal static string CodePointEscape(int code) => @"\u{" + code.ToString("X", CultureInfo.InvariantCulture) + "}";

    private static void AppendEscaped(StringBuilder destination, string element)
    {
        for (int i = 0; i < element.Length;)
        {
            OperationStatus status = Rune.DecodeFromUtf16(element.AsSpan(i), out Rune rune, out int consumed);
            int value = status == OperationStatus.Done ? rune.Value : element[i];
            i += status == OperationStatus.Done ? consumed : 1;
            if (value == '\\') destination.Append(@"\\");
            else if (value is >= 0x20 and <= 0x7e) destination.Append((char)value);
            else destination.Append(CodePointEscape(value));
        }
    }
}
