using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Terminal;

/// <summary>One cell as the screen draws it: its grapheme ("" for the second cell of a wide one), role, region and LS_COLORS entry.</summary>
internal readonly record struct ComposedCell(string Text, TerminalRole Role, TerminalRegion Region, int Ls);

/// <summary>A frame resolved into cells (spec §3.11): what <see cref="TerminalFrame.AsMonospaceText"/> prints and the screen draws.</summary>
internal sealed class ComposedFrame(ComposedCell[][] rows)
{
    internal ComposedCell[][] Rows { get; } = rows;

    internal int Height => Rows.Length;
    internal int Width => Rows.Length == 0 ? 0 : Rows[0].Length;

    /// <summary>The text of each row, trailing blanks removed.</summary>
    internal string Text() => string.Join('\n', Rows.Select(row => string.Concat(row.Select(cell => cell.Text)).TrimEnd()));

    /// <summary>A row's text, untrimmed.</summary>
    internal string RowText(int y) => string.Concat(Rows[y].Select(cell => cell.Text));

    /// <summary>How many of a row's cells start an ambiguous character that the terminal draws wide (M-66).</summary>
    internal static int AmbiguousWideCount(ComposedCell[] row)
    {
        if (!TerminalText.AmbiguousWide) return 0;
        int count = 0;
        foreach (var cell in row)
            if (TerminalText.IsAmbiguousWideElement(cell.Text)) count++;
        return count;
    }

