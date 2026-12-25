using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary><c>validate</c>: every rule of <c>CATALOG_FORMAT.md</c> §8 over the files of the repository.</summary>
internal static class ValidateVerb
{
    private const string Component = "--component";
    private const string LanguageOption = "--language";
    private const string SourceOnly = "--source-only";
    private const string ReviewedOnly = "--reviewed-only";
    private const string WidthExceptions = "--width-exceptions";
    private const string Release = "--release";
    private const string Promotion = "--promotion";

    public static Verb Verb { get; } = new("validate",
        $"[{Component} <name>]… [{LanguageOption} <id>]… [{SourceOnly} | {Release} | {Promotion}] [{ReviewedOnly}] [{WidthExceptions} <file>]",
        [Component, LanguageOption, WidthExceptions], [SourceOnly, ReviewedOnly, Release, Promotion], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"validate takes no argument {options.Plain[0]}");
        var (components, languages) = (options.All(Component), options.All(LanguageOption));
        string? exceptions = options.One(WidthExceptions);
        if (exceptions is not null && languages.Count != 1) throw new UsageException($"{WidthExceptions} needs one {LanguageOption}");
        var (isRelease, isPromotion) = (options.Has(Release), options.Has(Promotion));
        if (isPromotion && (isRelease || languages.Count == 0)) throw new UsageException(isRelease ? $"{Release} and {Promotion} are given together" : $"{Promotion} needs the {LanguageOption} that is to be a reviewed one");
        if ((isRelease || isPromotion) && (components.Count > 0 || options.Has(SourceOnly))) throw new UsageException($"{(isRelease ? Release : Promotion)} is about whole languages");

        var findings = new Findings();
        var set = SourceSet.Read(repository, IsSelected, findings);
        foreach (string component in components)
            if (!Repository.Components.ContainsKey(component) && set.Parts.ExtraComponents.All(e => e.Component != component))
                throw new UsageException($"there is no component {component}");
        foreach (string language in languages) TranslationSet.Named(set.Languages, language);

        set.Languages?.CheckPluralForms();
        var rules = set.Rules(findings);
        foreach (var component in set.Catalogs.Where(c => IsSelected(c.Component)).GroupBy(c => c.Component))
        {
            foreach (var catalog in component) rules.Check(catalog);
            rules.CheckAccessKeys(component);
            if (component.Key == SetupVerb.Component) rules.CheckInstallerNames(component);
        }

        // The translations of a text that is wrong itself cannot be judged.
        LanguageTexts? texts = null;
        IReadOnlyList<TranslationFinding> translated = [];
        if (findings.Errors == 0 && !options.Has(SourceOnly))
        {
            CheckFolders(repository, set, findings);
            texts = LanguageTexts.Read(repository, set, TranslationSet.Translated(set.Languages).Where(l => languages.Count == 0 || languages.Contains(l.Id)), IsSelected, findings);
            translated = texts.Check(IsSelected, errorsOnly: false);
            foreach (var files in texts.Files) SecondPassLedger.Read(repository, files.Language.Id, findings);
            if (components.Count == 0)
                foreach (var files in texts.Files.Where(f => isPromotion || f.Language.State == LanguageState.Reviewed))
                    translated = [.. translated, .. StateRules.Check(repository, set, files, isPromotion, isRelease || isPromotion ? FindingLevel.Error : FindingLevel.Warning).Select(f => new TranslationFinding(f, null))];
        }
        // Rule V-19 reads the compiled form, which only sound texts have.
        if (findings.Errors == 0 && !translated.Any(t => t.Finding is { Level: FindingLevel.Error, Rule: not StateRules.Rule }))
            foreach (string component in set.ComponentsWithCode.Where(IsSelected))
                ComponentCompiler.Compile(set, component, [.. set.CatalogsOf(component)], BuildFlavor.Test, IndexWriter.DefaultCatalogClass(component), findings, texts is null ? null : texts.Of);

        if (exceptions is not null && texts is not null) WriteExceptions(repository, exceptions, set, texts.Files[0], IsSelected, output);
        bool reviewedOnly = options.Has(ReviewedOnly) && findings.Errors == 0;
        var shown = reviewedOnly ? new Findings() : findings;
        foreach (var (finding, entry) in translated)
            if (!reviewedOnly || entry?.State == EntryState.Reviewed) shown.Add(finding);
        shown.WriteTo(output);
        int unapproved = shown.All.Count(f => f.Rule == "V-13");
        output.WriteLine(unapproved == 0 ? shown.Summary : string.Create(CultureInfo.InvariantCulture, $"{shown.Summary}; {unapproved} entries without a line of the review ledger count as drafts"));
        return shown.Errors == 0 ? ToolMain.Success : ToolMain.CheckFailed;

        bool IsSelected(string component) => components.Count == 0 || components.Contains(component);
    }

    // The files of a folder that is no component's would never be read.
    private static void CheckFolders(Repository repository, SourceSet set, Findings findings)
    {
        foreach (var language in TranslationSet.Translated(set.Languages))
            foreach (string folder in repository.FoldersIn($"lang/{language.Id}"))
                if (folder.StartsWith(SourceCatalog.ComponentPrefix, StringComparison.Ordinal) && !Repository.Components.ContainsKey(folder))
                    findings.Error($"lang/{language.Id}/{folder}", "V-02", $"there is no component {folder}");
    }

    private static void WriteExceptions(Repository repository, string path, SourceSet set, TranslationSet files, Func<string, bool> selected, TextWriter output)
    {
        var rows = new TranslationRules(set, files, new TermFinder(set.Glossary)).WidthExceptions(selected).OrderBy(e => e.Entry.Id, StringComparer.Ordinal);
        repository.Write(repository.Relative(path), TsvFile.Text(rows.Select(r => new[] { r.Entry.Id, r.Cells.ToString(CultureInfo.InvariantCulture), r.Reason })), output);
    }
}
