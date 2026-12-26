using System.Globalization;

namespace FileCat.Localization.Tool;

/// <param name="Entry">The entry that the finding is about; null for one about a file.</param>
internal sealed record TranslationFinding(Finding Finding, TranslatedEntry? Entry);

/// <summary>
/// The rules of <c>CATALOG_FORMAT.md</c> §8 for one language's translation files. An entry can be judged by itself too, so
/// that an import or a review refuses what the files may not hold.
/// </summary>
/// <param name="errorsOnly">Leaves out the rules that never find an error, which a build does not print.</param>
internal sealed class TranslationRules(SourceSet set, TranslationSet translations, TermFinder terms, bool errorsOnly = false)
{
    /// <summary>The comment on an entry whose row is wider than its limit on purpose; the reason follows it.</summary>
    public const string WidthException = "Width exception:";

    /// <summary>The comment with which a reviewer accepts a warning about an approved text; a rule's ID and the reason follow it.</summary>
    public const string AcceptedWarning = "Reviewed warning:";

    /// <summary>A text without a limit of its own may be this many times as long as the English one, and as many characters longer.</summary>
    private const int MostTimes = 3, MostMore = 40;

    private readonly Language _language = translations.Language;
    private readonly Measure _measure = new(set, translations.Language, translations.Text), _english = new(set, set.English);
    private readonly GlossaryRules _glossary = new(set, translations, terms);
    private readonly TypographyRules _typography = new(translations.Language, set.Glossary);
    private readonly ScriptRules _script = new(set, translations);
    private readonly IReadOnlyList<bool> _hasOneNumber = CldrPlurals.HaveOneNumber(set.Plurals, translations.Language);
    private readonly Lazy<ILookup<(string Component, string Group, char Key), string>> _accessKeys = new(() => AccessKeysOf(translations)
        .SelectMany(t => t.Message.Mnemonics.Select(g => (Place: (t.Message.Catalog.Component, g, char.ToUpperInvariant(t.Key)), t.Message.Id))).ToLookup(k => k.Place, k => k.Id));

