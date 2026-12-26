using System.Globalization;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// The order of the cells of FileCat's own texts in a language that is written from right to left
/// (<c>docs/design/localization/RIGHT_TO_LEFT.md</c> §7). The terminal draws the cells in the order in which it gets them, so no
/// control character is written. Texts are cut and wrapped in the order in which they are read, and only then put into the order
/// of their cells. No other language comes here.
/// </summary>
internal static class RightToLeftRow
{
    /// <summary>The cells of a row: each text by itself, data as it is.</summary>
    internal static string Cells(IEnumerable<TerminalPiece> pieces) =>
        string.Concat(pieces.Select(piece => piece.Parts is { } parts ? Cells(parts, [], parts.IsKeyRow).Text : piece.Text));

    /// <summary>The cells of a text, and where the keys are that stood at <paramref name="keys"/> in it.</summary>
    /// <param name="isKeyRow">The items of a row of keys keep their places from the left.</param>
    internal static (string Text, List<(int Start, int Length)> Keys) Cells(TextSegments text, IReadOnlyList<(int Start, int Length)> keys, bool isKeyRow)
    {
        var shown = new StringBuilder();
        var spans = new List<(int Start, int Length)>();
        foreach (var (unit, isKey) in isKeyRow && !text.LeftToRightBase ? KeyRow(text, keys) : Ordered(text, keys))
        {
            if (isKey && spans is [.., var last] && last.Start + last.Length == shown.Length) spans[^1] = (last.Start, last.Length + unit.Text.Length);
            else if (isKey) spans.Add((shown.Length, unit.Text.Length));
            shown.Append(unit.Text);
        }
        return (shown.ToString(), spans);
    }

    /// <summary>
    /// The items of a row of keys, from the left as in English, with the spaces between them. One that begins with a key is laid out
    /// from the left too, and each label in its own cells; any other is a text of the language.
    /// </summary>
    private static List<Cell> KeyRow(TextSegments row, IReadOnlyList<(int Start, int Length)> keys)
    {
        var cells = new List<Cell>();
        var item = new List<Part>();
        foreach (var part in PartsOf(row, 0))
        {
            if (part.Segment.Kind != SegmentKind.Literal)
            {
                item.Add(part);
                continue;
            }
            string words = part.Segment.Text;
            for (int start = 0, end; start < words.Length; start = end)
            {
                end = start + GapAt(words, start);
                bool isGap = end > start;
                while (!isGap && end < words.Length && GapAt(words, end) == 0) end++;
                var piece = new Part(part.Segment with { Text = words[start..end] }, part.Start + start);
                if (!isGap)
                {
                    item.Add(piece);
                    continue;
                }
                AddItem(item, cells, keys);
                cells.AddRange(InOrder(piece, keys));
            }
        }
        AddItem(item, cells, keys);
        return cells;

        // Two or more spaces stand between two items.
        static int GapAt(string words, int at)
        {
            int end = at;
            while (end < words.Length && words[end] == ' ') end++;
            return end - at >= 2 ? end - at : 0;
        }
    }

    private static void AddItem(List<Part> item, List<Cell> cells, IReadOnlyList<(int Start, int Length)> keys)
    {
        // A bracket before the key changes nothing: no word stands before it.
        int first = item.FindIndex(part => HintRow.IsKey(part.Segment) || part.Segment.Text.Any(char.IsLetterOrDigit));
        if (first >= 0 && !HintRow.IsKey(item[first].Segment)) cells.AddRange(Ordered(item, keys));
        else
            for (int i = 0, end; i < item.Count; i = end)
            {
                end = i + 1;
                if (HintRow.IsKey(item[i].Segment))
                {
                    cells.AddRange(Ordered(item[i], fromTheLeft: true, keys));
                    continue;
                }
                while (end < item.Count && !HintRow.IsKey(item[end].Segment)) end++;
                var label = Ordered(item[i..end], keys);
                // The spaces at the two ends of a label stay between it and the keys beside it.
                int before = 0, behind = 0;
                if (item[i].Segment is { Kind: SegmentKind.Literal } start) before = start.Text.Length - start.Text.TrimStart(' ').Length;
                if (before < label.Count && item[end - 1].Segment is { Kind: SegmentKind.Literal } last) behind = last.Text.Length - last.Text.TrimEnd(' ').Length;
                cells.AddRange(label[^before..]);
                cells.AddRange(label[behind..^before]);
                cells.AddRange(label[..behind]);
            }
        item.Clear();
    }

