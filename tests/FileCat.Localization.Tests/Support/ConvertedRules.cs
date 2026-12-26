using System.Globalization;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tests.Support;

/// <summary>
/// The product with the files of <c>Fixtures/rewrite</c>, one for each rule of conversion, after <c>rewrite</c> and after a
/// person accepted every proposal but those for names, which get a marker.
/// </summary>
public sealed partial class ConvertedRules : IDisposable
{
    // The rule for the terminal's rows needs the terminal.
    private const string InTerminal = "C15", Folder = "Rules";

    private static readonly string s_source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "rewrite");

    private readonly ProductFixture _product = new();

    public ConvertedRules()
    {
        foreach (string file in Directory.EnumerateFiles(s_source, "*.before.*"))
        {
            string name = Path.GetFileName(file).Replace(".before", "").Replace(".txt", "");
            _product.WriteWhole($"{Folder}/{name}", File.ReadAllText(file), ProjectOf(name));
        }
        _product.Files.Commit();
        Report = Rewrite();
        string[] accepted = [.. ProposalOfReport.Matches(Report).Where(p => p.Groups[2].Value is not ("C-08" or "C-09")).Select(p => p.Groups[1].Value)];
        var acceptance = _product.Accept(accepted);
        Assert.Contains($"{accepted.Length} of {accepted.Length} proposals converted, and 0 statements after them", acceptance.Output);
        Assert.Equal(0, acceptance.ExitCode);
        _product.BuildAll();
    }

    /// <summary>What <c>rewrite</c> reported on the files as they were.</summary>
    public string Report { get; }

    /// <summary>Runs <c>rewrite</c> on the files and returns its report.</summary>
    public string Rewrite() => _product.Rewrite($"src/{ProductFixture.App}/{Folder}/*", $"src/{ProductFixture.Terminal}/{Folder}/*").Report;

    /// <summary>The files and catalogs as they are now, by their paths.</summary>
    public IReadOnlyDictionary<string, string> State() => new[] { ProductFixture.App, ProductFixture.Terminal }.SelectMany(p => new[] { Folder, "Messages" }.Select(f => _product.Files.Full($"src/{p}/{f}")))
        .Where(Directory.Exists).SelectMany(Directory.EnumerateFiles).ToDictionary(f => Path.GetRelativePath(_product.Files.Root, f), File.ReadAllText);

    /// <summary>
    /// Asserts how many statements of the rule's file the rewriter converted, proposed and left to a person, and that the file
    /// and its catalog are now those of the fixture.
    /// </summary>
    public void Check(string rule, int converted, int proposals = 0, int byHand = 0)
    {
        string after = Directory.EnumerateFiles(s_source, $"{rule}.after.*").Single(), name = Path.GetFileName(after).Replace(".after", "").Replace(".txt", "");
        string project = ProjectOf(name), path = $"src/{project}/{Folder}/{name}", catalog = $"src/{project}/Messages/{rule}.messages.json", expected = Path.Combine(s_source, $"{rule}.messages.json");
        Assert.Equal(File.ReadAllText(after).ReplaceLineEndings("\n"), File.ReadAllText(_product.Files.Full(path)).ReplaceLineEndings("\n"));
        Assert.Equal(File.Exists(expected) ? File.ReadAllText(expected) : "", File.Exists(_product.Files.Full(catalog)) ? File.ReadAllText(_product.Files.Full(catalog)) : "");
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"| {path} | {converted} | {proposals} | {byHand} |"), Report.Split('\n'));
    }

    public void Dispose() => _product.Dispose();

    private static string ProjectOf(string file) => file.StartsWith(InTerminal, StringComparison.Ordinal) ? ProductFixture.Terminal : ProductFixture.App;

    [GeneratedRegex(@"^\*\*(\d+)\.\*\* \S+ — (C-\d\d)", RegexOptions.Multiline)]
    private static partial Regex ProposalOfReport { get; }
}
