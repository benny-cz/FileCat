// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Diagnostics.CodeAnalysis;

namespace FileCat.Core.Localization;

/// <summary>
/// The languages of this build. They come from <c>lang/languages.json</c> through a resource of this assembly; no other place
/// lists languages.
/// </summary>
public static class LanguageRegistry
{
    // The registry of a damaged installation: English, which needs no data but its two plural forms. The keys have their
    // canonical names.
    private static RegistryEntry BuiltInEnglish => new()
    {
        Id = RegistryFormat.SourceLanguage,
        Name = "English",
        Endonym = "English",
        Script = "Latn",
        State = LanguageState.Source,
        Enabled = true,
        Match = [RegistryFormat.SourceLanguage],
        TypedLetters = "abcdefghijklmnopqrstuvwxyz",
        Windows = "en-US",
        Categories = [PluralCategory.One, PluralCategory.Other],
        Plural = PluralRule.English,
    };

    private static readonly UiLanguage[] Languages = Load();
    private static readonly AsyncLocal<UiLanguage[]?> TestLanguages = new();

    /// <summary>Every registered language in the order of the language list, disabled ones and a test build's test languages included.</summary>
    public static IReadOnlyList<UiLanguage> All => Current;

    /// <summary>The language that FileCat is written in, and the one it falls back to.</summary>
    public static UiLanguage English { get; } = SourceOf(Languages);

    /// <summary>The languages that a person can choose.</summary>
    public static IReadOnlyList<UiLanguage> Shipped => [.. Current.Where(l => l.Enabled && l.State != LanguageState.Test)];

    /// <summary>The build has another language than English. Without one there is no language setting.</summary>
    public static bool HasChoice => Array.Exists(Current, l => l.Enabled && l.State != LanguageState.Source);

    /// <summary>Finds a language of <see cref="All"/> by its exact ID.</summary>
    public static bool TryGet(string? id, [NotNullWhen(true)] out UiLanguage? language)
    {
        language = Array.Find(Current, l => l.Id == id);
        return language is not null;
    }

    /// <summary>
    /// The build has other languages until the result is disposed, for the current asynchronous flow alone. Their texts are
    /// those of the build's own catalogs, so a language that must have texts is taken from <see cref="All"/>.
    /// </summary>
    internal static IDisposable UseForTest(IReadOnlyList<UiLanguage> languages)
    {
        var scope = new TestScope(TestLanguages.Value);
        TestLanguages.Value = [.. languages];
        return scope;
    }

    private static UiLanguage[] Current => TestLanguages.Value ?? Languages;

    private sealed class TestScope(UiLanguage[]? before) : IDisposable
    {
        public void Dispose() => TestLanguages.Value = before;
    }

    /// <summary>The languages of a registry; English alone, with a diagnostic line, for one that fails its checks.</summary>
    internal static UiLanguage[] Parse(ReadOnlySpan<byte> resource) =>
        Of(RegistryFormat.Read(resource, out string? problem), problem);

    private static unsafe UiLanguage[] Load()
    {
        using var resource = typeof(LanguageRegistry).Assembly.GetManifestResourceStream(RegistryFormat.ResourceName) as UnmanagedMemoryStream;
        return resource is null
            ? Of(null, "it is missing")
            : Parse(new ReadOnlySpan<byte>(resource.PositionPointer, (int)Math.Min(resource.Length, int.MaxValue)));
    }

    private static UiLanguage[] Of(RegistryEntry[]? entries, string? problem)
    {
        if (entries is null) Loc.Report($"the language registry was not used: {problem}");
        entries ??= [BuiltInEnglish];
        var languages = new UiLanguage[entries.Length];
        for (int i = 0; i < languages.Length; i++) languages[i] = new UiLanguage(entries[i]);
        return languages;
    }

    private static UiLanguage SourceOf(UiLanguage[] languages)
    {
        int source = 0;
        while (languages[source].State != LanguageState.Source) source++; // RegistryFormat takes no registry without one.
        return languages[source];
    }
}
