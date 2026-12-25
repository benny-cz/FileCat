using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>The shared one-line prompt: readline editing, selection, grapheme safety, limits and its scrolling view.</summary>
public sealed class TerminalTextFieldTests
{
    private static KeyChord K(string key, KeyMods mods = KeyMods.None) => new(key, mods);

    private static TerminalTextField Typed(string text)
    {
        var field = new TerminalTextField();
        field.Set("");
        foreach (char c in text) field.Edit(K(c.ToString()), c.ToString());
        return field;
    }

    [Fact]
    public void Typing_moving_and_deleting_happen_at_the_cursor()
    {
        var field = Typed("onlyleft.txt");
        Assert.Equal("onlyleft.txt", field.Text);
        for (int i = 0; i < 4; i++) field.Edit(K("Left"), null);
        field.Edit(K("-"), "-");
        field.Edit(K("2"), "2");
        Assert.Equal("onlyleft-2.txt", field.Text);
        field.Edit(K("Home"), null);
        field.Edit(K("Delete"), null);
        Assert.Equal("nlyleft-2.txt", field.Text);
        field.Edit(K("End"), null);
        field.Edit(K("Back"), null);
        Assert.Equal("nlyleft-2.tx", field.Text);
        field.Edit(K("A", KeyMods.Ctrl), null);
        field.Edit(K("O", KeyMods.Shift), "O");
        Assert.Equal("Onlyleft-2.tx", field.Text);
        Assert.Equal(1, field.Cursor);
        field.Edit(K("E", KeyMods.Ctrl), null);
        Assert.Equal(field.Text.Length, field.Cursor);
        // Alt+letter and Ctrl+letter never type.
        Assert.Equal(TerminalTextField.Result.Unhandled, field.Edit(K("X", KeyMods.Alt), "x"));
        Assert.Equal(TerminalTextField.Result.Unhandled, field.Edit(K("X", KeyMods.Ctrl), "x"));
        Assert.Equal("Onlyleft-2.tx", field.Text);
    }

    [Fact]
    public void Word_motions_and_kills_follow_readline()
    {
        var field = Typed("/tmp/left/report-2026.txt");
        field.Edit(K("W", KeyMods.Ctrl), null);
        Assert.Equal("/tmp/left/report-2026.", field.Text);
        field.Edit(K("Left", KeyMods.Ctrl), null);
        Assert.Equal("/tmp/left/report-".Length, field.Cursor);
        field.Edit(K("B", KeyMods.Alt), null);
        Assert.Equal("/tmp/left/".Length, field.Cursor);
        field.Edit(K("K", KeyMods.Ctrl), null);
        Assert.Equal("/tmp/left/", field.Text);
        field.Edit(K("Home"), null);
        field.Edit(K("F", KeyMods.Alt), null);
        Assert.Equal("/tmp".Length, field.Cursor);
        field.Edit(K("Right", KeyMods.Ctrl), null);
        Assert.Equal("/tmp/left".Length, field.Cursor);
        field.Edit(K("Back", KeyMods.Alt), null);
        Assert.Equal("/tmp//", field.Text);
        field.Edit(K("U", KeyMods.Ctrl), null);
        Assert.Equal("", field.Text);
        Assert.Equal(0, field.Cursor);
    }

    [Fact]
    public void A_selected_name_part_is_replaced_by_typing_and_kept_when_the_cursor_moves()
    {
        var field = new TerminalTextField();
        string path = "/tmp/left/onlyleft.txt";
        field.Set(path, 4096, path.Length - "onlyleft.txt".Length, "onlyleft".Length);
        Assert.Equal((path.Length - 12, 8), field.Selection);
        field.Edit(K("R", KeyMods.Shift), "R");
        field.Edit(K("e"), "e");
        Assert.Equal("/tmp/left/Re.txt", field.Text);
        Assert.Null(field.Selection);

        field.Set(path, 4096, path.Length - 12, 8);
        field.Edit(K("Left"), null);
        Assert.Equal(path.Length - 12, field.Cursor);
        Assert.Null(field.Selection);
        Assert.Equal(path, field.Text);

        field.Set(path, 4096, path.Length - 12, 8);
        field.Edit(K("Back"), null);
        Assert.Equal("/tmp/left/.txt", field.Text);
    }

    [Fact]
    public void Graphemes_are_never_split_and_limits_refuse_whole_insertions()
    {
        string accented = "é"; // e + combining acute accent: one grapheme, two UTF-16 units
        string family = "\U0001F468‍\U0001F469‍\U0001F467"; // one ZWJ emoji grapheme
        var field = new TerminalTextField();
        field.Set("a" + accented + family);
        field.Edit(K("Left"), null);
        Assert.Equal(1 + accented.Length, field.Cursor);
        field.Edit(K("Left"), null);
        Assert.Equal(1, field.Cursor);
        field.Edit(K("Delete"), null);
        Assert.Equal("a" + family, field.Text);
        field.Edit(K("End"), null);
        field.Edit(K("Back"), null);
        Assert.Equal("a", field.Text);

        field.Set("abc", 5);
        Assert.Equal(TerminalTextField.Result.Moved, field.Insert("def"));
        Assert.Equal("abc", field.Text);
        Assert.Equal(TerminalTextField.Result.Changed, field.Insert("de"));
        Assert.Equal("abcde", field.Text);
        // A clipped preset stops at a grapheme boundary.
        field.Set("ab" + accented, 3);
        Assert.Equal("ab", field.Text);
    }

    [Fact]
    public void The_view_scrolls_to_keep_the_cursor_visible_and_escapes_controls()
    {
        var field = new TerminalTextField();
        field.Set("/very/long/path/" + new string('x', 60) + "/end.txt");
        var (runs, cursor) = field.Render(20);
        string shown = string.Concat(runs.Select(run => run.Text));
        Assert.StartsWith("…", shown);
        Assert.EndsWith("/end.txt", shown);
        Assert.Equal(TerminalText.Width(shown), cursor);
        Assert.True(cursor <= 19);

        field.Edit(K("Home"), null);
        (runs, cursor) = field.Render(20);
        shown = string.Concat(runs.Select(run => run.Text));
        Assert.Equal(0, cursor);
        Assert.StartsWith("/very/long", shown);
        Assert.EndsWith("…", shown);
        Assert.True(TerminalText.Width(shown) <= 20);

        field.Set("two\nlines");
        (runs, cursor) = field.Render(40);
        shown = string.Concat(runs.Select(run => run.Text));
        Assert.DoesNotContain("\n", shown);
        Assert.Equal(TerminalText.Width(shown), cursor);

        field.Set("abcdef", 4096, 2, 2);
        (runs, _) = field.Render(40);
        Assert.Equal([("ab", false), ("cd", true), ("ef", false)], runs);
    }
}
