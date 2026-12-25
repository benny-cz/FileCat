namespace FileCat.Terminal.Tests;

/// <summary>Footers name only the keys that apply, two spaces apart, with the same labels at every width (L-30).</summary>
public sealed class TerminalFooterKeysTests
{
    private static string Footer(string frame) => frame.Split('\n').Last(line => line.Trim().Length > 0).TrimEnd();

    [Fact]
    public void Operations_with_no_jobs_offers_no_job_keys()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("footer-operations");
        fixture.Start();
        Assert.True(fixture.WaitListed("ACTIVE"), fixture.Frame());
        fixture.Key("F12");
        string footer = Footer(fixture.Frame());
        foreach (string jobKey in new[] { "D Details", "P Pause", "C Cancel", "U Undo", "Enter Decide", "Up/Down" })
            Assert.DoesNotContain(jobKey, footer, StringComparison.Ordinal);
        Assert.Contains("I Interrupted  E Edits  Y Hex recovery  Esc Back", footer, StringComparison.Ordinal);
    }

    [Fact]
    public void Disk_usage_keeps_its_labels_and_two_spaces_at_80_and_60_columns()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("footer-disk-usage");
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        File.WriteAllBytes(Path.Join(fixture.Source, "sub", "data.bin"), new byte[4096]);
        File.WriteAllBytes(Path.Join(fixture.Source, "top.bin"), new byte[100]);
        fixture.Start();
        Assert.True(fixture.WaitListed("top.bin"), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("sub/", StringComparison.Ordinal)), fixture.Frame());
        // The largest row, sub/, is focused: Enter opens it; at the top Backspace has nowhere to go.
        string wide = Footer(fixture.Frame(80, 24)), narrow = Footer(fixture.Frame(60, 18));
        foreach (string footer in new[] { wide, narrow })
        {
            Assert.StartsWith("Enter Open  ", footer, StringComparison.Ordinal);
            Assert.EndsWith("  Esc Panels", footer, StringComparison.Ordinal);
            Assert.DoesNotContain("Bksp Up", footer, StringComparison.Ordinal);
            Assert.Contains("M Measure  ", footer, StringComparison.Ordinal);
            Assert.Contains("I Problems", footer, StringComparison.Ordinal);
            Assert.DoesNotContain("Metric", footer, StringComparison.Ordinal);
            Assert.True(TerminalText.Width(footer) <= (footer == wide ? 80 : 60), footer);
        }
        // The least used give way first: the export, which a wide terminal still shows.
        Assert.Contains("E Export", Footer(fixture.Frame(120, 24)), StringComparison.Ordinal);
        Assert.DoesNotContain("E Export", wide, StringComparison.Ordinal);
        Assert.DoesNotContain("E Export", narrow, StringComparison.Ordinal);
        // Inside sub/, Backspace goes up, and its only row, a file, does not open.
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        string inside = Footer(fixture.Frame(80, 24));
        Assert.StartsWith("Bksp Up  ", inside, StringComparison.Ordinal);
        Assert.DoesNotContain("Enter Open", inside, StringComparison.Ordinal);
    }
}
