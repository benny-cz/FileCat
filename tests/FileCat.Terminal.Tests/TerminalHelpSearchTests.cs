using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Help opens at the section about the page it covers, finds text with / and n/N in its own field, and starts every section
/// with a key table (M-49).
/// </summary>
public sealed class TerminalHelpSearchTests
{
    private static string Body(string frame) => frame.Split('\n')[4].TrimEnd();

    [Fact]
    public void F1_from_disk_usage_opens_at_its_section_and_slash_stop_finds_how_C_stops_the_scan()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-search");
        File.WriteAllBytes(Path.Join(fixture.Source, "data.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F1");
        string help = fixture.Frame();
        Assert.Contains("[DISK USAGE]", help, StringComparison.Ordinal);
        Assert.Equal("DISK USAGE", Body(help));

        // / opens Help's own field; Enter finds the first match from the top line: the C row of the section's table.
        session.OnKey(new KeyChord("/", KeyMods.None), "/");
        Assert.Contains("Find in Help >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("stop");
        fixture.Key("Enter");
        string found = Body(fixture.Frame());
        Assert.StartsWith("  C ", found, StringComparison.Ordinal);
        Assert.Contains("stops the scan", found, StringComparison.Ordinal);
        Assert.Contains("n next  N previous", fixture.Frame(), StringComparison.Ordinal);
        // n (the letter typed without Shift) goes on to the section's prose, whose paragraph says "C stops the scan and keeps
        // what it read"; N (with Shift) comes back to the table row.
        fixture.Key("N");
        Assert.StartsWith("D reads the active folder", Body(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("N", KeyMods.Shift);
        Assert.StartsWith("  C ", Body(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("DISK USAGE", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Help_search_leaves_the_field_of_the_page_under_it_as_typed()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-search-field");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("abc");
        fixture.Key("F1");
        Assert.Contains("[PROMPTS]", fixture.Frame(), StringComparison.Ordinal);
        session.OnKey(new KeyChord("/", KeyMods.None), "/");
        fixture.Type("tab");
        fixture.Key("Enter");
        fixture.Key("Escape");
        Assert.Contains("Location > abc", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    /// <summary>Help's whole text, one paragraph per line where it fits, wrapped lines joined again.</summary>
    private static string HelpText(LocalTerminalSession session) =>
        string.Join(" ", session.HelpLinesForTests(400).Select(line => line.Text.TrimEnd()));

    [Fact]
    public void Help_says_an_archive_s_replace_rule_asks_for_its_word_and_then_replaces_without_a_question()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-archive-rules");
        string help = HelpText(fixture.Start());
        // M-54: REPLACE asks for its word on the review and asks nothing more; only Ask leaves collisions to Operations.
        Assert.DoesNotContain("Ask and Replace require a separate decision in Operations", help, StringComparison.Ordinal);
        Assert.Contains("Ask leaves each name that collides to a decision in Operations, Skip keeps the existing member, and " +
            "Replace asks for replace typed on the review, then replaces existing members without asking again.", help,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Help_names_the_typed_words_and_keys_the_pages_ask_for_now()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-words");
        string help = HelpText(fixture.Start());
        // M-44: each word is typed, in any case, then Enter; no page takes a bare letter or an upper-case word any longer.
        foreach (string old in new[] { "typing DELETE", "type DELETE", "needs REBASE", "needs OVERWRITE", "needs CREATE",
            "Type REPLACE", "typing MOVE", "D deletes only", "F finishes or B rolls back" })
            Assert.DoesNotContain(old, help, StringComparison.Ordinal);
        foreach (string now in new[] { "F8 permanently deletes one file: type delete, then Enter.",
            "type finish or rollback, then Enter applies it", "asks for rebase, typed before Enter",
            "a changed file asks for overwrite and a missing name for create, typed before Enter",
            "permanent removal of exact members: type delete, then Enter.", "type delete, in any case, then Enter.",
            "Type replace, then Enter or F9", "asks for move typed (move and replace with the Replace rule)",
            "deletes only the exact approved incomplete artifact: type delete, then Enter." })
            Assert.Contains(now, help, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_longer_than_its_column_keeps_a_space_before_its_action()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-key-column");
        var session = fixture.Start();
        session.Host = TerminalHost.Detect(name => name == "TERM_PROGRAM" ? "Apple_Terminal" : null, kittyKeyboard: false, macOS: true);
        var lines = session.HelpLinesForTests(120);
        // The route for the pages that macOS Terminal scrolls itself fills the 15-cell column; such a key ran into its action.
        Assert.Contains(lines, line => line.Text.TrimEnd() == "  Shift+PgUp/PgDn pages; Up/Down a line");
        Assert.Contains(lines, line => line.Text.TrimEnd() == "  D              analyzes this folder");
    }

    [Fact]
    public void A_key_rows_action_wraps_under_itself_at_a_compact_width()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-key-wrap");
        var lines = fixture.Start().HelpLinesForTests(40).Select(line => line.Text.TrimEnd()).ToList();
        // At 40 columns the action of SERVERS' Ctrl+L takes two rows: the second starts under the action, not at column 0.
        int row = lines.FindIndex(line => line.StartsWith("  Ctrl+L         opens sftp://", StringComparison.Ordinal));
        Assert.True(row >= 0, string.Join("\n", lines));
        Assert.StartsWith(new string(' ', 17), lines[row + 1], StringComparison.Ordinal);
        Assert.Equal("opens sftp://, ftpes:// and other addresses",
            lines[row]["  Ctrl+L         ".Length..] + " " + lines[row + 1].TrimStart());
        Assert.All(lines, line => Assert.True(TerminalText.Width(line) <= 40, line));
    }

    [Fact]
    public void Every_section_starts_with_its_key_table()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("help-tables");
        var session = fixture.Start();
        foreach (int width in new[] { 60, 80, 120 })
        {
            var lines = session.HelpLinesForTests(width);
            int sections = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Tone != FrameTone.Accent) continue;
                sections++;
                bool taskFirst = LocalTerminalSession.HelpReadabilityEnabled && lines[i].Text == "REVIEWED TRANSFERS";
                Assert.True(i + 1 < lines.Count && (taskFirst
                    ? lines[i + 1].Tone == FrameTone.Default && lines[i + 1].Text.StartsWith("Copy to the other panel.", StringComparison.Ordinal)
                    : lines[i + 1].Tone == FrameTone.Target && lines[i + 1].Text.StartsWith("  ", StringComparison.Ordinal)),
                    $"{lines[i].Text} at {width}");
                Assert.True(TerminalText.Width(lines[i + 1].Text) <= width, lines[i + 1].Text);
            }
            Assert.True(sections >= 20, $"{sections} sections at {width}");
        }
    }
}
