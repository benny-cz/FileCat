using System.Globalization;
using System.Diagnostics;
using System.Text;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>One read-only, byte-addressed screen over a held local file and the shared bounded page cache.</summary>
internal sealed class TerminalContentViewer : IDisposable
{
    private sealed class InlineProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private const int MaxWindow = 64 * 1024;
    private const int MaxTextLine = 4096;
    private readonly byte[] _window = new byte[MaxWindow];
    private readonly IHeldContentSource _source;
    private readonly PagedReader _reader;
    private readonly EncodingGuess _guess;
    private LineIndex? _lines;
    private int _encodingChoice = -1;
    private int _horizontalGraphemes;
    private long? _nextLine;
    // Whether the top screen line continues a line that started above it, and whether the next page's would.
    private bool _topContinues, _nextStartsLine = true;
    private readonly TerminalSyntaxHighlighter.Language? _syntaxLanguage;
    private readonly SortedDictionary<long, TerminalSyntaxHighlighter.State> _syntaxStates = new();
    private ContentRevision? _syntaxRevision;
    private int _syntaxCodePage;
    private int _syntaxGrammarRevision;
    private bool _syntaxEnabled;
    private int _lastSyntaxRecoveryBytes;
    private const int SyntaxRecoveryBytes = 256 * 1024;
    private const int SyntaxRecoveryMilliseconds = 20;
    private const int SyntaxTotalMilliseconds = 30;
    private const int MaximumSyntaxCachedStates = 512;

    internal TerminalContentViewer(IHeldContentSource source, EncodingGuess guess, bool hex)
    {
        _source = source;
        _guess = guess;
        Hex = hex || guess.LooksBinary;
        Offset = StartOffset;
        TopLine = Hex ? null : 1;
        _reader = new PagedReader(source, maxPages: 8);
        _syntaxLanguage = TerminalSyntaxHighlighter.ForPath(source.DisplayName);
    }

    /// <summary>The line number of the first text line on screen when it is known. The text gutter shows line numbers;
    /// while a number is still being counted (after a jump), it shows an ellipsis.</summary>
    internal long? TopLine { get; private set; }

    /// <summary>The bytes a text takes in the viewer's current encoding.</summary>
    internal int EncodedLength(string text) => Encoding.GetByteCount(text);

    /// <summary>A search hit to show in the opposite video.</summary>
    internal (long Offset, int Length)? Highlight { get; set; }

    internal event Action? PageLoaded
    {
        add => _reader.PageLoaded += value;
        remove => _reader.PageLoaded -= value;
    }

    internal bool Hex { get; private set; }
    internal long Offset { get; private set; }
    internal long Length => _reader.Length;
    internal string Path => _source.DisplayName;
    internal string EncodingName => Encoding.WebName;
    internal int HorizontalGraphemes => _horizontalGraphemes;
    internal string Evidence => _guess.Evidence;
    internal bool SyntaxAvailable => _syntaxLanguage is not null && _source.CanSeek && _reader.Revision is not null;
    internal bool SyntaxEnabled
    {
        get => _syntaxEnabled;
        set
        {
            if (_syntaxEnabled == value) return;
            _syntaxEnabled = value;
            ResetSyntax();
        }
    }
    internal int LastSyntaxRecoveryBytes => _lastSyntaxRecoveryBytes;
    internal int SyntaxCachedStates => _syntaxStates.Count;
    /// <summary>The person chose the encoding with F8 instead of the detected one.</summary>
    internal bool EncodingChosen => _encodingChoice >= 0;

    /// <summary>
    /// The encoding as the header names it (L-33): "UTF-8", "UTF-16 LE BOM", "ASCII", not the detection's evidence ("valid
    /// UTF-8 sequences"), which I's facts keep; a chosen one with how it was chosen.
    /// </summary>
    internal string EncodingLabel
    {
        get
        {
            if (EncodingChosen) return TextDecoding.Choices[_encodingChoice].Name + " (F8)";
            bool bom = _guess.PreambleLength > 0;
            return _guess.Encoding.CodePage switch
            {
                65001 => _guess.Evidence == "plain ASCII" ? "ASCII" : bom ? "UTF-8 BOM" : "UTF-8",
                1200 => bom ? "UTF-16 LE BOM" : "UTF-16 LE (guessed)",
                1201 => bom ? "UTF-16 BE BOM" : "UTF-16 BE (guessed)",
                _ when _guess.LooksBinary => "binary",
                _ => _guess.Encoding.WebName + " (not UTF-8)",
            };
        }
    }
    internal string? ReadError => _reader.ReadError;
    internal bool IsStillNamed() => _source.IsStillNamed();
    internal InspectionReport? Inspect(CancellationToken cancellation) => Inspectors.Inspect(_source, cancellation);
    private Encoding Encoding => _encodingChoice < 0 ? _guess.Encoding : TextDecoding.Choices[_encodingChoice].Get();
    private long StartOffset => Hex || _encodingChoice >= 0 && Encoding.CodePage != _guess.Encoding.CodePage
        ? 0 : _guess.PreambleLength;

    /// <summary>One screen line: its text and tone, and the cells of a search hit on it.</summary>
    internal readonly record struct ScreenLine(string Text, FrameTone Tone, (int Column, int Cells)? Mark = null,
        IReadOnlyList<(int Column, int Cells)>? Escapes = null,
        IReadOnlyList<(int Column, int Cells, TerminalRole Role)>? Syntax = null);

