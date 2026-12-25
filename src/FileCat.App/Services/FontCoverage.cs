using System.Collections.Concurrent;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>Whether the installed fonts can show a language, and what FileCat says when they cannot.</summary>
internal static class FontCoverage
{
    private static readonly ConcurrentDictionary<string, bool> s_answers = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<Func<UiLanguage, bool>?> s_assumed = new();

    /// <summary>Asks the running application's fonts, once for each language. A language in Latin letters is covered without a question.</summary>
    internal static bool Covers(UiLanguage language) =>
        s_assumed.Value is { } assumed ? assumed(language)
        : language.Sample.Length == 0 || s_answers.GetOrAdd(language.Id, static (_, asked) => Covers(asked, character => HasGlyph(character, asked)), language);

    internal static bool Covers(UiLanguage language, Func<int, bool> hasGlyph) => language.Sample.EnumerateRunes().All(letter => hasGlyph(letter.Value));

    /// <summary>A language's own name, or its English one when no font can show the first.</summary>
    [DisplayText]
    internal static string NameOf(UiLanguage language) => Covers(language) ? language.Endonym : language.EnglishName;

    /// <summary>What to install for the language of this run; null when it can be shown.</summary>
    internal static LocalizedText? NoticeFor(LanguageDecision decision) => NoticeFor(decision.Language);

    /// <summary>What to install for a language; null when it can be shown, and when every system brings fonts for its script.</summary>
    internal static LocalizedText? NoticeFor(UiLanguage language) => Covers(language) ? null : Notice(language, Loc.Host, Distribution());

    /// <param name="distribution">The words that name a Linux distribution and those that it is made from.</param>
    internal static LocalizedText? Notice(UiLanguage language, HostSystem system, IReadOnlyCollection<string> distribution)
    {
        bool isHan = FontFallbackPlan.IsHan(language);
        if (!isHan && language.Script != "Hebr") return null;
        // l10n: technical (names of packages)
        string? package = system != HostSystem.Linux ? null
            : IsOneOf("debian", "ubuntu") ? isHan ? "fonts-noto-cjk" : "fonts-noto-core"
            : IsOneOf("fedora", "rhel") ? isHan ? "google-noto-sans-cjk-vf-fonts" : "google-noto-sans-hebrew-vf-fonts"
            : IsOneOf("arch") ? isHan ? "noto-fonts-cjk" : "noto-fonts" : null;
        if (package is not null) return LanguageMsg.NoFontInstallPackageText(language.Endonym, language.EnglishName, package);
        // l10n: technical (names of font families)
        string family = system switch
        {
            HostSystem.Windows => isHan ? "Microsoft YaHei UI" : "Segoe UI",
            HostSystem.MacOS => isHan ? "PingFang SC" : "Arial Hebrew",
            _ => isHan ? "Noto Sans CJK SC" : "Noto Sans Hebrew",
        };
        return LanguageMsg.NoFontInstallFontText(language.Endonym, language.EnglishName, family);

        bool IsOneOf(params ReadOnlySpan<string> names)
        {
            foreach (string name in names)
                if (distribution.Contains(name)) return true;
            return false;
        }
    }

    /// <summary>The words of ID and ID_LIKE in the text of <c>/etc/os-release</c>.</summary>
    internal static IReadOnlyList<string> DistributionOf(string osRelease)
    {
        var words = new List<string>();
        foreach (string line in osRelease.Split('\n'))
            if (line.IndexOf('=') is > 0 and var at && line[..at].Trim() is "ID" or "ID_LIKE")
                words.AddRange(line[(line.IndexOf('=') + 1)..].Trim().Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return words;
    }

    /// <summary>For a test: the languages that can be shown, for this flow of calls. The fonts of the test applications know no letters.</summary>
    internal static IDisposable AssumeForTest(Func<UiLanguage, bool> covers)
    {
        s_assumed.Value = covers;
        return new Assumption();
    }

    private static IReadOnlyList<string> Distribution()
    {
        if (!OperatingSystem.IsLinux()) return [];
        try { return DistributionOf(File.ReadAllText("/etc/os-release")); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return []; }
    }

    // The answer depends on the culture, and FileCat's texts are drawn with that of the language.
    private static bool HasGlyph(int character, UiLanguage language) =>
        FontManager.Current.TryMatchCharacter(character, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, null, language.Culture, out var found)
        && !IsLastResort(found.FontFamily.Name);

    /// <summary>macOS has an answer for every character: a font whose glyphs are boxes that name the script.</summary>
    internal static bool IsLastResort(string family) => family.TrimStart('.').Equals("LastResort", StringComparison.OrdinalIgnoreCase); // l10n: technical (name of a font)

    private sealed class Assumption : IDisposable
    {
        public void Dispose() => s_assumed.Value = null;
    }
}
