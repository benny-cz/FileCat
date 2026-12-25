using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Hebrew as the tests of right-to-left rows need it, until FileCat has a translation: the units of sizes and durations are its own,
/// and every other text is the English one and says so.
/// </summary>
internal static class HebrewLanguage
{
    private static readonly Lazy<UiLanguage> s_language = new(Make);

    internal static UiLanguage Language => s_language.Value;

    /// <summary>Texts are in this language, with the terminal's key names and the numbers of one region, until the result is disposed.</summary>
    internal static IDisposable Use() => Loc.UseForTest(Language, keyNames: KeyNameUse.Terminal, regional: RegionalFormat.ForTest("en-US"));

    private static UiLanguage Make()
    {
        var english = RegistryFormat.Read(FixtureTexts.Resource(typeof(Loc), RegistryFormat.ResourceName), out _)!.Single(entry => entry.Id == LanguageRegistry.English.Id);
        var language = new UiLanguage(english with
        {
            Id = "he", Name = "Hebrew", Endonym = "עברית", Script = "Hebr", RightToLeft = true, State = LanguageState.Preview, Match = ["he"], Windows = "he",
        });
        Open(FileCat.Core.Messages.MessageIndex.Table, typeof(Loc), new Dictionary<string, string[]>
        {
            ["Units_Bytes"] = ["{0} בייט", "{0} בייטים"],
            ["Units_DurationMinS"] = ["{0} דק׳ {1} שנ׳"],
        }, typeof(FileCat.Core.Messages.MessageIndex));
        Open(MessageIndex.Table, typeof(LocalTerminalSession), [], typeof(MessageIndex));
        return language;

        void Open(MessageTable table, Type component, Dictionary<string, string[]> texts, Type index) =>
            table.OpenForTest(language, FixtureTexts.With(FixtureTexts.Resource(component, CatalogFormat.ResourcePrefix + LanguageRegistry.English.Id),
                texts.ToDictionary(text => FixtureTexts.Position(index, text.Key), text => text.Value), othersAreMissing: true));
    }
}
