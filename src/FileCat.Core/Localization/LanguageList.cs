namespace FileCat.Core.Localization;

/// <summary>What an entry of the list of languages is.</summary>
public enum LanguageEntryKind
{
    /// <summary>The language that the operating system's list selects.</summary>
    System,

    /// <summary>A language that this version includes.</summary>
    Language,

    /// <summary>A language for tests, which only a test build has.</summary>
    Test,

    /// <summary>The stored language, which this version does not include.</summary>
    NotIncluded,
}

/// <summary>An entry of the list from which a person chooses the language of FileCat.</summary>
/// <param name="Choice">What the settings store for it: "System" or an ID.</param>
/// <param name="Language">
/// The language that a start with this choice would run in for "System", otherwise the one that the ID names, or null for an ID
/// that this build does not know.
/// </param>
public sealed record LanguageEntry(string Choice, UiLanguage? Language, LanguageEntryKind Kind);

/// <summary>The list from which a person chooses the language, the same in both programs.</summary>
public static class LanguageList
{
    /// <summary>
    /// "System", English, the other languages in the order of the registry, the test languages, and at the end the stored
    /// choice when nothing before it is that one: it stays selected, so that a person who changes nothing keeps it.
    /// </summary>
    /// <param name="systemLanguage">The language that a start with the choice "System" would run in now.</param>
    public static IReadOnlyList<LanguageEntry> Of(IReadOnlyList<UiLanguage> languages, UiLanguage systemLanguage, string storedChoice)
    {
        List<LanguageEntry> entries = [new(LanguageChoice.FollowsSystem, systemLanguage, LanguageEntryKind.System)];
        foreach (var state in (ReadOnlySpan<LanguageState?>)[LanguageState.Source, null, LanguageState.Test])
            foreach (var language in languages)
                if (language.Enabled && state == (language.State is LanguageState.Source or LanguageState.Test ? language.State : null))
                    entries.Add(new(language.Id, language, language.State == LanguageState.Test ? LanguageEntryKind.Test : LanguageEntryKind.Language));
        if (!entries.Exists(entry => entry.Choice == storedChoice))
            entries.Add(new(storedChoice, languages.FirstOrDefault(language => language.Id == storedChoice), LanguageEntryKind.NotIncluded));
        return entries;
    }
}