    /// <summary>The findings in the files that have been read.</summary>
    /// <param name="selected">The components to judge.</param>
    /// <param name="needsEveryEntry">The language is one that people can choose, so every English text has its entry.</param>
    public IReadOnlyList<TranslationFinding> CheckFiles(Func<string, bool> selected, bool needsEveryEntry)
    {
        var found = new List<TranslationFinding>();
        foreach (var file in translations.Files.Where(f => selected(f.Component)))
        {
            CheckHeader(file, found);
            foreach (var entry in file.Po.Entries.Where(e => !e.IsObsolete))
            {
                if (translations.Find(entry.Id) is not { } translated || translated.File != file)
                {
                    if (needsEveryEntry) Report(file, entry.Line, null, EntryProblem.Error("V-03", null, $"no English text of the area has the ID {entry.Id}; run {ToolMain.Name} sync"));
                    continue;
                }
                if (!entry.English.SequenceEqual(translated.Source.English) && needsEveryEntry)
                    Report(file, entry.Line, translated, EntryProblem.Error("V-03", null, $"the English text has changed; run {ToolMain.Name} sync"));
                foreach (var problem in Check(translated.Source, entry)) Report(file, LineOf(entry, problem), translated, problem);
                if (translated.LacksReview && !errorsOnly)
                    Report(file, entry.Line, translated, new EntryProblem("V-13", null, "no line of the review ledger is for this text as it stands, so it counts as a draft", FindingLevel.Note, FindingLevel.Note));
            }
        }
        if (needsEveryEntry) CheckCompleteness(selected, found);
        CheckGroups(selected, found);
        return found;

        void Report(TranslationFile file, int line, TranslatedEntry? entry, EntryProblem problem)
        {
            var level = problem.LevelIn(entry?.State ?? EntryState.Draft);
            if (errorsOnly && level != FindingLevel.Error) return;
            string where = entry is null ? "" : problem.Form is { } form && entry.Source.IsPlural ? $"{entry.Id}#{_language.Plural[form]}: " : $"{entry.Id}: ";
            string accepted = "";
            if (level == FindingLevel.Warning && entry?.State == EntryState.Reviewed && entry.Entry.CommentsWith($"{AcceptedWarning} {problem.Rule} ").FirstOrDefault() is { Length: > 0 } reason)
                (level, accepted) = (FindingLevel.Note, $"; accepted: {reason}");
            found.Add(new(new Finding(file.Source.Path, line + 1, 1, level, problem.Rule, where + problem.Message + accepted), entry));
        }

        void CheckGroups(Func<string, bool> selected, List<TranslationFinding> found)
        {
            var entries = translations.Entries.Where(e => e.State != EntryState.Missing && selected(e.Source.Message.Catalog.Component)).ToList();
            foreach (var component in AccessKeysOf(translations).Where(t => selected(t.Message.Catalog.Component)).GroupBy(t => t.Message.Catalog.Component))
                foreach (var (entry, key, group, other) in AccessKeyRules.Duplicates(component))
                    Report(entry.File, LineOf(entry.Entry, null), entry, EntryProblem.Error("V-10", null, $"the access key “{key}” is that of {other.Id} too, in the group {group}"));
            var words = entries.Where(e => e.Source.Message.Role == TypedWords.Role).ToList();
            var english = words.Select(w => (Item: (TranslatedEntry?)null, w.Source.Message.Id, Word: w.Source.Main.Raw));
            foreach (var (entry, other) in TypedWords.Shared(english.Concat(words.Select(w => (Item: (TranslatedEntry?)w, w.Source.Message.Id, Word: w.Texts[0].Raw)))))
                if (entry is not null) Report(entry.File, LineOf(entry.Entry, null), entry, EntryProblem.Error("V-18", null, $"{Findings.Quote(entry.Texts[0].Raw)} confirms {other} too, in the language or in English; one word confirms one action"));
        }
    }

    /// <summary>What is wrong with some of the entries as they stand, by their IDs.</summary>
    public ILookup<string, Finding> FindingsOf(IReadOnlyCollection<string> ids)
    {
        var components = ids.Select(translations.Find).OfType<TranslatedEntry>().Select(e => e.Source.Message.Catalog.Component).ToHashSet(StringComparer.Ordinal);
        return CheckFiles(components.Contains, needsEveryEntry: false).Where(f => f.Entry is not null && ids.Contains(f.Entry.Id)).ToLookup(f => f.Entry!.Id, f => f.Finding);
    }

