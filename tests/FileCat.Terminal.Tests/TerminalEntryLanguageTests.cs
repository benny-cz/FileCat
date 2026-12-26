using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary><c>--ui-language</c>, which filecat-tui takes off before it reads its other options.</summary>
public sealed class TerminalEntryLanguageTests
{
    [Fact]
    public void Option_is_accepted_with_elevated()
    {
        // As the administrator launcher starts filecat-tui: with the person's arguments and its own behind them.
        string[] remaining = TerminalEntry.StartLanguage(["--ui-language", "en", "--left", "/etc", "--elevated"]);
        Assert.Equal(["--left", "/etc", "--elevated"], remaining);
        Assert.True(InstalledTerminalEntry.TryParse(remaining, out var options));
        Assert.Equal((true, "/etc"), (options.Elevated, options.Left));
    }

    [Fact]
    public void Option_is_removed_before_the_second_parse()
    {
        foreach (string[] typed in new string[][] { ["--ui-language", "en", "--left", "/a"], ["--ui-language=en", "--left", "/a"], ["--ui-language", "nobody", "--left", "/a"] })
            Assert.Equal(["--left", "/a"], TerminalEntry.StartLanguage(typed));

        // Everything else is the person's, whatever it is called.
        foreach (string[] typed in new string[][] { ["--left", "--ui-language"], ["--profile", "--ui-language=en"], [] })
            Assert.Equal(typed, TerminalEntry.StartLanguage(typed));
    }

    [Theory]
    [InlineData("--ui-language")]
    [InlineData("--ui-language=")]
    [InlineData("--ui-language --left /a")]
    [InlineData("--ui-language en --ui-language en")]
    [InlineData("--left /a --ui-language en")]
    [InlineData("--elevated --ui-language=en")]
    public void Option_without_its_value_or_in_another_place_is_a_usage_error(string arguments)
    {
        string[] typed = arguments.Split(' ');
        string[] remaining = TerminalEntry.StartLanguage(typed);
        Assert.False(InstalledTerminalEntry.TryParse(remaining, out _));
        Assert.Equal("--ui-language takes one language ID and comes before the other options", InstalledTerminalEntry.ParseProblem(remaining));
        Assert.Equal(2, TerminalEntry.RunPaired(typed));
    }

    [Fact]
    public void Help_and_version_answer_whatever_the_language_is()
    {
        foreach (string asked in new[] { "--help", "--version" })
        {
            Assert.Equal(0, TerminalEntry.RunPaired(["--ui-language", "en", asked]));
            Assert.Equal(0, TerminalEntry.RunPaired(["--ui-language", asked]));
        }
    }

    [Fact]
    public void Usage_names_the_option()
    {
        Assert.StartsWith("filecat-tui [--ui-language ID] ", InstalledTerminalEntry.UsageLines[0], StringComparison.Ordinal);
        Assert.Equal("                   [--charset utf-8|ascii] [--elevated]", InstalledTerminalEntry.UsageLines[^1]);
        Assert.All(InstalledTerminalEntry.UsageLines, line => Assert.InRange(line.Length, 1, 80));
        Assert.Contains("\n--ui-language ID starts in that interface language; en is always available.\nIn the panels F1 lists every key",
            InstalledTerminalEntry.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_and_a_refused_command_line_show_the_usage_as_it_is_typed()
    {
        string usage = string.Join('\n', InstalledTerminalEntry.UsageLines);
        Assert.StartsWith(usage + "\n       filecat-tui --version | --help\nOpen two local panels in ", InstalledTerminalEntry.Help, StringComparison.Ordinal);
        Assert.Equal("filecat-tui: unknown option --colour\nusage: " + usage, InstalledTerminalEntry.ArgumentsRefused(["--colour", "x"]));
        Assert.Equal("filecat-tui: --left needs a value\nusage: " + usage, InstalledTerminalEntry.ArgumentsRefused(["--left"]));
    }

    [Fact]
    public void Texts_of_these_tests_name_keys_as_the_terminal_does() => Assert.Equal(KeyNameUse.Terminal, KeyNames.DefaultUse);
}
