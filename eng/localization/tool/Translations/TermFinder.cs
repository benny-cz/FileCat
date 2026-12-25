using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>What rule V-12 asks of the translations of one English text.</summary>
/// <param name="Fixed">The names and command-line options that stay as they are, each with the number of times it stands in the text.</param>
/// <param name="Terms">The glossary's words in the text. Where several entries have the same English word, a form of any of them will do.</param>
internal sealed record EnglishTerms(IReadOnlyList<KeyValuePair<string, int>> Fixed, IReadOnlyList<IReadOnlyList<GlossaryTerm>> Terms);

/// <summary>
/// Finds the terms of the glossary in English texts. The languages share one, because what it finds does not depend on them.
/// </summary>
internal sealed partial class TermFinder
{
    /// <param name="Words">The words of the phrase in lower case, except the last.</param>
    /// <param name="Between">What stands before each word but the first.</param>
    /// <param name="Last">The last word with its regular endings.</param>
    private sealed record Phrase(GlossaryTerm Term, string[] Words, string[] Between, HashSet<string> Last);

    private readonly record struct Occurrence(int Start, int End, GlossaryTerm Term);

    private readonly Glossary _glossary;
    private readonly Dictionary<string, List<Phrase>> _phrases = new(StringComparer.Ordinal);
    private readonly HashSet<GlossaryTerm> _ofOneSystem;
    private readonly ConcurrentDictionary<SourceEntry, EnglishTerms> _found = new(ReferenceEqualityComparer.Instance);

    public TermFinder(Glossary glossary)
    {
        _glossary = glossary;
        foreach (var term in glossary.Terms)
            foreach (string english in term.EnglishAlso.Prepend(term.English)) Add(term, english);
        _ofOneSystem =
        [
            .. glossary.Terms.Where(t => t.Platform is not null
                && !glossary.Terms.Any(o => o.Platform != t.Platform && string.Equals(o.English, t.English, StringComparison.OrdinalIgnoreCase))),
        ];
    }

    public EnglishTerms In(SourceEntry source) => _found.GetOrAdd(source, Find);

    /// <summary>The command-line options of a text: the words that begin with two hyphens.</summary>
    public static IEnumerable<string> OptionsIn(string text) => Option.Matches(text).Select(m => m.Value);

    /// <summary>The system that a variant is written for, by the member that selects it; null for a text of every system.</summary>
    public static string? SystemOf(SourceMessage message, string? member) => (message.Select?.EnumType?.Split('.')[^1], member) switch
    {
        ("HostSystem", "windows") or ("BinKind", "recycleBin") => "windows",
        ("HostSystem", "macOS") or ("BinKind", "macTrash") => "macos",
        ("HostSystem", "linux") or ("BinKind", "trash") => "linux",
        _ => null,
    };

    private EnglishTerms Find(SourceEntry source)
    {
        string text = source.Message.Shown(source.Main.Skeleton);
        var names = _glossary.DoNotTranslate.Select(t => KeyValuePair.Create(t.Text, WholeWords.Find(text, t.Text).Count())).Where(t => t.Value > 0);
        var options = OptionsIn(text).CountBy(o => o, StringComparer.Ordinal);
        return new EnglishTerms([.. names, .. options], Terms(text, source.Message.Role, SystemOf(source.Message, source.Member)));
    }

    private List<IReadOnlyList<GlossaryTerm>> Terms(string text, string role, string? system)
    {
        if (_phrases.Count == 0) return [];
        var words = Word.Matches(text);
        var found = new List<Occurrence>();
        for (int first = 0; first < words.Count; first++)
            foreach (var phrase in _phrases.GetValueOrDefault(words[first].Value.ToLowerInvariant()) ?? [])
                if (Applies(phrase.Term, role, system) && EndOf(phrase, text, words, first) is { } end && !IsAnotherWord(phrase.Term, text, words[first].Index, end))
                    found.Add(new Occurrence(words[first].Index, end, phrase.Term));
        // A part of a longer term is no term of its own: "link" in "symbolic link".
        var own = found.Where(o => !found.Any(l => l.Start <= o.Start && l.End >= o.End && l.End - l.Start > o.End - o.Start));
        return [.. own.GroupBy(o => (o.Start, o.End), o => o.Term).Select(g => (IReadOnlyList<GlossaryTerm>)[.. g.Distinct()]).DistinctBy(t => string.Join(' ', t.Select(e => e.Id)))];
    }

    private bool Applies(GlossaryTerm term, string role, string? system) =>
        (term.Roles.Count == 0 || term.Roles.Contains(role))
        && (term.Platform is null || term.Platform == system || system is null && _ofOneSystem.Contains(term));

    /// <summary>Where a phrase ends that begins with a word of the text; null when another phrase stands there.</summary>
    private static int? EndOf(Phrase phrase, string text, MatchCollection words, int first)
    {
        int last = first + phrase.Between.Length;
        if (last >= words.Count || !phrase.Last.Contains(words[last].Value.ToLowerInvariant())) return null;
        for (int i = first; i < last; i++)
        {
            if (i > first && words[i].Value.ToLowerInvariant() != phrase.Words[i - first]) return null;
            var between = text.AsSpan(words[i].Index + words[i].Length, words[i + 1].Index - words[i].Index - words[i].Length);
            string expected = phrase.Between[i - first];
            if (!between.SequenceEqual(expected) && !(expected == " " && between.Length > 0 && between.IsWhiteSpace())) return null;
        }
        return words[last].Index + words[last].Length;
    }

    private static bool IsAnotherWord(GlossaryTerm term, string text, int start, int end)
    {
        foreach (string phrase in term.EnglishNot)
            for (int at = text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(phrase, at + 1, StringComparison.OrdinalIgnoreCase))
                if (at <= start && at + phrase.Length >= end && WholeWords.IsEdge(text, at - 1) && WholeWords.IsEdge(text, at + phrase.Length)) return true;
        return false;
    }

    private void Add(GlossaryTerm term, string english)
    {
        var words = Word.Matches(english);
        if (words.Count == 0) return;
        string[] lower = [.. words.Select(w => w.Value.ToLowerInvariant())];
        string[] between = [.. Enumerable.Range(1, words.Count - 1).Select(i => english[(words[i - 1].Index + words[i - 1].Length)..words[i].Index])];
        var phrase = new Phrase(term, lower[..^1], between, [.. WithEndings(lower[^1])]);
        foreach (string first in words.Count == 1 ? phrase.Last : [lower[0]])
        {
            if (!_phrases.TryGetValue(first, out var phrases)) _phrases[first] = phrases = [];
            phrases.Add(phrase);
        }
    }

    /// <summary>A word in its own form and with English's regular endings.</summary>
    private static IEnumerable<string> WithEndings(string word)
    {
        yield return word;
        foreach (string ending in (string[])["s", "es", "d", "ed", "ing"]) yield return word + ending;
        if (word[^1] == 'e') foreach (string ending in (string[])["ed", "ing"]) yield return word[..^1] + ending;
        if (word[^1] == 'y') foreach (string ending in (string[])["ies", "ied"]) yield return word[..^1] + ending;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word { get; }

    [GeneratedRegex(@"(?<![\p{L}\p{N}-])--[A-Za-z][A-Za-z0-9-]*(?<!-)")]
    private static partial Regex Option { get; }
}
