using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// L-27: the disk usage export takes its extension in any letter case and .htm, proposes a name in local time, names its
/// scroll keys only when the review scrolls, and confirms with Enter as the other terminal reviews do (asking first, C-01).
/// </summary>
public sealed class TerminalDiskUsageExportReviewTests
{
    private static void Analyze(TerminalSessionFixture fixture, string shown)
    {
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(shown, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void The_export_takes_any_letter_case_and_htm_names_itself_in_local_time_and_confirms_with_Enter()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-export-enter");
        File.WriteAllText(Path.Join(fixture.Source, "alpha.txt"), "captured");
        Analyze(fixture, "alpha.txt");
        bool first = true;
        foreach (string name in new[] { "usage.MD", "usage.htm", "usage.Csv" })
        {
            string report = Path.Join(fixture.Destination, name);
            fixture.Key("E");
            Assert.True(fixture.WaitFor(f => f.Contains("DISK USAGE / EXPORT", StringComparison.Ordinal)), fixture.Frame());
            if (first)
            {
                // The proposed name's time is the local clock's.
                var stamp = Regex.Match(fixture.Frame(200, 24), @"filecat-usage-(\d{8}-\d{6})\.md");
                Assert.True(stamp.Success, fixture.Frame(200, 24));
                var proposed = DateTime.ParseExact(stamp.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                Assert.True(Math.Abs((DateTime.Now - proposed).TotalMinutes) < 5, stamp.Value + " at " + DateTime.Now.ToString("O"));
                first = false;
            }
            fixture.Key("U", KeyMods.Ctrl);
            fixture.Session!.OnPaste(report);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(f => f.Contains("Enter Export", StringComparison.Ordinal)), fixture.Frame());
            // A review that fits names no scroll keys; one cut by a small terminal does.
            Assert.DoesNotContain("scroll the full review", fixture.Frame(), StringComparison.Ordinal);
            Assert.Contains("scroll the full review", fixture.Frame(60, 18), StringComparison.Ordinal);
            fixture.Frame();
            Assert.False(File.Exists(report));
            // The Enter that opened the review is the review's own key: its Enter asks first, and Y writes.
            fixture.Key("Enter");
            Assert.Equal("Write the report? Y writes it, Esc goes back.", fixture.Session.OpenQuestionForTests);
            Assert.False(File.Exists(report));
            fixture.Key("Y");
            Assert.True(fixture.WaitFor(f => File.Exists(report) && f.Contains("Wrote ", StringComparison.Ordinal)), fixture.Frame());
        }
        Assert.Contains("<html", File.ReadAllText(Path.Join(fixture.Destination, "usage.htm")), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("# FileCat disk space report", File.ReadAllText(Path.Join(fixture.Destination, "usage.MD")), StringComparison.Ordinal);
        Assert.Contains("alpha.txt", File.ReadAllText(Path.Join(fixture.Destination, "usage.Csv")), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }
}
