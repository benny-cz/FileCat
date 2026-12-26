using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Which language of FileCat the languages of the operating system select (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §5.2).</summary>
public sealed class LanguageMatcherTests
{
    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("en-US,cs", "en")]
    [InlineData("cs-CZ,en-US", "cs")]
    [InlineData("de-AT", "de")]
    [InlineData("de-CH,fr-CH", "de")]
    [InlineData("fr-CA", "fr")]
    [InlineData("fr-BE", "fr")]
    [InlineData("es-MX", "es")]
    [InlineData("es-419", "es")]
    [InlineData("es-ES", "es")]
    [InlineData("es-US", "es")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("pt", "pt-BR")]
    [InlineData("pt-AO", "pt-BR")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("zh-Hans-HK", "zh-Hans")]
    [InlineData("zh-MY", "zh-Hans")]
    [InlineData("zh-TW", null)]
    [InlineData("zh-HK", null)]
    [InlineData("zh-MO", null)]
    [InlineData("zh-Hant", null)]
    [InlineData("zh-Hant-CN", null)]
    [InlineData("zh-TW,zh-CN,en", "zh-Hans")]
    [InlineData("iw-IL", "he")]
    [InlineData("iw", "he")]
    [InlineData("he-IL", "he")]
    [InlineData("he", "he")]
    [InlineData("sk-SK,cs-CZ", "sk")]
    [InlineData("uk-UA,ru-RU", "uk")]
    [InlineData("ru-UA", "ru")]
    [InlineData("ja,ru,en", "ru")]
    [InlineData("it,nb", null)]
    [InlineData("de-DE-EURO", "de")]
    [InlineData("sr-RS-LATIN", null)]
    [InlineData("xx-YY", null)]
    [InlineData("", null)]
    [InlineData("en-CZ", "en")]
    public void Table_rows(string systemList, string? language) =>
        Assert.Equal(language, LanguageMatcher.Match(systemList.Split(',', StringSplitOptions.RemoveEmptyEntries), FixtureLanguages.FirstWave)?.Language.Id);

    [Fact]
    public void First_match_in_list_order_wins()
    {
        // The registry has German before French.
        Assert.Equal(("fr", "fr-CA"), Matched("nb-NO", "fr-CA", "de-DE"));
        Assert.Equal(("de", "de-DE"), Matched("nb-NO", "de-DE", "fr-CA"));
        Assert.Equal(("en", "en-GB"), Matched("en-GB", "de-DE"));
        Assert.Equal(("de", "DE_at.UTF-8"), Matched("DE_at.UTF-8")); // as the system writes it
    }

    [Fact]
    public void Excluded_tags_do_not_match()
    {
        foreach (string tag in new[] { "zh-Hant", "zh-hant-hk", "zh_TW", "ZH-HK", "zh-MO" }) Assert.Null(Matched(tag));

        // The walk goes on with the next language, which may want what the one before it does not.
        var traditional = new UiLanguage(new RegistryEntry { Id = "zh-Hant", Match = ["zh-Hant", "zh-TW"] });
        var both = FixtureLanguages.FirstWave.Append(traditional).ToList();
        Assert.Equal("zh-Hant", LanguageMatcher.Match(["zh-TW"], both)?.Language.Id);
        Assert.Equal("zh-Hans", LanguageMatcher.Match(["zh-Hans-TW"], both)?.Language.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("d")]
    [InlineData("deu1")]
    [InlineData("german")]
    [InlineData("de--AT")]
    [InlineData("x-de")]
    [InlineData("i-de")]
    [InlineData("dé")]
    [InlineData("../de")]
    [InlineData("dex")] // a language of its own, not German with something behind it
    public void Unknown_and_malformed_tags_are_ignored(string tag)
    {
        Assert.Null(Matched(tag));
        Assert.Equal(("cs", "cs"), Matched(tag, "cs"));
    }

    [Theory]
    [InlineData("zh-hant-tw", "zh-Hant-TW")]
    [InlineData("ES-419", "es-419")]
    [InlineData("sl-rozaj-biske", "sl")]
    [InlineData("de-CH-1996", "de-CH")]
    [InlineData("de-u-co-phonebk", "de")]
    [InlineData("en-a-de-DE", "en")] // what an extension holds is no region
    [InlineData("cmn", "cmn")]
    public void Normal_form_has_the_language_the_script_and_the_region(string tag, string normal) => Assert.Equal(normal, LanguageMatcher.Normalize(tag));

    private static (string Language, string Tag)? Matched(params string[] tags) =>
        LanguageMatcher.Match(tags, FixtureLanguages.FirstWave) is { } match ? (match.Language.Id, match.Tag) : null;
}
