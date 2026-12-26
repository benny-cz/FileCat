using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>What each operating system says about a person's languages (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7.2).</summary>
public sealed class SystemLanguagesTests
{
    [Fact]
    public void Windows_registry_list_then_API_list()
    {
        Assert.Equal(["cs-CZ", "en-US", "de-DE"], SystemLanguages.OfWindows("cs-CZ\0en-US\0\0", "EN-us\0de-DE\0\0"));
        Assert.Equal(["en-US"], SystemLanguages.OfWindows(null, "en-US\0\0"));
        Assert.Equal(["cs-CZ"], SystemLanguages.OfWindows("cs-CZ\0", null)); // a value that somebody has written without its end
        Assert.Empty(SystemLanguages.OfWindows("\0", ""));
    }

    [Fact]
    public void Linux_LANGUAGE_before_the_messages_locale()
    {
        Assert.Equal(["de", "fr", "en-US"], Linux("LANGUAGE=de:fr LANG=en_US.UTF-8"));
        Assert.Equal(["de-AT", "cs-CZ"], Linux("LANGUAGE=:de_AT:: LC_MESSAGES=cs_CZ.UTF-8 LANG=en_US.UTF-8"));
        Assert.Equal(["sk-SK"], Linux("LC_ALL=sk_SK LC_MESSAGES=cs_CZ.UTF-8 LANG=en_US.UTF-8"));
        Assert.Equal(["en-US"], Linux("LC_ALL= LC_MESSAGES= LANG=en_US.UTF-8"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("LANGUAGE=de")]
    [InlineData("LANGUAGE=de LANG=C")]
    [InlineData("LANGUAGE=de LANG=POSIX")]
    [InlineData("LANGUAGE=de LANG=C.UTF-8")]
    [InlineData("LANGUAGE=de LC_ALL=C LANG=de_DE.UTF-8")]
    public void Linux_C_and_POSIX_give_an_empty_list(string variables) => Assert.Empty(Linux(variables));

    [Theory]
    [InlineData("de_DE.UTF-8", "de-DE")]
    [InlineData("de_DE.UTF-8@euro", "de-DE")]
    [InlineData("sr_RS@latin", "sr-Latn-RS")]
    [InlineData("sr_RS.UTF-8@cyrillic", "sr-Cyrl-RS")]
    [InlineData("zh_CN.GB18030", "zh-CN")]
    [InlineData("iw_IL", "iw-IL")]
    [InlineData("fr", "fr")]
    public void Posix_name_to_tag(string name, string tag) => Assert.Equal(tag, PosixLocale.ToTag(name));

    [Theory]
    [InlineData("LANGUAGE=de:fr LANG=en_US.UTF-8", "de")]
    [InlineData("LANGUAGE=zh_TW:zh_CN:en LANG=en_US.UTF-8", "zh-Hans")]
    [InlineData("LANG=en_US.UTF-8 LC_MESSAGES=cs_CZ.UTF-8", "cs")]
    [InlineData("LANG=de_DE.UTF-8 LC_MESSAGES=C", null)]
    public void Linux_variables_to_the_matched_language(string variables, string? language) =>
        Assert.Equal(language, LanguageMatcher.Match(Linux(variables), FixtureLanguages.FirstWave)?.Language.Id);

    [Fact]
    public void macOS_preferred_languages()
    {
        string?[] array = ["cs-CZ", null, "", "en-CZ"];
        Assert.Equal(["cs-CZ", "en-CZ"], SystemLanguages.OfMacOS(array.Length, i => array[i]));
        Assert.Empty(SystemLanguages.OfMacOS(0, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void Live_read_returns() => Assert.All(SystemLanguages.Read(), tag => Assert.NotEqual("", tag));

    private static IReadOnlyList<string> Linux(string variables)
    {
        var values = variables.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => v[1]);
        return SystemLanguages.OfVariables(values.GetValueOrDefault);
    }
}
