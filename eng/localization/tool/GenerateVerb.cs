namespace FileCat.Localization.Tool;

/// <summary>
/// <c>generate</c>: the accessor file of every source catalog. It writes the files that differ, removes those whose catalog
/// is gone, and prints their names; <c>--check</c> writes nothing and fails instead. Both refuse a linked source that uses an
/// area which its other project does not have (<see cref="LinkedSources"/>).
/// </summary>
internal static class GenerateVerb
{
    private const string CheckSwitch = "--check";

    public static Verb Verb { get; } = new("generate", $"[{CheckSwitch}]", [], [CheckSwitch], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"generate takes no argument {options.Plain[0]}");
        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var rules = set.Rules(findings);
        var catalogs = set.ComponentsWithCode.SelectMany(set.CatalogsOf).ToList();
        foreach (var catalog in catalogs) rules.Check(catalog);
        IReadOnlyList<(string Path, string? Text)> outdated =
            findings.Errors > 0 ? [] : Generated.OutdatedAccessors(repository, catalogs, set.ComponentsWithCode.Select(c => set.MessagesFolder(c)!));
        if (options.Has(CheckSwitch)) Generated.ReportOutdated(outdated, findings);
        else
            foreach (var (path, text) in outdated)
            {
                if (text is null) File.Delete(repository.Full(path));
                else File.WriteAllText(repository.Full(path), text);
                output.WriteLine($"{(text is null ? "removed" : "written")}: {path}");
            }
        LinkedSources.Check(repository, catalogs, findings);

        return ToolMain.Report(findings, output);
    }
}
