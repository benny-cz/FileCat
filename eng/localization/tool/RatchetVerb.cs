namespace FileCat.Localization.Tool;

/// <summary>
/// <c>ratchet</c>: holds what <c>check</c> has counted against the record. A converted file has no finding any more, and no
/// project declares more strings technical than its record allows. What other files have left is printed and never fails.
/// </summary>
internal static class RatchetVerb
{
    public static Verb Verb { get; } = new("ratchet", "[--counts <file>] [--update] [--merge <ratchet.json of the other branch>]", ["--counts", "--merge"], ["--update"], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var record = Read(repository, repository.Full(Repository.Ratchet), findings) is { } file ? RatchetFile.Read(file, parts, findings) : null;
        var counts = Read(repository, options.One("--counts") ?? repository.Full(CountsFile.DefaultPath), findings) is { } counted ? CountsFile.Read(counted, findings) : null;
        var other = options.One("--merge") is not { } branch ? null : Read(repository, branch, findings) is { } theirs ? RatchetFile.Read(theirs, parts, findings) : null;
        if (findings.Errors > 0 || record is null || counts is null) return ToolMain.Report(findings, output);

        if (other is not null) record = record.MergedWith(other);
        if (options.Has("--update")) record = record.Updated(counts);
        if (other is not null || options.Has("--update")) Generated.WriteIfChanged(repository.Full(Repository.Ratchet), record.ToString());

        foreach (var (path, rules) in counts.Files)
            if (record.IsConverted(path, parts))
                findings.Error(path, RatchetFile.Rule, $"the file is converted and has {rules.Values.Sum()} findings ({string.Join(", ", rules.Select(r => $"{r.Key} {r.Value}"))}); {ToolMain.Name} check names their places");
        foreach (var (project, count) in counts.Projects)
        {
            var known = record.Projects.GetValueOrDefault(project);
            output.WriteLine($"{project}: {count.Findings} findings{Difference(count.Findings, known?.Findings)}, {count.Exemptions} exemptions{Difference(count.Exemptions, known?.Exemptions)}");
            if (count.Exemptions > (known?.Exemptions ?? 0))
                findings.Error(Repository.Ratchet, RatchetFile.Rule, $"{project} has {count.Exemptions} exemptions and the record allows {known?.Exemptions ?? 0}; whoever adds one raises the record by hand and gives the reason");
        }
        return ToolMain.Report(findings, output);
    }

    private static string Difference(int count, int? record) => record switch
    {
        null => " (no record)",
        _ when count == record => "",
        _ => $" (record {record})",
    };

    private static SourceText? Read(Repository repository, string path, Findings findings)
    {
        string name = repository.Relative(Path.GetFullPath(path));
        if (File.Exists(path)) return SourceText.Of(name, File.ReadAllBytes(path), findings);
        findings.Error(name, "V-02", "the file is missing");
        return null;
    }
}
