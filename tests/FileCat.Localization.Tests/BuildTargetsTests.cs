using System.Diagnostics;
using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// What <c>eng/localization/FileCat.Localization.targets</c> does in a build that is no ordinary one. An ordinary build is
/// tested by every test of this project: without its result nothing here runs.
/// </summary>
public sealed class BuildTargetsTests
{
    /// <summary>
    /// <c>dotnet publish --no-build</c> hands <c>NoBuild</c> to each referenced project and refuses the build of any of them.
    /// Nix packages FileCat so. The assembly's catalogs then come from the build before, which may have been one for the packages:
    /// CI builds FileCat.Core like that directly before these tests, and MSBuild then removes what the build with the test
    /// languages had compiled.
    /// </summary>
    [Fact]
    public void A_project_that_must_not_build_uses_what_the_last_build_compiled()
    {
        bool testLanguages = File.Exists(Path.Combine(FileCat.Tests.CatalogForTests.Root, "src", "FileCat.Core", "obj", "Release", "net10.0", "l10n", "test.outputs"));
        var (exitCode, output) = Run("msbuild", "src/FileCat.Core/FileCat.Core.csproj", "-nologo", "-nodeReuse:false", "-t:AssignTargetPaths",
            "-p:Configuration=Release", "-p:NoBuild=true", "-p:FileCatTestLanguages=" + (testLanguages ? "true" : "false"), "-getItem:EmbeddedResource");

        Assert.True(exitCode == 0, output);
        string[] resources = [.. JsonNode.Parse(output)!["Items"]!["EmbeddedResource"]!.AsArray().Select(item => (string?)item!["LogicalName"] ?? "")];
        Assert.Contains("FileCat.Languages", resources);
        Assert.Contains("FileCat.Catalog.en", resources);
        Assert.Equal(testLanguages, resources.Contains("FileCat.Catalog.qps-ploc"));
    }

    private static (int ExitCode, string Output) Run(params string[] arguments)
    {
        // Started in the repository, so that global.json chooses the SDK as in the build before.
        var start = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = FileCat.Tests.CatalogForTests.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, process.ExitCode == 0 ? output : output + error.Result);
    }
}
