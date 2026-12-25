using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The test collection of every class that changes the process-wide text policy of M-66 (ambiguous width, grapheme clusters,
/// right-to-left names, the first start's answers): one at a time, after the parallel tests.
/// </summary>
[CollectionDefinition(TerminalTextPolicy.Collection, DisableParallelization = true)]
public sealed class TerminalTextPolicyCollection;

/// <summary>Puts M-66's process-wide policy back to the defaults the other tests assume.</summary>
internal static class TerminalTextPolicy
{
    internal const string Collection = "Terminal text policy";

    internal static void Reset()
    {
        TerminalLookHost.ResetForTests();
        TerminalText.AmbiguousWide = false;
        TerminalText.GraphemeClusters = false;
        TerminalText.RightToLeft = RightToLeftNames.Reorder;
        TerminalText.CharsetOption = null;
        TerminalGlyphs.Tier = GlyphTier.Full;
        TerminalModes.ResetForTests();
    }
}

/// <summary>
/// M-66's terminal modes: what the first start asks and every start sets, what every exit, suspend and handoff restores,
/// how the answers change that, the width probe's reply, and where right-to-left names are reordered or escaped.
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalModesTests : IDisposable
{
    private static readonly string Esc = ((char)0x1B).ToString();

    public TerminalModesTests() => TerminalTextPolicy.Reset();

    public void Dispose() => TerminalTextPolicy.Reset();

    [Fact]
    public void The_first_start_asks_and_every_start_sets_the_numeric_keypad_explicit_bidi_and_autowrap_off()
    {
        Assert.Equal(Esc + "[?7$p" + Esc + "[?2027$p" + Esc + ">" + Esc + "[8l" + Esc + "[2J" + Esc + "[?7l", TerminalModes.StartSequence(1000));
        Assert.Equal(Esc + ">" + Esc + "[8l" + Esc + "[2J" + Esc + "[?7l", TerminalModes.StartSequence(5000));
        // No answer: implicit bidi (VTE's default) and autowrap on again.
        Assert.Equal(Esc + "[8h" + Esc + "[?7h", TerminalModes.EndSequence());
    }

    [Fact]
    public void The_answers_restore_autowrap_as_found_and_turn_on_grapheme_clusters_where_they_are_off()
    {
        TerminalModes.StartSequence(1000);
        Assert.Null(TerminalModes.Answered(Esc + "[?7;2$y", 1200, out bool changed));
        Assert.False(changed);
        Assert.Equal(false, TerminalModes.AutowrapFound);
        Assert.Equal(Esc + "[?2027h", TerminalModes.Answered(Esc + "[?2027;2$y", 1300, out changed));
        Assert.True(changed);
        Assert.True(TerminalText.GraphemeClusters);
        Assert.Equal(GraphemeMode.SetByFileCat, TerminalModes.Graphemes);
        Assert.Equal(Esc + ">" + Esc + "[8l" + Esc + "[2J" + Esc + "[?7l" + Esc + "[?2027h", TerminalModes.StartSequence(9000));
        Assert.Equal(Esc + "[8h" + Esc + "[?2027l", TerminalModes.EndSequence());
        // A second answer changes nothing.
        Assert.Null(TerminalModes.Answered(Esc + "[?7;1$y", 1400, out _));
        Assert.Equal(false, TerminalModes.AutowrapFound);
    }

    [Fact]
    public void Mode_2027_already_on_is_used_and_left_alone_and_an_unknown_mode_is_not_used()
    {
        TerminalModes.StartSequence(1000);
        Assert.Null(TerminalModes.Answered(Esc + "[?2027;1$y", 1100, out bool changed));
        Assert.True(changed);
        Assert.Equal(GraphemeMode.AlreadyOn, TerminalModes.Graphemes);
        Assert.True(TerminalText.GraphemeClusters);
        Assert.DoesNotContain("2027", TerminalModes.EndSequence(), StringComparison.Ordinal);
        TerminalTextPolicy.Reset();
        TerminalModes.StartSequence(1000);
        Assert.Null(TerminalModes.Answered(Esc + "[?2027;0$y", 1100, out changed));
        Assert.False(changed);
        Assert.Equal(GraphemeMode.Unsupported, TerminalModes.Graphemes);
        Assert.False(TerminalText.GraphemeClusters);
    }

    [Fact]
    public void A_late_answer_or_one_to_no_question_is_dropped()
    {
        Assert.Null(TerminalModes.Answered(Esc + "[?7;2$y", 1000, out _));
        Assert.Null(TerminalModes.AutowrapFound);
        TerminalModes.StartSequence(1000);
        Assert.Null(TerminalModes.Answered(Esc + "[?7;2$y", 1000 + TerminalModes.AnswerMilliseconds + 1, out _));
        Assert.Null(TerminalModes.AutowrapFound);
        Assert.Null(TerminalModes.Answered(Esc + "[?7;2", 1100, out _));
    }

    [Theory]
    [InlineData("[2;2R", false)]
    [InlineData("[2;3R", true)]
    [InlineData("[1;3R", null)]
    [InlineData("[2;4R", null)]
    [InlineData("[?2;3R", null)]
    public void The_width_probe_reads_only_its_own_row(string reply, bool? wide) =>
        Assert.Equal(wide, TerminalModes.ProbeAnswer(Esc + reply));

    [Fact]
    public void The_probe_prints_one_ambiguous_character_on_row_two_and_puts_the_cursor_back()
    {
        Assert.StartsWith(Esc + "7" + Esc + "[2;1H", TerminalModes.WidthProbe, StringComparison.Ordinal);
        Assert.EndsWith(Esc + "[6n" + Esc + "8", TerminalModes.WidthProbe, StringComparison.Ordinal);
        string printed = TerminalModes.WidthProbe[(Esc.Length + 1 + Esc.Length + 5)..^(Esc.Length * 2 + 4)];
        Assert.True(printed.Length == 1 && TerminalUnicode.IsAmbiguous(printed[0]), printed);
    }

    [Theory]
    [InlineData("TMUX", "/tmp/tmux-1000/default,1,0", "Escape")]
    [InlineData("STY", "1234.pts-0.host", "Escape")]
    [InlineData("ZELLIJ", "0", "Escape")]
    [InlineData("KONSOLE_VERSION", "230804", "Escape")]
    [InlineData("TERM_PROGRAM", "mintty", "Escape")]
    [InlineData("TERM_PROGRAM", "Apple_Terminal", "Escape")]
    [InlineData("TERM_PROGRAM", "iTerm.app", "Escape")]
    [InlineData("VTE_VERSION", "7600", "Reorder")]
    [InlineData("WT_SESSION", "1", "Reorder")]
    [InlineData("TERM_PROGRAM", "vscode", "Reorder")]
    public void Right_to_left_names_are_escaped_where_the_terminal_may_reorder_them(string name, string value, string expected)
    {
        var (names, reason) = TerminalModes.DetectRightToLeft(variable => variable == name ? value : variable == "TERM" ? "xterm-256color" : null, elevatedOrRoot: false);
        Assert.Equal(expected, names.ToString());
        Assert.NotEmpty(reason.ToString());
    }

    [Fact]
    public void Names_with_right_to_left_letters_show_in_visual_order_or_escaped()
    {
        string shalom = new(new[] { (char)0x5E9, (char)0x5DC, (char)0x5D5, (char)0x5DD });
        string visual = new(new[] { (char)0x5DD, (char)0x5D5, (char)0x5DC, (char)0x5E9 });
        Assert.Equal(visual + ".txt", TerminalText.Evidence(shalom + ".txt"));
        Assert.Equal("\"" + visual + ".txt\"", TerminalText.NameEvidence(shalom + ".txt"));
        // Each name of a path is its own isolate: the separators stay where they are.
        Assert.Equal("\"/tmp/" + visual + "/a " + visual + ".txt\"",
            TerminalText.PathEvidence("/tmp/" + shalom + "/a " + shalom + ".txt", TerminalText.PathStyle.Unix));
        TerminalText.RightToLeft = RightToLeftNames.Escape;
        Assert.Equal(@"\u{5E9}\u{5DC}\u{5D5}\u{5DD}.txt", TerminalText.Evidence(shalom + ".txt"));
    }

    [Fact]
    public void Where_ambiguous_characters_draw_wide_names_escape_them_and_readable_text_counts_two_cells()
    {
        Assert.Equal("café.txt", TerminalText.Evidence("café.txt"));
        Assert.Equal(1, TerminalText.ElementWidth("é"));
        Assert.Equal("…", TerminalText.CutMark);
        TerminalText.AmbiguousWide = true;
        Assert.Equal(@"caf\u{E9}.txt", TerminalText.Evidence("café.txt"));
        Assert.Equal(@"\u{3B1}\u{3B2}.txt", TerminalText.Evidence("αβ.txt"));
        Assert.Equal("\"café.txt\"", TerminalText.NameEvidence("café.txt", readable: true));
        Assert.Equal(2, TerminalText.ElementWidth("é"));
        Assert.Equal(1, TerminalText.ToolkitWidth("é"));
        Assert.Equal(2, TerminalText.ElementWidth("中"));
        Assert.Equal(1, TerminalText.ElementWidth("e"));
        Assert.Equal(6, TerminalText.Width("é①…"));
        // FileCat's own ambiguous glyphs take their ASCII forms.
        Assert.Equal("..", TerminalText.CutMark);
        Assert.Equal("a -> b", TerminalText.Shown(Fmt.Route(TerminalText.Code("a"), TerminalText.Code("b"))));
        Assert.Equal("^", TerminalGlyphs.SortArrow(descending: false));
        // Typed text reads as typed.
        Assert.Equal("é①", TerminalText.FieldEvidence("é①"));
    }

    [Theory]
    [InlineData("utf-8", null, true)]
    [InlineData("UTF8", null, true)]
    [InlineData(null, "utf-8", true)]
    [InlineData("ascii", "utf-8", false)]
    [InlineData("latin1", "ascii", false)]
    [InlineData(null, null, null)]
    [InlineData("", "", null)]
    public void Charset_option_then_environment_decide_over_the_locale(string? option, string? environment, bool? utf8) =>
        Assert.Equal(utf8, TerminalText.CharsetOverride(option, environment));

    [Fact]
    public void The_charset_option_is_taken_from_the_arguments_and_named_in_the_ascii_tier()
    {
        Assert.Equal(["--left", "a"], TerminalLookHost.TakeOptions(["--charset", "utf-8", "--left", "a"]));
        Assert.Equal("utf-8", TerminalText.CharsetOption);
        Assert.Empty(TerminalLookHost.TakeOptions(["--charset=ascii"]));
        Assert.Equal("ascii", TerminalText.CharsetOption);
        var (tier, reason) = TerminalGlyphs.Detect(name => name == "TERM" ? "xterm" : null, false, false, false);
        Assert.Equal(GlyphTier.Ascii, tier);
        Assert.Contains("--charset", reason, StringComparison.Ordinal);
        TerminalText.CharsetOption = null;
        (_, reason) = TerminalGlyphs.Detect(name => name == "TERM" ? "xterm" : null, false, false, false);
        Assert.Contains("FILECAT_CHARSET=utf-8", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void With_grapheme_clusters_emoji_sequences_show_as_themselves_and_a_narrow_base_stays_escaped()
    {
        string coder = char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F4BB);
        string heart = ((char)0x2764).ToString() + (char)0xFE0F;
        string flag = char.ConvertFromUtf32(0x1F1E8) + char.ConvertFromUtf32(0x1F1FF);
        Assert.Equal(@"\u{1F469}\u{200D}\u{1F4BB}.txt", TerminalText.Evidence(coder + ".txt"));
        TerminalText.GraphemeClusters = true;
        Assert.Equal(coder + ".txt", TerminalText.Evidence(coder + ".txt"));
        Assert.Equal(2, TerminalText.ElementWidth(coder));
        Assert.Equal(flag, TerminalText.Evidence(flag));
        Assert.Equal(2, TerminalText.ElementWidth(flag));
        Assert.Equal(@"\u{2764}\u{FE0F}.txt", TerminalText.Evidence(heart + ".txt"));
        Assert.False(TerminalText.IsEmojiCluster(heart));
    }
}
