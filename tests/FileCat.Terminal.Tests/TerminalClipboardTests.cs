using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalClipboardTests
{
    /// <summary>
    /// A message wider than its row takes rows from the bottom of the panel list, so a 60-column terminal reads it whole;
    /// the marks row moves up and stays, and the next key that moves the focus gives the rows back. The clipboard's status
    /// had been cut after "press Ctrl+V; pa".
    /// </summary>
    [Fact]
    public void A_long_message_takes_the_rows_it_needs_until_the_focus_moves()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-long-status");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)));
        fixture.Key("End");
        Assert.StartsWith("TARGET R ", fixture.Frame(60, 18).Split('\n')[^3], StringComparison.Ordinal);
        fixture.Key("C", KeyMods.Ctrl);
        const string status = "Internal clipboard: 1 item to copy. In a local target folder, B (or Ctrl+V) starts a fresh paste review.";
        foreach ((int width, int height) in new[] { (60, 18), (80, 24) })
        {
            string[] rows = fixture.Frame(width, height).Split('\n');
            Assert.Equal(status, rows[^3].TrimEnd() + " " + rows[^2].TrimEnd());
            Assert.Contains("marked", rows[^4], StringComparison.Ordinal);
        }
        Assert.StartsWith("TARGET R ", fixture.Frame(60, 18).Split('\n')[^4], StringComparison.Ordinal);
        fixture.Key("Up");
        string[] after = fixture.Frame(60, 18).Split('\n');
        Assert.StartsWith("TARGET R ", after[^3], StringComparison.Ordinal);
        Assert.DoesNotContain(after, row => row.Contains("Internal clipboard", StringComparison.Ordinal));
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Windows Terminal turns Ctrl+V into a text paste, which the panels ignore: B pastes FileCat's buffer instead, the hint
    /// names it, and a paste on the panels starts nothing and says which key pastes (M-57).
    /// </summary>
    [Fact]
    public void B_reviews_a_paste_of_the_buffer_and_pasted_text_on_the_panels_starts_nothing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-b-key");
        string source = Path.Join(fixture.Source, "data.bin");
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("C", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(_ => session.StatusForTests.Contains("B (or Ctrl+V) starts a fresh paste review",
            StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        // A bracketed paste, as Windows Terminal sends for Ctrl+V, of a path and of key names: nothing opens or acts.
        foreach (string text in new[] { source, "F5", "\r", "y\r" })
        {
            session.OnPaste(text);
            Assert.DoesNotContain("F8 Start", fixture.Frame(60, 18), StringComparison.Ordinal);
            Assert.Equal("Pasted text does nothing on the panels: B pastes FileCat's file buffer; Ctrl+L takes a path.",
                session.StatusForTests);
        }
        // B, the key the hint names, opens the copy review into the active folder.
        fixture.Key("B");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains(fixture.Destination, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.False(File.Exists(Path.Join(fixture.Destination, "data.bin")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Internal_copy_survives_panel_navigation_but_requires_a_fresh_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-copy");
        byte[] bytes = "A\0a"u8.ToArray();
        string source = Path.Join(fixture.Source, "data.bin");
        string target = Path.Join(fixture.Destination, "data.bin");
        File.WriteAllBytes(source, bytes);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("C", KeyMods.Ctrl);
        Assert.Contains("Internal clipboard: 1 item to copy", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Home");
        fixture.Key("Enter"); // leave the captured source folder before pasting
        fixture.Key("Tab");
        fixture.Key("V", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains(fixture.Source, StringComparison.Ordinal) &&
            frame.Contains(fixture.Destination, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.False(File.Exists(target));
        Assert.Empty(fixture.Journals());

        // The captured source is still the old panel's item; the destination panel is now active.
        fixture.Key("V", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(_ => File.Exists(target) && !fixture.Session!.HasActiveWork), fixture.Frame());
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Internal_cut_moves_only_after_review_and_refuses_a_changed_source()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-cut");
        string source = Path.Join(fixture.Source, "cut.bin");
        string target = Path.Join(fixture.Destination, "cut.bin");
        File.WriteAllBytes(source, "before"u8.ToArray());
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("cut.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("X", KeyMods.Ctrl);
        fixture.Key("Tab");
        fixture.Key("V", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
        Assert.Empty(fixture.Journals());

        // A new review must inspect today's source, even though the buffer was captured before navigation.
        File.WriteAllBytes(source, "changed content"u8.ToArray());
        fixture.Key("V", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was listed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Internal_cut_moves_the_reviewed_file_and_terminal_text_paste_stays_inert()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("clipboard-move");
        string source = Path.Join(fixture.Source, "move.bin");
        string target = Path.Join(fixture.Destination, "move.bin");
        File.WriteAllBytes(source, "move me"u8.ToArray());
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("move.bin", StringComparison.Ordinal)));
        fixture.Session!.OnPaste(source + "\n");
        fixture.Key("Tab");
        fixture.Key("V", KeyMods.Ctrl);
        Assert.Contains("clipboard is empty", fixture.Frame(), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
        Assert.Empty(fixture.Journals());

        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("X", KeyMods.Ctrl);
        fixture.Key("Tab");
        fixture.Key("V", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains("Move 1 item", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(_ => File.Exists(target) && !File.Exists(source) &&
            !fixture.Session!.HasActiveWork), fixture.Frame());
        Assert.Equal("move me"u8.ToArray(), File.ReadAllBytes(target));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }
}
