namespace FileCat.Core.Localization;

/// <summary>Names of FileCat's that a person may type, such as that of a place.</summary>
public static class CatalogNames
{
    /// <summary>
    /// The typed text is the name in the language of the interface or in English, without regard to case and to spaces around
    /// it.
    /// </summary>
    public static bool Matches(string? typed, LocalizedText name)
    {
        string text = Composed((typed ?? "").Trim());
        return text.Length > 0 && (IsTyped(name.ToString()) || IsTyped(name.ToEnglish()));

        bool IsTyped(string shown) => string.Equals(text, Composed(shown), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The text with its accents in one form. Half of a character has no form and stays.</summary>
    internal static string Composed(string text)
    {
        try { return text.Normalize(); }
        catch (ArgumentException) { return text; }
    }
}
