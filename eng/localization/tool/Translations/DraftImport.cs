using System.Globalization;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>draft import</c>: writes what a drafter has made of batches into the translation files (<c>TRANSLATION_GUIDE.md</c>
/// §7.4). It takes only what the language still needs as it was exported, so results can be imported again at any time.
/// </summary>
internal static class DraftImport
{
    /// <summary>The comment that says who drafted a text, when, and with which glossary.</summary>
    public const string MachineDraft = "Machine draft:";

    private const string LanguageOption = "--language", Model = "--model", Date = "--date";

    public static Verb Verb { get; } = new("draft import", $"{LanguageOption} <id> {Model} <name> [{Date} <YYYY-MM-DD>] <result file>…", [LanguageOption, Model, Date], [], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        string id = options.Needed(LanguageOption), model = options.Needed(Model), date = options.One(Date) ?? ReviewLedger.Today;
        if (options.Plain.Count == 0) throw new UsageException("draft import needs the files with the results");
        if (!ReviewLedger.IsDate(date)) throw new UsageException($"{Date} is no date like {ReviewLedger.Today}: {date}");
        if (model.Any(char.IsControl)) throw new UsageException($"{Model} has a tab or a line break");

        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var language = TranslationSet.Named(set.Languages, id);
        var translations = TranslationSet.Read(repository, set, language, _ => true, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        // One wrong file stops all of them: nobody then has to find out which texts came from a wrong result.
        var results = options.Plain.Select(path => DraftResult.Read(repository, path, id, findings)).ToList();
        foreach (var twice in results.OfType<DraftResult>().SelectMany(r => r.Entries.Values).GroupBy(e => e.Id).Where(e => e.Count() > 1))
            findings.Error(twice.Last().Source, twice.Last().Offset, DraftBatch.Rule, $"two of the results have the entry {twice.Key}");
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var (spacing, terms) = (new Spacing(language, set.Glossary), new TermFinder(set.Glossary));
        var drafts = new Dictionary<string, PoEntry>(StringComparer.Ordinal);
        int unchanged = 0, skipped = 0, refused = 0;
        foreach (var result in results.OfType<DraftResult>())
            foreach (var exported in result.Batch.Entries)
            {
                if (!result.Entries.TryGetValue(exported.Id, out var drafted) || drafted.Translation is null)
                {
                    var (source, offset) = drafted is null ? (result.Source, 0) : (drafted.Source, drafted.Offset);
                    findings.Error(source, offset, DraftBatch.Rule, $"{exported.Id}: the result has no translation");
                    refused++;
                }
                else if (translations.Find(exported.Id) is not { IsInStep: true } entry || entry.Source.Contract != exported.Source)
                    Skip(drafted, "the English text is another one now; export the entry again");
                else if (entry.State == EntryState.Reviewed) Skip(drafted, "a reviewer has approved the present text");
                else if (Problem(entry.Source, language, drafted.Translation) is { } problem)
                {
                    findings.Error(drafted.Source, drafted.Translation.Offset, DraftBatch.Rule, $"{exported.Id}: {problem}");
                    refused++;
                }
                else if (Draft(entry, drafted, result.Batch) is var draft && entry.State == EntryState.Draft && draft.Texts.SequenceEqual(entry.Entry.Texts)) unchanged++;
                else if (DraftBatch.PriorOf(entry) != exported.Prior) Skip(drafted, "the entry has changed since the export; export it again");
                else drafts.Add(exported.Id, draft);
            }

        // The rules see each text among those that come with it: two of them can claim one access key.
        var judged = new TranslationRules(set, translations.With(set, drafts.Values, translations.Ledger), terms).FindingsOf(drafts.Keys);
        foreach (var finding in judged.SelectMany(f => f)) findings.Add(finding);
        var good = translations.With(set, drafts.Values.Where(d => judged[d.Id].All(f => f.Level != FindingLevel.Error)), translations.Ledger);
        int written = drafts.Keys.Count(d => judged[d].All(f => f.Level != FindingLevel.Error));
        var files = good.Files.Zip(translations.Files).Where(f => !f.First.Po.Entries.SequenceEqual(f.Second.Po.Entries)).Select(f => (f.Second.Source.Path, (SourceText?)f.Second.Source, PoWriter.Write(f.First.Po))).ToList();
        if (!repository.Replace(files, DraftBatch.Rule, findings, output)) return ToolMain.Report(findings, output);
        WriteTerms(repository, id, [.. results.OfType<DraftResult>().SelectMany(r => r.NewTerms)], output);
        findings.WriteTo(output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{written} drafts written, {unchanged} unchanged, {skipped} skipped, {refused + drafts.Count - written} refused; {findings.Summary}"));
        return findings.Errors == 0 ? ToolMain.Success : ToolMain.CheckFailed;

        void Skip(DraftedEntry drafted, string reason)
        {
            findings.Warning(drafted.Source, drafted.Offset, DraftBatch.Rule, $"{drafted.Id} is left as it is: {reason}");
            skipped++;
        }

        PoEntry Draft(TranslatedEntry entry, DraftedEntry drafted, DraftBatch batch) => entry.Entry with
        {
            Texts = [.. TextsOf(entry.Source, language, drafted.Translation!).Select(t => spacing.WithDirectives(spacing.Normalize(entry.Source.Message, WorkFile.Composed(t))))],
            Flags = EntryNotes.Flags(entry.Source, isFuzzy: true),
            Previous = null,
            Comments =
            [
                $"{MachineDraft} {model}, {date}, glossary {batch.Glossary}",
                .. drafted.Note is { } note ? [$"{TranslatorNote.Draft} {note}"] : Array.Empty<string>(),
                .. drafted.IsSameAsEnglish ? [ScriptRules.SameAsEnglish] : Array.Empty<string>(),
                .. drafted.GlossaryExceptions.Select(t => $"{GlossaryRules.Exception} {t}"),
                .. drafted.WidthException is { } reason ? [$"{TranslationRules.WidthException} {reason}"] : Array.Empty<string>(),
                .. entry.Entry.Comments.Where(c => !IsOfDraft(c)),
            ],
        };
    }

    /// <summary>The comment came with a text that another one replaces now.</summary>
    private static bool IsOfDraft(string comment) => comment == ScriptRules.SameAsEnglish
        || new[] { MachineDraft, TranslatorNote.Draft, GlossaryRules.Exception, TranslationRules.WidthException }.Any(s => comment.StartsWith(s, StringComparison.Ordinal));

    /// <summary>Why a translation does not have the form that the entry asks for, or null.</summary>
    private static string? Problem(SourceEntry source, Language language, JsonValue translation)
    {
        if (!source.IsPlural) return translation.Kind != JsonKind.String ? "the translation is not a text" : translation.Text.Length == 0 ? "the translation is empty" : null;
        if (translation.Kind != JsonKind.Object) return $"the translation is not an object with the plural forms {string.Join(", ", language.Plural)}";
        if (translation.Members.FirstOrDefault(m => !language.Plural.Contains(m.Name)) is { Name: { } other }) return $"the language has no plural form {Findings.Quote(other)}, only {string.Join(", ", language.Plural)}";
        return language.Plural.FirstOrDefault(c => translation[c] is not { Kind: JsonKind.String, Text.Length: > 0 }) is { } missing ? $"the plural form {missing} has no text" : null;
    }

    private static IEnumerable<string> TextsOf(SourceEntry source, Language language, JsonValue translation) => source.IsPlural ? language.Plural.Select(c => translation[c]!.Text) : [translation.Text];

    /// <summary>Adds the words that drafters had to choose to the language's list, from which a person takes them into the glossary.</summary>
    private static void WriteTerms(Repository repository, string language, IReadOnlyList<NewTerm> terms, TextWriter output)
    {
        string path = $"artifacts/l10n/draft/{language}/new-terms.json";
        var findings = new Findings();
        var known = (repository.Has(path) ? repository.ReadJson(path, findings).Root?["terms"]?.Items ?? [] : []).Select(t => new NewTerm(t["en"]?.Text ?? "", t["form"]?.Text ?? "", t["note"]?.Text ?? "")).ToList();
        var all = known.Concat(terms).DistinctBy(t => (t.English, t.Form)).OrderBy(t => t.English, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.English, StringComparer.Ordinal).ThenBy(t => t.Form, StringComparer.Ordinal).ToList();
        if (all.Count == known.Count) return;
        repository.Write(path, JsonText.File(new JsonObject
        {
            ["version"] = DraftBatch.Version,
            ["language"] = language,
            ["terms"] = new JsonArray([.. all.Select(t => new JsonObject { ["en"] = t.English, ["form"] = t.Form, ["note"] = t.Note })]),
        }), output);
    }
}
