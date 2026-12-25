using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A language of these tests alone. The words that a person types to confirm are its own, as a translation has them, and all
/// other texts are the English ones.
/// </summary>
internal static class WordLanguage
{
    /// <summary>The words that are not the English ones. PLAIN and CHANGE are the same in every language.</summary>
    internal static IReadOnlyDictionary<TypedWord, string> Words { get; } = new Dictionary<TypedWord, string>
    {
        [TypedWord.Delete] = "löschen", [TypedWord.Replace] = "ersetzen", [TypedWord.Discard] = "verwerfen", [TypedWord.Rebase] = "umsetzen",
        [TypedWord.Finish] = "beenden", [TypedWord.Rollback] = "rückgängig", [TypedWord.Move] = "verschieben", [TypedWord.MoveAndReplace] = "neu verschieben",
        [TypedWord.Create] = "anlegen", [TypedWord.Overwrite] = "schreiben", [TypedWord.Trust] = "vertrauen",
    };

    private static readonly Lazy<UiLanguage> s_language = new(Make);

    /// <summary>Texts are in this language, with the terminal's key names, until the result is disposed.</summary>
    internal static IDisposable Use() => Loc.UseForTest(s_language.Value, keyNames: KeyNameUse.Terminal);

    private static UiLanguage Make()
    {
        var english = RegistryFormat.Read(FixtureTexts.Resource(typeof(Loc), RegistryFormat.ResourceName), out _)!.Single(entry => entry.Id == LanguageRegistry.English.Id);
        var language = new UiLanguage(english with { Id = "de" });
        var texts = Words.ToDictionary(word => FixtureTexts.Position(typeof(MessageIndex), "Session_TypedWord" + word.Key), word => new[] { word.Value });
        MessageIndex.Table.OpenForTest(language, FixtureTexts.With(FixtureTexts.Resource(typeof(LocalTerminalSession), CatalogFormat.ResourcePrefix + LanguageRegistry.English.Id), texts));
        return language;
    }
}
