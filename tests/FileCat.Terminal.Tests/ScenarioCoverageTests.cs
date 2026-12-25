using System.Reflection;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Every kind of page that a session can show is drawn by a scenario of <see cref="TerminalScenarios"/>, or
/// <c>scenario-skip.txt</c> says why not (<c>docs/design/localization/TESTS.md</c> §9).
/// </summary>
public sealed class ScenarioCoverageTests
{
    private const string OfAnotherSystem = "platform";
    private static readonly string[] Reasons = ["device", "server", "registry", "elevation", OfAnotherSystem, "transient"];
    private static readonly string[] Systems = [TerminalScenarios.Windows, TerminalScenarios.Linux, TerminalScenarios.MacOS];

    /// <summary>
    /// The scenarios of all three systems are read on each of them: a page that has lost its scenario on Linux is found on Windows
    /// too. That a scenario reaches the page it names is what <see cref="TerminalScenarioCapture"/> checks where it applies.
    /// </summary>
    [Fact]
    public void Every_page_kind_has_a_scenario_or_a_skip_line()
    {
        string[] pages = Enum.GetNames(typeof(LocalTerminalSession).GetNestedType("Page", BindingFlags.NonPublic)!);
        string[][] lines = [.. File.ReadAllLines(Path.Join(AppContext.BaseDirectory, "scenario-skip.txt")).Select(line => line.Split('\t'))];
        Assert.All(lines, line => Assert.Equal(2, line.Length));
        Assert.All(lines, line => Assert.Contains(line[1], Reasons));
        var skipped = lines.ToDictionary(line => line[0], line => line[1], StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (string page in pages)
        {
            string[] without = [.. Systems.Where(system => !TerminalScenarios.All.Any(scenario => PageOn(scenario, system) == page))];
            problems.AddRange((skipped.GetValueOrDefault(page), without.Length) switch
            {
                (null, 0) => [],
                (null, _) => [$"{page}: no scenario on {string.Join(", ", without)} and no line"],
                (OfAnotherSystem, 0) => [$"{page}: has a scenario on every system, so its line goes"],
                (OfAnotherSystem, 3) => [$"{page}: a page of one system needs a scenario there"],
                (OfAnotherSystem, _) => [],
                (_, 3) => [],
                (var reason, _) => [$"{page}: has a scenario, so its line \"{reason}\" goes"],
            });
        }
        problems.AddRange(skipped.Keys.Except(pages, StringComparer.Ordinal).Select(name => name + ": no page kind has this name"));
        problems.AddRange(TerminalScenarios.All.SelectMany(scenario => Systems.Select(system => PageOn(scenario, system))).OfType<string>()
            .Distinct().Except(pages, StringComparer.Ordinal).Select(name => name + ": a scenario names a page kind that does not exist"));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static string? PageOn(TerminalScenario scenario, string system) =>
        scenario.OnlyOn.Length > 0 && scenario.OnlyOn != system ? null
        : system == TerminalScenarios.Windows ? scenario.Page : scenario.OnUnix ?? scenario.Page;
}
