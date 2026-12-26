// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
namespace FileCat.Core.Localization;

/// <summary>What a process does, which decides what its language may depend on.</summary>
public enum StartKind
{
    /// <summary>The desktop application, or a program that helps it.</summary>
    Application,

    /// <summary>filecat-tui.</summary>
    Terminal,

    /// <summary>
    /// A process that words nothing for a person. Some run where neither a file nor the registry can be opened, so only an
    /// argument can give it another language than English.
    /// </summary>
    Worker,
}

/// <summary>What has decided the language, or was asked last when nothing has.</summary>
public enum LanguageSource { English, Argument, Environment, Stored, System }

/// <summary>The language of a process, and why it is that one.</summary>
/// <param name="PreviewOffer">
/// The first language of the system's list that FileCat has, when its translation is a preview: FileCat asks before it uses one.
/// </param>
/// <param name="MatchedSystemTag">The tag of the system's list that has selected the language, as the system writes it.</param>
/// <param name="Suppressed">The language that was selected and that this front end cannot show.</param>
/// <param name="DisabledChoice">The stored language that this version does not include, until the person has been told.</param>
/// <param name="StoredChoice">"System" or an ID, as the settings hold it.</param>
/// <param name="ChoiceIsReadOnly">A newer FileCat has written the choice, so this one does not change it.</param>
public sealed record LanguageDecision(UiLanguage Language, LanguageSource Source, UiLanguage? PreviewOffer, string? MatchedSystemTag,
    UiLanguage? Suppressed, UiLanguage? DisabledChoice, string StoredChoice, bool ChoiceIsReadOnly)
{
    /// <summary>One line for the log for each language that was named and does not exist.</summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    /// <summary>English, and nobody has asked for it: no other language fits, or the one that does cannot be used.</summary>
    internal bool IsFallback { get; init; }

    /// <summary>What holds before a process has chosen.</summary>
    internal static LanguageDecision NotStarted => field ??= new(LanguageRegistry.English, LanguageSource.English, null, null, null, null, LanguageChoice.FollowsSystem, false) { IsFallback = true };

    /// <summary>What an argument that names the language would decide.</summary>
    internal static LanguageDecision OfArgument(UiLanguage language) => new(language, LanguageSource.Argument, null, null, null, null, LanguageChoice.FollowsSystem, false);
}

/// <summary>Everything that the choice of a language depends on.</summary>
/// <param name="Argument">The value of the option <c>--ui-language</c>.</param>
/// <param name="EnvironmentValue">The variable <c>FILECAT_UI_LANGUAGE</c>.</param>
/// <param name="Stored">The person's choice; null while the settings are not known, and in a process without any.</param>
/// <param name="SystemTags">The operating system's languages, the most preferred first.</param>
/// <param name="All">The languages of the registry.</param>
/// <param name="CanShow">Whether the front end can show a language; null when it can show every one.</param>
internal readonly record struct LanguageInputs(string? Argument, string? EnvironmentValue, LanguageChoice? Stored,
    IReadOnlyList<string> SystemTags, bool ElevatedOrRoot, StartKind Kind, IReadOnlyList<UiLanguage> All, FrontEnd FrontEnd,
    Func<UiLanguage, bool>? CanShow);

/// <summary>Chooses the language of a process (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.7). It reads and changes nothing.</summary>
internal static class LanguageSelection
{
    public const string EnvironmentVariable = "FILECAT_UI_LANGUAGE";

    /// <summary>The longest part of an unknown language's name that a diagnostic line repeats.</summary>
    private const int LongestUnknown = 40;

