namespace FileCat.Terminal.Tests;

/// <summary>
/// H-13: nothing a page draws can put a raw control or bidi character on the terminal, and file diff escapes exception
/// text where it is set. H-10: Help says what Replace does to the previous file on each system.
/// </summary>
public sealed class TerminalControlGuardTests
{
    private static IEnumerable<char> Unsafe()
    {
        for (int c = 0; c < 0x20; c++) yield return (char)c;
        for (int c = 0x7f; c <= 0x9f; c++) yield return (char)c;
        yield return (char)0x061c;
        yield return (char)0x200e;
        yield return (char)0x200f;
        for (int c = 0x202a; c <= 0x202e; c++) yield return (char)c;
        for (int c = 0x2066; c <= 0x2069; c++) yield return (char)c;
    }

    [Fact]
    public void Put_never_emits_a_raw_control_or_bidi_character_and_shows_each_as_its_escape()
    {
        foreach (char c in Unsafe())
        {
            var frame = new TerminalFrame(80, 4);
            frame.Put(0, 0, "a" + c + "b");
            frame.Put(3, 0, "Esc Back " + c);
            foreach (var run in frame.Runs)
                Assert.DoesNotContain(run.Text, ch => TerminalFrame.IsUnsafe(ch));
            Assert.StartsWith($"a\\u{{{(int)c:X}}}b", frame.AsMonospaceText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_character_the_guard_lets_through_is_safe()
    {
        var all = new System.Text.StringBuilder();
        for (int c = 0; c < 0x10000; c++)
            if (!char.IsSurrogate((char)c)) all.Append((char)c);
        string guarded = TerminalFrame.GuardControls(all.ToString());
        Assert.DoesNotContain(guarded, ch => TerminalFrame.IsUnsafe(ch));
        // Text with nothing to escape comes back as the same instance: the guard costs a scan, not a copy.
        const string plain = "Plain text, 123 → ok";
        Assert.Same(plain, TerminalFrame.GuardControls(plain));
    }

    [Fact]
    public void File_diff_escapes_a_hostile_name_carried_by_an_exception()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("diff-hostile-exception");
        string name = "a" + (char)0x1b + "[31mred" + (char)0x07 + "bell" + (char)0x9b + "csi" + (char)0x202e + "evil.txt";
        File.WriteAllText(Path.Join(fixture.Source, name), "left");
        File.WriteAllText(Path.Join(fixture.Destination, name), "right");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => fixture.Frame(200, 24).Contains("bell", StringComparison.Ordinal)), fixture.Frame(200, 24));
        // Listed, then gone: opening it fails with an exception whose message holds the raw name.
        File.Delete(Path.Join(fixture.Source, name));
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Cannot compare:", StringComparison.Ordinal)), fixture.Frame());
        var rendered = fixture.Session!.Render(120, 30);
        foreach (var run in rendered.Runs) Assert.DoesNotContain(run.Text, ch => TerminalFrame.IsUnsafe(ch));
        string shown = rendered.AsMonospaceText();
        Assert.Contains("\\u{1B}[31mred\\u{7}bell\\u{9B}csi\\u{202E}evil.txt", shown, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Help_says_what_replace_does_to_the_previous_file_on_each_system()
    {
        string windows = LocalTerminalSession.ReplaceHelpText(windows: true);
        Assert.Contains("Replace deletes the previous file", windows, StringComparison.Ordinal);
        Assert.Contains("nothing goes to the Recycle Bin", windows, StringComparison.Ordinal);
        Assert.Contains("Undo cannot restore", windows, StringComparison.Ordinal);
        Assert.DoesNotContain("keeps the previous file", windows, StringComparison.Ordinal);
        string unix = LocalTerminalSession.ReplaceHelpText(windows: false);
        Assert.Contains("keeps the previous file in the Trash", unix, StringComparison.Ordinal);
        Assert.DoesNotContain("Recycle Bin", unix, StringComparison.Ordinal);
    }
}
