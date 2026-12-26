using Avalonia.Media;
using FileCat.Core.Localization;
using SkiaSharp;

namespace FileCat.App.Services;

/// <summary>
/// The fonts that draw what the fonts of a theme lack. Left to the system, Simplified Chinese gets Japanese or Korean glyphs on
/// Windows and Linux, so its own font is named when the windows, or an offer in them, are in Chinese. On Linux a font is named for
/// Hebrew in every language. Otherwise the system decides, as it always did: a file name keeps the look that the person knows.
/// </summary>
internal static class FontFallbackPlan
{
    private static readonly (int First, int Last)[] s_han =
        [(0x2E80, 0x2FDF), (0x3000, 0x303F), (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xF900, 0xFAFF), (0xFE30, 0xFE4F), (0xFF00, 0xFFEF), (0x20000, 0x2FFFF)];

    private static readonly (int First, int Last)[] s_hebrew = [(0x0590, 0x05FF), (0xFB1D, 0xFB4F)];

    /// <summary>The plan for this system and the fonts that it has.</summary>
    internal static IReadOnlyList<FontFallback> For(LanguageDecision decision) => For(decision.Language, decision.PreviewOffer, Loc.Host, IsInstalled);

    /// <summary>One entry for each range of characters. A script whose fonts are all missing has none.</summary>
    internal static IReadOnlyList<FontFallback> For(UiLanguage language, UiLanguage? offered, HostSystem system, Func<string, bool> isInstalled)
    {
        var plan = new List<FontFallback>();
        if (IsHan(language) || offered is not null && IsHan(offered)) Add(HanFamilies(system), s_han);
        if (system == HostSystem.Linux) Add(HebrewFamilies(), s_hebrew);
        return plan;

        void Add(string[] families, (int First, int Last)[] ranges)
        {
            if (families.FirstOrDefault(isInstalled) is not { } family) return;
            foreach (var (first, last) in ranges) plan.Add(new FontFallback { FontFamily = new FontFamily(family), UnicodeRange = new UnicodeRange(first, last) });
        }
    }

    internal static bool IsHan(UiLanguage language) => language.Script == "Hans";

    /// <summary>The best first.</summary>
    private static string[] HanFamilies(HostSystem system)
    {
        // l10n: technical (names of font families)
        return system switch
        {
            HostSystem.Windows => ["Microsoft YaHei UI", "Microsoft YaHei", "SimSun"],
            HostSystem.MacOS => ["PingFang SC", "Hiragino Sans GB", "STHeiti"],
            _ => ["Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", "WenQuanYi Micro Hei", "Droid Sans Fallback"],
        };
    }

    private static string[] HebrewFamilies()
    {
        // l10n: technical (names of font families)
        return ["Noto Sans Hebrew", "DejaVu Sans", "Liberation Sans", "FreeSans"];
    }

    /// <summary>Asks the library that draws the text. For a name that it does not know it answers with another family.</summary>
    internal static bool IsInstalled(string family)
    {
        using var typeface = SKFontManager.Default.MatchFamily(family);
        return string.Equals(typeface?.FamilyName, family, StringComparison.OrdinalIgnoreCase);
    }
}
