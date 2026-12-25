using FileCat.App.Messages;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// The command search (plan §4.4, UX-010). Every word typed must match the start of a word in a command's title,
/// search keywords, menu path, category, id, or shortcut, in any order, or be a close misspelling of one ("recovry").
/// Title matches rank first, then keywords, then the rest; a title that starts with the whole query ranks higher still,
/// as does a title with few words besides those typed, and recently used commands break ties. Titles and keywords are searched
/// in the language of the windows and in English, and the better of the two counts.
/// </summary>
internal static class CommandSearch
{
    /// <summary>A command as the search sees and shows it.</summary>
    /// <param name="EnglishTitle">Its title in English; null where a person's own label stands in its place.</param>
    /// <param name="EnglishKeywords">Its search words in English.</param>
    internal sealed record Entry(string Id, [DisplayText] string Title, [DisplayText] string Category, [DisplayText] string? Gesture,
        [DisplayText] string? MenuPath, IReadOnlyList<string> Keywords, bool Enabled = true, [DisplayText] string? Reason = null,
        [DisplayText] string? Description = null, [DisplayText] string? EnglishTitle = null, IReadOnlyList<string>? EnglishKeywords = null)
    {
        // Avalonia's list-item peer falls back to the item's ToString for its accessible name.
        // Keep the command ID and record fields out of what a screen reader announces.
        public override string ToString() => Title;
    }

    /// <summary>
    /// The commands matching <paramref name="query"/>, best first; with nothing typed, the recently used ones in the
    /// order they were last used, followed by all the others when <paramref name="allWhenEmpty"/> is set.
    /// </summary>
    internal static IReadOnlyList<Entry> Rank(string? query, IReadOnlyList<Entry> entries, IReadOnlyList<string> recent,
        int max = 40, bool allWhenEmpty = false)
    {
        var typed = CommandSearchMatcher.Words(query);
        // Articles between other words ("open with the system") match no command and would refuse them all; the last word
        // stays, as it may be the start of one still being typed ("a" of archive).
        var words = typed.Count > 1
            ? typed.Where((word, index) => index == typed.Count - 1 || word is not ("a" or "an" or "the")).ToList()
            : typed;
        if (words.Count == 0)
        {
            var listed = recent.Select(id => entries.FirstOrDefault(e => e.Id == id)).OfType<Entry>();
            if (allWhenEmpty) listed = listed.Concat(entries.Where(e => !recent.Contains(e.Id)));
            return listed.Take(max).ToList();
        }
        var found = new List<(Entry Entry, double Score, bool IsEnglish)>();
        foreach (var entry in entries)
        {
            var shown = new Names(entry.Title, entry.Keywords);
            var english = EnglishNamesOf(entry);
            // What has one form in every language.
            (List<string> Words, double Weight)[] others =
                [(CommandSearchMatcher.Words(entry.Gesture), 2), (CommandSearchMatcher.Words(entry.MenuPath), 1), (CommandSearchMatcher.Words(entry.Category), 1), (CommandSearchMatcher.Words(entry.Id), 1)];
            double total = 0;
            bool isEnglish = false;
            foreach (string word in words)
            {
                double own = shown.Score(word), inEnglish = english?.Score(word) ?? 0;
                double best = Math.Max(Math.Max(own, inEnglish), others.Max(other => Best(word, other.Words, other.Weight)));
                if (best <= 0)
                {
                    total = -1;
                    break;
                }
                total += best;
                isEnglish |= own <= 0 && inEnglish > 0;
            }
            if (total < 0) continue;
            total += Math.Max(shown.Closeness(words), english?.Closeness(words) ?? 0);
            int used = IndexOf(recent, entry.Id);
            if (used >= 0) total += 1.5 * (recent.Count - used) / recent.Count;
            found.Add((entry, total, isEnglish));
        }
        var titles = StringComparer.Create(Loc.Language.Culture, ignoreCase: true);
        return found.OrderByDescending(f => f.Score).ThenBy(f => f.IsEnglish).ThenBy(f => f.Entry.Title, titles)
            .Take(max).Select(f => f.IsEnglish ? WithEnglishTitle(f.Entry) : f.Entry).ToList();
    }

