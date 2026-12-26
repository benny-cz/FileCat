using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>Whether a row shows all of its text.</summary>
internal enum TextCut
{
    None,

    /// <summary>A part is left out, and a mark says so.</summary>
    Marked,

    /// <summary>A part is left out, and there was no room for a mark.</summary>
    Unmarked,
}

/// <summary>One text or one datum in a row of a session whose language is written from right to left.</summary>
/// <param name="Parts">The text in the order in which it is read; null for data, whose cells have their order already.</param>
internal readonly record struct TerminalPiece(string Text, TextSegments? Parts);

/// <summary>A row that is cut at its end, whole.</summary>
/// <param name="Column">Where the cell that is cut begins among the characters of the row; 0 for a row without cells.</param>
internal sealed record TerminalLineEnd(TerminalLine Row, int Column);

/// <summary>
/// A row that is laid out already: one of FileCat's texts, a line of one that was wrapped, data, or several of them side by side.
/// Their places are the same in every language, for the terminal is never mirrored
/// (<c>docs/design/localization/RIGHT_TO_LEFT.md</c> §7). In a right-to-left language each text keeps its parts, so that a cut
/// falls where the text ends for its reader and the frame can put its cells into order.
/// </summary>
internal readonly struct TerminalLine
{
    private readonly TerminalPiece[]? _pieces;

    /// <summary>Data: a name, a path, a number, a sign.</summary>
    internal TerminalLine(string? data) => Text = data!;

    private TerminalLine(string text, TerminalPiece[]? pieces, IReadOnlyList<LocalizedText> sources) => (Text, _pieces, Sources) = (text, pieces, sources);

    /// <summary>What the row holds, each text in the order in which it is read. Null for a row that is not there.</summary>
    internal string Text { get; }

    /// <summary>The texts of FileCat's that are in it.</summary>
    internal IReadOnlyList<LocalizedText> Sources { get => field ?? []; }

    /// <summary>Whether FileCat's own words are in it.</summary>
    internal bool IsLocalizedText => Sources.Count > 0;

    internal TextCut IsCut { get; private init; }

    /// <summary>What was cut at the row's end, for a frame that has more rows for it (<see cref="TerminalFrame.MakeRoom"/>).</summary>
    internal TerminalLineEnd? End { get; private init; }

    /// <summary>A row of a list (<see cref="InList"/>).</summary>
    internal bool IsListRow { get; private init; }

    /// <summary>Which line of a wrapped text this is, and how many that text has; no lines for a text that was not wrapped.</summary>
    internal (int Index, int Count) Wrapped { get; private init; }

    internal int Width => TerminalText.Width(Text ?? "");

    /// <summary>Its texts and data from the left.</summary>
    internal IReadOnlyList<TerminalPiece> Pieces => _pieces ?? (string.IsNullOrEmpty(Text) ? [] : [new TerminalPiece(Text, null)]);

    public static implicit operator TerminalLine(string? data) => new(data);

    /// <summary>One of FileCat's texts as the screen takes it; no line where there is no text.</summary>
    public static implicit operator TerminalLine(LocalizedText? text) => text is null ? default
        : Loc.Language.IsRightToLeft ? text.ToSegments() : new TerminalLine(TerminalText.Shown(text), null, [text]);

    public static implicit operator TerminalLine(TextSegments text)
    {
        if (!Loc.Language.IsRightToLeft) return new TerminalLine(TerminalText.Shown(text), null, text.Sources);
        var shown = TerminalText.ShownParts(text);
        string words = shown.ToString();
        return new TerminalLine(words, [new TerminalPiece(words, shown)], text.Sources);
    }

    /// <summary>
    /// A row of a report that reached filecat-tui as one string, with its columns already in place. Each of them, between two or more
    /// spaces, has the direction of its first letter.
    /// </summary>
    internal static TerminalLine OfReport([DisplayText] string row) =>
        new(row, Loc.Language.IsRightToLeft ? RightToLeftRow.Columns(row) : null, [LocalizedText.Rendered(row)]);

    /// <summary>Two rows side by side. Each keeps its own direction.</summary>
    public static TerminalLine operator +(TerminalLine left, TerminalLine right)
    {
        if (string.IsNullOrEmpty(right.Text)) return left;
        if (string.IsNullOrEmpty(left.Text)) return right;
        return new TerminalLine(left.Text + right.Text, left._pieces is null && right._pieces is null ? null : [.. left.Pieces, .. right.Pieces],
            left.Sources.Count == 0 ? right.Sources : right.Sources.Count == 0 ? left.Sources : [.. left.Sources, .. right.Sources])
        {
            IsCut = (TextCut)Math.Max((int)left.IsCut, (int)right.IsCut), Wrapped = right.Wrapped.Count > 0 ? right.Wrapped : left.Wrapped,
            End = right.End is { } end ? new TerminalLineEnd(left + end.Row, left.Text.Length + end.Column) : string.IsNullOrWhiteSpace(right.Text) ? left.End : null,
        };
    }

    /// <summary>One line of the text after it was wrapped, which begins at <paramref name="start"/> in it.</summary>
    internal TerminalLine Line(string text, int start, int index, int count) => new(text, _pieces is null ? null : RightToLeftRow.Slice(_pieces, start, text.Length), Sources)
    {
        IsCut = IsCut, Wrapped = (index, count),
    };

    /// <summary>The last line that a page has a row for, with the mark of a cut: the text goes on behind it.</summary>
    internal TerminalLine LastLine(int start, int index, int count, int cells) => From(start).Cut(cells) with { Wrapped = (index, count) };

    /// <summary>The same row, <paramref name="cells"/> cells further to the right.</summary>
    internal TerminalLine Indent(int cells) => new TerminalLine(new string(' ', cells)) + this;

    /// <summary>The beginning that fits the cells, with the mark of a cut where not all of it does.</summary>
    internal TerminalLine Cut(int cells)
    {
        var cut = Changed(TerminalText.Cell(Text ?? "", cells), "...", cells, pieces => RightToLeftRow.Cut(pieces, cells));
        // A column that has no cells is not there, so nothing of it is missing.
        return cells <= 0 || cut.Text == Text ? cut : cut with { End = End ?? new TerminalLineEnd(this, 0) };
    }

    /// <summary>
    /// The row as one of a list in which a cursor moves. It is cut at its end and never gets a second row: what the focused row
    /// says stands whole elsewhere on the page, or on the page that Enter or a key named there opens.
    /// </summary>
    internal TerminalLine InList() => this with { IsListRow = true };

    /// <summary>The end that fits the cells, behind the mark of a cut: for a path, whose last names say the most.</summary>
    internal TerminalLine Tail(int cells) => Changed(TerminalText.TailCell(Text ?? "", cells), "...", cells, pieces => RightToLeftRow.Tail(pieces, cells, "..."));

    /// <summary>The same with the mark that reviews use.</summary>
    internal TerminalLine ReviewTail(int cells) =>
        Changed(TerminalText.ReviewCell(Text ?? "", cells), TerminalText.CutMark, cells, pieces => RightToLeftRow.Tail(pieces, cells, TerminalText.CutMark));

    /// <summary>The beginning and the end that fit the cells, for a name; one of FileCat's texts is cut at its end.</summary>
    internal TerminalLine NameCut(int cells) =>
        Changed(TerminalText.NameCell(Text ?? "", cells), TerminalText.CutMark, cells, pieces => RightToLeftRow.Cut(pieces, cells));

    /// <summary>A wide row's cells from <paramref name="column"/> on, with a sign at each end that hides more.</summary>
    internal TerminalLine Panned(int column, int cells) => new(TerminalText.PanCells(Cells, column, cells), null, Sources);

    /// <summary>What is left behind the first <paramref name="start"/> characters: a row that is read by moving it sideways.</summary>
    internal TerminalLine From(int start) => Part(start, Text.Length - start, IsCut);

    /// <summary>The first <paramref name="length"/> characters, for a page that marks the cut itself.</summary>
    internal TerminalLine Until(int length) => Part(0, length, TextCut.Marked);

    private TerminalLine Part(int start, int length, TextCut cut) =>
        new(Text.Substring(start, length), _pieces is null ? null : RightToLeftRow.Slice(_pieces, start, length), Sources) { IsCut = cut, Wrapped = Wrapped };

    /// <summary>The row with spaces up to the end of its cells.</summary>
    internal TerminalLine Pad(int cells) => Width is var width && width >= cells ? this : (Text is null ? "" : this) + new string(' ', cells - width);

    /// <summary>The row at the end of its cells: a number in its column.</summary>
    internal TerminalLine PadStart(int cells) => Width is var width && width >= cells ? this : new TerminalLine(new string(' ', cells - width)) + this;

    /// <summary>The row as the terminal can draw it. <paramref name="drawable"/> changes characters only that no terminal should get.</summary>
    internal TerminalLine Drawn(Func<string, string> drawable)
    {
        string text = drawable(Text ?? "");
        if (text == Text) return this;
        return new TerminalLine(text, _pieces?.Select(piece => new TerminalPiece(drawable(piece.Text),
            piece.Parts is { } parts ? parts.With([.. parts.Select(part => RightToLeftRow.Changed(part, drawable))]) : null)).ToArray(), Sources) { IsCut = IsCut, End = End, Wrapped = Wrapped };
    }

    /// <summary>What the cells of the row hold, from the left.</summary>
    internal string Cells
    {
        get
        {
            if (_pieces is null) return Text;
            // The space at which a text was wrapped belongs to no line: it would stand before the first word of a reader from the right.
            int words = Wrapped.Count > 0 && Wrapped.Index < Wrapped.Count - 1 ? Text.TrimEnd(' ').Length : Text.Length;
            return words is 0 || words == Text.Length ? RightToLeftRow.Cells(_pieces) : RightToLeftRow.Cells(RightToLeftRow.Slice(_pieces, 0, words)) + Text[words..];
        }
    }

    private TerminalLine Changed(string text, [Technical] string mark, int cells, Func<TerminalPiece[], TerminalPiece[]> change)
    {
        if (text == (Text ?? "")) return this;
        var pieces = _pieces is null ? null : change(_pieces);
        return new TerminalLine(pieces is null ? text : string.Concat(pieces.Select(piece => piece.Text)), pieces, Sources)
        {
            // A column that has no cells is not there, which is no cut.
            IsCut = cells <= 0 ? IsCut : cells > TerminalText.Width(mark) ? IsCut is TextCut.None ? TextCut.Marked : IsCut : TextCut.Unmarked, Wrapped = Wrapped,
        };
    }

    /// <summary>The row in the order in which a reader meets its characters.</summary>
    public override string ToString() => Text ?? "";
}

/// <summary>One cell of <see cref="TerminalText.Row"/>: what it shows, its width, and whether that stands at the cell's end.</summary>
internal readonly record struct TerminalCell(TerminalLine Content, int Width, bool AtEnd = false);
