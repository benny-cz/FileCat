namespace FileCat.Localization.Tool;

/// <summary><c>docs</c>: writes the texts of the catalogs into the tables of the documents that show them; <c>--check</c> writes nothing and fails instead.</summary>
internal static class DocsVerb
{
    private const string CheckSwitch = "--check";

    public static Verb Verb { get; } = new("docs", $"[{CheckSwitch}]", [], [CheckSwitch], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"docs takes no argument {options.Plain[0]}");
        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var tables = DocumentTable.Read(repository, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var outdated = new List<(string Path, string Text)>();
        foreach (var document in tables.GroupBy(t => t.File))
            if (new DocumentWriter(set, document.Key, [.. document], findings).Write(File.ReadAllText(repository.Full(document.Key))) is var (text, line))
            {
                outdated.Add((document.Key, text));
                if (options.Has(CheckSwitch)) findings.Add(new Finding(document.Key, line, 1, FindingLevel.Error, DocumentWriter.Rule, $"the table is not what the catalogs say; run {ToolMain.Name} docs"));
            }
        if (!options.Has(CheckSwitch) && findings.Errors == 0) // a document that cannot be written stops all of them
            foreach (var (path, text) in outdated) repository.Write(path, text, output);
        return ToolMain.Report(findings, output);
    }
}
