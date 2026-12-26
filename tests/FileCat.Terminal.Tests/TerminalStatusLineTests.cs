using FileCat.Core.Commands;
using FileCat.Core.FileSystem;

namespace FileCat.Terminal.Tests;

/// <summary>A message belongs to the key that set it: the next key ends it, on the panels and in disk usage (L-29, M-31).</summary>
public sealed class TerminalStatusLineTests
{
    [Fact]
    public void A_panel_message_ends_with_the_next_key_even_one_that_does_not_move_the_focus()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("status-next-key");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home"); // The parent row: there is nothing to copy.
        fixture.Key("C", KeyMods.Ctrl);
        Assert.Equal("Focus or mark a local item before copying or cutting.", session.StatusForTests);
        Assert.Contains("Focus or mark a local item", fixture.Frame(), StringComparison.Ordinal);
        // Ctrl+D moves nothing and says nothing of its own; the old message ends with it.
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Equal("", session.StatusForTests);
        Assert.DoesNotContain("Focus or mark a local item", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_panel_message_ends_with_a_click_as_with_a_key()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("status-click");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home"); // The parent row: there is nothing to copy.
        fixture.Key("C", KeyMods.Ctrl);
        Assert.Equal("Focus or mark a local item before copying or cutting.", session.StatusForTests);
        // A click on b.txt's row (the parent row, then a.txt and b.txt, from the panel's fourth row) ends the message.
        Assert.True(session.OnMouse(2, 5, TerminalMouseAction.Focus));
        Assert.Equal("", session.StatusForTests);
        Assert.Contains(">  b.txt", fixture.Frame(), StringComparison.Ordinal);
        // A message, then a click on the row already focused: the click is input too.
        fixture.Key("Home");
        fixture.Key("C", KeyMods.Ctrl);
        Assert.NotEqual("", session.StatusForTests);
        Assert.True(session.OnMouse(2, 3, TerminalMouseAction.Focus));
        Assert.Equal("", session.StatusForTests);
    }

    [Fact]
    public void The_marks_row_and_disk_usage_show_the_volume_free_and_total_space()
    {
        // The panels' volume shows its free and total space on the marks row, df style, and disk usage shows the analyzed
        // volume's (L-32).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("status-free-space");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.NotNull(FileSystemCapacity.QuerySpace(fixture.Source));
        // Each panel's volume is read by itself; "Free R" stands alone until the active panel's is known too.
        Assert.True(fixture.WaitFor(frame => frame.Contains("   Free ", StringComparison.Ordinal) &&
            !frame.Contains("   Free R ", StringComparison.Ordinal)), fixture.Frame());
        string row = fixture.Frame().Split('\n').First(line => line.Contains("   Free ", StringComparison.Ordinal));
        Assert.StartsWith("Left 0 marked   Right 0 marked   Free ", row, StringComparison.Ordinal);
        Assert.Matches(@"Free [0-9.]+[KMGTPE]? of [0-9.]+[KMGTPE]?", row);
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        Assert.Matches(@"Done: .* free of [0-9.]+[KMGTPE]?", fixture.Frame(120, 24));
    }

    [Fact]
    public void A_disk_usage_message_ends_with_the_next_key_and_Esc_leaves_none_on_the_panels()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("status-disk-usage");
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        File.WriteAllBytes(Path.Join(fixture.Source, "sub", "data.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("sub/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        // The table follows "Done:"; until it shows, the keys have nothing to act on.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("100.0%", StringComparison.Ordinal)), fixture.Frame());
        // Into sub/, then Enter on its file: only folders open here.
        fixture.Key("Home");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.StartsWith("Only folders open here", session.StatusForTests, StringComparison.Ordinal);
        // Backspace goes back up and says nothing of its own: the message does not outlive it.
        fixture.Key("Back");
        Assert.Equal("", session.StatusForTests);
        Assert.DoesNotContain("Only folders open here", fixture.Frame(), StringComparison.Ordinal);
        // M names the measure; Esc returns to the panels, which show the focused item's line, not that message.
        fixture.Key("M");
        Assert.StartsWith("Measure:", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("", session.StatusForTests);
        Assert.Empty(fixture.Journals());
    }
}
