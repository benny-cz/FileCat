using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Which numbers and dates the operating system asks for (<c>docs/design/localization/FORMATTING.md</c> §1).</summary>
[Collection(ProcessSettings.Name)]
public sealed class RegionalFormatTests
{
    [Theory]
    [MemberData(nameof(TestRows.Of), "regional", "linux", MemberType = typeof(TestRows))]
    public void Linux_precedence(string all, string numeric, string time, string lang, string current, string numbers, string dates)
    {
        var variables = new Dictionary<string, string> { ["LC_ALL"] = all, ["LC_NUMERIC"] = numeric, ["LC_TIME"] = time, ["LANG"] = lang };

        var format = RegionalFormat.Detect(v => variables[v] switch { "" => null, "(empty)" => "", var value => value }, Culture(current), unix: true);

        Assert.Equal(Culture(numbers), format.Numbers);
        Assert.Equal(Culture(dates), format.Dates);
    }

    [Fact]
    public void Windows_and_macOS_use_the_current_culture()
    {
        var current = CultureInfo.GetCultureInfo("de-DE");

        var format = RegionalFormat.Detect(_ => throw new InvalidOperationException("No variable decides."), current, unix: false);

        Assert.Same(current, format.Numbers);
        Assert.Same(current, format.Dates);
    }

    /// <summary>The names of Linux locales, which are no language tags.</summary>
    [Theory]
    [InlineData("de_DE.UTF-8", "de-DE")]
    [InlineData("de_DE@euro", "de-DE")]
    [InlineData("sr_RS@latin", "sr-Latn-RS")]
    [InlineData("sr_RS.UTF-8@latin", "sr-Latn-RS")]
    [InlineData("uz_UZ@cyrillic", "uz-Cyrl-UZ")]
    [InlineData("zh_CN.GB18030", "zh-CN")]
    [InlineData("cs", "cs")]
    public void Posix_name_to_tag(string name, string tag) => Assert.Equal(tag, PosixLocale.ToTag(name));

    /// <summary>A test sets the culture of its thread, as the tests of today do, and the texts follow it.</summary>
    [Fact]
    public void Test_host_follows_the_current_culture()
    {
        bool testHost = Loc.TestHost;
        var before = CultureInfo.CurrentCulture;
        try
        {
            Loc.TestHost = true;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("1.234", Fmt.Count(1234));
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Equal("1,234", Fmt.Count(1234));
        }
        finally
        {
            (CultureInfo.CurrentCulture, Loc.TestHost) = (before, testHost);
        }
    }

    /// <summary>A culture that a program has made can lack a sign that a number's format has to have.</summary>
    [Fact]
    public void Culture_whose_marks_are_direction_marks_writes_numbers()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        string mark = ((char)0x200F).ToString();
        (culture.NumberFormat.NumberDecimalSeparator, culture.NumberFormat.NumberGroupSeparator, culture.NumberFormat.NegativeSign) = (mark, mark, mark + "~");
        using var scope = Loc.UseForTest(LanguageRegistry.English, regional: RegionalFormat.Of(culture));

        Assert.Equal("-1234567", Fmt.Count(-1_234_567));
        Assert.Equal("1.5", Fmt.Number(1.5, NumberStyle.Decimal1));
    }

    private static CultureInfo Culture(string name) => name == "invariant" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(name);
}
