using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Localization.Tests;

/// <summary>
/// The dry run of a language that is added (docs/design/localization/TRANSLATION_GUIDE.md §10.5). Its branch names the language in
/// FILECAT_PROOF_LANGUAGE and says in <c>lang/(id)/proof-counts.tsv</c> what each count has to show: the number, the plural
/// category that CLDR gives it and the whole text, written down apart from the translation file.
/// </summary>
public sealed class CatalogProofTests
{
    private const string Variable = "FILECAT_PROOF_LANGUAGE";

    private static readonly long[] s_counts = [0, 1, 2, 3, 6, 10];

    [Fact]
    public void Each_count_shows_the_whole_text_of_its_plural_form()
    {
        string id = Environment.GetEnvironmentVariable(Variable) ?? "";
        Assert.SkipWhen(id.Length == 0, Variable + " names no language that is being added.");
        Assert.True(LanguageRegistry.TryGet(id, out var language), $"This build has no language {id}.");
        string[][] expected = [.. File.ReadLines(Path.Join(CatalogForTests.Root, "lang", id, "proof-counts.tsv")).Where(l => l.Length > 0).Select(l => l.Split('\t'))];
        Assert.Equal(s_counts, expected.Select(row => long.Parse(row[0], CultureInfo.InvariantCulture)));

        var message = CatalogForTests.All("FileCat.Core").First(m => m is { Area: "JobTitles", Plural: not null });
        using var scope = Loc.UseForTest(id);
        Assert.Equal(expected.Select(row => row[1]), s_counts.Select(CategoryOf));
        Assert.Equal(expected.Select(row => row[2]), s_counts.Select(count => CatalogForTests.Sample(message, message.VariantKeys[0], 1, count).ToString()));
        // The counts reach every form that the language has.
        Assert.Equal(language!.Categories.Order(), s_counts.Select(count => language.Plural.Select(PluralOperands.From(count))).Distinct().Order());

        string CategoryOf(long count) => language!.Categories[language.CategoryIndex(PluralOperands.From(count))].ToString().ToLowerInvariant();
    }
}
