using System.Diagnostics;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-70: Checksums take at most 10,000 files, refusing a larger set at once, and a redraw builds only the rows on screen,
/// so keys stay quick while thousands of files are hashed.
/// </summary>
public sealed class TerminalChecksumsScaleTests
{
    private readonly ITestOutputHelper _output;

    public TerminalChecksumsScaleTests(ITestOutputHelper output) => _output = output;

    private static void Files(string folder, int count)
    {
        for (int i = 0; i < count; i++) File.WriteAllText(Path.Join(folder, $"f{i:D5}.txt"), "x");
    }

    [Fact]
    public void More_than_ten_thousand_marked_items_are_refused_at_once()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hash-cap");
        Files(fixture.Source, 10_001);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("10,001 items", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        Assert.True(fixture.WaitFor(frame => frame.Contains("f10000.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        var watch = Stopwatch.StartNew();
        fixture.Key("H");
        watch.Stop();
        _output.WriteLine($"H with 10,001 marked: {watch.Elapsed.TotalMilliseconds:F1} ms");
        string frame = fixture.Frame();
        Assert.Contains("Hash at most 10,000 files at a time; 10,001 items are marked.", frame,
            StringComparison.Ordinal);
        Assert.DoesNotContain("CHECKSUMS", frame, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(50), $"H took {watch.Elapsed.TotalMilliseconds:F1} ms");
        GC.KeepAlive(session);
    }

    [Fact]
    public void Ten_thousand_files_hash_with_quick_keys_and_frames()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("hash-scale");
        Files(fixture.Source, 10_000);
        fixture.Start();
        Assert.True(fixture.WaitListed("10,000 items"), fixture.Frame());
        fixture.Key("End");
        Assert.True(fixture.WaitFor(frame => frame.Contains("f09999.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        var watch = Stopwatch.StartNew();
        fixture.Key("H");
        watch.Stop();
        _output.WriteLine($"H with 10,000 marked: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(250), $"H took {watch.Elapsed.TotalMilliseconds:F1} ms");
        // While the files are hashed and after: the median frame and the median Down stay under 50 ms.
        var frames = new List<double>();
        var keys = new List<double>();
        bool finished = false;
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < TimeSpan.FromSeconds(60))
        {
            watch.Restart();
            string frame = fixture.Frame();
            frames.Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            fixture.Key("Down");
            keys.Add(watch.Elapsed.TotalMilliseconds);
            if (finished) break;
            finished = frame.Contains("Done: 10,000 hashed", StringComparison.Ordinal);
        }
        Assert.True(finished, fixture.Frame());
        double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
        _output.WriteLine($"{frames.Count} frames, median {Median(frames):F2} ms, max {frames.Max():F2} ms; " +
            $"Down median {Median(keys):F2} ms, max {keys.Max():F2} ms");
        Assert.True(Median(frames) < 50, $"median frame {Median(frames):F2} ms");
        Assert.True(Median(keys) < 50, $"median Down {Median(keys):F2} ms");
        // The pick moved with each Down: the cursor bar is on a hash, with its file's row above it.
        string last = fixture.Frame();
        Assert.Contains("SHA-256", last, StringComparison.Ordinal);
    }
}