    private void ResetSyntax()
    {
        _syntaxStates.Clear();
        _syntaxRevision = _reader.Revision;
        _syntaxCodePage = Encoding.CodePage;
        _syntaxGrammarRevision = TerminalSyntaxHighlighter.GrammarRevision;
        _syntaxStates[StartOffset] = TerminalSyntaxHighlighter.State.Normal;
    }

    private void StoreSyntax(long offset, TerminalSyntaxHighlighter.State state)
    {
        _syntaxStates[offset] = state;
        while (_syntaxStates.Count > MaximumSyntaxCachedStates)
        {
            long first = _syntaxStates.Keys.First(key => key != StartOffset);
            _syntaxStates.Remove(first);
        }
    }

    /// <summary>Recover only from a version-bound checkpoint over already cached, seekable bytes.</summary>
    private TerminalSyntaxHighlighter.State? SyntaxAt(long target, Stopwatch clock)
    {
        _lastSyntaxRecoveryBytes = 0;
        if (!_syntaxEnabled || !SyntaxAvailable || _syntaxLanguage is not { } language) return null;
        if (_syntaxRevision != _reader.Revision || _syntaxCodePage != Encoding.CodePage ||
            _syntaxGrammarRevision != TerminalSyntaxHighlighter.GrammarRevision) ResetSyntax();
        if (_syntaxStates.TryGetValue(target, out var exact)) return exact.Mode == TerminalSyntaxHighlighter.Mode.Disabled ? null : exact;
        var prior = _syntaxStates.Where(pair => pair.Key < target).LastOrDefault();
        if (!_syntaxStates.ContainsKey(prior.Key) || target - prior.Key > SyntaxRecoveryBytes) return null;
        long offset = prior.Key;
        var state = prior.Value;
        int unit = TextDecoding.UnitSize(Encoding);
        var bytes = new byte[8192];
        while (offset < target)
        {
            if (clock.ElapsedMilliseconds >= SyntaxRecoveryMilliseconds) return null;
            int request = (int)Math.Min(bytes.Length, target - offset);
            request -= request % unit;
            if (request <= 0 || !_reader.TryRead(offset, bytes.AsSpan(0, request), out int read) || read != request)
                return null;
            _lastSyntaxRecoveryBytes += read;
            int newline = FindNewline(bytes.AsSpan(0, read), Encoding);
            if (newline < 0) return null;
            string content = Encoding.GetString(bytes.AsSpan(0, newline)).TrimEnd('\r');
            var parsed = TerminalSyntaxHighlighter.Parse(language, content, state);
            if (!parsed.Complete || parsed.Next.Mode == TerminalSyntaxHighlighter.Mode.Disabled) return null;
            offset += newline + unit;
            state = parsed.Next;
            StoreSyntax(offset, state);
        }
        return offset == target ? state : null;
    }

    private IReadOnlyList<(int Start, int End, TerminalRole Role)> SyntaxFor(string content, long nextOffset,
        bool completeLine, int carry, Stopwatch clock, ref TerminalSyntaxHighlighter.State? state)
    {
        if (state is not { } before || _syntaxLanguage is not { } language) return [];
        if (clock.ElapsedMilliseconds >= SyntaxTotalMilliseconds) { state = null; return []; }
        var result = TerminalSyntaxHighlighter.Parse(language, content, before, completeLine);
        if (!result.Complete) { state = null; StoreSyntax(nextOffset, TerminalSyntaxHighlighter.State.Disabled); return []; }
        state = result.Next;
        StoreSyntax(nextOffset, result.Next);
        if (clock.ElapsedMilliseconds >= SyntaxTotalMilliseconds) return [];
        var mapped = new List<(int Start, int End, TerminalRole Role)>(result.Tokens.Count);
        foreach (var token in result.Tokens)
        {
            if (clock.ElapsedMilliseconds >= SyntaxTotalMilliseconds) return [];
            string beforeShown = TerminalText.ContentEvidence(content[..token.Start], null, TabStop, carry, ShowControls);
            string throughShown = TerminalText.ContentEvidence(content[..token.End], null, TabStop, carry, ShowControls);
            var role = token.Kind switch
            {
                TerminalSyntaxHighlighter.Kind.Comment => TerminalRole.SyntaxComment,
                TerminalSyntaxHighlighter.Kind.Keyword => TerminalRole.SyntaxKeyword,
                TerminalSyntaxHighlighter.Kind.String => TerminalRole.SyntaxString,
                TerminalSyntaxHighlighter.Kind.Number => TerminalRole.SyntaxNumber,
                TerminalSyntaxHighlighter.Kind.Type => TerminalRole.SyntaxType,
                TerminalSyntaxHighlighter.Kind.Error => TerminalRole.SyntaxError,
                _ => TerminalRole.SyntaxPunctuation,
            };
            mapped.Add((beforeShown.Length, throughShown.Length, role));
        }
        return mapped;
    }

    /// <summary>Tab stops, in cells from the start of the file's line (H-08).</summary>
    internal int TabStop { get; set; } = 8;

