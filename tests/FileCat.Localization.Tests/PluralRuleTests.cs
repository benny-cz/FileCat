extern alias tool;

using System.Globalization;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledCategory = tool::FileCat.Core.Localization.PluralCategory;
using CompiledEntry = tool::FileCat.Core.Localization.RegistryEntry;
using CompiledState = tool::FileCat.Core.Localization.LanguageState;

namespace FileCat.Localization.Tests;

/// <summary>
/// The plural rules against the sample numbers that CLDR gives for each category. The rules take the way that a build gives
/// them: through the tool's compiler, the registry resource and Core's reader.
/// </summary>
public sealed class PluralRuleTests : IDisposable
{
    private const int LastNumber = 1_000_100;
    private const int WholeRange = 20;

    private static readonly string[] Locales = ["en", "es", "pt", "de", "fr", "cs", "pl", "sk", "uk", "ru", "zh", "he", "cy", "ar"];
    private static readonly string CldrFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "repository", "eng", "localization", "cldr", "plurals.json");
    private static readonly IReadOnlyDictionary<string, UiLanguage> Languages = ReadLanguages();
    private readonly FixtureRepository _repository = new();

    public static TheoryData<string> LocaleRows => [.. Locales];

    public void Dispose() => _repository.Dispose();

    [Theory]
    [MemberData(nameof(LocaleRows))]
    public void Category_for_integers(string locale)
    {
        var samples = Samples(locale, "@integer").SelectMany(s => Integers(s.Low, s.High).Select(n => (s.Category, Number: n))).ToList();

        Assert.NotEmpty(samples);
        Assert.All(samples, s => Assert.Equal(s.Category, Languages[locale].Plural.Select(PluralOperands.From(s.Number)).ToString(), ignoreCase: true));
    }

    [Theory]
    [MemberData(nameof(LocaleRows))]
    public void Category_for_fractions(string locale)
    {
        var samples = Samples(locale, "@decimal").SelectMany(s => new[] { s.Low, s.High }.Distinct().Select(n => (s.Category, Number: n))).ToList();

        Assert.NotEmpty(samples);
        Assert.All(samples, s => Assert.Equal(s.Category, Languages[locale].Plural.Select(Operands(s.Number)).ToString(), ignoreCase: true));
    }

    [Theory]
    [InlineData("cy", new long[] { 0, 1, 2, 3, 6, 10 })]
    [InlineData("ar", new long[] { 0, 1, 2, 3, 11, 100 })]
    public void All_six_categories_are_reached(string locale, long[] numbers) =>
        Assert.Equal([PluralCategory.Zero, PluralCategory.One, PluralCategory.Two, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other],
            numbers.Select(n => Languages[locale].Plural.Select(PluralOperands.From(n))));

    [Fact]
    public void Plural_Forms_expression_agrees_with_the_rule()
    {
        var languages = new FixtureCatalogs(_repository).Languages;
        using var list = JsonDocument.Parse(File.ReadAllText(_repository.Full(FixtureRepository.Languages)));

        Parallel.ForEach(list.RootElement.GetProperty("languages").EnumerateArray().ToList(), entry =>
        {
            var language = languages.Single(l => l.Id == entry.GetProperty("id").GetString());
            var forms = PluralForms.Parse(entry.GetProperty("poPluralForms").GetString()!);
            Assert.Equal(language.Categories.Length, forms.Count);
            for (long n = 0; n <= LastNumber; n++)
                if (forms.Index(n) != language.CategoryIndex(PluralOperands.From(n)))
                    Assert.Fail($"{language.Id}: {n} has the form {forms.Index(n)} and the category {language.CategoryIndex(PluralOperands.From(n))}");
        });
    }

    [Fact]
    public void Fraction_uses_Other_or_the_last_slot()
    {
        var languages = new FixtureCatalogs(_repository).Languages;
        var fraction = PluralOperands.From(1.5m, 1);

        // Russian counts whole numbers as one, few and many; a fraction is "other", for which it has no text.
        var russian = languages.Single(l => l.Id == "ru");
        Assert.Equal((PluralCategory.Other, 2, PluralCategory.Many), (russian.Plural.Select(fraction), russian.CategoryIndex(fraction), russian.Categories[2]));

        // In Czech a fraction is "many", which no whole number is; the text of "other" serves.
        var czech = languages.Single(l => l.Id == "cs");
        Assert.Equal((PluralCategory.Many, PluralCategory.Other), (czech.Plural.Select(fraction), czech.Categories[czech.CategoryIndex(fraction)]));
    }

    private static PluralOperands Operands(string number) =>
        PluralOperands.From(decimal.Parse(number, CultureInfo.InvariantCulture), number.Contains('.') ? number.Length - number.IndexOf('.') - 1 : 0);

    /// <summary>A sample is a number or a range; every number of a short range is one, and three of a longer one.</summary>
    private static IEnumerable<long> Integers(string low, string high)
    {
        long first = long.Parse(low, CultureInfo.InvariantCulture), last = long.Parse(high, CultureInfo.InvariantCulture);
        return last - first <= WholeRange + 1 ? Enumerable.Range(0, (int)(last - first) + 1).Select(i => first + i) : [first, (first + last) / 2, last];
    }

    /// <param name="kind">"@integer" or "@decimal", which begins the list of samples in a rule.</param>
    private static IEnumerable<(string Category, string Low, string High)> Samples(string locale, string kind)
    {
        using var cldr = JsonDocument.Parse(File.ReadAllText(CldrFile));
        foreach (var rule in cldr.RootElement.GetProperty("supplemental").GetProperty("plurals-type-cardinal").GetProperty(locale).EnumerateObject().ToList())
        {
            string text = rule.Value.GetString()!;
            int start = text.IndexOf(kind, StringComparison.Ordinal);
            if (start < 0) continue;
            string samples = text[(start + kind.Length)..].Split('@')[0];
            foreach (string sample in samples.Split(", ", StringSplitOptions.TrimEntries))
                if (sample != "…" && !sample.Contains('c') && !sample.Contains('e'))
                    yield return (rule.Name["pluralRule-count-".Length..], sample.Split('~')[0], sample.Split('~')[^1]);
        }
    }

    private static Dictionary<string, UiLanguage> ReadLanguages()
    {
        var plurals = CldrPlurals.Read(new Repository(Path.Combine(AppContext.BaseDirectory, "Fixtures", "repository")), new Findings())!;
        byte[] registry = RegistryWriter.Write([.. Locales.Select(locale => new CompiledEntry
        {
            Id = locale,
            State = locale == "en" ? CompiledState.Source : CompiledState.Preview,
            Categories = [.. CldrPlurals.WithIntegers(plurals.Rules(locale)!).Select(r => Enum.Parse<CompiledCategory>(r.Category, ignoreCase: true))],
            Plural = CldrPlurals.Compile(plurals.Rules(locale)!),
        })]);
        return LanguageRegistry.Parse(registry).ToDictionary(l => l.Id);
    }
}
