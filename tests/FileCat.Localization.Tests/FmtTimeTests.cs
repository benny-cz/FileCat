using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Durations and the time that a job still needs (<c>docs/design/localization/FORMATTING.md</c> §6).</summary>
public sealed class FmtTimeTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "durations", "default", MemberType = typeof(TestRows))]
    public void Durations_per_language(string language, string regional, string seconds, string expected) => Check(language, regional, DurationStyle.Default, seconds, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "durations", "padded", MemberType = typeof(TestRows))]
    public void Padded_durations_round_up(string language, string regional, string seconds, string expected) => Check(language, regional, DurationStyle.Padded, seconds, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "durations", "long", MemberType = typeof(TestRows))]
    public void Unit_plurals_follow_the_language(string language, string regional, string seconds, string expected) => Check(language, regional, DurationStyle.Long, seconds, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "timeleft", "left", MemberType = typeof(TestRows))]
    public void Time_left_ranges(string language, string regional, string likely, string pessimistic, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.TimeLeft(new TimeEstimate(Seconds(likely), Seconds(pessimistic)))));
    }

    [Fact]
    public void A_few_seconds()
    {
        using var scope = SeedLanguages.Use("en", "en-US");

        Assert.Equal("a few seconds", Fmt.TimeLeft(new TimeEstimate(TimeSpan.Zero, TimeSpan.FromSeconds(7.4))));
        Assert.Equal("about 10 s", Fmt.TimeLeft(new TimeEstimate(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8))));
    }

    /// <summary>The longest times that .NET has take no other path than an hour does.</summary>
    [Fact]
    public void Extreme_times_are_written()
    {
        using var scope = SeedLanguages.Use("en", "en-US");

        Assert.Equal("256204778 h 48 min", Fmt.Duration(TimeSpan.MaxValue));
        Assert.Equal("10,675,199 days, 3 hours", Fmt.Duration(TimeSpan.MaxValue, DurationStyle.Long));
        Assert.Equal("0 s", Fmt.Duration(TimeSpan.MinValue, DurationStyle.Padded));
        Assert.Equal("about 256204779 h", Fmt.TimeLeft(new TimeEstimate(TimeSpan.MaxValue, TimeSpan.MaxValue)));
    }

    private static void Check(string language, string regional, DurationStyle style, string seconds, string expected)
    {
        using var scope = SeedLanguages.Use(language, regional);

        Assert.Equal(expected, TestRows.Cell(Fmt.Duration(Seconds(seconds), style)));
    }

    private static TimeSpan Seconds(string text) => TimeSpan.FromSeconds(double.Parse(text, CultureInfo.InvariantCulture));
}
