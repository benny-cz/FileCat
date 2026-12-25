using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Rates of transfer (<c>docs/design/localization/FORMATTING.md</c> §5).</summary>
public sealed class FmtRateTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "rates", "rate", MemberType = typeof(TestRows))]
    public void Rates_per_language(string language, string regional, string bytesPerSecond, string expected) => Check(language, regional, bytesPerSecond, expected, average: false);

    [Theory]
    [MemberData(nameof(TestRows.Of), "rates", "average", MemberType = typeof(TestRows))]
    public void Average_below_a_kilobyte_has_a_decimal(string language, string regional, string bytesPerSecond, string expected) =>
        Check(language, regional, bytesPerSecond, expected, average: true);

    private static void Check(string language, string regional, string bytesPerSecond, string expected, bool average)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.Rate(double.Parse(bytesPerSecond, CultureInfo.InvariantCulture), average)));
    }
}
