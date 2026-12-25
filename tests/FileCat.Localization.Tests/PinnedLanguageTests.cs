extern alias tool;

using System.Globalization;
using System.Xml.Linq;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>
/// No test, tool or harness depends on the language of the machine, because <c>tests/PinUiLanguage.cs</c> is compiled into
/// each of them (<c>docs/design/localization/TESTS.md</c> §2).
/// </summary>
public sealed class PinnedLanguageTests : IDisposable
{
    private const string Pin = "PinUiLanguage.cs", OptOut = "FileCatPinUiLanguage";
    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-l10n-pin-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Variable_is_set_for_the_process()
    {
        Assert.Equal("en", Environment.GetEnvironmentVariable(LanguageSelection.EnvironmentVariable));
        Assert.Equal(("en-US", "en-US"), (CultureInfo.CurrentCulture.Name, CultureInfo.DefaultThreadCurrentCulture?.Name));
    }

    [Theory]
    [InlineData(false, "Environment")]
    [InlineData(true, "English")] // It reads neither the variable nor the system's list.
    public void Child_process_is_English(bool isElevated, string source)
    {
        string registry = Path.Combine(_folder, "languages.bin");
        File.WriteAllBytes(registry, FixtureLanguages.Registry("cs reviewed, de reviewed"));
        string[] arguments = ["--registry", registry, "--freeze", .. isElevated ? ["--elevated"] : Array.Empty<string>()];
        (string, string?)[] german = [("LANG", "de_DE.UTF-8"), ("LANGUAGE", "de")];

        foreach (var child in new[] { ProbeProcess.RunPinned(arguments), ProbeProcess.RunPinned(arguments, german), ProbeProcess.RunPinned([.. arguments, "--system-languages", "de"]) })
            Assert.Equal(("en", source), ((string?)child["language"], (string?)child["source"]));

        // The same child without the pin speaks the system's language.
        Assert.Equal(isElevated ? "en" : "de", (string?)ProbeProcess.Run([.. arguments, "--system-languages", "de"])["language"]);
    }

    [Fact]
    public void Every_test_project_and_tool_compiles_the_pin()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");
        string tests = Path.Combine(root, "tests");

        // MSBuild imports the nearest file of this name alone, so another one further down would hide this one.
        string shared = Assert.Single(FilesBelow(tests, "Directory.Build.targets"));
        var item = Assert.Single(XDocument.Load(shared).Descendants("Compile"), i => ((string)i.Attribute("Include")!).EndsWith(Pin, StringComparison.Ordinal));
        Assert.Equal(("$(MSBuildThisFileDirectory)" + Pin, null), ((string?)item.Attribute("Include"), (string?)item.Attribute("Condition")));
        Assert.Equal($"'$({OptOut})' != 'false'", (string?)item.Parent!.Attribute("Condition"));

        string[] projects = [.. FilesBelow(tests, "*.csproj")];
        Assert.Contains(projects, p => Path.GetFileName(p) == "FileCat.WorkerProbe.csproj");
        Assert.Equal(["FileCat.Localization.Benchmark", "FileCat.Localization.Probe"],
            projects.Where(p => XDocument.Load(p).Descendants(OptOut).Any()).Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal));

        foreach (string tool in new[] { "eng/Screenshots/Screenshots.csproj", "tools/FileCat.InstanceSmoke/FileCat.InstanceSmoke.csproj" })
        {
            string project = Path.Combine(root, tool);
            Assert.Contains(XDocument.Load(project).Descendants("Compile"),
                i => Path.GetFullPath((string)i.Attribute("Include")!, Path.GetDirectoryName(project)!) == Path.Combine(tests, Pin));
        }
    }

    /// <summary>A project lies at most two folders down; what is further down is the output of builds.</summary>
    private static IEnumerable<string> FilesBelow(string folder, string pattern) =>
        Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3 });
}
