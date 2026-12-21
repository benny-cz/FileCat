using System.Globalization;
using FileCat.Core.Commands;

namespace FileCat.Terminal;

/// <summary>
/// One editable line with a cursor and an optional selection, edited with readline keys: Left/Right, Ctrl+Left/Right or
/// Alt+B/F by word, Home/End or Ctrl+A/E, Backspace and Delete (or Ctrl+D), Ctrl+W or Alt+Backspace for the word before
/// the cursor, Ctrl+K to the end and Ctrl+U to clear. Typing replaces a selection. The text is literal, never interpreted;
/// it is displayed through the shared evidence renderer one grapheme at a time, so the cursor never splits a character.
/// </summary>
internal sealed class TerminalTextField(Action<int, int, int>? replaced = null)
{
    /// <summary>A shell command field: <c>'\'</c> shows as itself (see <see cref="TerminalText.FieldElementEvidence"/>).</summary>
    internal bool LiteralBackslash { get; init; }

    private string _text = "";
    private int _cursor;
    private int _anchor = -1;

    /// <summary>The longest text the field accepts, in UTF-16 units.</summary>
    internal int Limit { get; private set; } = 4096;

    internal string Text => _text;

    /// <summary>The cursor as a UTF-16 index at a grapheme boundary.</summary>
    internal int Cursor => _cursor;

    internal (int Start, int Length)? Selection =>
        _anchor < 0 || _anchor == _cursor ? null : (Math.Min(_anchor, _cursor), Math.Abs(_anchor - _cursor));

    internal enum Result { Unhandled, Moved, Changed }

    /// <summary>
    /// A paste into this one-line field: a trailing line ending is dropped (a copied line brings one). Several lines, or
    /// more than the field takes, are not pasted; the reason comes back instead of nothing happening (the third review's
    /// N7). Null when the paste went in.
    /// </summary>
    internal string? PasteLine(string value)
    {
        value = value.TrimEnd('\r', '\n');
        if (value.Length == 0) return null;
        if (value.Contains('\n') || value.Contains('\r'))
            return "Several lines were pasted and this field takes one, so nothing was pasted.";
        int room = Limit - _text.Length + (Selection?.Length ?? 0);
        if (value.Length > room)
            return $"The paste has {value.Length.ToString("N0", CultureInfo.InvariantCulture)} characters; this field takes " +
                $"{Limit.ToString("N0", CultureInfo.InvariantCulture)}, so nothing was pasted.";
        Insert(value);
        return null;
    }

    /// <summary>Replace the text with the cursor at its end, or select a range so that typing replaces it.</summary>
    internal void Set(string text, int limit = 4096, int selectStart = 0, int selectLength = 0)
    {
        Limit = Math.Max(1, limit);
        _text = Clip(text, Limit);
        var boundaries = Boundaries(_text);
        if (selectLength > 0 && boundaries.Contains(selectStart) && boundaries.Contains(selectStart + selectLength))
        {
            _anchor = selectStart;
            _cursor = selectStart + selectLength;
        }
        else
        {
            _anchor = -1;
            _cursor = _text.Length;
        }
    }

    internal Result Edit(KeyChord key, string? typed)
    {
        bool none = key.Mods == KeyMods.None, ctrl = key.Mods == KeyMods.Ctrl, alt = key.Mods == KeyMods.Alt;
        var selection = Selection;
        switch (key.Key)
        {
            case "Left" when none: return Move(selection is { } left ? left.Start : Previous(_cursor));
            case "Right" when none: return Move(selection is { } right ? right.Start + right.Length : Next(_cursor));
            case "Left" when ctrl:
            case "B" when alt: return Move(WordStart(_cursor));
            case "Right" when ctrl:
            case "F" when alt: return Move(WordEnd(_cursor));
            case "Home" when none:
            case "A" when ctrl: return Move(0);
            case "End" when none:
            case "E" when ctrl: return Move(_text.Length);
            case "Back" when none:
                return selection is { } back ? Replace(back.Start, back.Length, "") : Replace(Previous(_cursor), _cursor - Previous(_cursor), "");
            case "Delete" when none:
            case "D" when ctrl:
                return selection is { } delete ? Replace(delete.Start, delete.Length, "") : Replace(_cursor, Next(_cursor) - _cursor, "");
            case "W" when ctrl:
            case "Back" when alt: return Replace(WordStart(_cursor), _cursor - WordStart(_cursor), "");
            case "K" when ctrl: return Replace(_cursor, _text.Length - _cursor, "");
            case "U" when ctrl: return Replace(0, _text.Length, "");
        }
        // Text typed with no modifier, Shift or AltGr (H-15).
        if (TerminalInput.IsTypedText(key, typed)) return Insert(typed!);
        return Result.Unhandled;
    }

    /// <summary>Insert typed or pasted text at the cursor, replacing a selection; refused whole if it would pass the limit.</summary>
    internal Result Insert(string value)
    {
        var (start, length) = Selection ?? (_cursor, 0);
        if (value.Length == 0 || _text.Length - length + value.Length > Limit) return Result.Moved;
        return Replace(start, length, value);
    }

