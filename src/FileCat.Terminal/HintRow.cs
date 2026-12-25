using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>Which of its two key rows a review shows.</summary>
internal enum ReviewKeys
{
    /// <summary>Before its work starts, Escape cancels it.</summary>
    Review,

    /// <summary>Its complete paths or hidden marks are on screen, and Escape goes back to its list.</summary>
    Details,
}

/// <summary>What stands between two gaps of a key row: keys with their label, keys alone, or words.</summary>
/// <param name="Key">The chord of the first key in it, for the key's chip; null without a key.</param>
internal readonly record struct HintItem(KeyChord? Key, TextSegments Segments);

/// <summary>One key of a row with its label, or words between two of them, and the spaces that stand before it.</summary>
internal readonly record struct HintPair(string Gap, KeyChord? Key, IReadOnlyList<TextSegment> Segments);

/// <summary>
/// The key rows of the pages (spec §3.3), laid out by their keys and gaps and never by their words
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.2).
/// </summary>
internal static class HintRow
{
    private const string Gap = "  ";

    /// <summary>
    /// The name of a key, or what a catalog marks as a key that has no chord ("{key:n}", <c>CATALOG_FORMAT.md</c> §5.3).
    /// </summary>
    internal static bool IsKey(TextSegment segment) => segment.Key is not null || segment.PlaceholderType == "key";

    /// <summary>The items of a row, which two or more spaces in FileCat's own words separate.</summary>
    internal static IReadOnlyList<HintItem> Split(TextSegments row)
    {
        var items = new List<HintItem>();
        var item = new List<TextSegment>();
        foreach (var segment in row)
        {
            if (segment.Kind != SegmentKind.Literal)
            {
                item.Add(segment);
                continue;
            }
            string words = segment.Text;
            int start = 0;
            for (int gap = words.IndexOf(Gap, StringComparison.Ordinal); gap >= 0; gap = words.IndexOf(Gap, start, StringComparison.Ordinal))
            {
                if (gap > start) item.Add(segment with { Text = words[start..gap] });
                End();
                start = gap;
                while (start < words.Length && words[start] == ' ') start++;
            }
            if (start < words.Length) item.Add(segment with { Text = words[start..] });
        }
        End();
        return items;

        void End()
        {
            if (item.Count == 0) return;
            var key = item.Find(segment => segment.Key is not null).Key;
            items.Add(new HintItem(key, new TextSegments([.. item], row.LeftToRightBase)));
            item.Clear();
        }
    }

    /// <summary>The keys of a row, each with its label, where one space alone can stand between two of them (the panels' rows).</summary>
    internal static List<HintPair> Pairs(TextSegments row)
    {
        var pairs = new List<HintPair>();
        var pair = new List<TextSegment>();
        string gap = "";
        for (int i = 0; i < row.Count; i++)
        {
            var segment = row[i];
            if (segment.Kind != SegmentKind.Literal)
            {
                pair.Add(segment);
                continue;
            }
            string words = segment.Text;
            for (int start = 0; start < words.Length;)
            {
                int end = start;
                while (end < words.Length && words[end] != ' ') end++;
                if (end > start) pair.Add(segment with { Text = words[start..end] });
                int next = end;
                while (next < words.Length && words[next] == ' ') next++;
                if (next - end > 1 || next == words.Length && next > end && i + 1 < row.Count && IsKey(row[i + 1])) End(words[end..next]);
                else if (next > end) pair.Add(segment with { Text = " " });
                start = next;
            }
        }
        End("");
        return pairs;

        void End(string spaces)
        {
            if (pair.Count > 0) pairs.Add(new HintPair(gap, pair.Find(segment => segment.Key is not null).Key, [.. pair]));
            pair.Clear();
            gap = spaces;
        }
    }

    /// <summary>The row of these keys, which are some of those in <paramref name="row"/>.</summary>
    internal static TextSegments Row(TextSegments row, IEnumerable<HintPair> pairs)
    {
        var segments = new List<TextSegment>();
        foreach (var pair in pairs)
        {
            if (segments.Count > 0) segments.Add(new TextSegment(pair.Gap, SegmentKind.Literal, null, null));
            segments.AddRange(pair.Segments);
        }
        return row.With(segments);
    }

