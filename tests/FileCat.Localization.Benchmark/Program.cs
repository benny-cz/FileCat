using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Localization.Benchmark.Messages;

namespace FileCat.Localization.Benchmark;

/// <summary>
/// Prints one JSON object with what a text costs: <c>lookupNs</c> for a text without values, <c>formatNs</c> for one with two,
/// <c>deferredNs</c> for the same one made first and shown later, <c>startMs</c> for the choice of the language in a new
/// process, and <c>first600Ms</c> for the first 600 texts after it. Each number is the best of five repetitions; no one judges
/// them here.
/// </summary>
internal static class Program
{
    private const int Repetitions = 5;
    private const int Lookups = 10_000_000;
    private const int Formats = 1_000_000;
    private const string StartAlone = "FILECAT_BENCHMARK_START";

    // What the loops read, so that no compiler drops them.
    private static long _length;

    private static int Main()
    {
        // As filecat-tui starts, and before anything else.
        long start = Stopwatch.GetTimestamp();
        Loc.Start(null, StartKind.Terminal, LocalizationBenchmarkCatalog.Table);
        Loc.OpenProfile(null);
        long started = Stopwatch.GetTimestamp();
        if (Environment.GetEnvironmentVariable(StartAlone) == "1")
        {
            long first = Stopwatch.GetTimestamp();
            _length = Texts.ReadAll();
            long read = Stopwatch.GetTimestamp(); // before the console is opened
            Console.Out.Write(string.Create(CultureInfo.InvariantCulture, $"{Milliseconds(start, started):R} {Milliseconds(first, read):R}"));
            return 0;
        }

        // A catalog that cannot be read gives short substitutes, and those would be fast.
        string[] texts = [BenchMsg.Plain, BenchMsg.TwoValues(1234, "report.pdf"), BenchMsg.DeferredText(1, "report.pdf"), BenchMsg.M599];
        if (!texts.SequenceEqual(["Benchmark text", "Copied 1,234 items to “report.pdf”.", "Copied 1 item to “report.pdf”.", "Benchmark text 599"]))
        {
            Console.Error.WriteLine("The texts are not those of the catalog: " + string.Join(" | ", texts));
            return 1;
        }

        double[][] starts = [.. Enumerable.Range(0, Repetitions).Select(_ => StartInNewProcess())];
        var numbers = new
        {
            lookupNs = Best(LookupNs),
            formatNs = Best(FormatNs),
            deferredNs = Best(DeferredNs),
            startMs = Math.Round(starts.Min(s => s[0]), 3),
            first600Ms = Math.Round(starts.Min(s => s[1]), 3),
        };
        Console.Out.WriteLine(JsonSerializer.Serialize(numbers));
        return 0;
    }

    private static double Milliseconds(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;

    private static double Best(Func<double> measure) => Math.Round(Enumerable.Range(0, Repetitions).Min(_ => measure()), 3);

    private static double LookupNs()
    {
        long length = 0, start = Stopwatch.GetTimestamp();
        for (int i = 0; i < Lookups; i++) length += BenchMsg.Plain.Length;
        return Mean(start, Lookups, length);
    }

    private static double FormatNs()
    {
        long length = 0, start = Stopwatch.GetTimestamp();
        for (int i = 0; i < Formats; i++) length += BenchMsg.TwoValues(i, "report.pdf").Length;
        return Mean(start, Formats, length);
    }

    private static double DeferredNs()
    {
        long length = 0, start = Stopwatch.GetTimestamp();
        for (int i = 0; i < Formats; i++) length += BenchMsg.DeferredText(i, "report.pdf").ToString().Length;
        return Mean(start, Formats, length);
    }

    private static double Mean(long start, int calls, long length)
    {
        var elapsed = Stopwatch.GetElapsedTime(start);
        _length += length;
        return elapsed.TotalNanoseconds / calls;
    }

    // This process has started and has read the texts already, so each repetition has a process of its own.
    private static double[] StartInNewProcess()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment[StartAlone] = "1";
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return [.. output.Split(' ').Select(number => double.Parse(number, CultureInfo.InvariantCulture))];
    }
}
