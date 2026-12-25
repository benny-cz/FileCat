using System.Text;

namespace FileCat.Terminal;

/// <summary>The Bidi_Class values of UAX #9, in the order the generated table numbers them.</summary>
internal enum BidiClass : byte
{
    L, R, AL, EN, ES, ET, AN, CS, NSM, BN, B, S, WS, ON, LRE, LRO, RLE, RLO, PDF, LRI, RLI, FSI, PDI,
}

/// <summary>
/// The Unicode properties the terminal's layout needs beyond what Terminal.Gui measures (M-66): East Asian Ambiguous width
/// and the bidi class, and the visual order of a right-to-left name.
/// </summary>
internal static partial class TerminalUnicode
{
    /// <summary>Whether a code point is East Asian Ambiguous (UAX #11): narrow in most terminals, wide in some.</summary>
    internal static bool IsAmbiguous(int code)
    {
        if (code < 0xA1) return false;
        int at = Array.BinarySearch(AmbiguousStarts, code);
        if (at >= 0) return true;
        at = ~at - 1;
        return at >= 0 && code <= AmbiguousEnds[at];
    }

    /// <summary>The bidi class of a code point; unassigned code points read as L.</summary>
    internal static BidiClass ClassOf(int code)
    {
        if (code < 0x80)
            return code switch
            {
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' => BidiClass.L,
                >= '0' and <= '9' => BidiClass.EN,
                _ => ClassOfTable(code),
            };
        return ClassOfTable(code);
    }

    private static BidiClass ClassOfTable(int code)
    {
        int at = Array.BinarySearch(BidiStarts, code);
        if (at < 0) at = ~at - 1;
        return at >= 0 && code <= BidiEnds[at] ? (BidiClass)BidiValues[at] : BidiClass.L;
    }

    /// <summary>
    /// One unit of a name for reordering: a grapheme shown as itself (its class is its first code point's), or an escape
    /// (<c>\u{200F}</c>), which is neutral and never broken apart.
    /// </summary>
    internal readonly record struct Unit(string Text, bool Escaped);

    /// <summary>
    /// The units of one name in the order a left-to-right terminal must draw them, so that the name reads as a bidi
    /// terminal would show it isolated, with a left-to-right base (UAX #9 at paragraph level 0, rules W1 to W7, N1, N2,
    /// I1, I2, L1, L2 and L4): runs of right-to-left letters are reversed, numbers keep their order inside them, an
    /// extension after a right-to-left stem stays at the end, and brackets inside a reversed run are mirrored. The name's
    /// own explicit embeddings and isolates never reach here: they are escaped (H-13), so they act as neutral units. Paired
    /// brackets follow N0, so "(1)" in a right-to-left name stays one unit of meaning.
    /// </summary>
    internal static IReadOnlyList<Unit> VisualOrder(IReadOnlyList<Unit> units) => VisualOrder(units, rightToLeftBase: false);

    /// <summary>
    /// The same with a base direction. A text of a right-to-left language has the paragraph level 1: what stands at its ends and
    /// between the two directions goes from right to left, and spaces at its end stand at the left.
    /// </summary>
    internal static IReadOnlyList<Unit> VisualOrder(IReadOnlyList<Unit> units, bool rightToLeftBase)
    {
        VisualIndexes(units, rightToLeftBase, out var visual);
        return visual;
    }