    /// <summary>
    /// The first of the argument, the variable, the stored choice and the system's list that names a language of this build. An
    /// elevated process and a worker look at the argument alone.
    /// </summary>
    public static LanguageDecision Decide(in LanguageInputs inputs)
    {
        List<string>? unknown = null;
        var decision = Choose(inputs, ref unknown);
        if (decision.Language.State != LanguageState.Source && inputs.CanShow is { } canShow && !canShow(decision.Language))
            decision = decision with { Language = EnglishOf(inputs), MatchedSystemTag = null, Suppressed = decision.Language, IsFallback = true };
        if (decision.PreviewOffer is { } offer && inputs.CanShow is { } canOffer && !canOffer(offer)) decision = decision with { PreviewOffer = null };
        if (unknown is null) return decision;
        for (int i = 0; i < unknown.Count; i++) unknown[i] = $"Localization: unknown language {unknown[i]}; using {decision.Language.Id}.";
        return decision with { Diagnostics = unknown };
    }

    private static LanguageDecision Choose(in LanguageInputs inputs, ref List<string>? unknown)
    {
        if (Named(inputs, inputs.Argument, LanguageArguments.Option, ref unknown) is { } argument) return Selected(inputs, argument, LanguageSource.Argument);
        if (inputs.ElevatedOrRoot || inputs.Kind == StartKind.Worker) return English(inputs, LanguageSource.English);
        if (Named(inputs, inputs.EnvironmentValue, EnvironmentVariable, ref unknown) is { } variable) return Selected(inputs, variable, LanguageSource.Environment);
        if (inputs.Stored is { Language: not LanguageChoice.FollowsSystem } choice)
        {
            var stored = Registered(inputs, choice.Language);
            if (stored is { Enabled: true }) return Selected(inputs, stored, LanguageSource.Stored);
            if (stored is not null)
                return English(inputs, LanguageSource.Stored) with { DisabledChoice = choice.DisabledNoticeShown.Contains(stored.Id) ? null : stored };
            Report(ref unknown, choice.Language, LanguageChoiceFile.FileName);
        }
        if (LanguageMatcher.Match(inputs.SystemTags, ForTheSystem(inputs)) is not { } match) return English(inputs, LanguageSource.System);
        if (match.Language.State != LanguageState.Preview) return Selected(inputs, match.Language, LanguageSource.System) with { MatchedSystemTag = match.Tag };
        bool isAnswered = inputs.Stored?.Offered(inputs.FrontEnd).Contains(match.Language.Id) ?? false;
        return English(inputs, LanguageSource.System) with { PreviewOffer = isAnswered ? null : match.Language };
    }

    /// <summary>The language that an input names, if this build includes it.</summary>
    private static UiLanguage? Named(in LanguageInputs inputs, string? id, string source, ref List<string>? unknown)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (Registered(inputs, id) is { Enabled: true } language) return language;
        Report(ref unknown, id, source);
        return null;
    }

    private static void Report(ref List<string>? unknown, string id, string source) =>
        (unknown ??= []).Add($"{OutsideText.Text(id, LongestUnknown)} in {source}");

    private static UiLanguage? Registered(in LanguageInputs inputs, string id)
    {
        for (int i = 0; i < inputs.All.Count; i++)
            if (inputs.All[i].Id == id) return inputs.All[i];
        return null;
    }

    /// <summary>The languages that the system's list can select. A test language never is one.</summary>
    private static UiLanguage[] ForTheSystem(in LanguageInputs inputs)
    {
        var languages = new UiLanguage[inputs.All.Count];
        int count = 0;
        for (int i = 0; i < languages.Length; i++)
            if (inputs.All[i] is { Enabled: true, State: not LanguageState.Test }) languages[count++] = inputs.All[i];
        return languages[..count];
    }

    private static UiLanguage EnglishOf(in LanguageInputs inputs) => Registered(inputs, RegistryFormat.SourceLanguage) ?? LanguageRegistry.English;

    private static LanguageDecision English(in LanguageInputs inputs, LanguageSource source) => Selected(inputs, EnglishOf(inputs), source) with { IsFallback = true };

    private static LanguageDecision Selected(in LanguageInputs inputs, UiLanguage language, LanguageSource source) =>
        new(language, source, null, null, null, null, inputs.Stored?.Language ?? LanguageChoice.FollowsSystem, inputs.Stored?.ReadOnly ?? false);
}
