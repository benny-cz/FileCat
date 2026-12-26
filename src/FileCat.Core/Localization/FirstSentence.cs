namespace FileCat.Core.Localization;

/// <summary>The first sentence of a text, found when the text is rendered (<c>docs/design/localization/FORMATTING.md</c> §8.4).</summary>
internal sealed record FirstSentence(LocalizedText Text) : TextContent
{
    public TextSegments Of(Rendering rendering)
    {
        var whole = MessageFormatter.Segments(rendering, Text);
        var parts = Parts(whole).ToList();
        string text = whole.ToString();
        for (int start = 0, i = 0; i < parts.Count; start += parts[i].Text.Length, i++)
        {
            // Only FileCat's own words can end a sentence. A name can hold any sign.
            if (parts[i].Kind != SegmentKind.Literal) continue;
            for (int at = start; at < start + parts[i].Text.Length; at++)
                if (Ends(text, at, start, before: i > 0 ? parts[i - 1] : null, rendering.Language)) return new TextSegments(Take(whole, at + 1), whole.LeftToRightBase);
        }
        return whole;
    }

    /// <param name="start">Where the words begin that hold the sign, after the value <paramref name="before"/>.</param>
    private static bool Ends(string text, int at, int start, TextSegment? before, UiLanguage language)
    {
        if (text[at] is '。' or '！' or '？') return true;
        if (text[at] is not ('.' or '!' or '?' or '…') || at + 2 >= text.Length || text[at + 1] != ' ' || !char.IsLetter(text, at + 2)) return false;
        return text[at] != '.' || !IsAbbreviation(text.AsSpan(start, at + 1 - start), before, language);
    }

    /// <summary>A period after a number ("1. svazek"), after one letter ("z. B.") or in a word that the language's list has.</summary>
    /// <param name="words">The words up to the period.</param>
    private static bool IsAbbreviation(ReadOnlySpan<char> words, TextSegment? before, UiLanguage language)
    {
        if (words.Length == 1) return before is { PlaceholderType: "count" or "number" or "ordinal" };
        if (char.IsDigit(words[^2]) || char.IsLetter(words[^2]) && (words.Length == 2 || !char.IsLetterOrDigit(words[^3]))) return true;
        foreach (string abbreviation in language.Abbreviations)
        {
            int word = words.Length - abbreviation.Length;
            if (words.EndsWith(abbreviation, StringComparison.OrdinalIgnoreCase) && (word == 0 || !char.IsLetter(words[word - 1]))) return true;
        }
        return false;
    }

    /// <summary>The parts in a row, with those of an English text among them. A path is one part.</summary>
    private static IEnumerable<TextSegment> Parts(IEnumerable<TextSegment> segments) =>
        segments.SelectMany(s => s is { Kind: SegmentKind.LeftToRight, Parts: { } inner } ? Parts(inner) : [s]);

    private static List<TextSegment> Take(IEnumerable<TextSegment> segments, int length)
    {
        var taken = new List<TextSegment>();
        foreach (var segment in segments)
        {
            if (length <= 0) break;
            if (segment.Text.Length <= length) taken.Add(segment);
            else taken.Add(segment with { Text = segment.Text[..length], Parts = segment.Parts is null ? null : Take(segment.Parts, length) });
            length -= segment.Text.Length;
        }
        return taken;
    }
}
