using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// Rule V-12 for a translation: the names that stay as they are, the approved words, the keys, and the texts of other
/// messages that a message quotes.
/// </summary>
internal sealed class GlossaryRules(SourceSet set, TranslationSet translations, TermFinder terms)
{
    private const string Rule = "V-12";

    /// <summary>The comment on an entry that uses another word on purpose; the term's ID follows it.</summary>
    public const string Exception = "Glossary exception:";

    private static readonly string[] RowRoles = ["hint", "keyBar"];
    private readonly KeyNamesInText _keys = new(set.KeyNames, translations.Language, set.English);

    /// <summary>What is wrong with one text of an entry.</summary>
    public IEnumerable<EntryProblem> Check(SourceEntry source, MessageText text, int form)
    {
        string shown = source.Message.Shown(text.Skeleton);
        foreach (var (name, times) in terms.In(source).Fixed)
        {
            int found = name.StartsWith("--", StringComparison.Ordinal) ? TermFinder.OptionsIn(shown).Count(o => o == name) : WholeWords.Find(shown, name).Count();
            if (found != times) yield return EntryProblem.Error(Rule, form, $"the text has {Findings.Quote(name)} {Times(found)}, the English text {Times(times)}; it stays as it is in every language");
        }
        foreach (var key in _keys.Find(new FlatText(source.Message, text), source.Message.Role))
        {
            string problem = $"the text names the key {Findings.Quote(key.Name)}, which a placeholder does in the language's own words";
            yield return key.IsCertain ? EntryProblem.Error(Rule, form, problem) : EntryProblem.Warning(Rule, form, problem);
        }
        foreach (var quoted in source.Message.Quotes)
            if (set.Find(quoted.Text) is { } other && Names(other, English).Any(n => source.Message.Shown(source.Main.Skeleton).Contains(n, StringComparison.Ordinal))
                && Names(other, translations.Text).ToList() is { Count: > 0 } names && !names.Any(n => shown.Contains(n, StringComparison.Ordinal)))
                yield return EntryProblem.ErrorInReviewed(Rule, form, $"the text does not contain that of {other.Id}, which it quotes: {Findings.Quote(names[0])}");
    }

    /// <summary>What is wrong with the words of an entry: one that departs from the glossary, and a comment that allows it without a need.</summary>
    public IEnumerable<EntryProblem> CheckTerms(SourceEntry source, PoEntry entry, IReadOnlyList<MessageText> texts)
    {
        var exceptions = entry.CommentsWith(Exception).ToList();
        var needed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var words in terms.In(source).Terms)
        {
            var stems = words.SelectMany(t => (t.Forms.GetValueOrDefault(translations.Language.Id) ?? []).Where(f => !f.IsShort || RowRoles.Contains(source.Message.Role)))
                .Select(f => (f.Text, Stem: set.Glossary.StemOf(f, translations.Language).Normalize(NormalizationForm.FormC))).ToList();
            int missing = stems.Count == 0 ? -1
                : texts.Index().Where(t => !stems.Any(s => source.Message.Shown(t.Item.Skeleton).Contains(s.Stem, StringComparison.OrdinalIgnoreCase))).Select(t => t.Index).FirstOrDefault(-1);
            if (missing < 0) continue;
            var ids = words.Select(t => t.Id).ToList();
            if (exceptions.Intersect(ids).ToList() is { Count: > 0 } allowed) needed.UnionWith(allowed);
            else
                yield return EntryProblem.Warning(Rule, missing,
                    $"{Findings.Quote(words[0].English)} is translated by none of its approved words: {string.Join(", ", stems.Select(s => s.Text).Distinct())} (the term {string.Join(" or ", ids)})");
        }
        foreach (string exception in exceptions.Distinct().Where(e => !needed.Contains(e)))
            yield return EntryProblem.ErrorInReviewed(Rule, null, $"the comment “# {Exception} {exception}” is not needed: the text has the term's approved word, or the English text has no such term");
    }

    /// <summary>
    /// The approved words of a term that the first of an entry's texts has. The short ones for narrow rows are not among them,
    /// because they differ on purpose. A word that another one of them contains counts only by itself.
    /// </summary>
    public static IReadOnlyList<string> FormsIn(SourceSet set, Language language, GlossaryTerm term, TranslatedEntry entry)
    {
        string text = entry.Source.Message.Shown(entry.Texts[0].Skeleton);
        var found = (term.Forms.GetValueOrDefault(language.Id) ?? []).Where(f => !f.IsShort)
            .Select(f => (f.Text, Stem: set.Glossary.StemOf(f, language).Normalize(NormalizationForm.FormC))).Where(f => text.Contains(f.Stem, StringComparison.OrdinalIgnoreCase)).ToList();
        return [.. found.Where(f => !found.Any(o => o.Stem.Length > f.Stem.Length && o.Stem.Contains(f.Stem, StringComparison.OrdinalIgnoreCase))).Select(f => f.Text)];
    }

    /// <summary>The texts of a message as another one names them: without the mark of the access key and the final ellipsis.</summary>
    private static IEnumerable<string> Names(SourceMessage message, Translation texts) => message.Variants
        .Select(v => texts(message, v.Member, v.Category, v.Step)?.Text).OfType<MessageText>().Select(t => message.Shown(t.Skeleton)).Select(t => t.TrimEnd('…')).Distinct();

    private static (MessageText Text, FileCat.Core.Localization.SlotState State)? English(SourceMessage message, string? member, string? category, int? step) =>
        (message.Text(member, category, step), FileCat.Core.Localization.SlotState.Reviewed);

    private static string Times(int times) => times == 1 ? "once" : $"{times} times";
}
