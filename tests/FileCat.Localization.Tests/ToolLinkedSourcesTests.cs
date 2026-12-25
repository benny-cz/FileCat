extern alias tool;

using System.Diagnostics;
using System.Xml.Linq;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>
/// The tool runs before anything of the product is built, so it compiles the sources that it shares with the product itself
/// (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.14).
/// </summary>
public sealed class ToolLinkedSourcesTests : IDisposable
{
    private const string Core = "src/FileCat.Core/", CellWidth = "src/FileCat.Terminal/CellWidth.cs", Package = "Wcwidth";
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");
    private static readonly string Project = Path.Combine(Root, "eng", "localization", "tool", "FileCat.Localization.Tool.csproj");

    /// <summary>The folder of the shared framework that runs the tests, <c>&lt;dotnet&gt;/shared/Microsoft.NETCore.App/&lt;version&gt;</c>.</summary>
    private static readonly string Framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static readonly string DotnetRoot = Path.GetFullPath(Path.Combine(Framework, "..", "..", ".."));
    private static readonly string Dotnet = Path.Combine(DotnetRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Tool_references_no_project_under_src()
    {
        var project = XDocument.Load(Project);

        Assert.Empty(project.Descendants("ProjectReference"));
        Assert.Equal([Package], project.Descendants("PackageReference").Select(p => p.Attribute("Include")?.Value));
        Assert.Contains(CellWidth, LinkedFiles());
        Assert.All(LinkedFiles(), file => Assert.True(file == CellWidth || file.StartsWith(Core, StringComparison.Ordinal), file));
    }

    /// <summary>These scripts build FileCat.Core from some folders of the repository only, or say which files such a build reads.</summary>
    [Theory]
    [InlineData("eng/validation/cab-archive/cab_route_fixture.py")]
    [InlineData("eng/validation/archive-writing/verify_fuzz_candidate_transport.py")]
    public void Scripts_that_list_the_inputs_of_a_build_name_the_linked_files(string script)
    {
        string text = File.ReadAllText(Path.Combine(Root, script));
        Assert.All(["src/FileCat.Core", "eng/localization", "lang", CellWidth], input => Assert.Matches($"\"{input}/?\"", text));
    }

    [Fact]
    public void Linked_files_compile_alone()
    {
        string usings = _repository.Full("Usings.cs");
        File.WriteAllLines(usings, new[] { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks" }.Select(n => $"global using {n};"));
        string[] options = ["-noconfig", "-nostdlib+", "-nologo", "-target:library", "-langversion:latest", "-nullable:enable", "-unsafe+", "-out:" + _repository.Full("Linked.dll")];
        string response = _repository.Full("Linked.rsp");
        File.WriteAllLines(response, [
            .. options, $"\"{usings}\"",
            .. LinkedFiles().Select(file => $"\"{Path.Combine(Root, file)}\""),
            .. FrameworkAssemblies().Append(Path.Combine(Path.GetDirectoryName(typeof(ToolMain).Assembly.Location)!, Package + ".dll")).Select(assembly => $"-reference:\"{assembly}\"")]);

        var (exitCode, output) = Run(Compiler(), "@" + response);

        Assert.True(exitCode == 0, output);
    }

    /// <summary>
    /// The C# compiler's libraries take longer to load than <c>compile</c> takes in all. Only the verbs that read product
    /// code use them.
    /// </summary>
    [Fact]
    public void Build_time_verbs_load_no_compiler_assembly()
    {
        FixtureRepository.Run("generate", "--root", _repository.Root);
        FixtureRepository.Run("sync", "--root", _repository.Root);
        _repository.Write("eng/localization/docs.json", """{ "version": 1, "tables": [] }""");
        string tool = typeof(ToolMain).Assembly.Location, list = _repository.Full("assemblies.txt");

        foreach (string[] verb in new string[][]
        {
            ["compile", "--component", "FileCat.Core", "--out", _repository.Full("out")],
            ["generate", "--check"],
            ["sync", "--check"],
            ["validate"],
            ["docs", "--check"],
            ["stats"],
            ["payload", AppContext.BaseDirectory],
        })
        {
            File.Delete(list);
            var (exitCode, output) = Run(tool, [.. verb, "--root", _repository.Root], new()
            {
                ["DOTNET_STARTUP_HOOKS"] = ProjectOutput.Probe, // Its StartupHook writes the list.
                ["FILECAT_LOADED_ASSEMBLIES"] = list,
            });

            // The folder of these tests is no package: it has the test languages.
            Assert.True(exitCode == 0 || (verb[0] == "payload" && exitCode == 1), output);
            string[] assemblies = File.ReadAllLines(list);
            Assert.Contains("filecat-l10n", assemblies);
            Assert.DoesNotContain(assemblies, a => a.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal));
        }
    }

    /// <summary>The product's files that the tool compiles, from the repository's root.</summary>
    private static List<string> LinkedFiles() =>
    [
        .. XDocument.Load(Project).Descendants("Compile").Select(c => c.Attribute("Include")!.Value.Replace('\\', Path.DirectorySeparatorChar))
            .Select(file => Path.GetRelativePath(Root, Path.Combine(Path.GetDirectoryName(Project)!, file)).Replace('\\', '/')),
    ];

    private static IEnumerable<string> FrameworkAssemblies() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(a => Path.GetDirectoryName(a) == Framework);

    /// <summary>The compiler of the newest SDK beside the framework.</summary>
    private static string Compiler() => Directory.EnumerateDirectories(Path.Combine(DotnetRoot, "sdk"))
        .Select(sdk => Path.Combine(sdk, "Roslyn", "bincore", "csc.dll")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).First();

    private static (int ExitCode, string Output) Run(string assembly, params string[] arguments) => Run(assembly, arguments, []);

    private static (int ExitCode, string Output) Run(string assembly, string[] arguments, Dictionary<string, string> variables)
    {
        var start = new ProcessStartInfo(Dotnet) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(assembly);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (name, value) in variables) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }
}
