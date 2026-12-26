using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// File content as itself (H-08): the viewer and file diff expand tabs to 8-cell stops from the line's start, show each
/// backslash once, and underline FileCat's own escapes (an ESC byte), never the literal text of one; C shows tab markers.
/// Names and messages keep their evidence form.
/// </summary>
public sealed class TerminalContentTextTests
{
    private const string Esc = "\u001b";

    [Fact]
    public void Content_expands_tabs_to_stops_and_shows_backslashes_once()
    {
        Assert.Equal("a       b               c", TerminalText.ContentEvidence("a\tb\t\tc"));
        Assert.Equal("1234567 x", TerminalText.ContentEvidence("1234567\tx"));
        Assert.Equal("12345678        x", TerminalText.ContentEvidence("12345678\tx"));
        // From where the file's line already is: 5 cells in, a tab reaches 8.
        Assert.Equal("   x", TerminalText.ContentEvidence("\tx", startCell: 5));
        Assert.Equal(@"C:\x", TerminalText.ContentEvidence(@"C:\x"));
        Assert.Equal("\"%d\\n\"", TerminalText.ContentEvidence("\"%d\\n\""));
        var escapes = new List<(int Start, int Length)>();
        string shown = TerminalText.ContentEvidence("a" + Esc + "[31m" + @" \u{1B}", escapes);
        Assert.Equal(@"a\u{1B}[31m \u{1B}", shown);
        // Only the ESC byte's escape is FileCat's; the literal text is the file's own.
        Assert.Equal([(1, 6)], escapes);
        // Names keep their evidence form: a tab and a backslash stay escaped there.
        Assert.Equal(@"a\u{9}b\\c", TerminalText.Evidence("a\tb\\c"));
    }

    [Fact]
    public void Show_controls_marks_each_tab_start_and_escapes_a_literal_marker()
    {
        string arrow = ((char)0x2192).ToString();
        var escapes = new List<(int Start, int Length)>();
        string shown = TerminalText.ContentEvidence("a\tb" + arrow, escapes, showControls: true);
        Assert.Equal("a" + arrow + "      b" + @"\u{2192}", shown);
        Assert.Single(escapes);
        Assert.Equal("a       b" + arrow, TerminalText.ContentEvidence("a\tb" + arrow));
    }

    private static string WriteSample(string folder, string name)
    {
        string path = Path.Join(folder, name);
        File.WriteAllText(path, "col\tnext\tend\n" + "1234567\tx\n" + @"C:\x" + "\n" + "\"%d\\n\"" + "\n" +
            Esc + "[31m red " + @"\u{1B}" + "\n");
        return path;
    }

    [Fact]
    public void The_viewer_shows_content_as_itself_and_underlines_only_its_own_escapes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("content-viewer");
        WriteSample(fixture.Source, "sample.txt");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("sample.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("col", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 30);
        Assert.Contains("col     next    end", frame, StringComparison.Ordinal);
        Assert.Contains("1234567 x", frame, StringComparison.Ordinal);
        Assert.Contains(@"C:\x", frame, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\\x", frame, StringComparison.Ordinal);
        Assert.Contains("\"%d\\n\"", frame, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\u{9}", frame, StringComparison.Ordinal);
        // The ESC byte's escape is a run of its own in the escape tone; the literal text in the file is not.
        var runs = session.Render(100, 30).Runs;
        var underlined = runs.Where(run => run.Tone == FrameTone.Escape).Select(run => run.Text).ToArray();
        Assert.Equal([@"\u{1B}"], underlined);
        Assert.Contains(runs, run => run.Tone != FrameTone.Escape && run.Text.EndsWith(@"red \u{1B}", StringComparison.Ordinal));
        // C marks each tab start.
        fixture.Key("C");
        Assert.Contains("col" + ((char)0x2192) + "    next" + ((char)0x2192) + "   end", fixture.Frame(100, 30), StringComparison.Ordinal);
        fixture.Key("C");
        // Panning counts expanded cells: 16 of them pass "col     next    ".
        fixture.Key("Right");
        Assert.Contains("‹end", fixture.Frame(100, 30), StringComparison.Ordinal);
        fixture.Key("Left");
        // -x sets the stops to 4, then 2, then 8 again.
        fixture.Type("-");
        fixture.Type("x");
        Assert.Contains("col next    end", fixture.Frame(100, 30), StringComparison.Ordinal);
        fixture.Type("-");
        fixture.Type("x");
        Assert.Contains("col next  end", fixture.Frame(100, 30), StringComparison.Ordinal);
        fixture.Type("-");
        fixture.Type("x");
        Assert.Contains("col     next    end", fixture.Frame(100, 30), StringComparison.Ordinal);
        // A search hit covers the cells its characters expand to.
        session.OnKey(new KeyChord("/", KeyMods.Shift), "/");
        fixture.Type("next");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(f => f.Contains("Found at 0x", StringComparison.Ordinal) &&
            f.Contains("col     next    end", StringComparison.Ordinal)), fixture.Frame());
        var marked = session.Render(100, 30).Runs.Where(run => run.Emphasis && run.Text == "next").ToArray();
        Assert.Single(marked);
        int lineStart = session.Render(100, 30).Runs.First(run => run.Text.Contains("col     next", StringComparison.Ordinal)).Text
            .IndexOf("col", StringComparison.Ordinal);
        Assert.Equal(lineStart + 8, marked[0].X);
    }

    [Fact]
    public void File_diff_shows_content_as_itself_in_its_removed_and_added_roles()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("content-diff");
        WriteSample(fixture.Source, "same.txt");
        File.WriteAllText(Path.Join(fixture.Destination, "same.txt"), "col\tnext\tEND\n" + @"C:\y" + "\n" + Esc + "x\n");
        var session = fixture.Start();
        Assert.True(fixture.WaitListedInBoth("same.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("next", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(120, 40);
        Assert.Contains("col     next    end", frame, StringComparison.Ordinal);
        Assert.Contains("col     next    END", frame, StringComparison.Ordinal);
        Assert.Contains(@"C:\x", frame, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", frame.Replace(@"\\server", "", StringComparison.Ordinal), StringComparison.Ordinal);
        var runs = session.Render(120, 40).Runs;
        Assert.Contains(runs, run => run.Tone == FrameTone.Warning && run.Text.StartsWith("< ", StringComparison.Ordinal));
        Assert.Contains(runs, run => run.Tone == FrameTone.Success && run.Text.StartsWith("> ", StringComparison.Ordinal));
        Assert.Contains(runs, run => run.Tone == FrameTone.Escape && run.Text == @"\u{1B}");
        fixture.Key("C");
        Assert.Contains("col" + ((char)0x2192) + "    next", fixture.Frame(120, 40), StringComparison.Ordinal);
    }
}
