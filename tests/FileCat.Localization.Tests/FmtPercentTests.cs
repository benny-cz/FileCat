using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Percentages, whose sign and its place are the regional format's (<c>docs/design/localization/FORMATTING.md</c> §3).</summary>
public sealed class FmtPercentTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "percent", "percent", MemberType = typeof(TestRows))]
    public void Percent_sign_and_spacing_per_language(string language, string regional, string fraction, string expected) => Check(language, regional, fraction, expected, decimal1: false);

    [Theory]
    [MemberData(nameof(TestRows.Of), "percent", "decimal", MemberType = typeof(TestRows))]
    public void Percent_with_one_decimal(string language, string regional, string fraction, string expected) => Check(language, regional, fraction, expected, decimal1: true);

    [Fact]
    public void Space_before_the_sign_is_U_00A0_outside_English()
    {
        using var scope = SeedLanguages.Use("cs", "de-DE");

        Assert.Equal($"42{(char)0x00A0}%", Fmt.Percent(0.42));
    }

    [Fact]
    public void English_keeps_the_ordinary_space()
    {
        using var scope = SeedLanguages.Use("en", "de-DE");

        Assert.Equal("42 %", Fmt.Percent(0.42));
    }

    /// <summary>The Arabic percent sign stays, and the mark after it that only sets a direction goes.</summary>
    [Fact]
    public void Trusted_culture_controls_are_removed()
    {
        using var scope = SeedLanguages.Use("en", "ar-SA");

        Assert.All([Fmt.Percent(0.42), Fmt.Percent(0.425, decimal1: true), Fmt.Percent(-0.42)], text =>
        {
            Assert.Contains((char)0x066A, text);
            Assert.Equal(TextDirection.StripControls(text), text);
        });
    }

    private static void Check(string language, string regional, string fraction, string expected, bool decimal1)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.Percent(double.Parse(fraction, CultureInfo.InvariantCulture), decimal1)));
    }
}
