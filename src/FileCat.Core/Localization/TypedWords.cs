namespace FileCat.Core.Localization;

/// <summary>
/// The words that a person types to confirm what cannot be undone, which are messages of the catalog. Each has the English
/// one beside it, for a person who cannot type the word of the interface's language.
/// </summary>
public static class TypedWords
{
    /// <summary>
    /// The typed text is the word in the language of the interface or in English, without regard to case. Nothing else is
    /// forgiven: a space around the word, or a letter without its accent, makes it another text.
    /// </summary>
    public static bool Matches(string? typed, LocalizedText word)
    {
        if (string.IsNullOrEmpty(typed)) return false;
        if (string.Equals(typed, word.ToEnglish(), StringComparison.OrdinalIgnoreCase)) return true;
        // An accent can be a character of its own, as some keyboards send it.
        return IsTranslated(word) && string.Equals(CatalogNames.Composed(typed), CatalogNames.Composed(word.ToString()), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The language of the interface has a word of its own, so that a sentence which asks for it names both.</summary>
    public static bool IsTranslated(LocalizedText word) => word.ToString() != word.ToEnglish();
}