    /// <summary>Facts and keys side by side on a page's last row, <paramref name="gap"/> spaces apart. One that is missing leaves no gap.</summary>
    internal static TextSegments SideBySide(int gap, IReadOnlyList<LocalizedText?> items)
    {
        var places = new List<TextSegments>();
        foreach (var item in items)
        {
            if (item is null) continue;
            if (places.Count > 0) places.Add(Sign(new string(' ', gap)));
            places.Add(item.ToSegments());
        }
        return InPlaces(places);
    }

    /// <summary>
    /// Texts and signs that have the same places from the left in every language. In one that is written from right to left each is
    /// a part of its own, which is ordered by itself. A row that names keys stays in its segments, for its items are found by them.
    /// </summary>
    private static TextSegments InPlaces(IReadOnlyList<TextSegments> places)
    {
        LocalizedText[] sources = [.. places.SelectMany(place => place.Sources)];
        bool namesKeys = places.Any(place => place.Any(IsKey));
        if (!Loc.Language.IsRightToLeft || namesKeys)
            return new TextSegments([.. places.SelectMany(place => place)], places.Any(place => place.LeftToRightBase)) { IsKeyRow = namesKeys, Sources = sources };
        return new TextSegments([.. places.Select(place => new TextSegment(place.ToString(),
            place.LeftToRightBase ? SegmentKind.LeftToRight : SegmentKind.RightToLeft, null, null, [.. place]))], leftToRightBase: true) { Sources = sources };
    }

    private static TextSegments Sign([Technical] string sign) => new([new TextSegment(sign, SegmentKind.Literal, null, null)], leftToRightBase: Loc.Language.IsRightToLeft);

    /// <summary>A text that stands <paramref name="cells"/> cells in from the page's edge.</summary>
    internal static TextSegments Indented(int cells, LocalizedText text) => Led(new string(' ', cells), text);

    /// <summary>A row on which the cursor can stand, with its sign before it.</summary>
    internal static TextSegments Marked(bool selected, LocalizedText text) => Led(selected ? "> " : "  ", text);

    /// <summary>The same for a row that has a label in a column of its own.</summary>
    internal static TextSegments Marked(bool selected, LocalizedText label, int column, LocalizedText text) =>
        InPlaces([Sign(selected ? "> " : "  "), label.ToSegments(), Sign(new string(' ', Math.Max(1, column - TerminalText.Width(label)))), text.ToSegments()]);

    /// <summary>A text behind a sign, or behind its number in a list.</summary>
    internal static TextSegments Led([Technical] string sign, LocalizedText text) => InPlaces([Sign(sign), text.ToSegments()]);

    /// <summary>
    /// A row that is too wide without the items that do not fit. The way out stays: the last item that names Escape and what
    /// follows it, or the last item where none does. The others are taken from the left as long as they fit.
    /// </summary>
    internal static TextSegments Fit(IReadOnlyList<HintItem> items, int width) => Fit(items, width, out _);

    /// <param name="keepsTheWayOut">The way out is not cut.</param>
    internal static TextSegments Fit(IReadOnlyList<HintItem> items, int width, out bool keepsTheWayOut)
    {
        keepsTheWayOut = true;
        if (items.Count == 0) return default;
        int required = items.Count - 1;
        for (int i = items.Count - 1; i >= 0; i--)
            if (items[i].Segments.Any(segment => segment.Key is { Key: "Escape", Mods: KeyMods.None })) { required = i; break; }
        var way = Joined(items.Skip(required));
        int taken = 0;
        while (taken < required && TerminalText.Width(Joined(items.Take(taken + 1).Concat(items.Skip(required)))) <= width) taken++;
        keepsTheWayOut = TerminalText.Width(way) <= width;
        return taken == 0 ? Cut(way, width) : Joined(items.Take(taken).Concat(items.Skip(required)));
    }

