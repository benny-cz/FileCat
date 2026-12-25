namespace FileCat.Core.Localization;

/// <summary>
/// The language tags FileCat accepts (<c>docs/design/localization/CATALOG_FORMAT.md</c> §7.1): a primary subtag of 2 to 8
/// ASCII letters and any number of subtags of 1 to 8 ASCII letters or digits, joined by hyphens. The localization tool
/// compiles this file too, so it uses nothing outside the base class library.
/// </summary>
internal static class LanguageTag
{
    public static bool IsWellFormed(string? tag)
    {
        if (tag is null) return false;
        int start = 0;
        for (int i = 0; i <= tag.Length; i++)
        {
            if (i < tag.Length && tag[i] != '-')
            {
                if (start == 0 ? !char.IsAsciiLetter(tag[i]) : !char.IsAsciiLetterOrDigit(tag[i])) return false;
                continue;
            }
            if (i - start > 8 || i - start < (start == 0 ? 2 : 1)) return false;
            start = i + 1;
        }
        return true;
    }
}
