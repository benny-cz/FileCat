using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Localization;
using SkiaSharp;

namespace FileCat.App.Tests;

public sealed class FontFallbackPlanTests
{
    private const string Hebrew = "Noto Sans Hebrew, DejaVu Sans, Liberation Sans, FreeSans";

    private static readonly UnicodeRange[] s_han =
    [
        new(0x2E80, 0x2FDF), new(0x3000, 0x303F), new(0x3400, 0x4DBF), new(0x4E00, 0x9FFF), new(0xF900, 0xFAFF), new(0xFE30, 0xFE4F), new(0xFF00, 0xFFEF), new(0x20000, 0x2FFFF),
    ];

    private static readonly UnicodeRange[] s_hebrew = [new(0x0590, 0x05FF), new(0xFB1D, 0xFB4F)];

    /// <summary>The families are tried in this order: each of them is used when those before it are missing.</summary>
    [Theory]
    [InlineData(HostSystem.Windows, "zh-Hans", "Microsoft YaHei UI, Microsoft YaHei, SimSun", "")]
    [InlineData(HostSystem.MacOS, "zh-Hans", "PingFang SC, Hiragino Sans GB, STHeiti", "")]
    [InlineData(HostSystem.Linux, "zh-Hans", "Noto Sans CJK SC, Noto Sans SC, Source Han Sans SC, WenQuanYi Micro Hei, Droid Sans Fallback", Hebrew)]
    [InlineData(HostSystem.Linux, "he", "", Hebrew)]
    [InlineData(HostSystem.Linux, "en", "", Hebrew)]
    [InlineData(HostSystem.Linux, "uk", "", Hebrew)]
    [InlineData(HostSystem.Windows, "he", "", "")]
    [InlineData(HostSystem.Windows, "en", "", "")]
    [InlineData(HostSystem.MacOS, "he", "", "")]
    [InlineData(HostSystem.MacOS, "uk", "", "")]
    public void Families_and_ranges_per_system_and_language(HostSystem system, string language, string han, string hebrew)
    {
        string[] hanFamilies = han.Split(", ", StringSplitOptions.RemoveEmptyEntries), hebrewFamilies = hebrew.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        for (int missing = 0; missing <= Math.Max(hanFamilies.Length, hebrewFamilies.Length); missing++)
        {
            string[] installed = [.. hanFamilies.Skip(missing), .. hebrewFamilies.Skip(missing), "Segoe UI", "Arial"];
            (string, UnicodeRange)[] expected =
            [
                .. s_han.Where(_ => missing < hanFamilies.Length).Select(range => (hanFamilies[missing], range)),
                .. s_hebrew.Where(_ => missing < hebrewFamilies.Length).Select(range => (hebrewFamilies[missing], range)),
            ];
            Assert.Equal(expected, Entries(FontFallbackPlan.For(Language(language), null, system, installed.Contains)));
        }
    }

    [Theory]
    [InlineData(HostSystem.Windows)]
    [InlineData(HostSystem.MacOS)]
    [InlineData(HostSystem.Linux)]
    public void Family_that_is_not_installed_is_left_out(HostSystem system)
    {
        Assert.Empty(FontFallbackPlan.For(Language("zh-Hans"), null, system, _ => false));
        // One script does not wait for the other's font.
        Assert.Equal(system == HostSystem.Linux ? s_hebrew.Select(range => ("FreeSans", range)) : [], Entries(FontFallbackPlan.For(Language("zh-Hans"), null, system, family => family == "FreeSans")));
    }

    [Theory]
    [InlineData(HostSystem.Windows)]
    [InlineData(HostSystem.MacOS)]
    [InlineData(HostSystem.Linux)]
    public void No_Han_fallback_unless_the_UI_language_or_the_offered_language_is_Chinese(HostSystem system)
    {
        foreach (string language in new[] { "en", "uk", "he" })
        {
            Assert.False(HasHan(language, null));
            Assert.False(HasHan(language, "he"));
            Assert.True(HasHan(language, "zh-Hans"));
        }
        Assert.True(HasHan("zh-Hans", null));

        bool HasHan(string language, string? offered) =>
            FontFallbackPlan.For(Language(language), offered is null ? null : Language(offered), system, _ => true).Any(entry => entry.UnicodeRange.IsInRange(0x6587));
    }

    [Fact]
    public void One_FontManagerOptions_keeps_the_Linux_default_family()
    {
        var decision = LanguageDecision.OfArgument(Language("zh-Hans"));
        var options = LocalizedApplication.FontOptions(decision, HostSystem.Linux);
        Assert.Equal(Program.SelectLinuxUiFont(SKFontManager.Default.GetFontFamilies()), options.DefaultFamilyName);
        Assert.Equal(Entries(FontFallbackPlan.For(decision)), Entries(options.FontFallbacks!));
        // Every other system has a default of its own.
        Assert.Null(LocalizedApplication.FontOptions(decision, HostSystem.Windows).DefaultFamilyName);
        Assert.Null(LocalizedApplication.FontOptions(decision, HostSystem.MacOS).DefaultFamilyName);
    }

    [Fact]
    public void Installed_is_what_the_drawing_library_has()
    {
        // Its answer for a name that it does not know is another family.
        Assert.False(FontFallbackPlan.IsInstalled("No Such Family 7419"));
        using var any = SKFontManager.Default.MatchCharacter('a');
        if (any is not null) Assert.True(FontFallbackPlan.IsInstalled(any.FamilyName.ToUpperInvariant()));
    }

    private static IEnumerable<(string, UnicodeRange)> Entries(IReadOnlyList<FontFallback> plan) => plan.Select(entry => (entry.FontFamily.Name, entry.UnicodeRange));

    private static UiLanguage Language(string id) => LanguageFixture.Make(id, id, id, LanguageState.Reviewed, script: id switch { "zh-Hans" => "Hans", "he" => "Hebr", "uk" => "Cyrl", _ => "Latn" });
}
