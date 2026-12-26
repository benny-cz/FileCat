using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Prompt history and completion (M-36): Location completes /tm to /tmp/, lists several matches and steps through them
/// with Tab, and recalls the last location with Up after a restart; the copy destination completes and recalls the same
/// way; the Find form keeps Tab and Down for its fields and recalls the previous Names mask with Ctrl+P after a restart.
/// The history file is private, and nothing with a password is kept.
/// </summary>
public sealed class TerminalPromptHistoryTests
{
    private static string Row(string frame, int row) => frame.Split('\n')[row];

    /// <summary>The prompt row of the 24-row screen, wide enough for the whole field.</summary>
    private static string Prompt(TerminalSessionFixture fixture) => Row(fixture.Frame(220, 24), 22);

    private static void OpenLocation(TerminalSessionFixture fixture)
    {
        fixture.Key("L", KeyMods.Ctrl);
        Assert.Contains("Location >", Prompt(fixture), StringComparison.Ordinal);
        fixture.Key("U", KeyMods.Ctrl);
    }

    [Fact]
    public void Location_completes_with_tab_steps_through_several_matches_and_recalls_after_a_restart()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("prompt-location");
        foreach (string name in new[] { "alpha", "alpine", "beta" }) Directory.CreateDirectory(Path.Join(fixture.Source, name));
        File.WriteAllText(Path.Join(fixture.Source, "alps.txt"), "a file, not a folder");
        fixture.Start();
        Assert.True(fixture.WaitListed("alpine"), fixture.Frame());

        // One match completes, with its separator.
        OpenLocation(fixture);
        fixture.Type("/tm");
        fixture.Key("Tab");
        Assert.True(SpinWait.SpinUntil(() => Prompt(fixture).EndsWith("Location > /tmp/", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), Prompt(fixture));

        // Several: their common start, and the list; Tab steps through them, Shift+Tab back. Location lists folders only.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type(fixture.Source + "/al");
        fixture.Key("Tab");
        Assert.True(SpinWait.SpinUntil(() => Prompt(fixture).EndsWith(fixture.Source + "/alp", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), Prompt(fixture));
        // The list sits above the prompt: a row that counts the matches, then the two folders (the file is not offered).
        string[] listed = fixture.Frame(220, 24).Split('\n');
        int counted = Array.FindIndex(listed, row => row.StartsWith("2 matches  Tab next   Shift+Tab previous", StringComparison.Ordinal));
        Assert.True(counted >= 0, string.Join('\n', listed));
        Assert.Equal("  alpha/", listed[counted + 1]);
        Assert.Equal("  alpine/", listed[counted + 2]);
        Assert.StartsWith("Location > ", listed[counted + 3], StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.EndsWith(fixture.Source + "/alpha/", Prompt(fixture), StringComparison.Ordinal);
        Assert.Contains("1 of 2", fixture.Frame(220, 24), StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.EndsWith(fixture.Source + "/alpine/", Prompt(fixture), StringComparison.Ordinal);
        fixture.Key("Tab", KeyMods.Shift);
        Assert.EndsWith(fixture.Source + "/alpha/", Prompt(fixture), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Opened", StringComparison.Ordinal)), fixture.Frame());

        // After a restart, Up recalls it; Down returns to what the prompt held.
        fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("alpine", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L", KeyMods.Ctrl);
        string draft = Prompt(fixture);
        fixture.Key("Up");
        Assert.EndsWith("Location > " + fixture.Source + "/alpha/", Prompt(fixture), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.Equal(draft, Prompt(fixture));

        // The history file is the account's alone and holds the location.
        string file = Path.Join(fixture.Root, "terminal-history.json");
        Assert.Contains("alpha", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(file) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
    }

    [Fact]
    public void A_completion_that_lands_under_help_fills_its_own_prompt()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("prompt-under-help");
        Directory.CreateDirectory(Path.Join(fixture.Source, "alphadir"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("alphadir", StringComparison.Ordinal)), fixture.Frame());
        OpenLocation(fixture);
        fixture.Type(fixture.Source + "/alp");
        // Help opens before the folder's names arrive; they land under it, in the prompt's own field (H-07).
        fixture.Key("Tab");
        fixture.Key("F1");
        Assert.True(fixture.WaitUnder(frame => Row(frame, 22).TrimEnd().EndsWith("alphadir/", StringComparison.Ordinal),
            frame => frame.Contains("KEY ATLAS", StringComparison.Ordinal)), session.RenderWorkingPageForTests(80, 24));
        fixture.Key("Escape");
        Assert.EndsWith(fixture.Source + "/alphadir/", Prompt(fixture), StringComparison.Ordinal);
        Assert.DoesNotContain("Completing", fixture.Frame(220, 24), StringComparison.Ordinal);
    }

    [Fact]
    public void The_copy_destination_completes_paths_and_recalls_the_last_destination()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("prompt-destination");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        Directory.CreateDirectory(Path.Join(fixture.Destination, "sub"));
        File.WriteAllText(Path.Join(fixture.Destination, "subfile.txt"), "a file the destination may name");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Tab completes, Up/Down recalls", fixture.Frame(), StringComparison.Ordinal);
        // A destination lists files as well as folders.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type(fixture.Destination + "/su");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => frame.Contains("2 matches", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("  subfile.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("> " + fixture.Destination + "/sub/", fixture.Frame(220, 24), StringComparison.Ordinal);
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "sub", "b.txt"))), fixture.Frame());

        // The next copy's destination recalls it with Up.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Up");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("> " + fixture.Destination + "/sub/", fixture.Frame(220, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void Find_keeps_tab_and_down_for_its_fields_and_recalls_the_names_mask_after_a_restart()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("prompt-find");
        File.WriteAllText(Path.Join(fixture.Source, "a.log"), "log");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.log"), fixture.Frame());
        fixture.Key("F");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND FILES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("*.log");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("FIND FILES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Escape");

        fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.log", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND FILES", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Ctrl+P/N History", fixture.Frame(120, 24), StringComparison.Ordinal);
        fixture.Key("P", KeyMods.Ctrl);
        string form = fixture.Frame();
        Assert.StartsWith(">", Row(form, 4), StringComparison.Ordinal);
        Assert.Contains("*.log", Row(form, 4), StringComparison.Ordinal);
        fixture.Key("N", KeyMods.Ctrl);
        Assert.DoesNotContain("*.log", Row(fixture.Frame(), 4), StringComparison.Ordinal);
        // Tab and Down still move between the fields.
        fixture.Key("Tab");
        Assert.StartsWith(">", Row(fixture.Frame(), 5), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.StartsWith(">", Row(fixture.Frame(), 7), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Theory]
    [InlineData("sftp://user:secret@host/path", false)]
    [InlineData("ftp://user:@host/", false)]
    [InlineData("sftp://user@host/path", true)]
    [InlineData("/tmp/a:b@c", true)]
    [InlineData("sftp://host/a:b@c", true)]
    [InlineData("two\nlines", false)]
    [InlineData("", false)]
    public void An_entry_with_a_password_or_a_line_break_is_never_kept(string entry, bool kept) =>
        Assert.Equal(kept, TerminalPromptHistory.MayRemember(entry));
}
