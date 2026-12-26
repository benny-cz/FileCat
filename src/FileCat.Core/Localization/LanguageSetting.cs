namespace FileCat.Core.Localization;

/// <summary>What has decided the language of this run, and what a stored choice would select. Both programs show their setting by it.</summary>
/// <param name="Resolve">The language that a start with a stored choice would run in now.</param>
public sealed record LanguageSetting(LanguageDecision Decision, Func<string, UiLanguage> Resolve)
{
    public static LanguageSetting OfThisProcess => new(Loc.Decision, choice => Loc.Resolve(choice));

    /// <summary>An option or a variable has decided this run, so it would decide the next one like it too.</summary>
    public bool IsOverridden => Decision.Source is LanguageSource.Argument or LanguageSource.Environment;
}
