using System.Globalization;
using System.Text;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Draws every scenario of <see cref="TerminalScenarios"/> at four sizes of the terminal. With <c>FILECAT_FRAMES_OUT</c> the
/// run writes each frame, the list of the texts on them and the layout report into that folder
/// (docs/design/localization/TESTS.md §9); <c>FILECAT_FRAMES_LANGUAGE</c> names the language.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalScenarioCapture(ITestOutputHelper output)
{
    [Fact]
    public void Every_scenario_draws_at_every_size()
    {
        string language = Environment.GetEnvironmentVariable("FILECAT_FRAMES_LANGUAGE") is { Length: > 0 } asked ? asked : "en";
        string? folder = Environment.GetEnvironmentVariable("FILECAT_FRAMES_OUT") is { Length: > 0 } named ? Path.GetFullPath(named, CheckoutRoot()) : null;
        var run = TerminalScenarioRun.In(language);
        string[] texts = [.. run.Frames.SelectMany(shown => TextsOf(shown.Scenario, shown.Frame))];
        string summary = $"scenarios: {run.Results.Count} of {TerminalScenarios.All.Count}, frames: {run.Results.Values.Sum(result => result.Frames.Count)}, " +
            $"page kinds: {run.Results.Values.Select(result => result.Page).Distinct().Count()}, language: {language}, seconds: {run.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)}\n" +
            ShownTexts.Totals(texts);
        output.WriteLine(summary);
        if (folder is not null) Write(folder, run, texts, summary);

        string[] problems = [.. run.Problems];
        Assert.True(problems.Length == 0, string.Join('\n', problems));
        Assert.Equal(TerminalScenarios.All.Count(scenario => scenario.IsApplicable), run.Results.Count);
    }

    /// <summary>
    /// A terminal lays its cells out itself, so no mark of a direction may reach it, neither as a character nor written out by
    /// the code that shows characters without a form. The run in <c>qps-plocm</c> says it of a language that would need them.
    /// </summary>
    [Fact]
    public void No_frame_holds_an_isolate_or_an_escaped_one()
    {
        string language = Environment.GetEnvironmentVariable("FILECAT_FRAMES_LANGUAGE") is { Length: > 0 } asked ? asked : "en";
        string[] marks = [.. Enumerable.Range(0x2066, 4).SelectMany(mark => (string[])[((char)mark).ToString(), $@"\u{mark:x4}"])];
        Assert.DoesNotContain(TerminalScenarioRun.In(language).Frames, shown =>
            shown.Frame.Rows.Any(row => marks.Any(mark => row.Contains(mark, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>
    /// One line per text, in the form of the desktop's sweep. A page that is not converted yet hands over strings, which count
    /// as data; the check for unconverted texts therefore reads the text and its brackets, not the kind.
    /// </summary>
    private static IEnumerable<string> TextsOf(string scenario, TerminalScenarioFrame frame) =>
        frame.Texts.Where(text => !string.IsNullOrWhiteSpace(text.Text))
            .Select(text => ShownTexts.Line(scenario, $"{frame.Width}x{frame.Height}", $"{text.Row},{text.Column}", text.IsLocalizedText, text.Text));

    private static void Write(string folder, TerminalScenarioRun run, string[] texts, string summary)
    {
        Directory.CreateDirectory(folder);
        // Only this run's frames: a scenario may have been renamed or removed since the last run into this folder.
        foreach (var (width, height) in TerminalScenarioRun.Sizes)
            foreach (string old in Directory.EnumerateFiles(folder, $"*-{width}x{height}.txt")) File.Delete(old);
        foreach (var (name, frame) in run.Frames)
            WriteLines($"{name}-{frame.Width}x{frame.Height}.txt", frame.Rows.Select(row => row.TrimEnd()));
        WriteLines(ShownTexts.FileName, texts);
        WriteLines("scenarios.tsv", TerminalScenarios.All.Select(scenario => run.Results.TryGetValue(scenario.Name, out var result)
            ? string.Join('\t', scenario.Name, result.Problem.Length == 0 ? "captured" : "failed", result.Page, result.Stack, result.Milliseconds)
            : string.Join('\t', scenario.Name, "not applicable", scenario.Page, scenario.OnlyOn + " only", 0)));
        WriteLines("summary.txt", [summary]);
        TerminalLayoutReport.Of(run).Write(Path.Combine(folder, TerminalLayoutReport.FileName));

        void WriteLines(string name, IEnumerable<string> lines) =>
            File.WriteAllText(Path.Combine(folder, name), string.Concat(lines.Select(line => line + "\n")), new UTF8Encoding(false));
    }

    private static string CheckoutRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "FileCat.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("The test runs outside a checkout of FileCat.");
    }
}
