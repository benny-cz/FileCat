using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Terminal.Tests;

/// <summary>What a scenario has drawn: its page at each size of the terminal, or what went wrong.</summary>
internal sealed class CapturedScenario
{
    public string Page = "", Stack = "", Problem = "";
    public long Milliseconds;
    public readonly List<TerminalScenarioFrame> Frames = [];
}

/// <summary>
/// Every scenario of <see cref="TerminalScenarios"/> in one language, drawn once and kept, because several tests read the same
/// frames. Only the tests of <see cref="TerminalTextPolicy.Collection"/> may ask for one.
/// </summary>
internal sealed class TerminalScenarioRun
{
    internal static readonly (int Width, int Height)[] Sizes = [(60, 18), (80, 24), (120, 40), (200, 60)];
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(8);
    private static readonly ConcurrentDictionary<string, Lazy<TerminalScenarioRun>> s_runs = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CapturedScenario> _results = new(StringComparer.Ordinal);

    private TerminalScenarioRun(string language) => Language = language;

    internal string Language { get; }

    /// <summary>The scenarios of this system, by their names.</summary>
    internal IReadOnlyDictionary<string, CapturedScenario> Results => _results;

    internal TimeSpan Elapsed { get; private set; }

    /// <summary>What went wrong, one line for each scenario.</summary>
    internal IEnumerable<string> Problems =>
        _results.Where(result => result.Value.Problem.Length > 0).Select(result => result.Key + ": " + result.Value.Problem).Order(StringComparer.Ordinal);

    /// <summary>The scenarios and their frames, in the order of the list.</summary>
    internal IEnumerable<(string Scenario, TerminalScenarioFrame Frame)> Frames => TerminalScenarios.All.Where(scenario => _results.ContainsKey(scenario.Name))
        .SelectMany(scenario => _results[scenario.Name].Frames.Select(frame => (scenario.Name, frame)));

    /// <summary>The run in a language, which the first caller waits for.</summary>
    internal static TerminalScenarioRun In(string language) => s_runs.GetOrAdd(language, id => new Lazy<TerminalScenarioRun>(() => Capture(id))).Value;

    /// <summary>One scenario in a language, drawn for the test that asks.</summary>
    internal static CapturedScenario One(string language, string scenario)
    {
        var captured = new CapturedScenario();
        Under(language, () => captured = CaptureOne(Number(scenario), TerminalScenarios.All[Number(scenario)]));
        return captured;
    }

    /// <summary>Gives <paramref name="act"/> the session of a scenario, when it has pressed the scenario's keys.</summary>
    internal static void With(string language, string scenario, Action<TerminalScenarioSession> act) => Under(language, () =>
    {
        var its = TerminalScenarios.All[Number(scenario)];
        using var session = new TerminalScenarioSession(Number(scenario), its.KeyFile, its.CommandFile, its.HasInterruptedCopy, its.Prepare,
            its.HasArchiveWorker);
        session.Run(its);
        Assert.Equal(its.PageHere, session.Page);
        act(session);
    });

    private static int Number(string scenario) => TerminalScenarios.All.Index().Single(item => item.Item.Name == scenario).Index;

    private static TerminalScenarioRun Capture(string language)
    {
        var clock = Stopwatch.StartNew();
        var run = new TerminalScenarioRun(language);
        Under(language, run.CaptureAll);
        run.Elapsed = clock.Elapsed;
        return run;
    }

    private static void Under(string language, Action act)
    {
        TerminalTextPolicy.Reset();
        var region = CultureInfo.CurrentCulture;
        using (Loc.UseForTest(language))
        using (ProcessAuthority.Assume(elevatedOrRoot: false))
        {
            // One region for everybody, so that the region of whoever runs this does not show.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            try { act(); }
            finally
            {
                CultureInfo.CurrentCulture = region;
                TerminalTextPolicy.Reset();
            }
        }
    }

    /// <summary>
    /// Scenarios mostly wait for work on other threads, so several run at once, each with a session and folders of its own.
    /// Their threads are the test's own: a page that hangs ends in a failure that names it, not in a run without an end.
    /// </summary>
    private void CaptureAll()
    {
        var waiting = new ConcurrentQueue<(int Number, TerminalScenario Scenario)>(TerminalScenarios.All.Index().Where(item => item.Item.IsApplicable));
        var running = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        Thread[] threads = [.. Enumerable.Range(1, Math.Clamp(Environment.ProcessorCount, 2, 8)).Select(number => new Thread(() =>
        {
            while (waiting.TryDequeue(out var next))
            {
                running[next.Scenario.Name] = true;
                _results[next.Scenario.Name] = CaptureOne(next.Number, next.Scenario);
                running.TryRemove(next.Scenario.Name, out _);
            }
        }) { IsBackground = true, Name = $"scenarios {number}" })];
        long end = Stopwatch.GetTimestamp() + (long)(Limit.TotalSeconds * Stopwatch.Frequency);
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads)
        {
            var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), end);
            if (!thread.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero))
                Assert.Fail($"Not finished after {Limit.TotalMinutes} minutes: {string.Join(", ", running.Keys)}");
        }
    }

    private static CapturedScenario CaptureOne(int number, TerminalScenario scenario)
    {
        var captured = new CapturedScenario();
        var clock = Stopwatch.StartNew();
        try
        {
            using var session = new TerminalScenarioSession(number, scenario.KeyFile, scenario.CommandFile, scenario.HasInterruptedCopy, scenario.Prepare,
                scenario.HasArchiveWorker);
            session.Run(scenario);
            (captured.Page, captured.Stack) = (session.Page, session.Stack);
            if (captured.Page != scenario.PageHere) captured.Problem = $"shows {captured.Page}, not {scenario.PageHere}";
            foreach (var (width, height) in Sizes)
            {
                var frame = session.Capture(width, height);
                captured.Frames.Add(frame);
                if (frame.Rows.Count != height || frame.Rows.FirstOrDefault(row => TerminalText.Width(row) != width) is not null)
                    captured.Problem = $"at {width}x{height} a row is not as wide as the terminal";
                if (frame.Texts.Count == 0) captured.Problem = $"at {width}x{height} nothing is drawn";
            }
        }
        catch (Exception problem) { captured.Problem = problem.ToString(); }
        captured.Milliseconds = clock.ElapsedMilliseconds;
        return captured;
    }
}
