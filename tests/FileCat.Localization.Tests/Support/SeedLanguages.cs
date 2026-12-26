extern alias tool;

using FileCat.Core.Localization;
using FileCat.Core.Messages;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>
/// The first eleven languages with the texts that <c>Data/formatting/seeds.tsv</c> has for the areas <c>Units</c> and
/// <c>Lists</c>. They are compiled once, for the messages that <c>FileCat.Core</c> has in this build, and given to its own
/// table, so <c>Fmt</c> uses them as it will use real translations.
/// </summary>
internal static class SeedLanguages
{
    private const string Messages = "src/FileCat.Core/Messages";
    private static readonly Lazy<Dictionary<string, UiLanguage>> Languages = new(Open);

    public static UiLanguage Of(string id) => id == LanguageRegistry.English.Id ? LanguageRegistry.English : Languages.Value[id];

    /// <summary>Texts are in the language, with the numbers and dates of the culture, until the result is disposed.</summary>
    public static IDisposable Use(string language, string regional, bool isolation = false) =>
        Loc.UseForTest(Of(language), isolation, KeyNameUse.Display, regional == "invariant" ? RegionalFormat.Invariant : RegionalFormat.ForTest(regional));

    private static Dictionary<string, UiLanguage> Open()
    {
        using var repository = new FixtureRepository();
        Directory.Delete(repository.Full(Messages), recursive: true);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory)!, Messages), "*.messages.json"))
            repository.Write($"{Messages}/{Path.GetFileName(file)}", File.ReadAllBytes(file));

        var rows = TestRows.Read("seeds").ToList();
        var texts = rows.Skip(1).SelectMany(r => rows[0].Zip(r).Skip(1).Where(c => c.Second.Length > 0).Select(c => (c.First, r[0], TestRows.Text(c.Second))));
        var catalogs = new FixtureCatalogs(repository, translations: new TestTranslations(texts).Of);

        var languages = catalogs.Languages.Where(l => rows[0].Contains(l.Id)).ToDictionary(l => l.Id);
        foreach (var language in languages.Values) MessageIndex.Table.OpenForTest(language, catalogs.Catalogs[language.Id]);
        return languages;
    }
}
