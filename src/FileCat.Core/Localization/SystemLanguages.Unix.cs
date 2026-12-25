namespace FileCat.Core.Localization;

internal static partial class SystemLanguages
{
    /// <summary>
    /// The languages of Linux and other Unix systems, by the rule of GNU gettext: LANGUAGE is a list of languages, which counts
    /// only where the locale for messages is a real one.
    /// </summary>
    /// <param name="environment">Reads an environment variable.</param>
    internal static IReadOnlyList<string> OfVariables(Func<string, string?> environment)
    {
        string? locale = Set("LC_ALL") ?? Set("LC_MESSAGES") ?? Set("LANG");
        if (locale is null || PosixLocale.IsInvariant(locale)) return [];
        string[] names = [.. (Set("LANGUAGE") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries), locale];
        for (int i = 0; i < names.Length; i++) names[i] = PosixLocale.ToTag(names[i]);
        return names;

        string? Set(string variable) => environment(variable) is { Length: > 0 } value ? value : null;
    }
}
