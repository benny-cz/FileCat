namespace FileCat.Localization.Tool;

/// <summary>
/// <c>sync</c>: gives every language an entry for every English text. It writes the files that differ and prints their names;
/// <c>--check</c> writes nothing and fails instead.
/// </summary>
internal static class SyncVerb
{
    private const string CheckSwitch = "--check";
    private const string DropObsolete = "--drop-obsolete";
    private const string Rule = "L10N-SYNC";

    public static Verb Verb { get; } = new("sync", $"[{CheckSwitch}] [{DropObsolete}]", [], [CheckSwitch, DropObsolete], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"sync takes no argument {options.Plain[0]}");
        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var rules = set.Rules(findings);
        foreach (var catalog in set.Catalogs) rules.Check(catalog);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var outdated = TranslationSet.Translated(set.Languages)
            .SelectMany(l => new Synchronizer(repository, set, l).Outdated(options.Has(DropObsolete), findings)).ToList();
        if (options.Has(CheckSwitch))
            foreach (var (path, _) in outdated) findings.Error(path, Rule, $"the file is not what the English texts ask for; run {ToolMain.Name} sync");
        else if (findings.Errors == 0) // a file that cannot be read stops all of them
            foreach (var (path, text) in outdated) repository.Write(path, text, output, keepsMark: false);
        return ToolMain.Report(findings, output);
    }
}
