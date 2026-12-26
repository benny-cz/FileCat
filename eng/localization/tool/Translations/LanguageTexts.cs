namespace FileCat.Localization.Tool;

/// <summary>The texts of the languages other than English: from their translation files, or made by the tool for a pseudo-language.</summary>
internal sealed class LanguageTexts(SourceSet set)
{
    private readonly Dictionary<string, TranslationSet> _files = new(StringComparer.Ordinal);

    /// <summary>The languages that have translation files, in the order of the registration list.</summary>
    public IReadOnlyList<TranslationSet> Files { get; private init; } = [];

    /// <param name="selected">The components whose files are read.</param>
    public static LanguageTexts Read(Repository repository, SourceSet set, IEnumerable<Language> languages, Func<string, bool> selected, Findings findings)
    {
        var read = Each(languages.Where(l => l.State != LanguageState.Source && l.Pseudo is null), (language, own) => TranslationSet.Read(repository, set, language, selected, own), findings);
        var texts = new LanguageTexts(set) { Files = read };
        foreach (var files in read) texts._files.Add(files.Language.Id, files);
        return texts;
    }

    /// <summary>What a compiler asks for a language's texts. It answers that there are none for a language whose files were not read.</summary>
    public Translation Of(Language language) =>
        language.Pseudo is not null ? new PseudoTexts(set, language).Text : _files.TryGetValue(language.Id, out var files) ? files.Text : (_, _, _, _) => null;

    /// <summary>Applies the rules to the files.</summary>
    /// <param name="errorsOnly">What a build needs: the rules that never find an error are left out.</param>
    public IReadOnlyList<TranslationFinding> Check(Func<string, bool> selected, bool errorsOnly)
    {
        var terms = new TermFinder(set.Glossary);
        return
        [
            .. Each(Files, (files, _) =>
            {
                // A language that is switched off waits for its next work without holding up anybody.
                bool isChosen = set.Languages?.Find(files.Language.Id) is { } language && (language.Enabled || language.State == LanguageState.Test);
                return new TranslationRules(set, files, terms, errorsOnly).CheckFiles(selected, needsEveryEntry: isChosen);
            }, new Findings()).SelectMany(f => f),
        ];
    }

    /// <summary>Does something for each language at the same time. The findings come in the order of the languages.</summary>
    private static TResult[] Each<T, TResult>(IEnumerable<T> items, Func<T, Findings, TResult> action, Findings findings)
    {
        T[] all = [.. items];
        var results = new TResult[all.Length];
        var found = new Findings[all.Length];
        Parallel.For(0, all.Length, i => results[i] = action(all[i], found[i] = new Findings()));
        foreach (var finding in found.SelectMany(f => f.All)) findings.Add(finding);
        return results;
    }
}