    /// <summary>What the entry's English names add to those that are shown; null in English, where they are the same.</summary>
    private static Names? EnglishNamesOf(Entry entry)
    {
        // l10n: same-process (search over shown text)
        string? title = entry.EnglishTitle == entry.Title ? null : entry.EnglishTitle;
        string[] keywords = [.. (entry.EnglishKeywords ?? []).Except(entry.Keywords)];
        return title is null && keywords.Length == 0 ? null : new Names(title, keywords);
    }

    /// <summary>A result that only English words have found shows why it is there.</summary>
    private static Entry WithEnglishTitle(Entry entry)
    {
        // l10n: same-process (search over shown text)
        if (entry.EnglishTitle is not { } english || english == entry.Title) return entry;
        return entry with { Title = Fmt.TitleWithEnglish(LocalizedText.Renamed(entry.Title, LocalizedText.Rendered(english))) };
    }

    /// <summary>A result's second line: where the command is in the menus (or its group) and why it does not apply here.</summary>
    internal static LocalizedText Detail(Entry entry)
    {
        var where = LocalizedText.Rendered(entry.MenuPath ?? entry.Category);
        if (!entry.Enabled) return Fmt.Parts(where, ServicesMsg.UnavailableHereText(LocalizedText.Rendered(entry.Reason ?? string.Empty)));
        return entry.Description is { Length: > 0 } description ? Fmt.Parts(where, LocalizedText.Rendered(description)) : where;
    }

    private static int IndexOf(IReadOnlyList<string> list, string id)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == id) return i;
        return -1;
    }

    /// <summary>A command's title and keywords in one language, taken apart into words once for a whole query.</summary>
    private sealed class Names(string? title, IReadOnlyList<string> keywords)
    {
        private readonly List<string> _title = CommandSearchMatcher.Words(title);
        private readonly List<string>[] _keywords = [.. keywords.Select(CommandSearchMatcher.Words)];

        /// <summary>How well one typed word matches them: 0 when it does not.</summary>
        public double Score(string typed)
        {
            double best = Best(typed, _title, 3);
            foreach (var keyword in _keywords) best = Math.Max(best, Best(typed, keyword, 2));
            return best;
        }

        /// <summary>What the query as a whole adds.</summary>
        public double Closeness(IReadOnlyList<string> typed)
        {
            string whole = string.Join(' ', typed);
            // A synonym phrase typed as a whole ("new folder" for Create folder) beats its words scattered in a title.
            double sum = Begins(_title) ? 5 : _keywords.Any(Begins) ? 4 : 0;
            // Of two titles with the words typed, the one with fewer other words is closer ("Find files" for "find files").
            if (_title.Count > 0) sum += (double)_title.Count(word => typed.Any(t => word.StartsWith(t, StringComparison.Ordinal))) / _title.Count;
            return sum;

            bool Begins(List<string> words) => string.Join(' ', words).StartsWith(whole, StringComparison.Ordinal);
        }
    }

    /// <summary>The best match of one typed word among the words of a text.</summary>
    private static double Best(string typed, List<string> words, double weight)
    {
        double best = 0;
        bool isAnywhere = CommandSearchMatcher.MatchesAnywhere(typed);
        foreach (string word in words)
        {
            double match = word == typed ? 1.0
                : isAnywhere ? word.Contains(typed, StringComparison.Ordinal) ? 0.8 : typed.Length >= 4 && Close(typed, word) ? 0.5 : 0
                : word.StartsWith(typed, StringComparison.Ordinal) ? 0.8
                : typed.Length >= 4 && Close(typed, word) ? 0.5
                : 0;
            best = Math.Max(best, match * weight);
        }
        return best;
    }

    /// <summary>
    /// A misspelling of a word or of its beginning: one letter missing, added, or different (two for longer words).
    /// </summary>
    private static bool Close(string typed, string word)
    {
        int allowed = typed.Length >= 8 ? 2 : 1;
        // Compared with the word cut near the typed length, so "recovry" is close to "recovery" and to "recover".
        for (int length = Math.Max(1, typed.Length - allowed); length <= Math.Min(word.Length, typed.Length + allowed); length++)
            if (Distance(typed, word[..length], allowed) <= allowed) return true;
        return false;
    }

    /// <summary>Edit distance, stopped early above <paramref name="limit"/>.</summary>
    private static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit) return limit + 1;
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previous[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            int rowBest = current[0];
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                rowBest = Math.Min(rowBest, current[j]);
            }
            if (rowBest > limit) return limit + 1;
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
