namespace FileCat.Localization.Tool;

/// <summary>
/// <c>pseudo</c>: writes the texts of the pseudo-languages as translation files, for a person who wants to read them. A build
/// makes the same texts itself.
/// </summary>
internal static class PseudoVerb
{
    private const string Out = "--out", LanguageOption = "--language";

    public static Verb Verb { get; } = new("pseudo", $"{Out} <folder> [{LanguageOption} <id>]…", [Out, LanguageOption], [], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"pseudo takes no argument {options.Plain[0]}");
        string folder = options.One(Out) ?? throw new UsageException($"pseudo needs {Out}");
        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var rules = set.Rules(findings);
        foreach (var catalog in set.Catalogs) rules.Check(catalog);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var all = set.Languages!.Languages.Where(l => l.Pseudo is not null).ToList();
        foreach (string id in options.All(LanguageOption))
            if (all.All(l => l.Id != id)) throw new UsageException($"there is no pseudo-language {id}");
        foreach (var language in all.Where(l => options.All(LanguageOption) is not { Count: > 0 } ids || ids.Contains(l.Id)))
        {
            var (texts, notes) = (new PseudoTexts(set, language), new EntryNotes(set, language));
            foreach (var catalog in set.Translated.Where(c => c.Messages.Any(m => !m.English)))
            {
                var file = new PoFile
                {
                    Header = PoWriter.HeaderOf(language, catalog.Component, catalog.Area, old: null),
                    Entries = [.. catalog.Messages.SelectMany(set.EntriesOf).OrderBy(e => e.Id, StringComparer.Ordinal).Select(Entry)],
                };
                repository.Write(repository.Relative(Path.Combine(folder, language.Id, catalog.Component, catalog.Area + PoFile.Ending)), PoWriter.Write(file), output);
            }

            PoEntry Entry(SourceEntry source) => new()
            {
                Id = source.Id,
                English = source.English,
                Texts = source.IsPlural ? [.. language.Plural.Select(c => TextOf(source, c))] : [TextOf(source, category: null)],
                Extracted = notes.Comments(source),
                Flags = EntryNotes.Flags(source, isFuzzy: false),
            };

            string TextOf(SourceEntry source, string? category) => texts.Text(source.Message, source.Member, category, source.Step)!.Value.Text.Raw;
        }
        return ToolMain.Success;
    }
}
