namespace FileCat.Terminal.Tests;

public sealed class TerminalFrameTests
{
    [Theory]
    [InlineData("F8\u001b[19~\n", @"F8\u{1B}[19~\u{A}")]
    [InlineData(@"\u{1B}", @"\\u{1B}")]
    [InlineData("A\u202EB\u009B", @"A\u{202E}B\u{9B}")]
    [InlineData("e\u0301 字 👩‍💻", "e\u0301 字 " + @"\u{1F469}\u{200D}\u{1F4BB}")]
    [InlineData("é 字 👩", "é 字 👩")]
    [InlineData("\u00A0\u0301", @"\u{A0}\u{301}")]
    public void Literal_evidence_has_no_control_sequences_and_separates_raw_escapes(string source, string display)
    {
        Assert.Equal(display, TerminalText.Evidence(source));
        Assert.All(display, character => Assert.False(char.IsControl(character)));
    }

    [Fact]
    public void Runs_clip_at_the_last_column_and_keep_their_visual_roles()
    {
        var frame = new TerminalFrame(80, 24);
        frame.Put(23, 76, "F8 Start", emphasis: true, tone: FrameTone.Warning);
        frame.Put(24, 0, "Outside the viewport");
        var run = Assert.Single(frame.Runs);
        Assert.Equal("F...", run.Text);
        Assert.True(run.Emphasis);
        Assert.Equal(FrameTone.Warning, run.Tone);
        Assert.EndsWith("F...", frame.AsMonospaceText().Split('\n')[23]);
    }

    [Fact]
    public void Backspace_removes_the_entire_grapheme_before_rendering()
    {
        Assert.Equal("a", TerminalText.Backspace("ae\u0301"));
        Assert.Equal("a", TerminalText.Backspace("a👩‍💻"));
    }

    [Fact]
    public void Invalid_utf16_code_unit_is_visible_as_evidence()
    {
        Assert.Equal(@"\u{D800}", TerminalText.Evidence(new string((char)0xd800, 1)));
        Assert.Equal("U+0065 U+0301", TerminalText.ScalarEvidence("e\u0301"));
    }

    [Fact]
    public void Clipping_wrapping_and_last_column_respect_terminal_cells()
    {
        Assert.Equal("字x", TerminalText.Cell("字xy", 3));
        Assert.Equal("e\u0301x", TerminalText.Cell("e\u0301xy", 2));
        Assert.Equal(["字e\u0301", "x"], TerminalText.Wrap("字e\u0301x", 3));
        Assert.Equal("...e\u0301", TerminalText.TailCell("abc字e\u0301", 5));
        var frame = new TerminalFrame(4, 1);
        frame.Put(0, 2, "字");
        Assert.Equal("  字", frame.AsMonospaceText());
        var combining = new TerminalFrame(4, 1);
        combining.Put(0, 3, "e\u0301");
        Assert.Equal("   e\u0301", combining.AsMonospaceText());
    }

    [Fact]
    public void Review_word_wrap_keeps_every_literal_space_and_stays_within_the_screen()
    {
        string[] evidence = ["0123 4567", "abcd ", "  /folder with two spaces/file ", "字e\u0301 /next"];
        foreach (string value in evidence)
            foreach (int width in new[] { 4, 5, 8 })
            {
                string[] lines = TerminalText.WordWrap(value, width).ToArray();
                Assert.Equal(value, string.Concat(lines));
                Assert.All(lines, line => Assert.InRange(TerminalText.Width(line), 0, width));
            }
        Assert.Equal(["0123 ", "4567"], TerminalText.WordWrap("0123 4567", 5));
    }
}