    /// <summary>Whether a tab's start shows its marker (C in the viewer).</summary>
    internal bool ShowControls { get; set; }

    /// <summary>less without -S (M-35): long lines wrap onto further rows instead of panning.</summary>
    internal bool Wrap { get; set; }

    /// <summary>less's -N (M-35): the line-number gutter, shown unless turned off.</summary>
    internal bool ShowLineNumbers { get; set; } = true;

    /// <summary>The cells a wrapped row has beside the line-number gutter.</summary>
    private int WrapRoom(int width) => Math.Max(1, width - (ShowLineNumbers ? 11 : 0));

    /// <summary>The rows shown text takes at <paramref name="room"/> cells: each row's characters, cut between graphemes.</summary>
    private static List<(int From, int To)> WrapRows(string shown, int room)
    {
        var rows = new List<(int From, int To)>();
        int from = 0, at = 0, used = 0;
        foreach (string element in TerminalText.Graphemes(shown))
        {
            int cells = TerminalText.ElementWidth(element);
            if (used > 0 && used + cells > room)
            {
                rows.Add((from, at));
                from = at;
                used = 0;
            }
            used += cells;
            at += element.Length;
        }
        rows.Add((from, at));
        return rows;
    }

    /// <summary>The wrapped rows a line's bytes take, their tab stops counted from <paramref name="carry"/> cells into it.</summary>
    private int WrappedRows(ReadOnlySpan<byte> bytes, int room, int carry) =>
        WrapRows(TerminalText.ContentEvidence(Encoding.GetString(bytes).TrimEnd('\r'), null, TabStop, carry, ShowControls), room).Count;

