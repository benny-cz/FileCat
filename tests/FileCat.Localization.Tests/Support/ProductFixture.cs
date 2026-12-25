extern alias tool;

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tests.Support;

/// <summary>
/// A repository with a little product for the verbs that read code. Its projects are never built: their compiler arguments are
/// written here, as the build of the real ones writes them. Avalonia's types are stubs in <c>Stubs.cs</c>. Of FileCat.Core it has
/// the table of commands; the other projects use the real assembly.
/// </summary>
public sealed partial class ProductFixture : IDisposable
{
    public const string App = "FileCat.App", Terminal = "FileCat.Terminal";
    private const string Core = "FileCat.Core";

    /// <summary>The file that <see cref="Check"/> writes.</summary>
    public const string CheckedPath = $"src/{App}/{CheckedFile}";
    public const string Positions = "eng/localization/positions.json", Parts = "eng/localization/parts.json", Ratchet = "eng/localization/ratchet.json";

    private const string CheckedFile = "Checked.cs", ReportName = "report.md";
    private const string Usings = "using Avalonia.Controls; using FileCat.Core.Localization; using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Linq; using System.Text; using System.Text.RegularExpressions;";

    private static readonly Lazy<string[]> s_references = new(() => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll" or $"{Core}.dll" || Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))]);

    private readonly FixtureRepository _files = new();
    private readonly Dictionary<string, SortedSet<string>> _sources = new() { [Core] = [], [App] = [], [Terminal] = [] };

    public ProductFixture()
    {
        // The tool looks for the compiler of the SDK that this file names.
        _files.Write("global.json", File.ReadAllBytes(Path.Combine(tool::FileCat.Localization.Tool.Repository.FindRoot(AppContext.BaseDirectory)!, "global.json")));
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "product");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            _files.Write(Path.GetRelativePath(source, file).Replace(".cs.txt", ".cs"), File.ReadAllBytes(file));
        foreach (string project in _sources.Keys)
        {
            _files.Write($"src/{project}/{project}.csproj", "<Project />");
            _sources[project].UnionWith(Directory.EnumerateFiles(_files.Full($"src/{project}"), "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_files.Full($"src/{project}"), f)));
        }
        BuildAll();
    }

    /// <summary>Writes the accessors of all catalogs and "builds" the projects with the accessors that there are now.</summary>
    public void BuildAll()
    {
        var accessors = Run("generate");
        Assert.True(accessors.ExitCode == 0, string.Join('\n', accessors.Output));
        foreach (string project in _sources.Keys)
        {
            _sources[project].RemoveWhere(s => !File.Exists(_files.Full($"src/{project}/{s}")));
            // The accessors of the core's fixture catalogs are not in the real assembly, and nothing here uses them.
            if (project != Core) _sources[project].UnionWith(Directory.EnumerateFiles(_files.Full($"src/{project}/Messages"), "*.g.cs").Select(f => Path.GetRelativePath(_files.Full($"src/{project}"), f)));
            Build(project);
        }
    }

    internal FixtureRepository Files => _files;

    /// <summary>Writes a file of a project with the usings that the tests need in its first line, and "builds" the project.</summary>
    /// <returns>The path from the repository's root.</returns>
    public string Write(string name, string code, string project = App, string? inNamespace = null)
    {
        WriteWhole(name, $"{Usings} using {project}.Messages; namespace {inNamespace ?? project};\n{code}\n", project);
        return $"src/{project}/{name}";
    }

    /// <summary>Writes a file of a project as it is, and "builds" the project.</summary>
    public void WriteWhole(string name, string text, string project = App)
    {
        _files.Write($"src/{project}/{name}", text);
        if (name.EndsWith(".cs", StringComparison.Ordinal)) _sources[project].Add(name);
        Build(project);
    }

    public void Remove(string name, string project = App)
    {
        File.Delete(_files.Full($"src/{project}/{name}"));
        _sources[project].Remove(name);
        Build(project);
    }

    /// <summary>Writes the arguments that the compiler would get. They are newer than every source then. FileCat.App makes <c>FileCat.dll</c>.</summary>
    public void Build(string project = App, string configuration = "Release") => _files.Write($"src/{project}/obj/Release/net10.0/l10n/csc.rsp",
        $"# Configuration={configuration}\n/noconfig\n/nostdlib+\n/langversion:latest\n/nullable:enable\n/target:library\n/out:obj/{(project == App ? "FileCat" : project)}.dll\n"
            + $"{string.Join('\n', s_references.Value.Where(r => project != Core || Path.GetFileNameWithoutExtension(r) != Core).Select(r => $"/reference:\"{r}\""))}\n"
            + $"{string.Join('\n', _sources[project].Select(s => $"\"{s}\""))}\n");

    internal ToolRun Run(string verb, params string[] options) => FixtureRepository.Run([verb, "--root", _files.Root, .. options]);

    /// <summary>Runs <c>rewrite</c> on some files.</summary>
    /// <returns>The line that counts what became of the statements, and the report.</returns>
    public (string Counts, string Report) Rewrite(params string[] files)
    {
        var run = Run("rewrite", ["--files", .. files, "--report", _files.Full(ReportName)]);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output));
        return (run.Output.Single(l => l.Contains(" by the rules ", StringComparison.Ordinal)), File.ReadAllText(_files.Full(ReportName)));
    }

    /// <summary>Accepts proposals of the last report; the last commit is the state before the conversion.</summary>
    internal ToolRun Accept(params string[] numbers) => Run("rewrite", ["--accept", _files.Full(ReportName), .. numbers, "--base", "HEAD"]);

    /// <summary>Compares a file's code, whatever the line ends of either side.</summary>
    public void HasCode(string path, string expected) => Assert.Equal(expected.ReplaceLineEndings("\n"), CodeOf(path));

    /// <summary>A file's code without the line that <see cref="Write"/> puts before it, and without the directives that the tool adds.</summary>
    private string CodeOf(string path) => string.Join('\n', File.ReadAllText(_files.Full(path)).ReplaceLineEndings("\n").Split('\n').SkipWhile(l => l.StartsWith("using ", StringComparison.Ordinal))).TrimEnd('\n');

    /// <summary>The messages of an area, each with its entry in one line.</summary>
    public IReadOnlyDictionary<string, string> MessagesOf(string area, string project = App) => JsonNode.Parse(File.ReadAllBytes(_files.Full($"src/{project}/Messages/{area}.messages.json")))!["messages"]!.AsObject()
        .ToDictionary(m => m.Key, m => m.Value!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    /// <summary>
    /// Asserts that <c>check</c> reports in some code exactly what the code says: a line that breaks rules names them in a
    /// comment at its end, as in <c>// A-02, A-04</c>.
    /// </summary>
    public void Check(string code, string project = App, string? inNamespace = null)
    {
        string path = Write(CheckedFile, code, project, inNamespace);
        try
        {
            var found = Run("check", "--all").Findings.Where(f => f.File == path).ToLookup(f => f.Line - 1, f => f.Rule);
            string[] lines = code.ReplaceLineEndings("\n").Split('\n');
            Assert.Equal(lines.Select(Expected), lines.Index().Select(l => $"{Code(l.Item)} // {string.Join(", ", found[l.Index + 1].Distinct().Order(StringComparer.Ordinal))}"));
        }
        finally
        {
            Remove(CheckedFile, project);
        }

        static string Expected(string line) => RulesOfLine.Match(line) is { Success: true } rules ? $"{Code(line)} // {rules.Groups[1].Value}" : $"{Code(line)} // ";
        static string Code(string line) => RulesOfLine.Replace(line, "").TrimEnd();
    }

    /// <summary>What a file written by <c>check --counts</c> says of a project.</summary>
    public (int Findings, int Exemptions) CountsOf(string file, string project)
    {
        var count = JsonNode.Parse(File.ReadAllBytes(_files.Full(file)))!["projects"]![project]!;
        return ((int)count["findings"]!, (int)count["exemptions"]!);
    }

    /// <summary>What <c>check</c> counts in a file that is not C#: each text with its rule and line, in the order of the file.</summary>
    internal IReadOnlyList<string> TextsIn(string path, string text)
    {
        _files.Write(path, text);
        try
        {
            return [.. Run("check", "--all").Findings.Where(f => f.File == path).Select(f => $"{f.Rule} {f.Line} {TextOfFinding.Replace(f.Message, "$1")}")];
        }
        finally
        {
            File.Delete(_files.Full(path));
        }
    }

    /// <summary>Changes a list of <c>positions.json</c> until the result is disposed.</summary>
    internal IDisposable With(string list, params JsonNode[] entries)
    {
        byte[] before = File.ReadAllBytes(_files.Full(Positions));
        var file = JsonNode.Parse(before)!.AsObject();
        foreach (var entry in entries) file[list]!.AsArray().Add(entry);
        _files.Write(Positions, file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return new Restored(() => _files.Write(Positions, before));
    }

    public void Dispose() => _files.Dispose();

    [GeneratedRegex(@"\s*// ((?:A-\d\d|L10N-MARK)(?:, A-\d\d)*)\s*$")]
    private static partial Regex RulesOfLine { get; }

    [GeneratedRegex("^the text “(.*)” is in no catalog$", RegexOptions.Singleline)]
    private static partial Regex TextOfFinding { get; }

    private sealed class Restored(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