    /// <summary>Which unit stands at each place from the left, and in <paramref name="visual"/> how it is drawn there.</summary>
    internal static int[] VisualIndexes(IReadOnlyList<Unit> units, bool rightToLeftBase, out IReadOnlyList<Unit> visual)
    {
        int count = units.Count;
        var order = Enumerable.Range(0, count).ToArray();
        visual = units;
        if (count == 0) return order;
        // The embedding direction, which is that of the text's boundaries too (sos and eos).
        BidiClass edge = rightToLeftBase ? BidiClass.R : BidiClass.L;
        int paragraph = rightToLeftBase ? 1 : 0;
        var classes = new BidiClass[count];
        bool any = false;
        for (int i = 0; i < count; i++)
        {
            classes[i] = units[i].Escaped ? BidiClass.ON : ClassOf(FirstCode(units[i].Text));
            // Explicit formatting characters cannot appear unescaped; read any that would as neutral.
            if (classes[i] is BidiClass.LRE or BidiClass.LRO or BidiClass.RLE or BidiClass.RLO or BidiClass.PDF or
                BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI or BidiClass.B) classes[i] = BidiClass.ON;
            if (classes[i] is BidiClass.R or BidiClass.AL or BidiClass.AN) any = true;
        }
        if (!any && !rightToLeftBase) return order;
        // W1: a nonspacing mark takes the class of the unit before it (sos at the start). BN is kept as it is (X9 would
        // remove it; it is treated as neutral below).
        for (int i = 0; i < count; i++)
            if (classes[i] == BidiClass.NSM) classes[i] = i == 0 ? edge : classes[i - 1];
        // W2: a European number after an Arabic letter (the last strong before it) is an Arabic number.
        BidiClass strong = edge;
        for (int i = 0; i < count; i++)
        {
            if (classes[i] is BidiClass.L or BidiClass.R or BidiClass.AL) strong = classes[i];
            else if (classes[i] == BidiClass.EN && strong == BidiClass.AL) classes[i] = BidiClass.AN;
        }
        // W3: Arabic letters are right-to-left letters.
        for (int i = 0; i < count; i++) if (classes[i] == BidiClass.AL) classes[i] = BidiClass.R;
        // W4: one separator between two numbers of a kind joins them.
        for (int i = 1; i + 1 < count; i++)
        {
            if (classes[i] == BidiClass.ES && classes[i - 1] == BidiClass.EN && classes[i + 1] == BidiClass.EN) classes[i] = BidiClass.EN;
            else if (classes[i] == BidiClass.CS && classes[i - 1] == classes[i + 1] && classes[i - 1] is BidiClass.EN or BidiClass.AN)
                classes[i] = classes[i - 1];
        }
        // W5: terminators next to a European number belong to it.
        for (int i = 0; i < count; i++)
        {
            if (classes[i] != BidiClass.ET) continue;
            int end = i;
            while (end < count && classes[end] == BidiClass.ET) end++;
            bool joined = i > 0 && classes[i - 1] == BidiClass.EN || end < count && classes[end] == BidiClass.EN;
            if (joined) for (int j = i; j < end; j++) classes[j] = BidiClass.EN;
            i = end - 1;
        }
        // W6: remaining separators and terminators are neutral.
        for (int i = 0; i < count; i++) if (classes[i] is BidiClass.ES or BidiClass.ET or BidiClass.CS) classes[i] = BidiClass.ON;
        // W7: a European number after left-to-right text (or at the start of a left-to-right one) is left-to-right.
        strong = edge;
        for (int i = 0; i < count; i++)
        {
            if (classes[i] is BidiClass.L or BidiClass.R) strong = classes[i];
            else if (classes[i] == BidiClass.EN && strong == BidiClass.L) classes[i] = BidiClass.L;
        }
        // N0: paired brackets take the direction of what they hold, or of what comes before them, before the other neutrals:
        // "שלום (1).txt" keeps "(1)" together.
        ResolvePairedBrackets(units, classes, edge);
        // N1 and N2: a run of neutrals between two strong directions that agree takes that direction (numbers count as
        // right-to-left); any other takes the base direction, which sos and eos have too.
        for (int i = 0; i < count; i++)
        {
            if (!IsNeutral(classes[i])) continue;
            int end = i;
            while (end < count && IsNeutral(classes[end])) end++;
            BidiClass before = i == 0 ? edge : Direction(classes[i - 1]);
            BidiClass after = end == count ? edge : Direction(classes[end]);
            BidiClass resolved = before == after ? before : edge;
            for (int j = i; j < end; j++) classes[j] = resolved;
            i = end - 1;
        }
        // I1: at level 0, right-to-left text goes up one level and numbers two. I2: at level 1, left-to-right text and numbers go
        // up one.
        var levels = new int[count];
        for (int i = 0; i < count; i++)
            levels[i] = classes[i] switch { BidiClass.R => 1, BidiClass.AN or BidiClass.EN => 2, _ => rightToLeftBase ? 2 : 0 };
        // L1: whitespace at the end goes back to the base level.
        for (int i = count - 1; i >= 0 && units[i].Text is " " && !units[i].Escaped; i--) levels[i] = paragraph;
        // L2: reverse every run at each level from the highest down to 1.
        int highest = levels.Max();
        for (int level = highest; level >= 1; level--)
            for (int i = 0; i < count; i++)
            {
                if (levels[order[i]] < level) continue;
                int end = i;
                while (end < count && levels[order[end]] >= level) end++;
                Array.Reverse(order, i, end - i);
                i = end - 1;
            }
        // L4: a mirrored character at an odd level shows its mirror image.
        var drawn = new Unit[count];
        for (int i = 0; i < count; i++)
        {
            var unit = units[order[i]];
            drawn[i] = levels[order[i]] % 2 == 1 && !unit.Escaped && Mirror(unit.Text) is { } mirrored ? unit with { Text = mirrored } : unit;
        }
        visual = drawn;
        return order;
    }

