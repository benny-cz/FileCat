using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless.XUnit;
using FileCat.App.Services;

namespace FileCat.App.Tests;

/// <summary>Every application object of the repository shows what the product shows (<c>RIGHT_TO_LEFT.md</c> §2.1).</summary>
public sealed partial class LocalizedApplicationTests
{
    private static readonly string[] Applications =
    [
        "src/FileCat.App/App.axaml.cs", "src/FileCat.App/StartupRefusalAlert.cs", "tests/FileCat.App.Tests/FileListSmokeTests.cs",
        "tests/FileCat.Rendering.Tests/RenderingTestApp.cs", "tests/FileCat.Screenshots/Program.cs", "eng/Screenshots/Program.cs",
    ];

    /// <summary>They show harnesses of acceptance runs, in English.</summary>
    private const string Harnesses = "tests/FileCat.NativeAcceptance/";

    [Fact]
    public void Each_of_the_six_application_files_calls_Install_and_Configure()
    {
        string root = Root();
        foreach (string file in Applications)
        {
            string code = File.ReadAllText(Path.Combine(root, file));
            Assert.True(code.Contains("LocalizedApplication.Install(this)", StringComparison.Ordinal), file);
            // The product's builder stands beside its entry point.
            string builder = file == "src/FileCat.App/App.axaml.cs" ? File.ReadAllText(Path.Combine(root, "src/FileCat.App/Program.cs")) : code;
            Assert.True(builder.Contains("LocalizedApplication.Configure(", StringComparison.Ordinal), file);
        }
    }

    [Fact]
    public void No_other_class_derives_from_Application()
    {
        string root = Root();
        var found = new[] { "src", "tests", "eng" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !BuildOutput().IsMatch(file) && DerivesFromApplication().IsMatch(File.ReadAllText(Path.Combine(root, file)))).ToList();
        Assert.Equal(Applications.Order(StringComparer.Ordinal), found.Where(file => !file.StartsWith(Harnesses, StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(3, found.Count(file => file.StartsWith(Harnesses, StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public void The_test_application_is_installed() => Assert.True(LocalizedApplication.IsInstalled(Avalonia.Application.Current!));

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "FileCat.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run in a checkout.");
    }

    [GeneratedRegex(@"(^|/)(bin|obj)/")]
    private static partial Regex BuildOutput();

    [GeneratedRegex(@"\bclass\s+\w+(\([^)]*\))?\s*:\s*(Avalonia\.)?Application\b")]
    private static partial Regex DerivesFromApplication();
}