    /// <summary>The columns of a row that is one string, and the spaces between them.</summary>
    internal static TerminalPiece[] Columns(string row)
    {
        var pieces = new List<TerminalPiece>();
        for (int start = 0, end; start < row.Length; start = end)
        {
            end = start;
            while (end < row.Length && row[end] == ' ') end++;
            bool isGap = end > start;
            while (!isGap && end < row.Length)
            {
                int spaces = 0;
                while (end + spaces < row.Length && row[end + spaces] == ' ') spaces++;
                if (spaces > 1 || spaces > 0 && end + spaces == row.Length) break;
                end += Math.Max(1, spaces);
            }
            string words = row[start..end];
            pieces.Add(new TerminalPiece(words, isGap ? null : new TextSegments([new TextSegment(words, SegmentKind.FirstStrong, null, null)], leftToRightBase: false)));
        }
        return [.. pieces];
    }

    /// <summary>A part of a text and where it begins in it.</summary>
    private readonly record struct Part(TextSegment Segment, int Start);

    /// <summary>One element of a text, or an escape, and whether it belongs to the name of a key.</summary>
    private readonly record struct Cell(TerminalUnicode.Unit Unit, bool IsKey);

    /// <summary>A text in the order of its cells. The parts of one that reads from right to left stand from the right, each as one unit.</summary>
    private static List<Cell> Ordered(TextSegments text, IReadOnlyList<(int Start, int Length)> keys)
    {
        var parts = PartsOf(text, 0);
        return text.LeftToRightBase ? [.. parts.SelectMany(part => Ordered(part, fromTheLeft: true, keys))] : Ordered(parts, keys);
    }

    private static List<Cell> Ordered(List<Part> parts, IReadOnlyList<(int Start, int Length)> keys)
    {
        var cells = new List<Cell>();
        for (int i = parts.Count - 1; i >= 0; i--) cells.AddRange(Ordered(parts[i], fromTheLeft: false, keys));
        return cells;
    }

    private static List<Part> PartsOf(IReadOnlyList<TextSegment> segments, int start)
    {
        var parts = new List<Part>(segments.Count);
        foreach (var segment in segments)
        {
            parts.Add(new Part(segment, start));
            start += segment.Text.Length;
        }
        return parts;
    }

    /// <param name="fromTheLeft">FileCat's own words in the part are English.</param>
    private static IEnumerable<Cell> Ordered(Part part, bool fromTheLeft, IReadOnlyList<(int Start, int Length)> keys)
    {
        var (segment, start) = part;
        if (segment is { Kind: SegmentKind.RightToLeft, Parts: { } words }) return Ordered(PartsOf(words, start), keys);
        // A path, or a text in English: its parts stand from the left, and each decides for itself.
        if (segment.Parts is { } parts) return PartsOf(parts, start).SelectMany(inner => Ordered(inner, fromTheLeft: true, keys));
        var cells = InOrder(part, keys);
        if (segment.Kind == SegmentKind.OrderedTerminalEvidence) return cells;
        bool rightToLeft = segment.Kind switch
        {
            SegmentKind.Literal => !fromTheLeft,
            SegmentKind.RightToLeft => true,
            SegmentKind.FirstStrong => cells.Where(cell => !cell.Unit.Escaped).Select(cell => TerminalUnicode.ClassOf(TerminalUnicode.FirstCode(cell.Unit.Text)))
                .FirstOrDefault(value => value is BidiClass.L or BidiClass.R or BidiClass.AL) is BidiClass.R or BidiClass.AL,
            _ => false,
        };
        int[] order = TerminalUnicode.VisualIndexes([.. cells.Select(cell => cell.Unit)], rightToLeft, out var drawn);
        return order.Select((index, place) => new Cell(drawn[place], cells[index].IsKey));
    }

    /// <summary>The elements of a part in the order in which they are read. An escape is one of them.</summary>
    private static List<Cell> InOrder(Part part, IReadOnlyList<(int Start, int Length)> keys)
    {
        var cells = new List<Cell>();
        string text = part.Segment.Text;
        for (int at = 0; at < text.Length;)
        {
            int length = ElementAt(text, at), place = part.Start + at;
            cells.Add(new Cell(new TerminalUnicode.Unit(text.Substring(at, length), EscapeAt(text, at) > 0),
                keys.Any(key => place >= key.Start && place < key.Start + key.Length)));
            at += length;
        }
        return cells;
    }

    /// <summary>The length of the element or the escape that begins at a place.</summary>
    private static int ElementAt(string text, int at) => EscapeAt(text, at) is > 0 and var escape ? escape : StringInfo.GetNextTextElementLength(text, at);

    /// <summary>The length of an escape of FileCat's (<c>\u{202E}</c>) that begins at a place, or 0.</summary>
    private static int EscapeAt(string text, int at)
    {
        if (!text.AsSpan(at).StartsWith(@"\u{", StringComparison.Ordinal)) return 0;
        int end = at + 3;
        while (end < text.Length && char.IsAsciiHexDigit(text[end])) end++;
        return end > at + 3 && end < text.Length && text[end] == '}' ? end + 1 - at : 0;
    }

