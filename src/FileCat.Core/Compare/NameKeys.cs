using System.Text;

namespace FileCat.Core.Compare;

/// <summary>Which names a target folder may treat as one file (review finding C-02).</summary>
public enum NameKey
{
    /// <summary>Names pair by their exact spelling, with no grouping and no lookups: a folder known to store names exactly.</summary>
    Exact,
    /// <summary>
    /// NFC alone: canonically equivalent spellings (a name in NFC and in NFD) are one name, letter case keeps names apart.
    /// For folders known to keep case variants apart: case-sensitive APFS and HFSX, NTFS folders with the case-sensitive
    /// flag, and folders whose probe showed it.
    /// </summary>
    Canonical,
    /// <summary>
    /// Unicode's canonical caseless match (definition D145: NFD, full case folding without the Turkic mappings, NFD again),
    /// with dotless i (U+0131) read as i and every default-ignorable code point removed before folding.
    /// </summary>
    Wide,
}

/// <summary>
/// The keys that group names a target folder may resolve to one file (C-02). A key only decides what is held back, so a
/// wider key is always safe; the target's own lookups decide what pairs. The Unicode data is FileCat's own, pinned to
/// <see cref="UnicodeVersion"/> (.NET has no full case folding, and its normalization is the operating system's), so a key
/// is the same on every platform. A name that is not valid UTF-16 keeps its unpaired surrogates as they are.
/// </summary>
public static class NameKeys
{
    private const int HangulFirst = 0xAC00, HangulCount = 11172, LeadingFirst = 0x1100, VowelFirst = 0x1161, TrailingFirst = 0x11A7;
    private const int VowelCount = 21, TrailingCount = 28, VowelsAndTrailings = VowelCount * TrailingCount;
    private const int DotlessI = 0x131;

    /// <summary>The Unicode version of the case folding, decompositions and default-ignorable code points.</summary>
    public static string UnicodeVersion => UnicodeNameData.UnicodeVersion;

    /// <summary>The key of <paramref name="name"/> under <paramref name="key"/>.</summary>
    public static string Of(NameKey key, string name) => key switch
    {
        NameKey.Exact => name,
        NameKey.Canonical => Canonical(name),
        _ => Wide(name),
    };

    /// <summary>NFC alone: the canonical decomposition (NFD), which is the same for every canonically equivalent spelling.</summary>
    public static string Canonical(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Ascii.IsValid(name)) return name;
        var points = new List<int>(name.Length + 4);
        foreach (int point in Points(name)) Decompose(point, points);
        Reorder(points);
        return Text(points);
    }

    /// <summary>
    /// The wide key: NFD; dotless i as i and no default-ignorable code points; full case folding (statuses C and F); NFD.
    /// </summary>
    public static string Wide(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Ascii.IsValid(name)) return name.ToLowerInvariant();
        var decomposed = new List<int>(name.Length + 4);
        foreach (int point in Points(name)) Decompose(point, decomposed);
        Reorder(decomposed);
        var result = new List<int>(decomposed.Count + 4);
        foreach (int point in decomposed)
        {
            if (IsDefaultIgnorable(point)) continue;
            int read = point == DotlessI ? 'i' : point;
            int at = UnicodeNameData.FoldKeys.BinarySearch(read);
            if (at < 0)
            {
                Decompose(read, result);
                continue;
            }
            var folds = UnicodeNameData.FoldValues[UnicodeNameData.FoldStarts[at]..UnicodeNameData.FoldStarts[at + 1]];
            foreach (int folded in folds) Decompose(folded, result);
        }
        Reorder(result);
        return Text(result);
    }

    /// <summary>Whether a code point is default-ignorable (DerivedCoreProperties.txt), as HFS+ ignores some when it compares.</summary>
    public static bool IsDefaultIgnorable(int point)
    {
        var ranges = UnicodeNameData.IgnorableRanges;
        int low = 0, high = ranges.Length / 2 - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            if (point < ranges[2 * middle]) high = middle - 1;
            else if (point > ranges[2 * middle + 1]) low = middle + 1;
            else return true;
        }
        return false;
    }

    /// <summary>The canonical combining class of a code point (zero for starters and for unpaired surrogates).</summary>
    internal static int CombiningClass(int point)
    {
        int at = UnicodeNameData.CombiningKeys.BinarySearch(point);
        return at < 0 ? 0 : UnicodeNameData.CombiningValues[at];
    }

    /// <summary>The code points of a name; an unpaired surrogate is itself (it has no decomposition, folding or class).</summary>
    private static IEnumerable<int> Points(string name)
    {
        for (int i = 0; i < name.Length;)
        {
            if (Rune.DecodeFromUtf16(name.AsSpan(i), out var rune, out int used) == System.Buffers.OperationStatus.Done)
            {
                yield return rune.Value;
                i += used;
            }
            else yield return name[i++];
        }
    }

    /// <summary>Appends the full canonical decomposition of one code point (Hangul syllables by the algorithm, Unicode §3.12).</summary>
    private static void Decompose(int point, List<int> into)
    {
        if (point is >= HangulFirst and < HangulFirst + HangulCount)
        {
            int index = point - HangulFirst;
            into.Add(LeadingFirst + index / VowelsAndTrailings);
            into.Add(VowelFirst + index % VowelsAndTrailings / TrailingCount);
            if (index % TrailingCount != 0) into.Add(TrailingFirst + index % TrailingCount);
            return;
        }
        int at = UnicodeNameData.DecompositionKeys.BinarySearch(point);
        if (at < 0)
        {
            into.Add(point);
            return;
        }
        foreach (int part in UnicodeNameData.DecompositionValues[UnicodeNameData.DecompositionStarts[at]..UnicodeNameData.DecompositionStarts[at + 1]])
            into.Add(part);
    }

    /// <summary>The canonical ordering algorithm: each run of combining marks sorted, stably, by combining class.</summary>
    private static void Reorder(List<int> points)
    {
        for (int i = 1; i < points.Count; i++)
        {
            int point = points[i], weight = CombiningClass(point);
            if (weight == 0) continue;
            int j = i;
            while (j > 0 && CombiningClass(points[j - 1]) is var previous && previous > weight)
            {
                points[j] = points[j - 1];
                j--;
            }
            points[j] = point;
        }
    }

    private static string Text(List<int> points)
    {
        var text = new StringBuilder(points.Count + 4);
        foreach (int point in points)
        {
            if (point is >= 0xD800 and <= 0xDFFF) text.Append((char)point);
            else text.Append(char.ConvertFromUtf32(point));
        }
        return text.ToString();
    }
}
