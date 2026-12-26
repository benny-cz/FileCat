namespace FileCat.Localization.Tool;

/// <summary>
/// The list of <c>stats --consistency</c>: what a language says in more than one way. One line has an English text or a term,
/// and then each translation with the entries that have it. A difference can be right, so the list is no rule.
/// </summary>
internal static class ConsistencyReport
{
    public static void Write(Repository repository, SourceSet set, TranslationSet translations, string path, TextWriter output)
    {
        var entries = translations.Entries.Where(e => e.State != EntryState.Missing).ToList();
        var rows = Texts(entries).Concat(Terms(set, translations, entries)).ToList();
        repository.Write(path, TsvFile.Text(rows), output);
        output.WriteLine($"{translations.Language.Id}: {rows.Count} differences");
    }

    /// <summary>Equal English texts of one role with different translations.</summary>
    private static IEnumerable<IReadOnlyList<string>> Texts(IEnumerable<TranslatedEntry> entries) =>
        from same in entries.GroupBy(e => (e.Source.Message.Role, English: Joined(e.Source.English)))
        let translations = same.GroupBy(e => Joined(e.Entry.Texts), e => e.Id).ToList()
        where translations.Count > 1
        orderby same.Key.Role, same.Key.English
        select Row("text", same.Key.Role, same.Key.English, translations);

    /// <summary>Terms of which the translations use more than one of the ordinary approved words.</summary>
    private static IEnumerable<IReadOnlyList<string>> Terms(SourceSet set, TranslationSet translations, IReadOnlyList<TranslatedEntry> entries)
    {
        var finder = new TermFinder(set.Glossary);
        var used = from entry in entries
                   from terms in finder.In(entry.Source).Terms
                   where terms.Count == 1
                   from form in GlossaryRules.FormsIn(set, translations.Language, terms[0], entry)
                   select (Term: terms[0], Form: form, entry.Id);
        return from term in used.GroupBy(u => u.Term)
               let forms = term.GroupBy(u => u.Form, u => u.Id).ToList()
               where forms.Count > 1
               orderby term.Key.Id
               select Row("term", term.Key.Id, term.Key.English, forms);
    }

    private static string Joined(IReadOnlyList<string> texts) => string.Join(" | ", texts);

    private static IReadOnlyList<string> Row(string kind, string name, string english, IEnumerable<IGrouping<string, string>> translations) =>
        [kind, name, english, .. translations.OrderByDescending(t => t.Count()).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{Findings.Quote(t.Key)}: {string.Join(", ", t.Distinct().Order(StringComparer.Ordinal))}")];
}