    /// <summary>The closing bracket of each opening one that UAX #9 pairs (BD16): the ASCII and the fullwidth pairs.</summary>
    private static readonly Dictionary<char, char> ClosingOf = new()
    {
        ['('] = ')', ['['] = ']', ['{'] = '}', [(char)0xFF08] = (char)0xFF09, [(char)0xFF3B] = (char)0xFF3D, [(char)0xFF5B] = (char)0xFF5D,
    };

    /// <summary>
    /// UAX #9 BD16 and N0: a pair holding text of the base direction <paramref name="edge"/> takes that direction; one holding
    /// only text of the other direction (numbers count as right to left) takes the direction of the strong text before it (the
    /// base direction at the start); one holding neither is left to the other rules. Pairs are found with a stack of 63
    /// openings, as BD16 says, and resolved in the order they open, so an earlier pair's direction counts as text before a
    /// later one.
    /// </summary>
    private static void ResolvePairedBrackets(IReadOnlyList<Unit> units, BidiClass[] classes, BidiClass edge)
    {
        var pairs = new List<(int Open, int Close)>();
        var stack = new List<(char Closing, int Index)>();
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].Escaped || units[i].Text.Length != 1 || classes[i] != BidiClass.ON) continue;
            char c = units[i].Text[0];
            if (ClosingOf.TryGetValue(c, out char closing))
            {
                if (stack.Count == 63) break;
                stack.Add((closing, i));
                continue;
            }
            for (int s = stack.Count - 1; s >= 0; s--)
            {
                if (stack[s].Closing != c) continue;
                pairs.Add((stack[s].Index, i));
                stack.RemoveRange(s, stack.Count - s);
                break;
            }
        }
        pairs.Sort((a, b) => a.Open.CompareTo(b.Open));
        foreach (var (open, close) in pairs)
        {
            bool same = false, other = false;
            for (int k = open + 1; k < close; k++)
            {
                if (StrongOf(classes[k]) is not { } inside) continue;
                if (inside == edge) same = true;
                else other = true;
            }
            if (!same && !other) continue;
            var resolved = edge;
            if (!same)
            {
                for (int k = open - 1; k >= 0; k--)
                {
                    if (StrongOf(classes[k]) is not { } before) continue;
                    resolved = before;
                    break;
                }
            }
            classes[open] = classes[close] = resolved;
        }
    }

    /// <summary>The direction of a strong unit or a number, or null for any other.</summary>
    private static BidiClass? StrongOf(BidiClass value) => value switch
    {
        BidiClass.L => BidiClass.L,
        BidiClass.R or BidiClass.EN or BidiClass.AN => BidiClass.R,
        _ => null,
    };

    /// <summary>The first code point of a text (U+FFFD for an empty text or a lone surrogate).</summary>
    internal static int FirstCode(string text)
    {
        if (text.Length == 0) return 0xFFFD;
        if (char.IsHighSurrogate(text[0]) && text.Length > 1 && char.IsLowSurrogate(text[1])) return char.ConvertToUtf32(text[0], text[1]);
        return char.IsSurrogate(text[0]) ? 0xFFFD : text[0];
    }

    private static bool IsNeutral(BidiClass value) => value is BidiClass.ON or BidiClass.WS or BidiClass.S or BidiClass.BN or BidiClass.B;

    private static BidiClass Direction(BidiClass value) => value is BidiClass.L ? BidiClass.L : BidiClass.R;

    /// <summary>
    /// Brackets and comparison signs a right-to-left run shows mirrored (Bidi_Mirrored pairs FileCat names hold): the
    /// ASCII pairs, guillemets, single angle quotation marks, and less-or-equal and greater-or-equal.
    /// Written as code points, so the screen's own symbols stay the ones it can show in ASCII.
    /// </summary>
    private static readonly Dictionary<char, char> Mirrors = new()
    {
        ['('] = ')', [')'] = '(', ['['] = ']', [']'] = '[', ['{'] = '}', ['}'] = '{', ['<'] = '>', ['>'] = '<',
        [(char)0xAB] = (char)0xBB, [(char)0xBB] = (char)0xAB, [(char)0x2039] = (char)0x203A, [(char)0x203A] = (char)0x2039,
        [(char)0x2264] = (char)0x2265, [(char)0x2265] = (char)0x2264,
    };

    /// <summary>The mirror image of a bracket or comparison sign that a right-to-left run shows mirrored.</summary>
    private static string? Mirror(string text) =>
        text.Length == 1 && Mirrors.TryGetValue(text[0], out char mirrored) ? mirrored.ToString() : null;
}
