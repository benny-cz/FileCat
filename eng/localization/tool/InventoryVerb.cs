using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>inventory</c>: reports on the texts of the product (<c>CONVERSION_RULES.md</c> §8.6), each in a file of its own under
/// <c>artifacts/l10n/inventory</c>. <c>--areas</c> divides the areas that are too large, in <c>parts.json</c>.
/// </summary>
internal static class InventoryVerb
{
    private const string Folder = "artifacts/l10n/inventory";
    private const string AreasSwitch = "--areas";
    private const string SummarySwitch = "--summary";

    // The option of each report is the name of its file.
    private static readonly (string Name, Func<Repository, ProductScan, IReadOnlyList<FileReport>, IEnumerable<string[]>> Rows)[] s_reports =
    [
        ("units", (_, _, files) => Reports.Units(files)),
        ("sinks", (_, _, files) => Reports.Sinks(files)),
        ("text-flow", (_, scan, files) => CodeReports.TextFlow(scan, files)),
        ("plural-nouns", (_, scan, files) => CodeReports.PluralNouns(scan, files)),
        ("keys", (_, scan, files) => CodeReports.Keys(scan, files)),
        ("tests", (repository, _, files) => CodeReports.Tests(repository, files)),
    ];

    private static readonly string[] s_switches = [SummarySwitch, .. s_reports.Select(r => "--" + r.Name), AreasSwitch];

    public static Verb Verb { get; } = new("inventory", $"[{FileSelection.PartOption} <part> | {FileSelection.FilesOption} <glob>…] {string.Join(' ', s_switches.Select(s => $"[{s}]"))}",
        [FileSelection.PartOption, FileSelection.FilesOption], s_switches, Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        var asked = s_reports.Where(r => options.Has("--" + r.Name)).ToArray();
        if (!s_switches.Any(options.Has)) throw new UsageException("inventory needs the name of a report");
        var findings = new Findings();
        var parts = PartsFile.Read(repository, findings);
        var selection = FileSelection.Of(options, parts);
        var scan = ProductScan.Read(repository, findings);
        if (scan is null || findings.Errors > 0) return ToolMain.Report(findings, output);

        if (options.Has(AreasSwitch) && Generated.WriteIfChanged(repository.Full(Repository.Parts), JsonText.File(AreaSplit.Of(parts, scan.Files).ToJson())))
            output.WriteLine($"written: {Repository.Parts}");
        var files = scan.Files.Where(f => selection.Contains(f.Path)).ToArray();
        string folder = selection.Part is { } part ? $"{Folder}/{part.Id}" : Folder;
        Directory.CreateDirectory(repository.Full(folder));
        if (options.Has(SummarySwitch))
        {
            File.WriteAllText(repository.Full($"{folder}/summary.md"), SummaryReport.Write(scan, parts, files));
            output.WriteLine($"written: {folder}/summary.md");
        }
        foreach (var (name, rows) in asked)
        {
            string path = $"{folder}/{name}.tsv";
            int count = -1; // the header
            using (var file = new StreamWriter(repository.Full(path), append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { NewLine = "\n" })
                foreach (var row in rows(repository, scan, files))
                {
                    file.WriteLine(string.Join('\t', row.Select(Escape)));
                    count++;
                }
            output.WriteLine($"written: {path}, {count} rows");
        }
        return ToolMain.Report(findings, output);
    }

    /// <summary>A field stays on its line: a tab, a line break and a backslash in it are written as in C#.</summary>
    private static string Escape(string field) =>
        field.AsSpan().IndexOfAny("\\\t\r\n") < 0 ? field
            : field.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
