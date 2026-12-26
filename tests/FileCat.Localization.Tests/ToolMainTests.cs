extern alias tool;

using System.Runtime.InteropServices;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

public sealed class ToolMainTests
{
    [Theory]
    [InlineData("nonsense")]
    [InlineData]
    [InlineData("validate", "--nonsense")]
    [InlineData("validate", "--component")]
    [InlineData("validate", "stray")]
    [InlineData("validate", "--root", "a", "--root", "b")]
    [InlineData("validate", "--root", "no-such-folder")]
    public void Unknown_verb_is_usage_error_2(params string[] arguments)
    {
        var run = FixtureRepository.Run(arguments);

        Assert.Equal(2, run.ExitCode);
        Assert.Empty(run.Output);
        Assert.Contains("usage: filecat-l10n <verb>", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_prints_the_tool_and_format_versions()
    {
        var run = FixtureRepository.Run("--version");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([$"filecat-l10n 1 {RuntimeInformation.FrameworkDescription}"], run.Output);
    }

    [Fact]
    public void Root_is_the_nearest_parent_with_the_solution_file()
    {
        using var repository = new FixtureRepository();

        Assert.Equal(repository.Root, Repository.FindRoot(repository.Full("src/FileCat.Core/Messages")));
        Assert.Equal(repository.Root, Repository.FindRoot(repository.Root));

        string inner = Directory.CreateDirectory(repository.Full("src/inner/deep")).FullName;
        File.WriteAllText(repository.Full("src/inner/FileCat.slnx"), "<Solution />");
        Assert.Equal(repository.Full("src" + Path.DirectorySeparatorChar + "inner"), Repository.FindRoot(inner));

        File.Delete(repository.Full("FileCat.slnx"));
        Assert.NotEqual(repository.Root, Repository.FindRoot(repository.Full("lang")));
    }

    [Fact]
    public void Summary_line_counts_errors_and_warnings()
    {
        using var repository = new FixtureRepository();
        var clean = repository.Validate();
        Assert.Equal(0, clean.ExitCode);
        Assert.Empty(clean.Findings);
        Assert.Equal("0 errors, 0 warnings, 0 notes", clean.Output[^1]);

        repository.WriteMessages("""
            "LowerCase": { "text": "the folder is gone and stays gone", "role": "status", "note": "Warned about." }
            """);
        var warned = repository.Validate();
        Assert.Equal(0, warned.ExitCode);
        Assert.Equal("0 errors, 1 warnings, 0 notes", warned.Output[^1]);

        repository.WriteMessages("""
            "LowerCase": { "text": "the folder is gone and stays gone", "role": "status", "note": "Warned about." },
            "Doubled": { "text": "The folder  is gone and stays gone.", "role": "status" },
            "NoRole": { "text": "The folder is gone and stays gone." }
            """);
        var failed = repository.Validate();
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal("2 errors, 1 warnings, 0 notes", failed.Output[^1]);
    }

    [Fact]
    public void Component_option_narrows_the_catalogs()
    {
        using var repository = new FixtureRepository();
        repository.WriteMessages("""
            "Doubled": { "text": "The folder  is gone and stays gone.", "role": "status" }
            """);

        Assert.Equal(0, repository.Validate("--component", "FileCat.Terminal", "--component", "FileCat.Native").ExitCode);
        Assert.Equal(1, repository.Validate("--component", "FileCat.Terminal", "--component", "FileCat.Core").ExitCode);
        Assert.Equal(2, repository.Validate("--component", "FileCat.Nonsense").ExitCode);
    }
}
