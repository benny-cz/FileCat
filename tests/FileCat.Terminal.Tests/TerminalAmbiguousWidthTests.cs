using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// M-66 on the screen: where the terminal draws East Asian Ambiguous characters wide, lists escape them and every other row
/// shows them as themselves, counted as two cells, with a blank cell kept at the row's end for each; right-to-left names
/// show in visual order or escaped; and in mode 2027 emoji sequences show as one glyph while list columns stay aligned.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalAmbiguousWidthTests : IDisposable
{
    public TerminalAmbiguousWidthTests() => TerminalTextPolicy.Reset();

    public void Dispose() => TerminalTextPolicy.Reset();

    private static string FocusedRow(string frame) => frame.Split('\n').FirstOrDefault(line => line.StartsWith('>')) ?? "";

    private static ComposedCell[]? ComposedRow(LocalTerminalSession session, int width, int height, string holding)
    {
        var rows = session.Render(width, height).Compose(TerminalLook.Current).Rows;
        return rows.FirstOrDefault(row => string.Concat(row.Select(cell => cell.Text)).Contains(holding, StringComparison.Ordinal));
    }

    [Fact]
    public void Lists_escape_wide_ambiguous_letters_and_the_detail_line_reads_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.AmbiguousWideAnswered();
        using var fixture = new TerminalSessionFixture("ambiguous-wide-list");
        foreach (string name in new[] { "café.txt", "αβγ.txt", "Пр.txt", "plain.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), "12345");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("plain.txt", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 24);
        Assert.Contains(@"caf\u{E9}.txt", frame, StringComparison.Ordinal);
        Assert.Contains(@"\u{3B1}\u{3B2}\u{3B3}.txt", frame, StringComparison.Ordinal);
        Assert.Contains(@"\u{41F}\u{440}.txt", frame, StringComparison.Ordinal);
        fixture.Key("Home");
        for (int i = 0; i < 6 && !FocusedRow(fixture.Frame(100, 24)).Contains(@"caf\u{E9}", StringComparison.Ordinal); i++) fixture.Key("Down");
        Assert.Contains(@"caf\u{E9}", FocusedRow(fixture.Frame(100, 24)), StringComparison.Ordinal);
        // The detail line names it readably; é takes two cells there, and the row keeps one blank cell at its end for it.
        var row = ComposedRow(session, 100, 24, "\"café.txt\"");
        Assert.NotNull(row);
        Assert.Equal(1, ComposedFrame.AmbiguousWideCount(row));
        int at = Array.FindIndex(row, cell => cell.Text == "é");
        Assert.Equal("", row[at + 1].Text);
        Assert.Equal(" ", row[^1].Text);
        // No list row holds an ambiguous character, so their columns are exact.
        var listRow = ComposedRow(session, 100, 24, "plain.txt");
        Assert.NotNull(listRow);
        Assert.Equal(0, ComposedFrame.AmbiguousWideCount(listRow));
    }

    [Fact]
    public void A_prompt_counts_wide_ambiguous_characters_as_two_cells()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.AmbiguousWideAnswered();
        using var fixture = new TerminalSessionFixture("ambiguous-wide-prompt");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        var before = session.Render(100, 24).Cursor;
        Assert.NotNull(before);
        fixture.Type("é①…");
        var after = session.Render(100, 24).Cursor;
        Assert.NotNull(after);
        Assert.Equal(before.Value.X + 6, after.Value.X);
        Assert.Contains("é①…", fixture.Frame(100, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void The_viewer_shows_ambiguous_text_as_itself_and_keeps_the_rows_slack()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.AmbiguousWideAnswered();
        using var fixture = new TerminalSessionFixture("ambiguous-wide-viewer");
        string line = "Greek α, quotes “x”, circled ① and é end";
        File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), line + "\n" + new string('x', 200) + "é\n");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Greek", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains(line, fixture.Frame(100, 24), StringComparison.Ordinal);
        var row = ComposedRow(session, 100, 24, "Greek");
        Assert.NotNull(row);
        // Only the file's own line holds ambiguous characters: the rules and the gutter are ASCII here.
        foreach (var other in session.Render(100, 24).Compose(TerminalLook.Current).Rows)
        {
            string shown = string.Concat(other.Select(cell => cell.Text));
            if (!shown.Contains("Greek", StringComparison.Ordinal))
                Assert.True(ComposedFrame.AmbiguousWideCount(other) == 0, shown);
        }
        // The gutter's line is ASCII here; the five ambiguous characters are the file's.
        Assert.Contains("1 | Greek", string.Concat(row.Select(cell => cell.Text)), StringComparison.Ordinal);
        int wide = ComposedFrame.AmbiguousWideCount(row);
        Assert.True(wide == 5, string.Join(" ", row.Where(cell => TerminalText.IsAmbiguousWideElement(cell.Text))
            .Select(cell => ((int)cell.Text[0]).ToString("X"))) + " in " + string.Concat(row.Select(cell => cell.Text)));
        Assert.All(row[^wide..], cell => Assert.Equal(" ", cell.Text));
        fixture.Key("Escape");
    }

    [Fact]
    public void FileCats_own_glyphs_take_ascii_where_ambiguous_characters_draw_wide()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.AmbiguousWideAnswered();
        using var fixture = new TerminalSessionFixture("ambiguous-wide-glyphs");
        string name = "a-very-long-report-name-that-cannot-fit-in-a-narrow-panel-column.pdf";
        File.WriteAllText(Path.Join(fixture.Source, name), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(".pdf", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(80, 24);
        // The long name is cut in its middle with "..", and no row holds an ambiguous glyph of FileCat's own.
        Assert.Contains("..", frame.Split('\n').First(text => text.Contains(".pdf", StringComparison.Ordinal)), StringComparison.Ordinal);
        foreach (var row in session.Render(80, 24).Compose(TerminalLook.Current).Rows)
            Assert.True(ComposedFrame.AmbiguousWideCount(row) == 0, string.Concat(row.Select(cell => cell.Text)));
    }

    [Fact]
    public void Right_to_left_names_show_in_visual_order_or_escaped()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string shalom = new(new[] { (char)0x5E9, (char)0x5DC, (char)0x5D5, (char)0x5DD });
        string visual = new(new[] { (char)0x5DD, (char)0x5D5, (char)0x5DC, (char)0x5E9 });
        using var fixture = new TerminalSessionFixture("right-to-left-names");
        File.WriteAllText(Path.Join(fixture.Source, shalom + ".txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "plain.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("plain.txt"), fixture.Frame());
        Assert.Contains(visual + ".txt", fixture.Frame(100, 24), StringComparison.Ordinal);
        TerminalText.RightToLeft = RightToLeftNames.Escape;
        Assert.Contains(@"\u{5E9}\u{5DC}\u{5D5}\u{5DD}.txt", fixture.Frame(100, 24), StringComparison.Ordinal);
    }

    [Fact]
    public void In_mode_2027_emoji_sequences_show_as_one_glyph_and_list_columns_stay_aligned()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string coder = char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F4BB);
        string heart = ((char)0x2764).ToString() + (char)0xFE0F;
        TerminalText.GraphemeClusters = true;
        using var fixture = new TerminalSessionFixture("grapheme-clusters");
        foreach (string name in new[] { coder + ".txt", heart + ".txt", "ab.txt" })
            File.WriteAllText(Path.Join(fixture.Source, name), "12345");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ab.txt", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 24);
        Assert.Contains(coder + ".txt", frame, StringComparison.Ordinal);
        Assert.Contains(@"\u{2764}\u{FE0F}.txt", frame, StringComparison.Ordinal);
        // The cluster takes two cells, as "ab" does: the size column starts at the same cell in both rows.
        var rows = session.Render(100, 24).Compose(TerminalLook.Current).Rows;
        int SizeColumn(string holding)
        {
            var row = rows.First(cells => string.Concat(cells.Select(cell => cell.Text)).Contains(holding, StringComparison.Ordinal));
            int name = Array.FindIndex(row, cell => cell.Text == "t");
            return Array.FindIndex(row, name, cell => cell.Text == "5");
        }
        Assert.Equal(SizeColumn("ab.txt"), SizeColumn(coder + ".txt"));
    }
}
