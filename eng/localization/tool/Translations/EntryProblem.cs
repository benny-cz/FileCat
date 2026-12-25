namespace FileCat.Localization.Tool;

/// <summary>What a rule finds wrong with a translation.</summary>
/// <param name="Form">Which of the entry's texts, or null for the entry as a whole.</param>
/// <param name="InDraft">The level in a text that nobody has approved.</param>
/// <param name="InReviewed">The level in an approved text, which a release shows as finished.</param>
internal sealed record EntryProblem(string Rule, int? Form, string Message, FindingLevel InDraft, FindingLevel InReviewed)
{
    /// <summary>A problem that no build accepts.</summary>
    public static EntryProblem Error(string rule, int? form, string message) => new(rule, form, message, FindingLevel.Error, FindingLevel.Error);

    /// <summary>A problem that a draft may have and an approved text may not.</summary>
    public static EntryProblem ErrorInReviewed(string rule, int? form, string message) => new(rule, form, message, FindingLevel.Warning, FindingLevel.Error);

    /// <summary>A problem that a person has to look at.</summary>
    public static EntryProblem Warning(string rule, int? form, string message) => new(rule, form, message, FindingLevel.Warning, FindingLevel.Warning);

    public FindingLevel LevelIn(EntryState state) => state == EntryState.Reviewed ? InReviewed : InDraft;
}