    /// <summary>The row in <paramref name="width"/> cells, with the marks of <see cref="TerminalText.Cell"/> where it is cut.</summary>
    private static TextSegments Cut(TextSegments row, int width)
    {
        string text = row.ToString(), shown = TerminalText.Cell(text, width);
        if (shown == text) return row;
        // The cell keeps the row's beginning, then three periods where there is room for them.
        int kept = width > 3 ? shown.Length - 3 : shown.Length;
        var segments = new List<TextSegment>();
        foreach (var segment in row)
        {
            if (kept <= 0) break;
            segments.Add(segment.Text.Length <= kept ? segment : segment with { Text = segment.Text[..kept], Parts = null });
            kept -= segment.Text.Length;
        }
        if (width > 3) segments.Add(new TextSegment("...", SegmentKind.Literal, null, null));
        return new TextSegments(segments, row.LeftToRightBase);
    }

    private static TextSegments Joined(IEnumerable<HintItem> items)
    {
        var segments = new List<TextSegment>();
        bool leftToRight = false;
        foreach (var item in items)
        {
            if (segments.Count > 0) segments.Add(new TextSegment(Gap, SegmentKind.Literal, null, null));
            segments.AddRange(item.Segments);
            leftToRight = item.Segments.LeftToRightBase;
        }
        return new TextSegments(segments, leftToRight);
    }

    /// <summary>
    /// Where the keys of a text are, for their chips: the names of keys, what joins two of them ("Up/Down"), and signs that no
    /// chord names and that a row writes as they are typed ("/", "?", "n/N").
    /// </summary>
    internal static List<(int Start, int Length)> KeySpans(IReadOnlyList<TextSegment> segments)
    {
        var spans = new List<(int Start, int Length)>();
        int at = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (IsKey(segment) || segment is { Kind: SegmentKind.Literal, Text: "/" } && IsKeyAt(i - 1) && IsKeyAt(i + 1)) Add(at, segment.Text.Length);
            else if (segment.Kind == SegmentKind.Literal)
                foreach (var (start, length) in SignSpans(segment.Text, followsKey: IsKeyAt(i - 1), precedesKey: IsKeyAt(i + 1))) Add(at + start, length);
            at += segment.Text.Length;
        }
        return spans;

        bool IsKeyAt(int index) => index >= 0 && index < segments.Count && IsKey(segments[index]);

        // Two that touch are one chip.
        void Add(int start, int length)
        {
            if (spans is [.., var last] && last.Start + last.Length == start) spans[^1] = (last.Start, last.Length + length);
            else spans.Add((start, length));
        }
    }

    /// <summary>
    /// The words of FileCat's own that are signs of keys. A sign right after a key is that key's label, and one that touches a
    /// key is a key only when a slash joins them ("?/F1").
    /// </summary>
    private static IEnumerable<(int Start, int Length)> SignSpans(string words, bool followsKey, bool precedesKey)
    {
        for (int i = 0; i < words.Length;)
        {
            int spaces = 0;
            while (i < words.Length && words[i] == ' ') { i++; spaces++; }
            if (i == words.Length) yield break;
            int start = i;
            while (i < words.Length && words[i] != ' ') i++;
            if (spaces >= 2) followsKey = false;
            bool isSign = followsKey ? start == 0 && words[0] == '/' && IsSign(words.AsSpan(1, i - 1))
                : i < words.Length || !precedesKey ? IsSign(words.AsSpan(start, i - start))
                : words[i - 1] == '/' && IsSign(words.AsSpan(start, i - 1 - start));
            if (isSign) yield return (start, i - start);
            followsKey = isSign;
        }
    }

    /// <summary>A sign that is typed ("/", "?", "["), an option's letter ("-R"), or letters and digits with slashes between them ("n/N").</summary>
    private static bool IsSign(ReadOnlySpan<char> word)
    {
        if (word.IsEmpty) return false;
        const string signs = "/?:=+*[].,<>!-";
        if (word is ['-', var letter]) return char.IsAsciiLetter(letter);
        if (word.Length == 1) return signs.Contains(word[0]);
        // A capital letter that begins a word can be a word itself; a key of that letter is a placeholder.
        if (word.Length % 2 == 0 || !(char.IsAsciiLetterLower(word[0]) || char.IsAsciiDigit(word[0]) || signs.Contains(word[0]))) return false;
        for (int i = 1; i < word.Length; i++)
            if (i % 2 == 1 ? word[i] != '/' : !(char.IsAsciiLetterOrDigit(word[i]) || word[i] is '+' or '-')) return false;
        return true;
    }
}