    private Result Replace(int start, int length, string value)
    {
        if (length == 0 && value.Length == 0) return Move(_cursor);
        _text = string.Concat(_text.AsSpan(0, start), value, _text.AsSpan(start + length));
        replaced?.Invoke(start, length, value.Length);
        _cursor = start + value.Length;
        _anchor = -1;
        return Result.Changed;
    }

    private Result Move(int position)
    {
        _cursor = Math.Clamp(position, 0, _text.Length);
        _anchor = -1;
        return Result.Moved;
    }

    /// <summary>Grapheme boundaries of a text, from 0 to its length.</summary>
    private static List<int> Boundaries(string text)
    {
        var boundaries = new List<int> { 0 };
        int index = 0;
        while (index < text.Length)
        {
            index = Math.Min(text.Length, index + Math.Max(1, StringInfo.GetNextTextElementLength(text, index)));
            boundaries.Add(index);
        }
        return boundaries;
    }

    private int Previous(int index) => Boundaries(_text).LastOrDefault(boundary => boundary < index);

    private int Next(int index) => index >= _text.Length ? _text.Length : Boundaries(_text).First(boundary => boundary > index);

    private bool IsWordElement(int start) => start < _text.Length && char.IsLetterOrDigit(_text, start);

    /// <summary>The start of the word before the cursor: back over separators, then over word characters.</summary>
    private int WordStart(int index)
    {
        var boundaries = Boundaries(_text);
        int i = boundaries.LastIndexOf(boundaries.LastOrDefault(boundary => boundary <= index));
        while (i > 0 && !IsWordElement(boundaries[i - 1])) i--;
        while (i > 0 && IsWordElement(boundaries[i - 1])) i--;
        return boundaries[i];
    }

    /// <summary>The end of the word after the cursor: over separators, then over word characters.</summary>
    private int WordEnd(int index)
    {
        var boundaries = Boundaries(_text);
        int i = boundaries.IndexOf(boundaries.First(boundary => boundary >= index));
        while (i < boundaries.Count - 1 && !IsWordElement(boundaries[i])) i++;
        while (i < boundaries.Count - 1 && IsWordElement(boundaries[i])) i++;
        return boundaries[i];
    }

    private static string Clip(string text, int limit) =>
        text.Length <= limit ? text : text[..Boundaries(text).Last(boundary => boundary <= limit)];

    /// <summary>
    /// The part of the field shown in <paramref name="width"/> cells: its runs (selected or not) and the cursor's cell.
    /// A longer field scrolls so that the cursor stays visible; ellipses (or ASCII direction markers) mark cut text.
    /// </summary>
    internal (IReadOnlyList<(string Text, bool Selected)> Runs, int CursorCell) Render(int width)
    {
        width = Math.Max(3, width);
        var boundaries = Boundaries(_text);
        var elements = new List<(int Start, int End, string Shown, int Cells, int Column)>();
        int total = 0;
        string Element(int index) => _text[boundaries[index]..boundaries[index + 1]];
        for (int i = 0; i + 1 < boundaries.Count; i++)
        {
            string shown = TerminalText.FieldElementEvidence(Element(i), i > 0 ? Element(i - 1) : null,
                i + 2 < boundaries.Count ? Element(i + 1) : null, LiteralBackslash);
            int cells = TerminalText.Width(shown);
            elements.Add((boundaries[i], boundaries[i + 1], shown, cells, total));
            total += cells;
        }
        int cursorCell = elements.Where(element => element.End <= _cursor).Sum(element => element.Cells);
        // Everything fits with a cell left for the cursor after the text; otherwise scroll only as far as the cursor needs.
        int scroll = total + 1 <= width ? 0 : Math.Max(0, cursorCell - (width - 2));
        int firstColumn = scroll == 0 ? 0 : scroll + 1;
        var selection = Selection;
        var runs = new List<(string Text, bool Selected)>();
        int column = 0, cursorShown = -1;
        // The scroll markers take one cell, as counted here: ASCII where FileCat's glyphs are, '…' drawing wide there (M-66),
        // and on the Linux console, whose '.' for '…' made "…rest" read as the dot file ".rest" (review round 2).
        bool ascii = TerminalText.NarrowGlyphs || TerminalGlyphs.LinuxConsole;
        if (scroll > 0) { runs.Add((ascii ? "<" : "…", false)); column = 1; }
        foreach (var element in elements)
        {
            if (element.Column < firstColumn) continue;
            if (element.Start == _cursor) cursorShown = column;
            if (column + element.Cells > width - 1)
            {
                runs.Add((ascii ? ">" : "…", false));
                break;
            }
            bool selected = selection is { } range && element.Start >= range.Start && element.End <= range.Start + range.Length;
            if (runs.Count > 0 && runs[^1].Selected == selected && !(runs.Count == 1 && scroll > 0))
                runs[^1] = (runs[^1].Text + element.Shown, selected);
            else runs.Add((element.Shown, selected));
            column += element.Cells;
        }
        if (cursorShown < 0) cursorShown = Math.Min(column, width - 1);
        return (runs, cursorShown);
    }
}
