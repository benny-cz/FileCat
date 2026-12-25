using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// L-40: at 80 columns the Find results keep every key, on two rows as the viewer does, and a stopped search says why.
/// </summary>
public sealed class TerminalFindFooterTests
{
    [Fact]
    public void At_80_columns_every_results_key_shows_and_a_search_stopped_by_C_says_so()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("find-footer");
        // Enough folders that the search is still running when C arrives.
        for (int i = 0; i < 3000; i++)
        {
            string folder = Path.Join(fixture.Source, $"d{i:D4}");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Join(folder, "same.bin"), "x");
        }
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("d0000", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("same.bin");
        fixture.Key("Enter");
        string running = session.Render(80, 24).AsMonospaceText();
        if (running.Contains("Searching", StringComparison.Ordinal))
        {
            string[] rows = running.Split('\n');
            Assert.Contains("F3 View", rows[^2], StringComparison.Ordinal);
            Assert.Contains("S Skip", rows[^1], StringComparison.Ordinal);
            Assert.Contains("L Gaps", rows[^1], StringComparison.Ordinal);
            // L-43: while it runs the gaps list does not claim every folder was read, and Esc from a reopened form
            // shows the running search again instead of leaving it out of sight.
            fixture.Key("L");
            string log = session.Render(80, 24).AsMonospaceText();
            if (!log.Contains("Done  ", StringComparison.Ordinal) && !log.Contains("Stopped", StringComparison.Ordinal))
                Assert.DoesNotContain("Every folder under the root was read.", log, StringComparison.Ordinal);
            fixture.Key("L");
            // Alt+F7 opens the form over a running search (plain F does once it is done).
            fixture.Key("F7", KeyMods.Alt);
            fixture.Key("Escape");
            // A search still reading comes back; only one that has ended leaves the panels, as before.
            if (!session.Render(80, 24).AsMonospaceText().Contains("=^.^=  FIND", StringComparison.Ordinal))
            {
                Assert.False(session.SearchRunningForTests);
                // Back to the finished results: the form's F2 shows them.
                fixture.Key("F7", KeyMods.Alt);
                fixture.Key("F2");
            }
            fixture.Key("C");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Stopped by C", StringComparison.Ordinal)), fixture.Frame());
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("Stopped by C", StringComparison.Ordinal) ||
            frame.Contains("Done  ", StringComparison.Ordinal)), fixture.Frame());
        string[] done = fixture.Frame(80, 24).Split('\n');
        Assert.Contains("F3 View", done[^2], StringComparison.Ordinal);
        foreach (string key in new[] { "P Panel", "L Gaps", "F New", "Esc Back" }) Assert.Contains(key, done[^1], StringComparison.Ordinal);
        // Wide enough, every key is on one row, and the row above is the result's path again, not a second key row.
        string[] wide = fixture.Frame(120, 24).Split('\n');
        Assert.Contains("F3 View", wide[^1], StringComparison.Ordinal);
        Assert.Contains("Esc Back", wide[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("Enter Go", wide[^2], StringComparison.Ordinal);
    }

    [Fact]
    public void One_result_opened_in_the_panel_is_one_reference()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("find-one");
        File.WriteAllText(Path.Join(fixture.Source, "only.bin"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("only.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("only.bin");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done  ", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.StartsWith("Find results opened in the panel: 1 reference.", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void Inside_an_archive_a_text_search_gets_advice_it_can_follow()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("find-archive");
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Join(fixture.Source, "pack.zip"), System.IO.Compression.ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("inside.txt").Open());
            writer.Write("inside");
        }
        fixture.Start();
        Assert.True(fixture.WaitListed("pack.zip"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("Down");
        fixture.Type("needle");
        fixture.Key("Enter");
        string form = fixture.Frame(120, 30);
        Assert.Contains("Inside an archive, Find matches member names only: clear Text to search here.", form, StringComparison.Ordinal);
        Assert.DoesNotContain("turn Inside archives off", form, StringComparison.Ordinal);
    }
}
