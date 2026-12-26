using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// More rows for a text that a person has to read before acting (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.10, rule
/// T-L4). A page puts each text into the row where English has it, and a translation can be longer. Such a text goes on in the
/// next row, and what stands between it and the nearest row that the page leaves empty moves by one.
/// </summary>
internal sealed partial class TerminalFrame
{
    /// <summary>A row that is cut although a person has to read what it says before acting.</summary>
    /// <param name="Run">The place of the row among the drawing commands.</param>
    /// <param name="Column">Where the last cell of a row of a table begins among the characters of the row; 0 for a row without cells.</param>
    /// <param name="Parts">The parts of a row that is one text: a number stays with its unit, a key with its label.</param>
    /// <param name="Wrapped">Which line of a text it is that the page has wrapped, and how many that has.</param>
    private sealed record LongRow(int Run, TerminalLine Row, int Column, TextSegments? Parts, int Cells, (int Index, int Count) Wrapped, ObservedPut? Observed)
    {
        /// <summary>The lines of the row, or as many as there are rows for, with the mark of a cut in the last of them.</summary>
        internal TerminalLine[] Lines(int rows)
        {
            var places = Places();
            return [.. places.Take(rows).Select((place, line) => new string(' ', place.Cell) + (line == rows - 1 && places.Count > rows
                ? Row.LastLine(place.Start, line, places.Count, Cells - place.Cell)
                : Row.Line(Row.Text.Substring(place.Start, place.Length), place.Start, line, places.Count)))];
        }

        /// <summary>In which cell each line begins, and which characters of the row it holds.</summary>
        private List<(int Cell, int Start, int Length)> Places()
        {
            var lines = new List<(int, int, int)>();
            string text = Row.Text;
            // What goes on begins under the first word: behind the spaces or the sign of a cursor in front of it.
            int margin = text.StartsWith("> ", StringComparison.Ordinal) ? 2 : text.Length - text.TrimStart(' ').Length;
            if (margin > Cells / 4) margin = 0;
            for (int start = 0, cell = 0; ;)
            {
                string rest = text[start..];
                if (TerminalText.Width(rest) <= Cells - cell)
                {
                    lines.Add((cell, start, rest.Length));
                    return lines;
                }
                int first = start == 0 ? margin : 0, item = LastItem(rest, Cells - cell, Column - start), column = TerminalText.Width(rest[..item]);
                if (item > first && column * 2 > Cells)
                {
                    // A fact that begins in the right half of the row gets a row of its own.
                    lines.Add((cell, start, item));
                    (start, cell) = (start + item, margin);
                    continue;
                }
                // Any other goes on under the place where it begins.
                int from = Math.Max(first, item), indent = cell + TerminalText.Width(rest[..from]), at = start + from;
                foreach (string line in Wrap(at, Cells - indent))
                {
                    lines.Add(at == start + from ? (cell, start, from + line.Length) : (indent, at, line.Length));
                    at += line.Length;
                }
                return lines;
            }
        }

        private IEnumerable<string> Wrap(int start, int cells) => Parts is { } parts
            ? TerminalText.WordWrap(RightToLeftRow.Slice(parts, start, Row.Text.Length - start), cells).Select(line => line.Text)
            : TerminalText.WordWrap(Row.Text[start..], cells);

        /// <summary>
        /// Where the last fact begins that the first <paramref name="cells"/> cells of a row show: behind a gap of two or more
        /// spaces, or in <paramref name="column"/>. 0 for a row of one fact.
        /// </summary>
        private static int LastItem(string row, int cells, int column)
        {
            int item = 0, spaces = 0, at = 0, width = 0;
            foreach (string element in TerminalText.Graphemes(row))
            {
                if (width >= cells) break;
                if (element == " ") spaces++;
                else
                {
                    if (spaces > 1 || at == column) item = at;
                    spaces = 0;
                }
                at += element.Length;
                width += TerminalText.Width(element);
            }
            return item;
        }
    }

    /// <summary>What a test sees of a text once its page is complete: the text, or the lines it has got.</summary>
    private sealed class ObservedPut(int run, TerminalPutRecord record)
    {
        internal int Run => run;
        internal List<TerminalPutRecord> Lines { get; } = [record];
    }

    private List<LongRow>? _longRows;
    private List<ObservedPut>? _observed;
    private int[]? _pageRows;

    /// <summary>The row in which the page has put what stands in a row now, for a click; null when nothing has moved.</summary>
    internal IReadOnlyList<int>? PageRows => _pageRows;

    /// <summary>Notes a text for the observer of a test. It is called before the text's run is added.</summary>
    private ObservedPut? Observe(TerminalPutRecord record)
    {
        if (PutObserver is null) return null;
        var observed = new ObservedPut(_runs.Count, record);
        (_observed ??= []).Add(observed);
        return observed;
    }

    /// <summary>Notes a row that is cut, for <see cref="MakeRoom()"/>. It is called before the row's run is added.</summary>
    private void NoteLongRow(TerminalLine row, int column, TextSegments? parts, int cells, (int Index, int Count) wrapped, ObservedPut? observed)
    {
        if (row.Sources.Any(text => text.IsReadBeforeActing))
            (_longRows ??= []).Add(new LongRow(_runs.Count, row, column, parts, cells, wrapped, observed));
    }