    /// <summary>A part with other characters, and its own parts with the same change.</summary>
    internal static TextSegment Changed(TextSegment part, Func<string, string> change)
    {
        if (part.Parts is not { } inner) return part with { Text = change(part.Text) };
        TextSegment[] parts = [.. inner.Select(one => Changed(one, change))];
        return part with { Text = string.Concat(parts.Select(one => one.Text)), Parts = parts };
    }

    /// <summary>A part of a text by its characters. It begins and ends between two elements.</summary>
    internal static TextSegments Slice(TextSegments text, int start, int length) => text.With(Slice((IReadOnlyList<TextSegment>)text, start, length));

    private static List<TextSegment> Slice(IReadOnlyList<TextSegment> segments, int start, int length)
    {
        var slice = new List<TextSegment>();
        int at = 0;
        foreach (var segment in segments)
        {
            int from = Math.Max(start, at) - at, to = Math.Min(start + length, at + segment.Text.Length) - at;
            at += segment.Text.Length;
            if (from >= to) continue;
            slice.Add(from == 0 && to == segment.Text.Length ? segment
                : segment with { Text = segment.Text[from..to], Parts = segment.Parts is { } parts ? Slice(parts, from, to - from) : null });
        }
        return slice;
    }

    private static TerminalPiece Slice(TerminalPiece piece, int start, int length) =>
        new(piece.Text.Substring(start, length), piece.Parts is { } parts ? Slice(parts, start, length) : null);

    /// <summary>A part of a row by its characters. A line end in it, which the wrap had no row for, is a space.</summary>
    internal static TerminalPiece[] Slice(IReadOnlyList<TerminalPiece> pieces, int start, int length)
    {
        var slice = new List<TerminalPiece>();
        int at = 0;
        foreach (var piece in pieces)
        {
            int from = Math.Max(start, at) - at, to = Math.Min(start + length, at + piece.Text.Length) - at;
            at += piece.Text.Length;
            if (from >= to) continue;
            var part = Slice(piece, from, to - from);
            slice.Add(part.Text.Contains('\n') ? new TerminalPiece(OnOneRow(part.Text), part.Parts is { } parts
                ? parts.With([.. parts.Select(one => Changed(one, OnOneRow))]) : null) : part);
        }
        return [.. slice];

        static string OnOneRow(string text) => text.Replace('\n', ' ');
    }

    /// <summary>
    /// A piece with the mark of a cut before or behind it. In a text the mark is a part of its own, so it stands where the text
    /// begins or ends for its reader.
    /// </summary>
    private static TerminalPiece Marked(TerminalPiece piece, [Technical] string mark, bool behind)
    {
        string text = behind ? piece.Text + mark : mark + piece.Text;
        if (piece.Parts is not { } parts) return new TerminalPiece(text, null);
        var sign = new TextSegment(mark, SegmentKind.Literal, null, null);
        return new TerminalPiece(text, parts.With(behind ? [.. parts, sign] : [sign, .. parts]));
    }

    /// <summary>The beginning of a row that fits the cells, with a mark at the end of the text in which it is cut.</summary>
    internal static TerminalPiece[] Cut(IReadOnlyList<TerminalPiece> pieces, int cells)
    {
        string mark = TerminalText.CutMark;
        int room = cells - TerminalText.Width(mark);
        if (room <= 0) (mark, room) = ("", Math.Max(0, cells));
        var kept = new List<TerminalPiece>();
        foreach (var piece in pieces)
        {
            int width = TerminalText.Width(piece.Text);
            if (width < room)
            {
                kept.Add(piece);
                room -= width;
                continue;
            }
            kept.Add(Marked(Slice(piece, 0, LengthOf(piece.Text, room)), mark, behind: true));
            break;
        }
        return [.. kept];
    }

    /// <summary>The end of a row that fits the cells, with a mark at the beginning of the text in which it is cut.</summary>
    internal static TerminalPiece[] Tail(IReadOnlyList<TerminalPiece> pieces, int cells, [Technical] string mark)
    {
        int room = cells - TerminalText.Width(mark);
        if (room <= 0) return Cut(pieces, cells);
        for (int i = pieces.Count - 1; i >= 0; i--)
        {
            int width = TerminalText.Width(pieces[i].Text);
            if (width < room)
            {
                room -= width;
                continue;
            }
            string text = pieces[i].Text;
            int start = 0;
            // As few of the first characters go as make the rest fit.
            while (start < text.Length && TerminalText.Width(text[start..]) > room) start += ElementAt(text, start);
            return [Marked(Slice(pieces[i], start, text.Length - start), mark, behind: false), .. pieces.Skip(i + 1)];
        }
        return [.. pieces];
    }

    /// <summary>How many characters of a text fit the cells. A cut falls between two elements, and never inside an escape.</summary>
    private static int LengthOf(string text, int cells)
    {
        int at = 0;
        while (at < text.Length)
        {
            int length = ElementAt(text, at);
            cells -= TerminalText.Width(text.Substring(at, length));
            if (cells < 0) break;
            at += length;
        }
        return at;
    }
}
