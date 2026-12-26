using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A text that a person has to read before acting is not cut while its page has rows for it
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.10, rule T-L4).
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalFrameRoomTests : IDisposable
{
    private static readonly FixtureTexts s_texts = new(LanguageRegistry.English,
    [
        new("The copy stays until its bytes have been compared.", MessageFlags.ReadBeforeActing),
        new("The copy has its own name in the other panel."),
        new("Look at the copy, then {key:F8} Delete ends it.", MessageFlags.ReadBeforeActing),
    ]);

    private static LocalizedText Warning => s_texts.Of(0);
    private static LocalizedText Note => s_texts.Of(1);

    public TerminalFrameRoomTests() => TerminalTextPolicy.Reset();

    public void Dispose() => TerminalTextPolicy.Reset();

    /// <summary>A page with these rows: a text, a line that is laid out already, data, or nothing.</summary>
    private static TerminalFrame Page(int width, params object?[] rows)
    {
        var frame = new TerminalFrame(width, rows.Length);
        foreach (var (y, row) in rows.Index())
            if (row is LocalizedText text) frame.Put(y, 0, text);
            else if (row is TerminalLine line) frame.Put(y, 0, line);
            else if (row is string data) frame.Put(y, 0, data);
        return frame;
    }

    private static string[] Shown(TerminalFrame frame)
    {
        var composed = frame.Compose(TerminalLook.Build(new LookInputs()));
        return [.. Enumerable.Range(0, composed.Height).Select(row => composed.RowText(row).TrimEnd())];
    }

    [Fact]
    public void A_warning_takes_the_empty_rows_below_it()
    {
        var frame = Page(21, "Copy", Warning, null, null, null, "a.txt", "Esc Back");
        Assert.Equal(0, frame.MakeRoom());
        Assert.Equal(["Copy", "The copy stays until", "its bytes have been", "compared.", "", "a.txt", "Esc Back"], Shown(frame));
    }

    [Fact]
    public void A_warning_takes_the_empty_rows_above_it_where_there_is_none_below()
    {
        var frame = Page(21, "Copy", null, null, null, Warning, "a.txt", "Esc Back");
        Assert.Equal(0, frame.MakeRoom());
        Assert.Equal(["Copy", "", "The copy stays until", "its bytes have been", "compared.", "a.txt", "Esc Back"], Shown(frame));
    }

    /// <summary>One empty row stands between two paragraphs, so it goes only when no other is left.</summary>
    [Fact]
    public void A_single_empty_row_goes_last()
    {
        var frame = Page(21, "Copy", null, Warning, "a.txt", null, "b.txt", null, null, "Esc Back");
        Assert.Equal(0, frame.MakeRoom());
        Assert.Equal(["Copy", "", "The copy stays until", "its bytes have been", "compared.", "a.txt", "b.txt", "", "Esc Back"], Shown(frame));
    }

    [Fact]
    public void A_full_page_marks_the_cut_and_says_how_many_rows_are_missing()
    {
        var full = Page(21, "Copy", Warning, "a.txt", "Esc Back");
        Assert.Equal(2, full.MakeRoom());
        Assert.Equal(["Copy", "The copy stays unt...", "a.txt", "Esc Back"], Shown(full));
        var almost = Page(21, "Copy", Warning, null, "Esc Back");
        Assert.Equal(1, almost.MakeRoom());
        Assert.Equal(["Copy", "The copy stays until", "its bytes have bee...", "Esc Back"], Shown(almost));
    }

    [Fact]
    public void What_points_at_a_row_moves_with_it()
    {
        var frame = Page(21, "Copy", Warning, "> a.txt", "Word >", null, null, "Esc Back");
        frame.Focus = (0, 2);
        frame.Cursor = (7, 3);
        frame.MarkPromptRow(3);
        Assert.Equal(0, frame.MakeRoom());
        Assert.Equal(["Copy", "The copy stays until", "its bytes have been", "compared.", "> a.txt", "Word >", "Esc Back"], Shown(frame));
        Assert.Equal(((0, 4), (7, 5)), (frame.Focus.Value, frame.Cursor.Value));
        // A click in a row finds the row in which the page has put its text.
        Assert.Equal([0, 1, 1, 1, 2, 3, 6], frame.PageRows);
        Assert.Null(Page(60, "Copy", Warning, null, "Esc Back").PageRows);
    }

    [Fact]
    public void Other_texts_and_rows_of_a_list_keep_one_row()
    {
        var frame = Page(21, "Copy", Note, null, ((TerminalLine)Warning).InList(), null, "Esc Back");
        Assert.Equal(0, frame.MakeRoom());
        Assert.Equal(["Copy", "The copy has its o...", "", "The copy stays unt...", "", "Esc Back"], Shown(frame));
        // The empty rows of the two panels belong to their lists.
        var panels = Page(21, "Copy", Warning, null, null, "Esc Back");
        panels.TargetRegion = (10, 10, 0, 3);
        Assert.Equal(0, panels.MakeRoom());
        Assert.Equal("The copy stays unt...", Shown(panels)[1]);
    }

    [Fact]
    public void A_covered_text_takes_no_rows_and_no_report_has_it()
    {
        var texts = new List<TerminalPutRecord>();
        TerminalFrame.PutObserver = texts.Add;
        try
        {
            var frame = Page(21, "Copy", Warning, null, null, "Esc Back");
            frame.Put(1, 0, ((TerminalLine)"Word >").Pad(21));
            Assert.Empty(texts);
            Assert.Equal(["Copy", "Word >", "", "", "Esc Back"], Shown(frame));
        }
        finally { TerminalFrame.PutObserver = null; }
        Assert.Equal(["Copy", "Esc Back", "Word >"], texts.Select(text => text.Text.TrimEnd()));
    }

    /// <summary>What goes on stands under the fact that it belongs to, or, for a fact that begins far to the right, in rows of its own.</summary>
    [Fact]
    public void The_next_rows_begin_where_the_fact_begins()
    {
        Assert.Equal(["Copy", "0a1b  The copy stays", "      until its bytes", "      have been", "      compared.", "", "Esc Back"],
            Shown(Page(22, "Copy", TerminalText.InRow(2, "0a1b", Warning), null, null, null, null, "Esc Back")));
        Assert.Equal(["Copy", "0a1b2c3d4e5f6a7b", "The copy stays until its", "bytes have been compared.", "", "", "Esc Back"],
            Shown(Page(28, "Copy", TerminalText.InRow(2, "0a1b2c3d4e5f6a7b", Warning), null, null, null, null, "Esc Back")));
        // The sign of a cursor stands alone in front of the row that it is in.
        Assert.Equal(["Copy", "> The copy stays until", "  its bytes have been", "  compared.", "", "", "Esc Back"],
            Shown(Page(23, "Copy", TerminalText.InRow(0, "> ", Warning), null, null, null, null, "Esc Back")));
    }

    [Fact]
    public void A_key_stays_with_its_label()
    {
        Assert.Equal(["Copy", "Look at the copy, then", "F8 Delete ends it.", "", "Esc Back"],
            Shown(Page(26, "Copy", s_texts.Of(2), null, null, "Esc Back")));
    }

    /// <summary>The next rows of a row under a cursor are under it too, and they cover all of its cells.</summary>
    [Fact]
    public void The_row_under_a_cursor_stays_one_block()
    {
        var frame = new TerminalFrame(23, 6);
        frame.PutChoice(1, Warning, selected: true, 23);
        frame.Put(5, 0, "Esc Back");
        Assert.Equal(["", "> The copy stays until", "  its bytes have been", "  compared.", "", "Esc Back"], Shown(frame));
        Assert.Equal([1, 2, 3], frame.Runs.Where(run => run.Emphasis).Select(run => run.Y));
        Assert.All(frame.Runs.Where(run => run.Emphasis), run => Assert.Equal(23, TerminalText.Width(run.Text)));
    }

    [Fact]
    public void A_right_to_left_warning_takes_rows_too()
    {
        using var language = HebrewLanguage.Use();
        var texts = new FixtureTexts(HebrewLanguage.Language, new FixtureText("הקבצים האלה נמצאים בשתי התיקיות ולכן לא יועתקו שוב", MessageFlags.ReadBeforeActing));
        string whole = texts.Of(0).ToString();
        var lines = new List<TerminalPutRecord>();
        TerminalFrame frame;
        TerminalFrame.PutObserver = lines.Add;
        try
        {
            frame = Page(24, null, texts.Of(0), null, null, null, "Esc");
            frame.Complete();
        }
        finally { TerminalFrame.PutObserver = null; }
        lines.RemoveAll(line => line.Text != whole);
        Assert.Equal([(1, (0, 3)), (2, (1, 3)), (3, (2, 3))], lines.Select(line => (line.Row, line.Wrapped)));
        Assert.All(lines, line => Assert.Equal(TextCut.None, line.Cut));
        Assert.Equal(whole, string.Join(" ", lines.Select(line => line.Shown.TrimEnd())));
        // Each row holds its own words, in the order of the cells.
        string[] rows = Shown(frame);
        Assert.All(lines, line => Assert.Equal(new string([.. line.Shown.TrimEnd().Reverse()]), rows[line.Row]));
    }

    /// <summary>A page without an empty row takes some from the part of it that scrolls.</summary>
    [Fact]
    public void A_scrolling_part_leaves_rows_to_a_warning()
    {
        var captured = TerminalScenarioRun.One("qps-ploc", "hex-interrupted");
        Assert.Equal("", captured.Problem);
        var texts = captured.Frames.Single(frame => frame is { Width: 80, Height: 24 }).Texts;
        var warning = texts.Where(text => text.Text == Viewers("InterruptedPlaceSaveOriginalMayHold", texts)).ToList();
        Assert.Equal([(0, 2), (1, 2)], warning.Select(line => line.Wrapped));
        Assert.All(texts.Where(text => text.Sources.Any(source => source.IsReadBeforeActing)), text => Assert.Equal(TextCut.None, text.Cut));

        static string Viewers(string message, IEnumerable<TerminalPutRecord> texts) =>
            texts.First(text => text.Sources.Any(source => source.MessageId == "Terminal.Viewers." + message)).Text;
    }

    /// <summary>PgUp and PgDn go no further than the rows that such a part shows, so they pass over no line.</summary>
    [Fact]
    public void Paging_passes_over_no_line()
    {
        string scenario = OperatingSystem.IsWindows() ? "permissions" : OperatingSystem.IsLinux() ? "acl" : "mac-acl";
        TerminalScenarioRun.With("qps-ploc", scenario, session =>
        {
            var byLine = Walk("Down");
            Press("Home");
            for (int i = 0; i < 200; i++) Press("Up");
            Assert.Equal(byLine, Walk("PageDown"));

            // The rows of the page from its top to the end of its scrolling part, without the sign in the last column.
            HashSet<string> Walk(string key)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string last = "";
                for (int i = 0; i < 200; i++)
                {
                    string[] rows = [.. session.Capture(80, 24).Rows.Select(row => row[..^1].TrimEnd())];
                    if (string.Join('\n', rows) == last) return seen;
                    last = string.Join('\n', rows);
                    seen.UnionWith(rows);
                    Press(key);
                }
                throw new InvalidOperationException("The page has no end.");
            }

            void Press(string key) => session.Session.OnKey(new KeyChord(key, KeyMods.None), null);
        });
    }

    [Fact]
    public void A_click_finds_the_row_that_a_long_title_moved()
    {
        TerminalScenarioRun.With("en", "operation-detail", session =>
        {
            session.Session.OnKey(new KeyChord("I", KeyMods.None), null);
            session.Session.OnKey(new KeyChord("R", KeyMods.None), null);
            var rows = session.Capture(60, 18).Rows;
            int root = rows.Index().Single(row => row.Item.StartsWith("> 1. ", StringComparison.Ordinal)).Index;
            Assert.True(root > 7);
            Assert.True(session.Session.OnMouse(4, root, TerminalMouseAction.Focus));
            Assert.False(session.Session.OnMouse(4, root + 1, TerminalMouseAction.Focus));
        });
    }
}
