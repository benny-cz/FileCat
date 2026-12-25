namespace FileCat.Terminal.Tests;

/// <summary>The S prompt jumps to the first matching name as it is typed; Enter keeps the position, Esc restores it (M-48).</summary>
public sealed class TerminalTypeAheadTests
{
    private static string FocusedRow(string frame) =>
        frame.Split('\n').FirstOrDefault(line => line.StartsWith(">", StringComparison.Ordinal)) ?? "";

    [Fact]
    public void Typing_in_the_S_prompt_jumps_to_the_first_match_and_Esc_returns()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("type-ahead");
        foreach (string name in new[] { "alpha.txt", "annotations.txt", "beta.txt", "notes.md", "zeta.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("zeta.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        Assert.Contains("zeta.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);

        // A name that starts with the text comes first: "not" finds notes.md, not annotations.txt, before Enter.
        fixture.Key("S");
        fixture.Type("not");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Find name > not", fixture.Frame(), StringComparison.Ordinal);
        // Esc puts the focus back on the row the prompt opened on.
        fixture.Key("Escape");
        Assert.Contains("zeta.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);

        // Enter keeps the found row, and N goes on to the next name that contains the text.
        fixture.Key("S");
        fixture.Type("not");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("notes.md", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        Assert.StartsWith("Found \"notes.md\"", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("annotations.txt", StringComparison.Ordinal)), fixture.Frame());

        // Text that matches nothing says so and leaves the focus where it is.
        fixture.Key("S");
        fixture.Type("qqq");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No visible name contains", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("annotations.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void Text_that_starts_no_name_jumps_to_the_first_name_that_contains_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("type-ahead-part");
        foreach (string name in new[] { "alpha.txt", "annotations.txt", "beta.txt", "notes.md", "zeta.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), name);
        fixture.Start();
        Assert.True(fixture.WaitListed("zeta.txt"), fixture.Frame());
        fixture.Key("End");
        // No name starts with "tations": the second search, started from the owner loop once the first found nothing,
        // finds the name that contains it, from the row the prompt opened on round to the top.
        fixture.Key("S");
        fixture.Type("tations");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("annotations.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("No visible name contains", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("zeta.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
    }

    [Fact]
    public void The_actions_menu_names_the_text_found_once_escaped()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("type-ahead-escaped");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("S");
        fixture.Type(@"a\b");
        fixture.Key("Enter");
        // N and P in the Actions menu name the text as names show it: a \ escaped once, as on the status line.
        fixture.Key("C");
        string menu = fixture.Frame(100, 60);
        string shown = TerminalText.NameEvidence(@"a\b");
        Assert.Contains("Find the next name with " + shown, menu, StringComparison.Ordinal);
        Assert.Contains("Find the previous name with " + shown, menu, StringComparison.Ordinal);
        Assert.DoesNotContain(TerminalText.Evidence(shown), menu, StringComparison.Ordinal);
    }

    [Fact]
    public void Esc_returns_to_the_item_the_prompt_opened_on_after_a_refresh_moved_its_row()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("type-ahead-moved");
        foreach (string name in new[] { "b.txt", "c.txt", "d.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), name);
        fixture.Start();
        Assert.True(fixture.WaitListed("d.txt"), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Down");
        Assert.Contains("c.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("S");
        // The folder watch adds a row above c.txt while the prompt is open.
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("c.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // Esc puts the focus back on c.txt, not on the row c.txt had.
        fixture.Key("Escape");
        Assert.Contains("c.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // Emptying the prompt does too.
        fixture.Key("S");
        File.WriteAllText(Path.Join(fixture.Source, "a2.txt"), "a");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a2.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("d");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("d.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Back");
        Assert.Contains("c.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Escape");
    }
}