    /// <summary>Completes a page: <see cref="MakeRoom()"/>, and tells the observer of a test what the page shows.</summary>
    internal void Complete()
    {
        MakeRoom();
        var observed = _observed;
        _observed = null;
        foreach (var put in observed ?? [])
            if (!IsCovered(put.Run))
                foreach (var line in put.Lines)
                    PutObserver?.Invoke(line);
    }

    /// <summary>
    /// Gives the texts that a person has to read before acting the rows they need, as far as the page has empty ones. The two
    /// panels keep their rows, whose empty ones belong to the lists.
    /// </summary>
    /// <returns>How many rows are missing.</returns>
    internal int MakeRoom()
    {
        int missing = 0;
        if (_longRows is { } rows && TargetRegion is null)
            foreach (var row in rows)
                if (!IsCovered(row.Run))
                    missing += MakeRoom(row);
        _longRows = null;
        return missing;
    }

    private int MakeRoom(LongRow row)
    {
        int first = _runs[row.Run].Y, last = first, needed = row.Lines(int.MaxValue).Length;
        for (; last - first + 1 < needed; last++)
        {
            int free = EmptyRow(first, last);
            if (free < 0) break;
            if (free > last) Move(last + 1, free - 1, 1);
            else
            {
                Move(free + 1, last, -1);
                first--;
                last--;
            }
            _pageRows![last + 1] = _pageRows[first];
        }
        int missing = needed - (last - first + 1);
        if (first == last) return missing;
        var run = _runs[row.Run];
        var lines = row.Lines(last - first + 1);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            // The row under a cursor covers its cells, and what stands on the last row covers the keys that were there.
            if (run.Emphasis || last == height - 1) line = line.Pad(run.Extent);
            var placed = run with { Y = first + i, Text = line.Cells, Keys = first + i == height - 1 ? [] : null };
            if (i == 0) _runs[row.Run] = placed;
            else _runs.Add(placed);
            if (row.Observed is not { } observed) continue;
            var record = observed.Lines[0] with
            {
                Row = first + i, Shown = line.Text, Cut = line.IsCut,
                Wrapped = row.Wrapped.Count > 0 ? (row.Wrapped.Index + i, row.Wrapped.Count) : (i, needed),
            };
            if (i == 0) observed.Lines[0] = record;
            else observed.Lines.Add(record);
        }
        return missing;
    }

    /// <summary>
    /// The empty row that a text gets: the nearest one that has another empty row behind it, because a single one stands between
    /// two paragraphs; and one below the text before one above it. -1 when the page is full.
    /// </summary>
    private int EmptyRow(int first, int last)
    {
        var taken = new bool[height];
        taken[0] = taken[^1] = true;
        for (int row = first; row <= last; row++) taken[row] = true;
        foreach (var run in _runs)
            if (run.Emphasis || run.Bar is not null || !string.IsNullOrWhiteSpace(run.Text)) taken[run.Y] = true;
        foreach (int row in _promptRows) taken[row] = true;
        if (Cursor is { } cursor) taken[cursor.Y] = true;
        if (Focus is { } focus) taken[focus.Y] = true;
        for (int others = 1; others >= 0; others--)
        {
            for (int row = last + 1; row < height; row++)
                if (!taken[row] && !taken[row + others]) return row;
            for (int row = first - 1; row > 0; row--)
                if (!taken[row] && !taken[row - others]) return row;
        }
        return -1;
    }

    /// <summary>Whether something that was drawn later stands in all the cells of the text.</summary>
    private bool IsCovered(int index)
    {
        var text = _runs[index];
        int end = text.X + TerminalText.Width(text.Text);
        for (int i = index + 1; i < _runs.Count; i++)
            if (_runs[i] is var run && run.Y == text.Y && run.X <= text.X && run.X + Math.Max(run.Bar is null ? 0 : run.Extent, TerminalText.Width(run.Text)) >= end)
                return true;
        return false;
    }

    /// <summary>Moves the rows from <paramref name="from"/> to <paramref name="to"/> by one, with all that points at them.</summary>
    private void Move(int from, int to, int by)
    {
        _pageRows ??= [.. Enumerable.Range(0, height)];
        if (from > to) return;
        Array.Copy(_pageRows, from, _pageRows, from + by, to - from + 1);
        for (int i = 0; i < _runs.Count; i++)
            if (_runs[i].Y >= from && _runs[i].Y <= to) _runs[i] = _runs[i] with { Y = _runs[i].Y + by };
        if (Cursor is { } cursor && cursor.Y >= from && cursor.Y <= to) Cursor = (cursor.X, cursor.Y + by);
        if (Focus is { } focus && focus.Y >= from && focus.Y <= to) Focus = (focus.X, focus.Y + by);
        int[] prompts = [.. _promptRows.Where(row => row >= from && row <= to)];
        _promptRows.ExceptWith(prompts);
        _promptRows.UnionWith(prompts.Select(row => row + by));
        foreach (var put in _observed ?? [])
            for (int i = 0; i < put.Lines.Count; i++)
                if (put.Lines[i].Row >= from && put.Lines[i].Row <= to) put.Lines[i] = put.Lines[i] with { Row = put.Lines[i].Row + by };
    }
}
