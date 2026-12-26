using FileCat.Core.Commands;

namespace FileCat.Terminal;

/// <summary>
/// The Actions menu's filter (I-08): the typed characters must appear in the entry in order, not necessarily together, as
/// fzf and the command palettes of editors match. Case and spaces in what is typed are ignored. A match scores higher where
/// its characters start words and follow one another, and lower the farther apart they lie, so "copy path" finds "Copy the
/// path" and "f5" an entry whose key is F5. Accents and apostrophes are ignored too (<see cref="CommandSearchMatcher"/>).
/// </summary>
internal static class TerminalFuzzy
{
    private const int WordStart = 8, Together = 5, GapOpen = 2, GapExtend = 1, Unmatched = int.MinValue / 4;

    /// <summary>How well <paramref name="query"/> matches <paramref name="text"/>, or null when it does not.</summary>
    internal static int? Score(string query, string text)
    {
        var wanted = CommandSearchMatcher.Fold(query).Where(c => !char.IsWhiteSpace(c)).ToArray();
        if (wanted.Length == 0) return 0;
        text = CommandSearchMatcher.Fold(text, keepCase: true); // A capital in a word starts one too.
        if (wanted.Length > text.Length) return null;
        int n = text.Length;
        var lower = new char[n];
        var bonus = new int[n];
        for (int j = 0; j < n; j++)
        {
            lower[j] = char.ToLowerInvariant(text[j]);
            bool start = j == 0 || !char.IsLetterOrDigit(text[j - 1]) ||
                char.IsUpper(text[j]) && char.IsLower(text[j - 1]) || char.IsDigit(text[j]) != char.IsDigit(text[j - 1]);
            bonus[j] = 1 + (start ? WordStart : 0);
        }
        // best[j]: the highest score with the characters so far matched and the last of them at j. A gap of g characters
        // costs GapOpen + g * GapExtend, so the best match before a gap is the highest best[k] + k * GapExtend.
        var best = new int[n];
        var next = new int[n];
        for (int j = 0; j < n; j++) best[j] = lower[j] == wanted[0] ? bonus[j] : Unmatched;
        for (int i = 1; i < wanted.Length; i++)
        {
            long earlier = Unmatched; // max over k <= j - 2 of best[k] + k * GapExtend.
            for (int j = 0; j < n; j++)
            {
                if (j >= 2 && best[j - 2] > Unmatched) earlier = Math.Max(earlier, best[j - 2] + (long)(j - 2) * GapExtend);
                long joined = j >= 1 && best[j - 1] > Unmatched ? best[j - 1] + Together : Unmatched;
                long apart = earlier > Unmatched ? earlier - GapOpen - (long)(j - 1) * GapExtend : Unmatched;
                long before = Math.Max(joined, apart);
                next[j] = lower[j] == wanted[i] && before > Unmatched ? (int)(before + bonus[j]) : Unmatched;
            }
            (best, next) = (next, best);
        }
        int score = best.Max();
        return score > Unmatched ? score : null;
    }

    /// <summary>
    /// The entries that match <paramref name="query"/>, best first; entries that score alike keep their order. An empty
    /// query keeps every entry in its order.
    /// </summary>
    /// <param name="english">The entry's text in English, which is searched too; the better of the two counts.</param>
    /// <param name="foundInEnglish">What is listed for an entry that only its English text has matched.</param>
    internal static List<T> Filter<T>(IReadOnlyList<T> entries, string query, Func<T, string> text, Func<T, string>? english = null, Func<T, T>? foundInEnglish = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return [.. entries];
        var found = new List<(T Entry, int Score)>();
        foreach (var entry in entries)
        {
            string shown = text(entry), other = english?.Invoke(entry) ?? shown;
            // l10n: same-process (search over shown text)
            int? own = Score(query, shown), inEnglish = other == shown ? null : Score(query, other);
            if (own is null && inEnglish is null) continue;
            found.Add((own is null && foundInEnglish is not null ? foundInEnglish(entry) : entry, Math.Max(own ?? int.MinValue, inEnglish ?? int.MinValue)));
        }
        return [.. found.OrderByDescending(item => item.Score).Select(item => item.Entry)]; // Equal ones stay in their order.
    }
}
