using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Numbers in the regional format of the system (<c>docs/design/localization/FORMATTING.md</c> §2).</summary>
public sealed class FmtNumberTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "numbers", "counts", MemberType = typeof(TestRows))]
    public void Counts_group_by_the_regional_format(string language, string regional, string number, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);
        long value = Whole(number);

        Assert.Equal(expected, TestRows.Cell(Fmt.Count(value)));
        Assert.Equal(expected, TestRows.Cell(Fmt.Number(value)));
        Assert.Equal(expected, TestRows.Cell(Fmt.Ordinal(value)));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "numbers", "decimals", MemberType = typeof(TestRows))]
    public void Decimals_use_the_regional_mark(string language, string regional, string style, string number, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.Number(double.Parse(number, CultureInfo.InvariantCulture), Enum.Parse<NumberStyle>(style, ignoreCase: true))));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "numbers", "wholes", MemberType = typeof(TestRows))]
    public void Hex_two_digit_and_ordinal_styles(string language, string regional, string style, string number, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(style == "ordinal" ? Fmt.Ordinal(Whole(number)) : Fmt.Number(Whole(number), Enum.Parse<NumberStyle>(style, ignoreCase: true))));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "numbers", "western", MemberType = typeof(TestRows))]
    public void Hebrew_and_Chinese_use_Western_digits(string language, string regional, string number, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.Count(Whole(number))));
    }

    /// <summary>Also in a regional format whose country writes other digits. Its separators are the system's.</summary>
    [Theory]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("hi-IN")]
    public void Every_regional_format_has_Western_digits(string regional)
    {
        using var scope = SeedLanguages.Use("en", regional);
        string text = Fmt.Count(-1_234_567_890);

        Assert.Equal("1234567890", string.Concat(text.Where(char.IsDigit)));
        Assert.StartsWith("-1", text, StringComparison.Ordinal);
        Assert.Equal(TextDirection.StripControls(text), text);
    }

    [Fact]
    public void Number_that_is_none_is_a_question_mark()
    {
        using var scope = SeedLanguages.Use("en", "de-DE");

        Assert.All([double.NaN, double.PositiveInfinity, double.NegativeInfinity], value =>
        {
            Assert.Equal("?", Fmt.Number(value, NumberStyle.Decimal1));
            Assert.Equal("?", Fmt.Percent(value));
        });
    }

    private static long Whole(string number) => long.Parse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
}
