namespace FileCat.Core.Localization;

/// <summary>
/// Finds the language of FileCat that fits the languages a person has chosen in the operating system
/// (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §5.2). The rules of the registry decide, and never a culture of .NET.
/// </summary>
internal static class LanguageMatcher
{
    /// <summary>The first language that a tag selects, going through the tags in their order; null when none does.</summary>
    /// <param name="tags">Language tags, the most preferred first.</param>
    public static LanguageMatch? Match(IReadOnlyList<string> tags, IReadOnlyList<UiLanguage> shipped)
    {
        for (int i = 0; i < tags.Count; i++)
        {
            if (Normalize(tags[i]) is not { } wanted) continue;
            for (int k = 0; k < shipped.Count; k++)
                if (!IsOneOf(wanted, shipped[k].Exclude) && IsOneOf(wanted, shipped[k].Match)) return new LanguageMatch(shipped[k], tags[i]);
        }
        return null;
    }

    /// <summary>
    /// The language, the script and the region of a tag in their usual case, for example "zh-Hant-TW"; null for a tag that
    /// names no language.
    /// </summary>
    internal static string? Normalize(string tag)
    {
        string name = tag.Split('.', '@')[0].Replace('_', '-');
        if (!LanguageTag.IsWellFormed(name)) return null;
        string[] subtags = name.Split('-');
        if (subtags[0].Length > 3) return null;
        string normal = subtags[0].ToLowerInvariant();
        bool hasScript = false;
        for (int i = 1; i < subtags.Length; i++)
        {
            string subtag = subtags[i];
            if (subtag.Length == 1) break; // The rest belongs to an extension.
            if (IsRegion(subtag)) return $"{normal}-{subtag.ToUpperInvariant()}";
            if (hasScript || subtag.Length != 4 || !char.IsAsciiLetter(subtag[0])) continue;
            hasScript = true;
            normal += $"-{char.ToUpperInvariant(subtag[0])}{subtag[1..].ToLowerInvariant()}";
        }
        return normal;
    }

    private static bool IsRegion(string subtag) =>
        subtag.Length == 2 ? char.IsAsciiLetter(subtag[0]) && char.IsAsciiLetter(subtag[1])
        : subtag.Length == 3 && char.IsAsciiDigit(subtag[0]) && char.IsAsciiDigit(subtag[1]) && char.IsAsciiDigit(subtag[2]);

    private static bool IsOneOf(string tag, IReadOnlyList<string> prefixes)
    {
        for (int i = 0; i < prefixes.Count; i++)
            if (tag.StartsWith(prefixes[i], StringComparison.Ordinal) && (tag.Length == prefixes[i].Length || tag[prefixes[i].Length] == '-')) return true;
        return false;
    }
}

/// <summary>A language of FileCat, and the tag of the operating system that has selected it, as the system writes it.</summary>
internal sealed record LanguageMatch(UiLanguage Language, string Tag);
