namespace FileCat.Localization.Tool;

/// <summary>
/// <c>native</c>: the header with the texts of one native program. The build of the program runs it before the compiler, so it
/// prints errors alone, as <c>compile</c> does.
/// </summary>
internal static class NativeVerb
{
    public const string Component = "FileCat.Native";
    private const string Program = "--program", Out = "--out", Rule = "V-02";

    /// <summary>The areas of the programs for Linux and macOS end so; the others are for Windows.</summary>
    private const string ForUnix = "Unix";

    public static Verb Verb { get; } = new("native", $"{Program} <area> {Out} <folder> [{BuildFlavors.TestLanguages}] [{BuildFlavors.EnglishOnly}]",
        [Program, Out], [BuildFlavors.TestLanguages, BuildFlavors.EnglishOnly], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"native takes no argument {options.Plain[0]}");
        string program = options.Needed(Program), folder = options.Needed(Out);
        var findings = new Findings();
        var set = SourceSet.Read(repository, c => c == Component, findings);
        var catalog = PlatformText.Checked(set, Component, a => a == program, findings).FirstOrDefault();
        if (catalog is null && findings.Errors == 0) throw new UsageException($"{Component} has no area {program}");
        if (catalog is not null)
        {
            if (catalog.Messages.Count == 0) findings.Error(catalog.Source.Path, Rule, "a native program needs at least one message");
            foreach (var message in catalog.Messages.Where(m => m.Args.Count > NativeHeader.MostPlaceholders))
                findings.Error(catalog.Source, message.Offset, Rule, $"{message.Id}: a text of a native program has at most {NativeHeader.MostPlaceholders} placeholders");
        }
        if (findings.Errors > 0)
        {
            findings.WriteErrorsTo(output);
            return ToolMain.CheckFailed;
        }
        var languages = Languages(repository, set, catalog!, BuildFlavors.Of(options));
        string header = new NativeHeader(catalog!, isWide: !program.EndsWith(ForUnix, StringComparison.Ordinal)).Write(languages);
        Generated.WriteIfChanged(Path.Combine(folder, NativeHeader.FileName), header);
        return ToolMain.Success;
    }

    /// <summary>
    /// English and the enabled languages that have a text of the program. A text that is missing or breaks a rule is in English:
    /// a program that has something to refuse is built with every other text that it has. <c>validate</c> reports the rule.
    /// </summary>
    private static List<(Language, Func<SourceMessage, MessageText>)> Languages(Repository repository, SourceSet set, SourceCatalog catalog, BuildFlavor flavor)
    {
        var others = ComponentCompiler.Registered(set.Languages!.Languages, flavor).Where(l => l.Enabled && l.State != LanguageState.Source).ToList();
        var texts = LanguageTexts.Read(repository, set, others, c => c == Component, new Findings());
        var wrong = texts.Check(c => c == Component, errorsOnly: true).Where(f => f.Finding.Level == FindingLevel.Error).Select(f => f.Entry).ToHashSet();
        var languages = new List<(Language, Func<SourceMessage, MessageText>)> { (set.English, English) };
        foreach (var language in others)
        {
            var translation = texts.Of(language);
            var files = texts.Files.FirstOrDefault(f => f.Language.Id == language.Id);
            if (catalog.Messages.Any(m => Own(m) is not null)) languages.Add((language, m => Own(m) ?? English(m)));

            MessageText? Own(SourceMessage message) =>
                message.English || files?.Find(message.Id) is { } entry && wrong.Contains(entry) ? null : translation(message, null, null, null)?.Text;
        }
        return languages;

        static MessageText English(SourceMessage message) => message.Variants[0].Text;
    }
}
