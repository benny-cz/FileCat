// l10n-file: technical (the localization runtime itself: names of scripts)
namespace FileCat.Core.Localization;

/// <summary>The locale names of Linux and other Unix systems, as the variables LC_ALL and LANG hold them.</summary>
internal static class PosixLocale
{
    /// <summary>The name of the locale that has no language and no country, with or without a character set.</summary>
    public static bool IsInvariant(string name) => name is "C" or "POSIX" || name.StartsWith("C.", StringComparison.Ordinal);

    /// <summary>The language tag of a locale: "sr_RS.UTF-8@latin" is "sr-Latn-RS". Only the modifiers that name a script count.</summary>
    public static string ToTag(string name)
    {
        string modifier = name.IndexOf('@') is >= 0 and var at ? name[(at + 1)..] : "";
        string[] subtags = name.Split('.', '@')[0].Split('_');
        string? script = modifier switch { "latin" => "Latn", "cyrillic" => "Cyrl", _ => null };
        return string.Join('-', script is null ? subtags : [subtags[0], script, .. subtags[1..]]);
    }
}