    /// <summary>
    /// The attribute snapshot of spec §3.11: each row's text, then the role of every cell as one letter, and a legend that
    /// names each letter's role and the attributes the look resolved for it.
    /// </summary>
    internal string AsAttributedText(TerminalLook look)
    {
        var codes = new Dictionary<(TerminalRole, TerminalRegion, int), char>();
        const string Alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var text = new StringBuilder();
        foreach (var row in Rows)
        {
            text.Append('|').Append(string.Concat(row.Select(cell => cell.Text))).Append("|\n:");
            foreach (var cell in row)
            {
                if (cell.Text.Length == 0) continue;
                var key = (cell.Role, cell.Region, cell.Ls);
                if (!codes.TryGetValue(key, out char code)) codes[key] = code = codes.Count < Alphabet.Length ? Alphabet[codes.Count] : '?';
                // A wide grapheme takes as many code letters as it takes cells.
                text.Append(code, Math.Max(1, TerminalText.ElementWidth(cell.Text)));
            }
            text.Append(":\n");
        }
        foreach (var ((role, region, ls), code) in codes)
        {
            var style = ls > 0 ? look.LsStyle(ls - 1, role, region) : look.Style(role, region);
            text.Append(code).Append(' ').Append(role).Append(region == TerminalRegion.Page ? "" : "@" + region)
                .Append(ls > 0 ? " ls" + (ls - 1) : "").Append(": ").Append(style).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>The resolved style of a cell under <paramref name="look"/>.</summary>
    internal static RoleStyle StyleOf(ComposedCell cell, TerminalLook look) =>
        cell.Ls > 0 ? look.LsStyle(cell.Ls - 1, cell.Role, cell.Region) : look.Style(cell.Role, cell.Region);
}

internal sealed partial class TerminalFrame
{
    /// <summary>
    /// The frame's cells under <paramref name="look"/>: each run's tone becomes a role (spec §3.3's default mapping), row 0's
    /// emphasized runs become titles with a rule to the end of their extent, the last row's hints become key chips, emphasized
    /// runs elsewhere become the cursor bar, and bars get the look's glyphs.
    /// </summary>
    internal ComposedFrame Compose(TerminalLook look)
    {
        var rows = new ComposedCell[height][];
        for (int y = 0; y < height; y++)
        {
            rows[y] = new ComposedCell[width];
            for (int x = 0; x < width; x++)
                rows[y][x] = new ComposedCell(" ", y == height - 1 ? TerminalRole.KeyRow : TerminalRole.Page, RegionOf(x, y), 0);
        }
        static string ConsoleEllipses(string text)
        {
            if (!text.Contains('…')) return text;
            var builder = new StringBuilder(text.Length);
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                builder.Append(element == "…" ? "." : element);
            }
            return builder.ToString();
        }
        foreach (var run in _runs)
        {
            string text = look.Tier == GlyphTier.Ascii ? TerminalText.AsciiSymbols(run.Text)
                : run.Structure ? TerminalGlyphs.Structure(run.Text, look.Tier)
                // The Linux console's default font has no ellipsis: FileCat's own shows a dot (spec §3.9). Only FileCat's: an
                // outside text's '…' is escaped there (TerminalText.IsConsoleEllipsis), so no name turns into a look-alike.
                // A lone '…' only: one with a combining mark is never turned into a dot (review round 3, L6).
                : TerminalGlyphs.LinuxConsole && look.Tier == GlyphTier.Safe ? ConsoleEllipses(run.Text) : run.Text;
            if (run.Bar is { } share) PaintBar(rows, run, share, look);
            else if (run.Role is TerminalRole.TitleActive or TerminalRole.TitleTarget or TerminalRole.TitleDestructive)
                PaintTitle(rows, run, text, look, run.Role.Value);
            else if (run.Role is { } role) PaintRole(rows, run, text, role, look);
            // The row of the active text field: an emphasized bar there is a prompt (its label at the row's start, the typed
            // text after it), drawn on the status background, not a second cursor bar (spec §3.3).
            else if (run.Emphasis && Cursor is { } field && field.Y == run.Y && run.Y != height - 1)
            {
                if (run.X == 0) for (int x = 0; x < width; x++) rows[run.Y][x] = rows[run.Y][x] with { Region = TerminalRegion.Status };
                Paint(rows, run.Y, run.X, text, _ => (run.X == 0 ? TerminalRole.PromptLabel : TerminalRole.PromptText, 0));
            }
            else if (run.Y == height - 1) PaintKeys(rows, run, text);
            else if (run.Y == 0 && (run.Emphasis || run.Tone == FrameTone.Target)) PaintTitle(rows, run, text, look);
            // A run of nothing but line glyphs is a divider or a rule: the separator role (spec §3.3's migration table).
            else if (!run.Emphasis && IsRule(run.Text)) Paint(rows, run.Y, run.X, text, _ => (TerminalRole.Separator, 0));
            else Paint(rows, run.Y, run.X, text, _ => (DefaultRole(run.Tone, run.Emphasis), 0));
        }
        // Painted themes also draw the insertion point as an accent cell: a block cursor that inverts its cell would cancel a
        // reverse cell, and the terminal's own cursor may be invisible on a light page (spec §3.3 and §3.7).
        if (look.Kind == LookKind.Painted && Cursor is { } at && at.Y >= 0 && at.Y < height && at.X >= 0 && at.X < width &&
            rows[at.Y][at.X].Text.Length > 0)
        {
            rows[at.Y][at.X] = rows[at.Y][at.X] with { Role = TerminalRole.PromptInsertion, Ls = 0 };
            // A wide character's second cell takes the role too: a span starting inside the character would be written there.
            for (int x = at.X + 1; x < width && rows[at.Y][x].Text.Length == 0; x++)
                rows[at.Y][x] = rows[at.Y][x] with { Role = TerminalRole.PromptInsertion, Ls = 0 };
        }
        if (TerminalText.AmbiguousWide)
            foreach (var row in rows) ReserveSlack(row);
        return new ComposedFrame(rows);
    }

    /// <summary>
    /// A row holding ambiguous characters the terminal draws wide keeps its last cell blank (M-66). The toolkit counts each
    /// such character as one cell, so the screen writes the row one cell short per character and then the blanks it has
    /// left over; with autowrap off, every one of them lands on the row's last column. Pages lay such rows out in
    /// <see cref="TerminalText.RowRoom"/>, so this cuts nothing they drew; a character other rows put there is cut. (The spec
    /// keeps a cell per character; one is enough, as all the blanks fall on the same column.)
    /// </summary>
    private static void ReserveSlack(ComposedCell[] row)
    {
        if (row.Length == 0 || ComposedFrame.AmbiguousWideCount(row) == 0 || row[^1].Text == " ") return;
        int first = row.Length - 1;
        while (first > 0 && row[first].Text.Length == 0) first--;
        for (int i = first; i < row.Length; i++) row[i] = row[i] with { Text = " " };
    }

    private TerminalRegion RegionOf(int x, int y)
    {
        if (y == height - 1) return TerminalRegion.KeyRow;
        if (_promptRows.Contains(y)) return TerminalRegion.Status;
        if (TargetRegion is { } target && x >= target.X && x < target.X + target.Width && y >= target.Top && y < target.Bottom)
            return TerminalRegion.TargetPage;
        return TerminalRegion.Page;
    }

    /// <summary>Whether a run holds only line glyphs (and blanks): a divider or a rule, never a name.</summary>
    private static bool IsRule(string text) =>
        text.Trim().Length > 0 && text.All(c => c is ' ' or '─' or '━' or '│' or '┃' or '-' or '|') && text.Any(c => c is '─' or '━' or '│' or '┃');

    /// <summary>The default mapping of spec §3.3: colors only, and today's emphasis as the cursor bar.</summary>
    internal static TerminalRole DefaultRole(FrameTone tone, bool emphasis) => emphasis
        ? tone switch
        {
            FrameTone.Mark => TerminalRole.CursorMarked,
            FrameTone.Warning => TerminalRole.WarningCursor,
            _ => TerminalRole.CursorBar,
        }
        : tone switch
        {
            FrameTone.Accent => TerminalRole.Accent,
            FrameTone.Muted => TerminalRole.Secondary,
            FrameTone.Mark => TerminalRole.Marked,
            FrameTone.Success => TerminalRole.Success,
            FrameTone.Warning => TerminalRole.Warning,
            FrameTone.Escape => TerminalRole.Escape,
            _ => TerminalRole.Body,
        };

    /// <summary>
    /// Paints <paramref name="text"/> grapheme by grapheme from <paramref name="x"/>, as the terminal lays it out; a grapheme
    /// that does not fit before the row's end stops the run, and a wide grapheme's second cell is "".
    /// </summary>
    private void Paint(ComposedCell[][] rows, int y, int x, string text, Func<int, (TerminalRole Role, int Ls)> roleAt)
    {
        var row = rows[y];
        int column = x, offset = 0;
        foreach (string element in TerminalText.Graphemes(text))
        {
            int cells = TerminalText.ElementWidth(element);
            if (column + cells > width) break;
            var (role, ls) = roleAt(offset);
            offset += element.Length;
            if (column < width)
            {
                // Overwriting half of a wide grapheme blanks its other half.
                if (row[column].Text.Length == 0 && column > 0) row[column - 1] = row[column - 1] with { Text = " " };
                row[column] = new ComposedCell(element, role, row[column].Region, ls);
                for (int i = 1; i < cells; i++) row[column + i] = new ComposedCell("", role, row[column + i].Region, ls);
                int after = column + Math.Max(1, cells);
                if (after < width && row[after].Text.Length == 0) row[after] = row[after] with { Text = " " };
            }
            column += cells;
        }
    }

    private void PaintRole(ComposedCell[][] rows, Run run, string text, TerminalRole role, TerminalLook look)
    {
        // An error that resolves to a chip chips its first word (the message's label) and draws the rest in body text.
        bool chip = role == TerminalRole.Error &&
            (RegionOf(run.X, run.Y) is TerminalRegion.Status or TerminalRegion.KeyRow ? look.ErrorAsChipOnStatus : look.ErrorAsChip);
        if (role == TerminalRole.ColumnHeader)
        {
            // Only the column labels are underlined, never the blanks between them (spec §3.3).
            Paint(rows, run.Y, run.X, text, offset => (offset < text.Length && text[offset] == ' ' ? TerminalRole.Secondary : role, 0));
            return;
        }
        if (!chip)
        {
            Paint(rows, run.Y, run.X, text, _ => (role, run.Ls));
            return;
        }
        // The chip covers a leading "!" and the label after it ("! Cannot"), never the whole message.
        string trimmed = text.TrimStart();
        int lead = text.Length - trimmed.Length;
        int label = trimmed.IndexOfAny([' ', ':'], trimmed.StartsWith("! ", StringComparison.Ordinal) ? 2 : 0);
        int end = lead + (label < 0 ? trimmed.Length : label);
        Paint(rows, run.Y, run.X, text, offset => (offset < end ? TerminalRole.ErrorChip : TerminalRole.Body, 0));
    }

    /// <summary>
    /// A title (row 0, emphasized, or the target panel's header): the label as text, then a rule across the rest of its
    /// extent. A destructive page's title (a warning title) carries "!" (spec §3.3).
    /// </summary>
    private void PaintTitle(ComposedCell[][] rows, Run run, string text, TerminalLook look, TerminalRole? explicitRole = null)
    {
        var kind = explicitRole ?? (!run.Emphasis ? TerminalRole.TitleTarget
            : run.Tone == FrameTone.Warning ? TerminalRole.TitleDestructive : TerminalRole.TitleActive);
        var (labelRole, ruleRole) = kind switch
        {
            TerminalRole.TitleTarget => (TerminalRole.TitleTarget, TerminalRole.RuleTarget),
            TerminalRole.TitleDestructive => (TerminalRole.TitleDestructive, TerminalRole.RuleDestructive),
            _ => (TerminalRole.TitleActive, TerminalRole.RuleActive),
        };
        string label = text.TrimEnd();
        if (labelRole == TerminalRole.TitleDestructive && !label.Contains('!'))
            label = label.StartsWith("=^.^=  ", StringComparison.Ordinal) ? "=^.^=  ! " + label[7..] : "! " + label;
        int labelCells = TerminalText.Width(label);
        Paint(rows, run.Y, run.X, label, _ => (labelRole, 0));
        int end = Math.Min(width, run.X + Math.Max(run.Extent, labelCells));
        int ruleStart = run.X + labelCells + 1;
        if (ruleStart >= end) return;
        string rule = string.Concat(Enumerable.Repeat(look.Tier is GlyphTier.Narrow or GlyphTier.Ascii ? "-" : "─", end - ruleStart));
        Paint(rows, run.Y, ruleStart, rule, _ => (ruleRole, 0));
    }

    /// <summary>The key row: each key a chip, each label in the label role (or the tone's role, for a warning there).</summary>
    private void PaintKeys(ComposedCell[][] rows, Run run, string text)
    {
        var keys = KeySpans(text);
        var labelRole = run.Tone switch
        {
            FrameTone.Warning => TerminalRole.Warning,
            FrameTone.Success => TerminalRole.Success,
            FrameTone.Mark => TerminalRole.Marked,
            _ => TerminalRole.ChipLabel,
        };
        Paint(rows, run.Y, run.X, text, offset =>
            (keys.Any(span => offset >= span.Start && offset < span.Start + span.Length) ? TerminalRole.ChipKey
                : offset < text.Length && text[offset] == ' ' ? TerminalRole.KeyRow : labelRole, 0));
    }

    [GeneratedRegex(@"^(?:(?:Ctrl|Alt|Shift|Cmd|Opt)\+)+\S+$|^(?:F\d{1,2}|Enter|Esc|Tab|Space|Bksp|Backspace|Del|Delete|Ins|Insert|Home|End|PgUp|PgDn|Up|Down|Left|Right|[A-Z]|[a-z](?=/)|\d(?=/)|-[A-Za-z]|[/?:=+*\[\].,<>!-])(?:/(?:F\d{1,2}|Enter|Esc|Tab|Space|Bksp|Del|Insert|Home|End|PgUp|PgDn|Dn|Up|Down|Left|Right|[A-Za-z]|\d|[+-]))*$")]
    private static partial Regex KeyPattern();

    /// <summary>The named keys that, written alone right after a key, are that key's label ("Bksp Up").</summary>
    private static readonly HashSet<string> BareKeyWords = new(StringComparer.Ordinal)
    {
        "Up", "Down", "Left", "Right", "Home", "End", "Enter", "Tab", "Space", "Insert", "Delete", "Del", "Esc",
    };

    /// <summary>
    /// Where the keys are in a key row (char offsets and lengths). A word is a key where it reads as one (an F-key, a named
    /// key, a chord, a capital letter or a symbol) and does not stand right after another key as its label: "Bksp Up" is
    /// Backspace labelled Up, while "Esc Esc" and "Up/Down PgUp/PgDn Scroll" are keys side by side.
    /// </summary>
    internal static List<(int Start, int Length)> KeySpans(string text)
    {
        var spans = new List<(int Start, int Length)>();
        bool previousKey = false;
        string previous = "";
        int i = 0;
        while (i < text.Length)
        {
            int spaces = 0;
            while (i < text.Length && text[i] == ' ') { i++; spaces++; }
            if (i >= text.Length) break;
            int start = i;
            while (i < text.Length && text[i] != ' ') i++;
            string word = text[start..i];
            // Two or more spaces start a new group: its first word may be a key whatever came before.
            if (spaces >= 2) previousKey = false;
            bool looksLikeKey = KeyPattern().IsMatch(word);
            bool isKey = looksLikeKey && (!previousKey || word == previous || !BareKeyWords.Contains(word) &&
                (word.Contains('/') || word.Contains('+') || word.Length > 1 && word.StartsWith('F') && char.IsAsciiDigit(word[1])));
            if (isKey) spans.Add((start, word.Length));
            previousKey = isKey;
            previous = word;
        }
        return spans;
    }

    /// <summary>
    /// A bar's glyphs: whole blocks on a shade track (eighth blocks for the last cell in painted themes of the full tier), and
    /// # on - in the ASCII and narrow tiers and on the cursor row of the ANSI and monochrome looks, where reverse video would
    /// show a block as empty and a shade as nearly full.
    /// </summary>
    private void PaintBar(ComposedCell[][] rows, Run run, double share, TerminalLook look)
    {
        int cells = Math.Min(run.Extent, width - run.X);
        var row = rows[run.Y];
        var under = Enumerable.Range(run.X, cells).Select(x => row[x].Role).ToArray();
        bool cursor = under.Any(role => role is TerminalRole.CursorBar or TerminalRole.CursorMarked or TerminalRole.WarningCursor or
            TerminalRole.ErrorCursor);
        var cursorRole = under.FirstOrDefault(role => role is TerminalRole.CursorBar or TerminalRole.CursorMarked or
            TerminalRole.WarningCursor or TerminalRole.ErrorCursor);
        bool ascii = look.Tier is GlyphTier.Ascii or GlyphTier.Narrow || cursor && look.Kind != LookKind.Painted;
        var glyphs = new string[cells];
        var roles = new TerminalRole[cells];
        if (ascii || look.Kind != LookKind.Painted || look.Tier != GlyphTier.Full || cursor)
        {
            int filled = (int)Math.Round(share * cells);
            for (int i = 0; i < cells; i++)
            {
                glyphs[i] = i < filled ? (ascii ? "#" : "█") : (ascii ? "-" : "░");
                roles[i] = cursor ? cursorRole : i < filled ? TerminalRole.BarFill : TerminalRole.BarTrack;
            }
            // Painted themes draw the track as its own background, so a track cell is a blank on it.
            if (!cursor && !ascii && look.Kind == LookKind.Painted)
                for (int i = filled; i < cells; i++) glyphs[i] = " ";
        }
        else
        {
            int eighths = (int)Math.Round(share * cells * 8);
            for (int i = 0; i < cells; i++)
            {
                int part = Math.Clamp(eighths - 8 * i, 0, 8);
                glyphs[i] = part == 8 ? "█" : part == 0 ? " " : TerminalGlyphs.Eighths[part];
                roles[i] = part > 0 ? TerminalRole.BarFill : TerminalRole.BarTrack;
            }
        }
        for (int i = 0; i < cells; i++)
            row[run.X + i] = new ComposedCell(glyphs[i], roles[i], row[run.X + i].Region, 0);
    }
}
