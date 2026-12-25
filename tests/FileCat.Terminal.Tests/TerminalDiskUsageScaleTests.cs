using System.Diagnostics;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-32: disk usage sorts a scope's rows once per tree and scope, so Down, PgDn and M answer quickly in a large folder.
/// The suite runs 20,000 children. FILECAT_TEST_DU_SCALE sets another count (the spec's check uses 100,000), and
/// FILECAT_TEST_DU_TREE=FOLDERSxFILES adds a tree of that many folders and files (1000x1000 for a million paths).
/// </summary>
public sealed class TerminalDiskUsageScaleTests
{
    private readonly ITestOutputHelper _output;

    public TerminalDiskUsageScaleTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void A_large_folder_answers_Down_PgDn_and_M_within_50_ms()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        int children = int.TryParse(Environment.GetEnvironmentVariable("FILECAT_TEST_DU_SCALE"), out int count) ? count : 20_000;
        using var fixture = new TerminalSessionFixture("du-scale");
        var create = Stopwatch.StartNew();
        // Sizes differ, so the order is a real sort: largest first, then by name.
        for (int i = 0; i < children; i++) File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:D7}.bin"), new byte[i % 13]);
        int folders = 0;
        long treePaths = 0;
        if (Environment.GetEnvironmentVariable("FILECAT_TEST_DU_TREE") is { } tree && tree.Split('x') is [var a, var b] &&
            int.TryParse(a, out folders) && int.TryParse(b, out int files))
        {
            treePaths = (long)folders * (files + 1);
            for (int d = 0; d < folders; d++)
            {
                string folder = Path.Join(fixture.Source, $"d{d:D5}");
                Directory.CreateDirectory(folder);
                for (int f = 0; f < files; f++) File.WriteAllBytes(Path.Join(folder, $"g{f:D5}"), new byte[f % 50 == 0 ? 1 : 0]);
            }
        }
        _output.WriteLine($"{children:N0} children and {folders:N0} folders created in {create.Elapsed.TotalSeconds:F1} s");
        var session = fixture.Start();
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame().Contains($"{children + folders:N0} items", StringComparison.Ordinal),
            TimeSpan.FromMinutes(5)), fixture.Frame());
        var scan = Stopwatch.StartNew();
        fixture.Key("D");
        Assert.True(SpinWait.SpinUntil(() =>
        {
            string frame = fixture.Frame();
            // A tree past the analysis store's limit ends with "Scan limit at": its totals are partial.
            return (frame.Contains("Done:", StringComparison.Ordinal) || frame.Contains("Scan limit at", StringComparison.Ordinal)) &&
                frame.Contains("Share", StringComparison.Ordinal);
        }, TimeSpan.FromMinutes(30)), fixture.Frame());
        string heading = fixture.Frame(200, 30).Split((char)10)[1].Trim();
        _output.WriteLine($"Scanned in {scan.Elapsed.TotalSeconds:F1} s: " + heading);
        // The analysis store stops near 58,000 paths: past it the heading says the totals are partial, never "Done".
        if (children + 1 + treePaths > 60_000)
            Assert.StartsWith("Scan limit at", heading, StringComparison.Ordinal);

        // A key and the frame that shows it, as the host draws after each key.
        double Answer(string key)
        {
            var watch = Stopwatch.StartNew();
            fixture.Key(key);
            fixture.Frame();
            return watch.Elapsed.TotalMilliseconds;
        }
        var down = Enumerable.Range(0, 40).Select(_ => Answer("Down")).ToList();
        var pageDown = Enumerable.Range(0, 20).Select(_ => Answer("PageDown")).ToList();
        // M answers at once (the new measure is built in the background); the first frame of the new tree sorts it once.
        var measure = new List<double>();
        var firstFrames = new List<double>();
        foreach (string label in new[] { "file size", "unique file size", "files", "on disk" })
        {
            measure.Add(Answer("M"));
            Assert.Contains("measure: " + label, fixture.Frame(200, 30), StringComparison.Ordinal);
            // The slowest frame while the new measure's tree arrives: the one that sorts it.
            double slowest = 0;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                var watch = Stopwatch.StartNew();
                fixture.Frame();
                slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
                return !session.UsageRebuildingForTests;
            }, TimeSpan.FromMinutes(5)), fixture.Frame());
            firstFrames.Add(slowest);
        }
        static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
        _output.WriteLine($"Down median {Median(down):F2} ms max {down.Max():F2}; PgDn median {Median(pageDown):F2} ms max " +
            $"{pageDown.Max():F2}; M {string.Join(", ", measure.Select(value => value.ToString("F2")))} ms; slowest frame as a measure arrives " +
            $"{string.Join(", ", firstFrames.Select(value => value.ToString("F2")))} ms");
        Assert.True(Median(down) < 50, $"Down median {Median(down):F2} ms");
        Assert.True(Median(pageDown) < 50, $"PgDn median {Median(pageDown):F2} ms");
        Assert.True(Median(measure) < 50, $"M median {Median(measure):F2} ms");
    }
}
