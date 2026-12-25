namespace FileCat.Terminal.Tests;

public sealed class TerminalStaticInspectionTests
{
    [Fact]
    public void F3_static_image_facts_read_the_held_file_and_return_to_the_same_byte_view()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture uses the Linux local provider."); return; }
        using var fixture = new TerminalSessionFixture("static-image-facts");
        byte[] image = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        string path = Path.Join(fixture.Source, "pixel.png");
        File.WriteAllBytes(path, image);
        fixture.Start();
        Assert.True(fixture.WaitListed("pixel.png"), fixture.Frame());
        fixture.Key("Down");

        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            frame.Contains("0x0 / 70 bytes", StringComparison.Ordinal) && frame.Contains("pixel.png", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("I");
        fixture.Key("Escape");
        Assert.Contains("READ-ONLY VIEW", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("STATIC FACTS", StringComparison.Ordinal) &&
            frame.Contains("PNG image", StringComparison.Ordinal) && frame.Contains("1 × 1 pixels", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("STATIC FACTS", narrow, StringComparison.Ordinal);
        Assert.Contains("1 × 1 pixels", narrow, StringComparison.Ordinal);
        Assert.Contains("pixel.png", narrow, StringComparison.Ordinal);

        fixture.Key("Escape");
        Assert.Contains("READ-ONLY VIEW", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("pixel.png", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(image, File.ReadAllBytes(path));
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Page Down in the static facts starts on the line after the page it leaves: it stepped two lines past the rows the
    /// page draws, so two lines of every page were never shown (the twelfth review). A copy of the system's own "true"
    /// binary gives a report longer than one 60x18 page.
    /// </summary>
    [Fact]
    public void Page_Down_in_static_facts_starts_on_the_line_after_the_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture uses the Linux local provider."); return; }
        string tool = File.Exists("/usr/bin/true") ? "/usr/bin/true" : "/bin/true";
        using var fixture = new TerminalSessionFixture("static-facts-pages");
        string path = Path.Join(fixture.Source, "tool.bin");
        File.Copy(tool, path);
        byte[] before = File.ReadAllBytes(path);
        fixture.Start();
        Assert.True(fixture.WaitListed("tool.bin"), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("F3");
        // The held bytes are read before I asks for their facts, as in the tests above.
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            frame.Contains("0x0 / ", StringComparison.Ordinal) && frame.Contains("tool.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("STATIC FACTS", StringComparison.Ordinal) &&
            frame.Contains("ELF", StringComparison.Ordinal)), fixture.Frame());
        // Every fact line at this width, from a frame tall enough to hold them all.
        string[] tall = fixture.Frame(60, 200).Split('\n');
        var all = tall[5..198].Select(line => line.TrimEnd()).ToList();
        while (all.Count > 0 && all[^1].Length == 0) all.RemoveAt(all.Count - 1);
        Assert.True(all.Count > 11, string.Join("\n", all));
        // A 60x18 page draws rows 5 to 15: eleven lines.
        string top = fixture.Frame(60, 18);
        Assert.True(top.Split('\n')[5].TrimEnd() == all[0], top);
        // With no wide table on screen, Right stores no pan and Pan is not named (the sixteenth review: an unseen pan
        // moved a later table, and each Right past an end cost a Left).
        Assert.DoesNotContain("Left/Right", top.Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Right");
        Assert.DoesNotContain("pan +", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("PageDown");
        string next = fixture.Frame(60, 18);
        Assert.True(next.Split('\n')[5].TrimEnd() == all[Math.Min(11, all.Count - 11)], next);
        // Which lines are shown, on the row under them.
        Assert.Matches(@"Lines 12-22/\d+", next.Split('\n')[^2]);

        // A table row is never wrapped: it is cut at the edge with a marker and pans, so each value stays under its
        // heading (the thirteenth review found the section table wrapped like prose). A field's value stays whole.
        string[] wide = fixture.Frame(60, 200).Split('\n');
        string interp = wide.First(row => row.Contains(".interp", StringComparison.Ordinal));
        Assert.EndsWith("›", interp.TrimEnd(), StringComparison.Ordinal);
        Assert.True(TerminalText.Width(interp.TrimEnd()) <= 59, interp);
        Assert.Contains(wide, row => row.Contains("full (with BIND_NOW)", StringComparison.Ordinal));
        Assert.Contains("Left/Right Pan", wide[^1], StringComparison.Ordinal);
        fixture.Key("Right");
        string[] panned = fixture.Frame(60, 200).Split('\n');
        Assert.Contains(panned, row => row.StartsWith("‹", StringComparison.Ordinal) && row.Contains("PROGBITS", StringComparison.Ordinal));
        Assert.Contains("pan +16", panned[^2], StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void F3_static_facts_show_a_bounded_executable_warning_without_running_the_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture uses the Linux local provider."); return; }
        using var fixture = new TerminalSessionFixture("static-elf-facts");
        byte[] truncatedElf = new byte[16];
        "\u007fELF"u8.CopyTo(truncatedElf);
        truncatedElf[4] = 2;
        string path = Path.Join(fixture.Source, "truncated.elf");
        File.WriteAllBytes(path, truncatedElf);
        fixture.Start();
        Assert.True(fixture.WaitListed("truncated.elf"), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            frame.Contains("0x0 / 16 bytes", StringComparison.Ordinal) &&
            frame.Contains("truncated.elf", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("STATIC FACTS", StringComparison.Ordinal) &&
            frame.Contains("ELF (truncated)", StringComparison.Ordinal) &&
            frame.Contains("cut off", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("truncated.elf", narrow, StringComparison.Ordinal);
        Assert.Contains("no execution or pixel decode", narrow, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("READ-ONLY VIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(truncatedElf, File.ReadAllBytes(path));
        Assert.Empty(fixture.Journals());
    }
}
