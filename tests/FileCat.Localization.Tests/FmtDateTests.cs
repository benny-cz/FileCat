using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Dates and times (<c>docs/design/localization/FORMATTING.md</c> §7).</summary>
[Collection(ProcessSettings.Name)]
public sealed class FmtDateTests : IDisposable
{
    private static readonly DateTime Moment = new(2026, 12, 21, 14, 5, 9);

    public void Dispose() => Fmt.DateFormat = "Culture";

    [Theory]
    [MemberData(nameof(TestRows.Of), "dates", "regional", MemberType = typeof(TestRows))]
    public void Regional_styles_follow_the_regional_format_whatever_the_setting_is(string regional, string type, string style, string expected)
    {
        using var scope = SeedLanguages.Use("ru", regional);

        Assert.All(["Culture", "yyyy/MM/dd"], setting =>
        {
            Fmt.DateFormat = setting;
            Assert.Equal(expected, TestRows.Cell(Write(type, style)));
        });
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "dates", "column", MemberType = typeof(TestRows))]
    public void Column_styles_follow_the_date_format_setting(string setting, string type, string style, string expected)
    {
        using var scope = SeedLanguages.Use("en", "de-DE");
        Fmt.DateFormat = setting;

        Assert.Equal(expected, Write(type, style));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "dates", "names", MemberType = typeof(TestRows))]
    public void Custom_format_month_names_follow_the_UI_language(string language, string setting, string expected)
    {
        using var scope = SeedLanguages.Use(language, "en-US");
        Fmt.DateFormat = setting;

        Assert.Equal(expected, Write("dateTime", "column"));
    }

    [Theory]
    [MemberData(nameof(TestRows.Of), "dates", "cases", MemberType = typeof(TestRows))]
    public void Month_beside_a_day_is_genitive_and_alone_is_nominative(string language, string besideADay, string alone)
    {
        using var scope = SeedLanguages.Use(language, "en-US");

        Fmt.DateFormat = "d. MMMM yyyy";
        Assert.Equal(besideADay, Write("dateTime", "column"));
        Fmt.DateFormat = "MMMM yyyy";
        Assert.Equal(alone, Write("dateTime", "column"));
    }

    /// <summary>The Hebrew calendar writes its numbers and months in Hebrew letters, also under an English interface.</summary>
    [Fact]
    public void Hebrew_calendar_date_is_isolated()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.DateTimeFormat.Calendar = new HebrewCalendar();
        using var scope = Loc.UseForTest(LanguageRegistry.English, isolation: true, regional: RegionalFormat.Of(culture));

        string text = Fmt.Date(Moment);

        Assert.True(TextDirection.HasRightToLeft(text), TestRows.Cell(text));
        Assert.Equal(TextDirection.IsolateFirstStrong(TextDirection.StripIsolates(text)), text);
        Assert.Equal("12/21/2026", Shown(RegionalFormat.Invariant)); // no letter of that direction, so no isolate

        static string Shown(RegionalFormat regional)
        {
            using var scope = Loc.UseForTest(LanguageRegistry.English, isolation: true, regional: regional);
            return Fmt.Date(Moment);
        }
    }

    /// <summary>The marks that set only a direction go, whoever put them there; the letters and separators stay.</summary>
    [Fact]
    public void Direction_marks_of_a_format_are_removed()
    {
        using (SeedLanguages.Use("en", "ar-EG"))
        {
            string arabic = Fmt.DateAndTime(Moment);
            Assert.Equal(TextDirection.StripControls(arabic), arabic);
            Assert.True(TextDirection.HasRightToLeft(arabic), arabic);
        }

        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        string marks = string.Concat(new[] { 0x061C, 0x200E, 0x200F, 0x202A, 0x202E, 0x2066, 0x2069 }.Select(c => (char)c));
        (culture.DateTimeFormat.ShortDatePattern, culture.DateTimeFormat.LongTimePattern) = ($"dd'{marks}'.MM.yyyy", $"HH:mm:ss'{marks}'");
        using var injected = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.Of(culture));
        Assert.Equal("21.12.2026 14:05:09", Fmt.DateAndTime(Moment));
        Fmt.DateFormat = $"d.{marks} M. yyyy";
        Assert.Equal("21. 12. 2026", Fmt.DateAndTime(Moment, DateStyle.Column));
    }

    [Fact]
    public void Out_of_range_date_gives_the_invariant_fallback()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.DateTimeFormat.Calendar = new HebrewCalendar(); // it begins in 1583
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.Of(culture));
        var early = new DateTime(1066, 10, 14, 9, 30, 0);

        Assert.Equal("1066-10-14 09:30:00", Fmt.DateAndTime(early));
        Assert.Equal("1066-10-14 09:30", Fmt.DateAndTime(early, DateStyle.RegionalMinutes));
        Assert.Equal("1066-10-14", Fmt.Date(early));
        Assert.Equal("0001-01-01", Fmt.Date(DateTime.MinValue));
    }

    [Theory]
    [InlineData("%")]
    [InlineData("\\")]
    [InlineData("")]
    public void Date_format_that_is_none_gives_the_invariant_form_or_the_systems(string setting)
    {
        using var scope = SeedLanguages.Use("en", "invariant");
        Fmt.DateFormat = setting;

        Assert.Equal(setting.Length == 0 ? "12/21/2026 14:05:09" : "2026-12-21 14:05:09", Fmt.DateAndTime(Moment, DateStyle.Column));
    }

    private static string Write(string type, string style)
    {
        var how = Enum.Parse<DateStyle>(style, ignoreCase: true);
        return type switch { "date" => Fmt.Date(Moment, how), "time" => Fmt.Time(Moment, how), _ => Fmt.DateAndTime(Moment, how) };
    }
}
