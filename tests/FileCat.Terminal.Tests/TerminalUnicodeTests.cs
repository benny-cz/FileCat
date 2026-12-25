namespace FileCat.Terminal.Tests;

/// <summary>
/// M-66's Unicode data and the visual order of right-to-left names: East Asian Ambiguous width, bidi classes, and UAX #9
/// at a left-to-right base for one isolated name.
/// </summary>
public sealed class TerminalUnicodeTests
{
    private static string Hebrew(params int[] codes) => new(codes.Select(code => (char)code).ToArray());

    // Shin, lamed, vav, final mem: "shalom", and its visual (reversed) form.
    private static readonly string Shalom = Hebrew(0x5E9, 0x5DC, 0x5D5, 0x5DD);
    private static readonly string ShalomVisual = Hebrew(0x5DD, 0x5D5, 0x5DC, 0x5E9);

    [Theory]
    [InlineData(0xA1, true)]
    [InlineData(0xE9, true)]
    [InlineData(0x11B, true)]
    [InlineData(0x3B1, true)]
    [InlineData(0x411, true)]
    [InlineData(0x2026, true)]
    [InlineData(0x201C, true)]
    [InlineData(0x2460, true)]
    [InlineData(0x2500, true)]
    [InlineData('a', false)]
    [InlineData(0xA0, false)]
    [InlineData(0x4E2D, false)]
    [InlineData(0x1F600, false)]
    [InlineData(0xFF21, false)]
    public void East_asian_ambiguous_characters_come_from_the_table(int code, bool ambiguous) =>
        Assert.Equal(ambiguous, TerminalUnicode.IsAmbiguous(code));

    [Theory]
    [InlineData(0x5D0, "R")]
    [InlineData(0x628, "AL")]
    [InlineData(0x661, "AN")]
    [InlineData('1', "EN")]
    [InlineData('a', "L")]
    [InlineData('.', "CS")]
    [InlineData(' ', "WS")]
    [InlineData('(', "ON")]
    [InlineData('-', "ES")]
    [InlineData('%', "ET")]
    [InlineData(0x301, "NSM")]
    [InlineData(0x202E, "RLO")]
    [InlineData(0x4E2D, "L")]
    [InlineData(0xE0001, "BN")]
    public void Bidi_classes_come_from_the_table(int code, string expected) =>
        Assert.Equal(expected, TerminalUnicode.ClassOf(code).ToString());

    private static string Visual(string logical) => string.Concat(TerminalUnicode.VisualOrder(
        TerminalText.Graphemes(logical).Select(element => new TerminalUnicode.Unit(element, false)).ToList()).Select(unit => unit.Text));

    [Fact]
    public void Left_to_right_text_keeps_its_order() => Assert.Equal("report (v2).txt", Visual("report (v2).txt"));

    [Fact]
    public void A_right_to_left_stem_is_reversed_and_its_extension_stays_at_the_end()
    {
        Assert.Equal(ShalomVisual + ".pdf", Visual(Shalom + ".pdf"));
        Assert.Equal("abc " + ShalomVisual + " def", Visual("abc " + Shalom + " def"));
    }

    [Fact]
    public void Numbers_inside_a_right_to_left_run_keep_their_own_order()
    {
        Assert.Equal("123 " + ShalomVisual, Visual(Shalom + " 123"));
        // A hyphenated year after a Hebrew word: the run reads right to left, the year left to right.
        Assert.Equal("2024-" + Hebrew(0x5E8, 0x5E4, 0x5E1) + ".txt", Visual(Hebrew(0x5E1, 0x5E4, 0x5E8) + "-2024.txt"));
        // Arabic letters make the digits after them Arabic numbers, still in their own order.
        string file = Hebrew(0x645, 0x644, 0x641);
        Assert.Equal("12 " + Hebrew(0x641, 0x644, 0x645), Visual(file + " 12"));
    }

    [Fact]
    public void Brackets_inside_a_reversed_run_are_mirrored()
    {
        string alef = Hebrew(0x5D0), bet = Hebrew(0x5D1), gimel = Hebrew(0x5D2);
        Assert.Equal(gimel + "(" + bet + ")" + alef, Visual(alef + "(" + bet + ")" + gimel));
    }

    [Fact]
    public void An_escape_inside_a_reversed_run_moves_as_one_unit()
    {
        var units = new List<TerminalUnicode.Unit>
        {
            new(Hebrew(0x5E9), false), new(@"\u{200F}", true), new(Hebrew(0x5DC), false),
        };
        var visual = TerminalUnicode.VisualOrder(units);
        Assert.Equal(Hebrew(0x5DC) + @"\u{200F}" + Hebrew(0x5E9), string.Concat(visual.Select(unit => unit.Text)));
    }

    [Fact]
    public void Trailing_spaces_stay_at_the_end() => Assert.Equal(ShalomVisual + "  ", Visual(Shalom + "  "));
}