    /// <summary>What is wrong with a translation by itself. One without a text has no problem but a missing entry.</summary>
    public IReadOnlyList<EntryProblem> Check(SourceEntry source, PoEntry entry)
    {
        var problems = new List<EntryProblem>();
        foreach (string comment in entry.Comments)
            if (CharacterRules.Forbidden(comment) is { } forbidden) problems.Add(EntryProblem.Error("V-07", null, forbidden + ", in a comment"));
        int forms = source.FormsIn(_language);
        if (entry.Texts.Count != forms || entry.HasText && entry.Texts.Any(t => t.Length == 0))
            problems.Add(EntryProblem.Error("V-06", null, entry.Texts.Count == forms ? $"the entry has a text for some plural forms only; the language has {string.Join(", ", _language.Plural)}"
                : source.IsPlural ? $"the entry has {entry.Texts.Count} texts; the language has the plural forms {string.Join(", ", _language.Plural)}" : "the entry has plural forms, and the English text has none"));
        if (problems.Count > 0 || !entry.HasText) return problems;

        MessageText[] texts = [.. entry.Texts.Select(MessageText.Parse)];
        foreach (var (form, text) in texts.Index()) problems.AddRange(CheckForm(source, text, form));
        // The other rules are about the text that a person reads, which one with these problems does not have.
        if (problems.Count > 0) return problems;
        foreach (var (form, text) in texts.Index())
        {
            problems.AddRange(CheckLength(source, entry, text, form));
            if (SystemTemplate.LengthProblem(source.Message, text.Skeleton) is { } question) problems.Add(EntryProblem.Error("V-09", form, question));
            problems.AddRange(_typography.Check(source, entry, text, form));
            problems.AddRange(_glossary.Check(source, text, form));
            if (source.Message.Mnemonics.Count > 0 && AccessKeyRules.Problem(_language, source, text, k => IsTaken(source.Message, k)) is { } key) problems.Add(EntryProblem.Error("V-10", form, key));
            if (source.Message.Role == TypedWords.Role && TypedWords.Problem(source.Message, text.Raw, source.Main.Raw, _language) is { } word) problems.Add(EntryProblem.Error("V-18", form, word));
            if (source.Message.Role == "proposedName" && ProposedNames.Problem(_measure, source.Message, text) is { } name) problems.Add(EntryProblem.Error("V-20", form, name));
        }
        problems.AddRange(_glossary.CheckTerms(source, entry, texts));
        if (!errorsOnly) problems.AddRange(_script.Check(source, entry, texts));
        return problems;
    }

    /// <summary>The rows of the files that are wider than their limit on purpose, with the cells that each takes.</summary>
    public IEnumerable<(TranslatedEntry Entry, int Cells, string Reason)> WidthExceptions(Func<string, bool> selected) =>
        from entry in translations.Entries
        where entry.State != EntryState.Missing && selected(entry.Source.Message.Catalog.Component)
        from reason in entry.Entry.CommentsWith(WidthException).Take(1)
        select (entry, entry.Texts.Max(t => _measure.Cells(entry.Source.Message, t) ?? 0), reason);

    private IEnumerable<EntryProblem> CheckForm(SourceEntry source, MessageText text, int form)
    {
        if (CharacterRules.Forbidden(text.Raw) is { } forbidden) yield return EntryProblem.Error("V-07", form, forbidden);
        if (text.Problem is { } problem)
        {
            yield return EntryProblem.Error("V-05", form, problem);
            yield break;
        }
        var wrong = _language.RightToLeft ? PartKind.RightToLeft : PartKind.LeftToRight;
        if (text.Parts.Any(p => p.Kind == wrong))
            yield return EntryProblem.Error("V-05", form, _language.RightToLeft ? "“{rtl:…}” stands only in the catalog of a left-to-right language" : "“{ltr:…}” stands only in the catalog of a right-to-left language");
        if (PlaceholderCheck.Problem(source, text, source.IsPlural && _hasOneNumber[form]) is { } placeholder) yield return EntryProblem.Error("V-04", form, placeholder);
        bool isHint = source.Message.Role == "hint";
        if (CharacterRules.WhiteSpace(text.Skeleton, isHint) is { } space) yield return EntryProblem.Error("V-08", form, space);
        else if (text.Skeleton.Count(c => c == '\n') is var breaks && source.Main.Skeleton.Count(c => c == '\n') is var english && breaks != english)
            yield return EntryProblem.Error("V-08", form, string.Create(CultureInfo.InvariantCulture, $"the text has {breaks} line breaks, the English one {english}"));
        else if (isHint && HintRow.Problem(source.Main, text) is { } row) yield return EntryProblem.Error("V-08", form, row);
    }

