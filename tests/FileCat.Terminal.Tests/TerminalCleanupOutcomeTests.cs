using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A cleanup's outcome (M-42): shown whole and wrapped with its retained path as path evidence, kept by navigation keys,
/// shown in full by F3, and gone with the next action.
/// </summary>
public sealed class TerminalCleanupOutcomeTests
{
    [Fact]
    public void The_retained_path_shows_whole_at_60x18_and_survives_navigation()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("cleanup-outcome");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No interrupted jobs found.", StringComparison.Ordinal)), fixture.Frame());
        string retained = Path.Join(fixture.Root, "quarantine", "copy-artifact-of-a-long-report-name-kept-for-review.partial");
        session.ShowCleanupOutcomeForTests(new DirectCopyCleanupResult(false, LocalizedText.Rendered("The retained artifact changed before removal."), retained));
        // Wrapped rows joined without their spaces, so a break at a space or inside the path reads as the whole text.
        static string Joined(string frame) => string.Concat(frame.Split('\n').Select(row => row.Replace(" ", "", StringComparison.Ordinal)));
        static string Bare(string text) => text.Replace(" ", "", StringComparison.Ordinal);
        string narrow = fixture.Frame(60, 18);
        Assert.Contains(Bare("The retained artifact changed before removal."), Joined(narrow), StringComparison.Ordinal);
        Assert.Contains("\"" + retained + "\"", Joined(narrow), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.Contains("\"" + retained + "\"", Joined(fixture.Frame(60, 18)), StringComparison.Ordinal);
        fixture.Key("F3");
        string full = fixture.Frame(120, 24);
        Assert.Contains("CLEANUP OUTCOME", full, StringComparison.Ordinal);
        Assert.Contains(Bare("Retained \"" + retained + "\""), Joined(full), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("\"" + retained + "\"", Joined(fixture.Frame(60, 18)), StringComparison.Ordinal);
        // The next action ends it.
        fixture.Key("C");
        Assert.DoesNotContain(retained, Joined(fixture.Frame(60, 18)), StringComparison.Ordinal);
    }

    /// <summary>The bytes that the incomplete copy holds come before the bytes of the whole file.</summary>
    [Fact]
    public void The_review_says_how_much_of_the_file_the_incomplete_copy_holds()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess) { Assert.Skip("The review needs Linux and an ordinary account."); return; }
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        var scenario = TerminalScenarios.All.Single(item => item.Name == "interrupted-cleanup");
        using var session = new TerminalScenarioSession(9_500_000, interruptedCopy: scenario.HasInterruptedCopy);
        session.Run(scenario);
        string page = string.Join('\n', session.Capture(80, 24).Rows);
        var sizes = Regex.Match(page, "Observed ([0-9]+) of ([0-9]+) expected bytes");
        Assert.True(sizes.Success, page);
        // The scenario's copy was interrupted in the middle of the file.
        Assert.Equal(int.Parse(sizes.Groups[2].Value, CultureInfo.InvariantCulture) / 2, int.Parse(sizes.Groups[1].Value, CultureInfo.InvariantCulture));
    }
}
