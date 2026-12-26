namespace FileCat.Localization.Tool;

/// <summary>
/// <c>check</c>: the analyzer of <c>CONVERSION_RULES.md</c> §9 over the product's source. It fails for a finding in a file that
/// is converted, or in the part that the command line names. Every other file's findings are counted.
/// </summary>
internal static class CheckVerb
{
    public static Verb Verb { get; } = new("check", "[--package <part>] [--counts <file>] [--markers] [--all]", [FileSelection.PartOption, "--counts"], ["--markers", "--all"], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var selection = FileSelection.Of(options, parts);
        var (record, _) = repository.ReadJson(Repository.Ratchet, findings);
        var ratchet = record is null ? null : RatchetFile.Read(record, parts, findings);
        var scan = ProductScan.Read(repository, findings);
        if (scan is null || ratchet is null || findings.Errors > 0) return ToolMain.Report(findings, output);

        if (options.One("--counts") is { } counts)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(counts))!);
            File.WriteAllText(counts, CountsFile.Write(scan.Files));
        }
        var files = scan.Files.Where(f => selection.Contains(f.Path)).ToArray();
        foreach (var file in files)
        {
            bool isEnforced = !selection.IsAll || ratchet.IsConverted(file.Path, parts);
            foreach (var finding in file.Findings.All)
                if (isEnforced || !CountsFile.IsCounted(finding)) findings.Add(finding);
                else if (options.Has("--all")) findings.Add(finding with { Level = FindingLevel.Note });
        }
        if (options.Has("--markers"))
            foreach (var file in files)
                foreach (var marker in file.Markers)
                    output.WriteLine(new Finding(file.Path, marker.Line, 1, FindingLevel.Note, Marker.Rule, $"{marker.Kind}: {marker.Reason}"));
        foreach (var project in files.GroupBy(f => f.Project).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var rules = project.SelectMany(f => f.Findings.All).Where(CountsFile.IsCounted).GroupBy(f => f.Rule).OrderBy(r => r.Key, StringComparer.Ordinal);
            var kinds = project.SelectMany(f => f.Markers).GroupBy(m => m.Kind).OrderBy(k => k.Key, StringComparer.Ordinal);
            output.WriteLine($"{project.Key}: {rules.Sum(r => r.Count())} findings{List(rules.Select(r => $"{r.Key} {r.Count()}"))}, "
                + $"{project.Sum(f => f.Exemptions)} exemptions{List(kinds.Select(k => $"{k.Key} {k.Count()}"))}");
        }
        return ToolMain.Report(findings, output);
    }

    private static string List(IEnumerable<string> items) => items.Any() ? $" ({string.Join(", ", items)})" : "";
}