    private IEnumerable<EntryProblem> CheckLength(SourceEntry source, PoEntry entry, MessageText text, int form)
    {
        var message = source.Message;
        if (_measure.Longest(message, text) is not { } longest) yield break;
        int most = message.Max ?? MostTimes * (_measure.Longest(message, source.Main)?.Length ?? int.MaxValue / 8) + MostMore;
        if (longest.Length > most)
            yield return EntryProblem.ErrorInReviewed("V-09", form, string.Create(CultureInfo.InvariantCulture, $"the text has {longest.Length} characters with its placeholders at their longest; the most is {most}"));
        if (_measure.Cells(message, text) is not { } width) yield break;
        if ((source.Step ?? message.Steps) == message.Steps && _english.WidthLimit(message) is { } cells && width > cells && !entry.CommentsWith(WidthException).Any(r => r.Length > 0))
            yield return EntryProblem.ErrorInReviewed("V-09", form, string.Create(CultureInfo.InvariantCulture,
                $"the text takes {width} cells of a terminal with its placeholders at their longest; the most is {cells}, or the comment “# {WidthException} <reason>” says why it is wider"));
        if (source.Step > 1 && translations.Find(message.Id + SourceEntry.KeyOf(source.Member, source.Step - 1)) is { State: not EntryState.Missing } before
            && form < before.Texts.Count && _measure.Cells(message, before.Texts[form]) is { } wider && width > wider)
            yield return EntryProblem.ErrorInReviewed("V-09", form, string.Create(CultureInfo.InvariantCulture, $"the step takes {width} cells of a terminal, more than the {wider} of the step before it"));
    }

    private void CheckHeader(TranslationFile file, List<TranslationFinding> found)
    {
        if (file.Po.Header is not { } header)
        {
            Error(0, "the file has no header");
            return;
        }
        string name = PoWriter.NameOf(_language);
        if (header["Language"] != name) Error(header.Line, $"“Language” of the header is {Findings.Quote(header["Language"] ?? "")}, not {Findings.Quote(name)}");
        if (WithoutSpaces(header["Plural-Forms"]) != WithoutSpaces(_language.PoPluralForms))
            Error(header.Line, $"“Plural-Forms” of the header is {Findings.Quote(header["Plural-Forms"] ?? "")}, not {Findings.Quote(_language.PoPluralForms)} as in {Repository.Languages}");

        void Error(int line, string message) => found.Add(new(new Finding(file.Source.Path, line + 1, 1, FindingLevel.Error, "V-02", message), null));
        static string WithoutSpaces(string? text) => string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c))).TrimEnd(';');
    }

    // A whole file without entries is one finding.
    private void CheckCompleteness(Func<string, bool> selected, List<TranslationFinding> found)
    {
        foreach (var catalog in set.Translated.Where(c => selected(c.Component)))
        {
            var missing = catalog.Messages.SelectMany(set.EntriesOf).Where(e => translations.Find(e.Id) is null).Select(e => e.Id).ToList();
            if (missing.Count == 0) continue;
            string message = missing.Count == 1 ? $"{missing[0]} has no entry" : string.Create(CultureInfo.InvariantCulture, $"{missing.Count} English texts have no entry, the first is {missing[0]}");
            found.Add(new(new Finding(TranslationFile.PathOf(_language.Id, catalog.Component, catalog.Area), 1, 1, FindingLevel.Error, "V-03", $"{message}; run {ToolMain.Name} sync"), null));
        }
    }

    private bool IsTaken(SourceMessage message, char key) => message.Mnemonics.Any(g => _accessKeys.Value[(message.Catalog.Component, g, key)].Any(id => id != message.Id));

    /// <summary>The access keys of a language's texts that belong to a group.</summary>
    public static IEnumerable<KeyedText<TranslatedEntry>> AccessKeysOf(TranslationSet translations) =>
        from entry in translations.Entries
        where entry.State != EntryState.Missing && entry.Source.Message.Mnemonics.Count > 0
        from text in entry.Texts
        from key in AccessKeyMarker.KeysOf(text.Raw)
        select new KeyedText<TranslatedEntry>(entry, entry.Source.Message, entry.Source.Member, key);

    private static int LineOf(PoEntry entry, EntryProblem? problem) => (problem?.Form ?? 0) is var form && form < entry.TextLines.Count ? entry.TextLines[form] : entry.Line;
}
