namespace FileCat.Core.Localization;

/// <summary>How a text is written: its language, and all else that does not depend on the text itself.</summary>
/// <param name="regional">The regional format, or null for the one of the process.</param>
/// <param name="isolates">Marks keep the direction of a value from its surroundings. Only a window can show them.</param>
/// <param name="isRecord">Dates are written for a log or a stored text and not for the person at the screen.</param>
internal sealed class Rendering(UiLanguage language, RegionalFormat? regional, bool isolates, KeyNameUse keyNames, bool isRecord = false)
{
    /// <summary>English that says the same on every system: invariant numbers, ISO dates, no direction marks.</summary>
    public static Rendering Record => field ??= new(LanguageRegistry.English, RegionalFormat.Invariant, isolates: false, KeyNameUse.Display, isRecord: true);

    public UiLanguage Language { get; } = language;
    public RegionalFormat? Regional { get; } = regional;
    public bool Isolates { get; } = isolates;
    public KeyNameUse KeyNames { get; } = keyNames;
    public bool IsRecord { get; } = isRecord;

    public RegionalFormat Formats => Regional ?? Loc.ProcessRegional;
    public bool IsEnglish => Language.State == LanguageState.Source;

    /// <summary>The same without direction marks, for the parts of a value that is marked as a whole.</summary>
    public Rendering Bare => Isolates ? field ??= new Rendering(Language, Regional, isolates: false, KeyNames, IsRecord) : this;

    /// <summary>The same for a text that a screen reader speaks.</summary>
    public Rendering Spoken => field ??= new Rendering(Language, Regional, isolates: false, KeyNameUse.Spoken, IsRecord);
}