    /// <summary>How many of a line's bytes fit in <paramref name="rows"/> wrapped rows: at least one character's, so a page moves on.</summary>
    private int FitWrapped(ReadOnlySpan<byte> bytes, int rows, int room, int carry)
    {
        int unit = TextDecoding.UnitSize(Encoding);
        int units = bytes.Length / unit, low = 1, high = units, best = 0;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            int length = WholeCharacters(bytes, middle * unit);
            if (length > 0 && WrappedRows(bytes[..length], room, carry) <= rows) { best = length; low = middle + 1; }
            else high = middle - 1;
        }
        for (int count = 1; best == 0 && count <= units; count++) best = WholeCharacters(bytes, count * unit);
        return best > 0 ? best : bytes.Length;
    }

    /// <summary>The longest start of the first <paramref name="length"/> bytes that ends on a whole UTF-8 character.</summary>
    private int WholeCharacters(ReadOnlySpan<byte> bytes, int length) =>
        Encoding.CodePage == 65001 ? Utf8CompleteEnd(bytes[..length], 0) : length;

    /// <summary>Where a UTF-8 character starts at or after <paramref name="at"/>; other encodings align by their unit.</summary>
    private int CharacterStart(ReadOnlySpan<byte> bytes, int at, int length)
    {
        if (Encoding.CodePage != 65001) return at;
        while (at < length && (bytes[at] & 0xC0) == 0x80) at++;
        return at;
    }

    /// <summary>
    /// The wrapped rows of the bytes from <paramref name="start"/> to <paramref name="end"/>: a line, or the part of one above
    /// a top that continues it.
    /// </summary>
    private int RowsBetween(long start, long end, int room)
    {
        var bytes = new byte[(int)Math.Min(end - start, MaxTextLine)];
        int read = _reader.Read(start, bytes);
        var span = bytes.AsSpan(0, read);
        int newline = FindNewline(span, Encoding);
        return WrappedRows(newline >= 0 ? span[..newline] : span, room, 0);
    }

    /// <summary>
    /// Where the end of the bytes from <paramref name="start"/> to <paramref name="end"/> starts so that it fits in
    /// <paramref name="rows"/> wrapped rows.
    /// </summary>
    private long TailThatFits(long start, long end, int rows, int room)
    {
        int unit = TextDecoding.UnitSize(Encoding);
        var bytes = new byte[(int)Math.Min(end - start, MaxTextLine)];
        if (_reader.Read(start, bytes) != bytes.Length) return start;
        int newline = FindNewline(bytes, Encoding);
        int length = newline >= 0 ? newline : bytes.Length;
        int low = 0, high = length / unit, best = high;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            int from = CharacterStart(bytes, middle * unit, length);
            if (WrappedRows(bytes.AsSpan(from, length - from), room, 0) <= rows) { best = middle; high = middle - 1; }
            else low = middle + 1;
        }
        return start + CharacterStart(bytes, best * unit, length);
    }

    /// <summary>
    /// With wrapping on, up by at most a screen of rows: the lines between the new top and the old show whole, and a line
    /// above them that does not fit whole shows as much of its end as fits.
    /// </summary>
    private void UpByRows(int width, int rows)
    {
        int room = WrapRoom(width);
        int used = 0;
        while (Offset > StartOffset && used < rows)
        {
            long below = Offset;
            bool continues = _topContinues;
            long? number = TopLine;
            LineUp(width);
            if (Offset >= below) break;
            int needed = RowsBetween(Offset, below, room);
            if (used + needed <= rows)
            {
                used += needed;
                continue;
            }
            long tail = TailThatFits(Offset, below, rows - used, room);
            if (tail >= below)
            {
                Offset = below;
                _topContinues = continues;
                TopLine = number;
            }
            else if (tail > Offset)
            {
                Offset = tail;
                _topContinues = true;
                TopLine = null;
            }
            break;
        }
    }

    /// <summary>
    /// A search hit's characters in the shown text of the window's bytes from <paramref name="start"/> to
    /// <paramref name="end"/>, its line's tab stops counted from <paramref name="carry"/>.
    /// </summary>
    private (int Start, int End)? ShownHit(int start, int end, int carry)
    {
        if (Highlight is not { } hit || hit.Offset < Offset + start || hit.Offset >= Offset + end) return null;
        int before = (int)(hit.Offset - Offset - start);
        int length = (int)Math.Min(hit.Length, Offset + end - hit.Offset);
        string head = TerminalText.ContentEvidence(Encoding.GetString(_window.AsSpan(start, before)), null, TabStop, carry, ShowControls);
        string match = TerminalText.ContentEvidence(Encoding.GetString(_window.AsSpan(start + before, length)), null, TabStop,
            carry + TerminalText.Width(head), ShowControls);
        return (head.Length, head.Length + match.Length);
    }

    internal (IReadOnlyList<ScreenLine> Lines, long NextOffset, bool Loading) Screen(int width, int rows)
    {
        if (Offset >= Length) return ([new ScreenLine("End of file", FrameTone.Muted)], Offset, false);
        return Hex ? HexScreen(width, rows) : TextScreen(width, rows);
    }

    /// <summary>The hex digits of this file's offsets (M-52).</summary>
    private int OffsetDigits => TerminalText.HexOffsetDigits(Length);

    /// <summary>Bytes on a hex row: 16 where the offset, their hex and their text fit, else 8.</summary>
    private int HexPerRow(int width) => width >= OffsetDigits + 70 ? 16 : 8;

    private (IReadOnlyList<ScreenLine>, long, bool) HexScreen(int width, int rows)
    {
        int perRow = HexPerRow(width), digits = OffsetDigits;
        int requested = (int)Math.Min(Math.Min((long)rows * perRow, MaxWindow), Length - Offset);
        bool complete = _reader.TryRead(Offset, _window.AsSpan(0, requested), out int read);
        var lines = new List<ScreenLine>(rows);
        for (int i = 0; i < read; i += perRow)
        {
            int n = Math.Min(perRow, read - i);
            var bytes = _window.AsSpan(i, n);
            string hex = Convert.ToHexString(bytes);
            var spaced = new StringBuilder(n * 3);
            for (int b = 0; b < n; b++)
            {
                if (b > 0) spaced.Append(' ');
                spaced.Append(hex.AsSpan(b * 2, 2));
            }
            string ascii = new(bytes.ToArray().Select(value => value is >= 0x20 and <= 0x7e ? (char)value : '.').ToArray());
            (int, int)? mark = null;
            if (Highlight is { } hit && hit.Offset < Offset + i + n && hit.Offset + hit.Length > Offset + i)
            {
                long first = Math.Max(hit.Offset, Offset + i), last = Math.Min(hit.Offset + hit.Length, Offset + i + n);
                mark = (digits + 3 + (int)(first - Offset - i) * 3, (int)(last - first) * 3 - 1);
            }
            string bar = TerminalGlyphs.VerticalLine;
            lines.Add(new($"{(Offset + i).ToString("X" + digits, CultureInfo.InvariantCulture)} {bar} {spaced.ToString().PadRight(perRow * 3 - 1)} {bar} {ascii}",
                (i / perRow) % 2 == 0 ? FrameTone.Default : FrameTone.Muted, mark));
        }
        if (read == 0 && !complete) lines.Add(new("Loading bytes…", FrameTone.Muted));
        else if (complete && Offset + read >= Length && lines.Count < rows) lines.Add(EndMarker);
        return (lines, Offset + read, !complete);
    }

    private (IReadOnlyList<ScreenLine>, long, bool) TextScreen(int width, int rows)
    {
        int requested = (int)Math.Min(Math.Min(Math.Max(4096, rows * 1024), MaxWindow), Length - Offset);
        bool complete = _reader.TryRead(Offset, _window.AsSpan(0, requested), out int read);
        var lines = new List<ScreenLine>(rows);
        int unit = TextDecoding.UnitSize(Encoding);
        int cursor = 0;
        var syntaxClock = Stopwatch.StartNew();
        TerminalSyntaxHighlighter.State? syntaxState = Hex ? null : SyntaxAt(Offset, syntaxClock);
        long? lineNumber = TopLine;
        bool lineStart = !_topContinues;
        // Tab stops count from the start of the file's line: a continuation row goes on from the row above it, or, when
        // the viewer has not read its line's start (after a jump), from the row's own start.
        int carry = 0;
        // Wrapped rows do not pan, so their widths say nothing: a pan right after -S is not held back.
        _widestShown = Wrap ? int.MaxValue : 0;
        while (lines.Count < rows && cursor < read)
        {
            int start = cursor;
            int limit = Math.Min(read, cursor + MaxTextLine);
            limit -= (limit - start) % unit;
            if (limit == start) break;
            int newline = FindNewline(_window.AsSpan(start, limit - start), Encoding);
            int end = newline < 0 ? limit : start + newline;
            if (newline < 0 && Encoding.CodePage == 65001 && end < Length - Offset)
                end = Utf8CompleteEnd(_window.AsSpan(start, end - start), start);
            if (end == start && newline < 0) break;
            string content = Encoding.GetString(_window.AsSpan(start, end - start)).TrimEnd('\r');
            // Line numbers in one gutter, unless -N hides it: a line that continues one above it is marked +, and a number
            // still being counted after a jump shows as an ellipsis (the status row has the byte offset).
            string gutterLine = TerminalGlyphs.VerticalLine;
            string prefix = !ShowLineNumbers ? "" : !lineStart ? "       + " + gutterLine + " " : lineNumber is { } number ? $"{number,8} {gutterLine} "
                : "       " + TerminalGlyphs.Ellipsis + " " + gutterLine + " ";
            if (lineStart) carry = 0;
            // File content as itself (H-08): tabs expanded, '\' once, FileCat's own escapes marked for underlining.
            var spans = new List<(int Start, int Length)>();
            string shown = TerminalText.ContentEvidence(content, spans, TabStop, carry, ShowControls);
            if (Wrap)
            {
                // less without -S (M-35): a line takes the rows it needs and nothing pans. A line that does not fit in the
                // rows left shows as much as fits, and the next page goes on from there.
                // The row's last cell stays free where wide ambiguous characters need it (M-66), so wrapping loses nothing.
                int room = Math.Max(1, TerminalText.RowRoom(width) - TerminalText.Width(prefix));
                var wrapped = WrapRows(shown, room);
                if (wrapped.Count > rows - lines.Count)
                {
                    int take = FitWrapped(_window.AsSpan(start, end - start), rows - lines.Count, room, carry);
                    if (take < end - start)
                    {
                        end = start + take;
                        newline = -1;
                        content = Encoding.GetString(_window.AsSpan(start, take)).TrimEnd('\r');
                        spans.Clear();
                        shown = TerminalText.ContentEvidence(content, spans, TabStop, carry, ShowControls);
                        wrapped = WrapRows(shown, room);
                    }
                }
                var syntax = SyntaxFor(content, Offset + (newline < 0 ? end : end + unit),
                    newline >= 0 || Offset + end >= Length, carry, syntaxClock, ref syntaxState);
                var hit = ShownHit(start, end, carry);
                // Rows after a line's first leave the gutter blank, as less -N does.
                string gutter = prefix.Length == 0 ? "" : "         " + TerminalGlyphs.VerticalLine + " ";
                for (int row = 0; row < wrapped.Count && lines.Count < rows; row++)
                {
                    var (from, to) = wrapped[row];
                    string rowPrefix = row == 0 ? prefix : gutter;
                    int origin = TerminalText.Width(rowPrefix);
                    var rowEscapes = new List<(int Column, int Cells)>();
                    foreach (var (spanStart, spanLength) in spans)
                    {
                        int first = Math.Max(spanStart, from), last = Math.Min(spanStart + spanLength, to);
                        if (first < last) rowEscapes.Add((origin + TerminalText.Width(shown[from..first]), last - first));
                    }
                    var rowSyntax = new List<(int Column, int Cells, TerminalRole Role)>();
                    foreach (var token in syntax)
                    {
                        int first = Math.Max(token.Start, from), last = Math.Min(token.End, to);
                        if (first < last) rowSyntax.Add((origin + TerminalText.Width(shown[from..first]),
                            Math.Max(1, TerminalText.Width(shown[first..last])), token.Role));
                    }
                    (int, int)? rowMark = null;
                    if (hit is { } range && Math.Max(range.Start, from) < Math.Min(range.End, to))
                    {
                        int first = Math.Max(range.Start, from), last = Math.Min(range.End, to);
                        rowMark = (origin + TerminalText.Width(shown[from..first]), Math.Max(1, TerminalText.Width(shown[first..last])));
                    }
                    lines.Add(new(TerminalText.Cell(rowPrefix + shown[from..to], width), FrameTone.Default, rowMark, rowEscapes, rowSyntax));
                }
            }
            else
            {
                string lead = _horizontalGraphemes > 0 ? "‹" : "";
                string[] elements = TerminalText.Graphemes(shown).ToArray();
                _widestShown = Math.Max(_widestShown, elements.Length);
                string visible = string.Concat(elements.Skip(_horizontalGraphemes));
                string text = TerminalText.Cell(prefix + lead + visible, TerminalText.RowRoom(width));
                int panned = elements.Take(_horizontalGraphemes).Sum(TerminalText.ElementWidth);
                int origin = TerminalText.Width(prefix + lead);
                var syntax = SyntaxFor(content, Offset + (newline < 0 ? end : end + unit),
                    newline >= 0 || Offset + end >= Length, carry, syntaxClock, ref syntaxState);
                var visibleSyntax = new List<(int Column, int Cells, TerminalRole Role)>();
                foreach (var token in syntax)
                {
                    int column = origin + TerminalText.Width(shown[..token.Start]) - panned;
                    int cells = TerminalText.Width(shown[token.Start..token.End]);
                    if (column < origin) { cells -= origin - column; column = origin; }
                    if (cells > 0 && column < width)
                        visibleSyntax.Add((column, Math.Min(cells, width - column), token.Role));
                }
                var escapes = new List<(int Column, int Cells)>();
                foreach (var (spanStart, spanLength) in spans)
                {
                    int cell = TerminalText.Width(shown[..spanStart]) - panned;
                    int cells = spanLength;
                    if (cell < 0) { cells += cell; cell = 0; }
                    if (cells > 0 && origin + cell < width) escapes.Add((origin + cell, Math.Min(cells, width - origin - cell)));
                }
                bool continued = newline < 0 && end < read;
                (int, int)? mark = null;
                if (Highlight is { } hit && hit.Offset >= Offset + start && hit.Offset < Offset + end)
                {
                    int before = (int)(hit.Offset - Offset - start);
                    int length = (int)Math.Min(hit.Length, Offset + end - hit.Offset);
                    int skip = _horizontalGraphemes;
                    // The hit covers the cells its characters expand to, at the stops of the line around it.
                    string fullHead = TerminalText.ContentEvidence(Encoding.GetString(_window.AsSpan(start, before)), null, TabStop, carry,
                        ShowControls);
                    string head = string.Concat(TerminalText.Graphemes(fullHead).Skip(skip));
                    int headGraphemes = TerminalText.Graphemes(fullHead).Count();
                    string match = TerminalText.ContentEvidence(Encoding.GetString(_window.AsSpan(start + before, length)), null, TabStop,
                        carry + TerminalText.Width(fullHead), ShowControls);
                    if (headGraphemes >= skip)
                        mark = (TerminalText.Width(prefix + lead + head), Math.Max(1, TerminalText.Width(match)));
                }
                lines.Add(new(text + (continued && TerminalText.Width(text) < width ? " " + TerminalGlyphs.Continued : ""),
                    continued ? FrameTone.Warning : FrameTone.Default, mark, escapes, visibleSyntax));
            }
            carry += TerminalText.Width(shown);
            if (newline >= 0 && lineNumber is not null) lineNumber++;
            lineStart = newline >= 0;
            cursor = newline < 0 ? end : end + unit;
            if (cursor <= start) break;
        }
        if (lines.Count == 0 && !complete) lines.Add(new("Loading text…", FrameTone.Muted));
        else if (complete && Offset + cursor >= Length && lines.Count < rows) lines.Add(EndMarker);
        _nextLine = lineNumber;
        _nextStartsLine = lineStart;
        return (lines, Offset + cursor, !complete);
    }

    private static int Utf8CompleteEnd(ReadOnlySpan<byte> bytes, int start)
    {
        int i = bytes.Length - 1;
        while (i >= 0 && (bytes[i] & 0xC0) == 0x80) i--;
        if (i < 0) return start + bytes.Length;
        byte lead = bytes[i];
        int width = lead < 0x80 ? 1 : (lead & 0xE0) == 0xC0 ? 2 :
            (lead & 0xF0) == 0xE0 ? 3 : (lead & 0xF8) == 0xF0 ? 4 : 1;
        return start + (i + width > bytes.Length ? i : bytes.Length);
    }

    private static int FindNewline(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        int unit = TextDecoding.UnitSize(encoding);
        if (unit == 1) return bytes.IndexOf((byte)'\n');
        bool big = encoding.CodePage is 1201 or 12001;
        for (int i = 0; i + unit <= bytes.Length; i += unit)
        {
            int low = big ? i + unit - 1 : i;
            if (bytes[low] != (byte)'\n') continue;
            bool allZero = true;
            for (int b = 0; b < unit; b++) if (i + b != low && bytes[i + b] != 0) allZero = false;
            if (allZero) return i;
        }
        return -1;
    }

    private static ScreenLine EndMarker =>
        new(TerminalText.NarrowGlyphs ? "-- end of file --" : "── end of file ──", FrameTone.Muted);

    /// <summary>The next page, unless the screen already shows the end (an empty page after it says nothing).</summary>
    internal void Forward(long next)
    {
        if (next <= Offset || next >= Length) return;
        Offset = next;
        TopLine = Hex ? null : _nextLine;
        _topContinues = !Hex && !_nextStartsLine;
    }

    /// <summary>Show this byte offset at the top, with its line number when the caller knows it (G line).</summary>
    internal void Jump(long offset, long? line = null)
    {
        if (offset < 0 || offset > Length) return;
        Offset = offset;
        TopLine = Hex ? null : line;
        _topContinues = false;
        _horizontalGraphemes = 0;
    }

    /// <summary>A line number counted for <paramref name="offset"/> applies while that is still the top of the screen.</summary>
    internal void SetTopLine(long offset, long line)
    {
        if (!Hex && Offset == offset && !_topContinues) TopLine = line;
    }

    /// <summary>One line down: the next line in text (a part of a very long line), the next row in hex.</summary>
    internal void LineDown(int width)
    {
        if (Hex)
        {
            int perRow = HexPerRow(width);
            if (Offset + perRow < Length) Offset += perRow;
            return;
        }
        var (next, exact) = NextLineStart(Offset);
        if (next >= Length || next <= Offset) return;
        // A known number counts on from a line start; within a very long line the top continues it, unnumbered.
        TopLine = exact && !_topContinues && TopLine is { } line ? line + 1 : null;
        Offset = next;
        _topContinues = !exact;
    }

    /// <summary>One line up: the line before in text, the row before in hex.</summary>
    internal void LineUp(int width)
    {
        if (Hex)
        {
            int perRow = HexPerRow(width);
            Offset = Math.Max(0, Offset - perRow);
            return;
        }
        if (Offset <= StartOffset) return;
        int unit = TextDecoding.UnitSize(Encoding);
        // The line that ends just before the top: its start is after the last line feed before that.
        var (start, exact) = LineStartAt(_topContinues ? Offset : Offset - unit);
        if (start >= Offset) return;
        bool wasLineStart = !_topContinues;
        Offset = start;
        TopLine = !exact ? null : start == StartOffset ? 1 : wasLineStart && TopLine is { } line && line > 1 ? line - 1 : null;
        _topContinues = !exact;
    }

    /// <summary>A page up: as many lines as a screen shows, the mirror of a page down.</summary>
    internal void PageUp(int width, int rows)
    {
        // Wrapped lines take several rows each: a page up is a screen of rows, not of lines (M-35).
        if (Wrap && !Hex) { UpByRows(width, Math.Max(1, rows)); return; }
        for (int i = 0; i < Math.Max(1, rows) && Offset > (Hex ? 0 : StartOffset); i++) LineUp(width);
    }

    /// <summary>
    /// Where the line that holds <paramref name="position"/> starts: after the last line feed before it. A line longer than
    /// the window starts the window instead (not exact).
    /// </summary>
    private (long Start, bool Exact) LineStartAt(long position)
    {
        if (position <= StartOffset) return (StartOffset, true);
        int unit = TextDecoding.UnitSize(Encoding);
        position = Math.Max(StartOffset, position - (position - StartOffset) % unit);
        int back = (int)Math.Min(MaxTextLine, position - StartOffset);
        back -= back % unit;
        if (back == 0) return (position, position == StartOffset);
        var before = new byte[back];
        int read = _reader.Read(position - back, before);
        if (read != back) return (position, false);
        int newline = LastNewline(before, Encoding);
        if (newline >= 0) return (position - back + newline + unit, true);
        return position - back == StartOffset ? (StartOffset, true) : (position - back, false);
    }

    /// <summary>Where the line after the one at <paramref name="position"/> starts, or the next window of a very long line.</summary>
    private (long Start, bool Exact) NextLineStart(long position)
    {
        int unit = TextDecoding.UnitSize(Encoding);
        int ahead = (int)Math.Min(MaxTextLine, Length - position);
        ahead -= ahead % unit;
        if (ahead <= 0) return (Length, true);
        var bytes = new byte[ahead];
        int read = _reader.Read(position, bytes);
        read -= read % unit;
        int newline = FindNewline(bytes.AsSpan(0, read), Encoding);
        if (newline >= 0) return (position + newline + unit, true);
        return (position + read, position + read >= Length);
    }

    /// <summary>Counts the line number of <paramref name="offset"/> (bounded, cancellable; the caller runs it off the loop).</summary>
    internal long? ComputeLine(long offset, CancellationToken ct)
    {
        if (Hex) return null;
        var index = _lines ??= new LineIndex(_source, Encoding, StartOffset);
        ContentRevision? revision = _reader.Revision;
        long? result = null;
        _reader.WithSource(source =>
        {
            result = index.LineAt(offset, null, ct);
            if (source.GetRevision() != revision)
            {
                _lines = null;
                result = null;
            }
        });
        return result;
    }

    /// <summary>
    /// Show a search hit: in text, from the start of its line (looked for in the bytes held before it; the hit itself if
    /// those are not loaded or the line is longer than a screen line); in hex, from its row.
    /// </summary>
    internal void JumpToHit(long offset, int length, int width)
    {
        Highlight = (offset, Math.Max(1, length));
        long top = offset;
        if (Hex)
        {
            int perRow = HexPerRow(width);
            top = offset - offset % perRow;
        }
        else
        {
            int back = (int)Math.Min(MaxTextLine, offset - StartOffset);
            var before = _window.AsSpan(0, back);
            if (back > 0 && _reader.TryRead(offset - back, before, out int read) && read == back)
            {
                int unit = TextDecoding.UnitSize(Encoding);
                int newline = LastNewline(before, Encoding);
                if (newline >= 0) top = offset - back + newline + unit;
                else if (offset - back == StartOffset) top = StartOffset;
            }
        }
        Jump(top);
        _topContinues = !Hex && top == offset && !IsLineStart(top);
    }

    private bool IsLineStart(long offset) => offset <= StartOffset || LineStartAt(offset).Start == offset;

    private static int LastNewline(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        int unit = TextDecoding.UnitSize(encoding);
        int last = -1;
        for (int start = 0; ;)
        {
            int found = FindNewline(bytes[start..], encoding);
            if (found < 0) return last;
            last = start + found;
            start = last + unit;
            if (start >= bytes.Length) return last;
        }
    }

    /// <summary>
    /// Pans lines by <paramref name="graphemes"/>: never left of their start, and to the right no further than the widest
    /// line the last frame drew, whose last character stays in view (L-48), so no Right needs a Left to come back.
    /// </summary>
    internal void Pan(int graphemes)
    {
        int limit = Math.Max(0, _widestShown - 1);
        _horizontalGraphemes = graphemes < 0 ? Math.Max(0, _horizontalGraphemes + graphemes)
            : Math.Min(_horizontalGraphemes + graphemes, Math.Max(_horizontalGraphemes, limit));
    }

    /// <summary>
    /// The most graphemes a line of the last text frame had (int.MaxValue when its lines wrapped, as nothing then says how
    /// wide they are), for the pan's limit (L-48).
    /// </summary>
    private int _widestShown = int.MaxValue;
    internal void Home()
    {
        Offset = Hex ? 0 : StartOffset;
        TopLine = Hex ? null : 1;
        _topContinues = false;
    }

    /// <summary>The last screen: the last rows in hex, the last lines in text (their numbers are counted after).</summary>
    internal void End(int width, int rows)
    {
        if (Length == 0) { Home(); return; }
        if (Hex)
        {
            int perRow = HexPerRow(width);
            long lastRow = (Length - 1) / perRow * perRow;
            Offset = Math.Max(0, lastRow - (long)(Math.Max(1, rows) - 1) * perRow);
            return;
        }
        Offset = Length;
        TopLine = null;
        _topContinues = false;
        // Wrapped, the end is the last screen of rows, so the last line shows even when it is long (M-35).
        if (Wrap) { UpByRows(width, Math.Max(1, rows)); return; }
        for (int i = 0; i < Math.Max(1, rows) && Offset > StartOffset; i++) LineUp(width);
    }

    /// <summary>Switch text and hex at the same place: hex starts at the row holding the offset.</summary>
    internal void ToggleHex(int width)
    {
        Hex = !Hex;
        _horizontalGraphemes = 0;
        if (Hex)
        {
            int perRow = HexPerRow(width);
            // The text place is remembered: hex starts at the row holding it, and text comes back to it unless hex moved.
            _textPlace = (Offset, TopLine, _topContinues, Offset - Offset % perRow);
            Offset -= Offset % perRow;
            TopLine = null;
        }
        else if (_textPlace is { } place && place.HexRow == Offset)
        {
            (Offset, TopLine, _topContinues) = (place.Offset, place.Line, place.Continues);
            _textPlace = null;
        }
        else
        {
            // Text resumes at the start of the line that holds the place, never in the middle of one.
            var (start, exact) = LineStartAt(Math.Max(StartOffset, Offset));
            Offset = start;
            TopLine = start == StartOffset ? 1 : null;
            _topContinues = !exact;
            _textPlace = null;
        }
    }

    private (long Offset, long? Line, bool Continues, long HexRow)? _textPlace;

    /// <summary>The next encoding, at the same place: the start of the line that holds it in the new encoding.</summary>
    internal void CycleEncoding()
    {
        long place = Offset;
        long? line = TopLine;
        bool hex = Hex;
        int oldUnit = TextDecoding.UnitSize(Encoding);
        _encodingChoice = (_encodingChoice + 1) % TextDecoding.Choices.Count;
        _lines = null;
        Hex = false;
        ResetSyntax();
        _textPlace = null;
        _horizontalGraphemes = 0;
        var (start, exact) = LineStartAt(Math.Max(StartOffset, place));
        Offset = start;
        // Line feeds are found the same way in encodings of one unit size; others count the number again.
        TopLine = start == StartOffset ? 1 : !hex && exact && start == place && TextDecoding.UnitSize(Encoding) == oldUnit ? line : null;
        _topContinues = !exact;
    }

    internal bool Refresh()
    {
        bool changed = _reader.Refresh();
        if (changed) { _lines = null; ResetSyntax(); }
        return changed;
    }
    internal long? FindLine(long line, CancellationToken ct, Action<long>? progress = null)
    {
        if (line < 1) throw new ArgumentOutOfRangeException(nameof(line));
        var index = _lines ??= new LineIndex(_source, Encoding, StartOffset);
        ContentRevision? revision = _reader.Revision;
        long? result = null;
        _reader.WithSource(source =>
        {
            result = index.FindLineStart(line, progress is null ? null : new InlineProgress(progress), ct);
            if (source.GetRevision() != revision)
            {
                _lines = null;
                throw new IOException("The held file changed during line lookup. Refresh and try again.");
            }
        });
        return result;
    }
    internal long Find(string pattern, long from, bool backward, CancellationToken ct)
    {
        ContentRevision? revision = _reader.Revision;
        long found;
        if (Hex)
        {
            byte[] needle = ContentSearch.ParseHex(pattern) ?? throw new ArgumentException(
                "Enter hex bytes such as 4D 5A or 0x4D,0x5A.", nameof(pattern));
            found = backward ? ContentSearch.FindBytesBackward(_reader, from, needle, ct) :
                ContentSearch.FindBytes(_reader, from, needle, ct);
        }
        else found = backward ? ContentSearch.FindTextBackward(_reader, Encoding, from, pattern,
            matchCase: false, ct) : ContentSearch.FindText(_reader, Encoding, from, pattern,
            matchCase: false, ct);
        _reader.WithSource(source =>
        {
            if (source.GetRevision() != revision)
                throw new IOException("The held file changed during search. Refresh and try again.");
        });
        return found;
    }
    public void Dispose()
    {
        _syntaxStates.Clear();
        _reader.Dispose();
    }
}
