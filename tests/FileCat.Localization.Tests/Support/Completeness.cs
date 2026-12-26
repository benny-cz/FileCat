extern alias tool;

using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Tests;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>What a release asks of a language's texts. Each check gives a line for every text that is not as it has to be.</summary>
internal sealed class Completeness
{
    // One number at least for each plural category that whole numbers reach in any language of the list.
    private static readonly long[] Counts = [0, 1, 2, 3, 5, 11, 21, 100, 1_000_000];

    private readonly string _root;
    private readonly SourceSet _set;
    private readonly LanguageTexts _texts;
    private readonly Language _language;

    public Completeness(string root, string language)
    {
        _root = root;
        var findings = new Findings();
        _set = SourceSet.Read(new Repository(root), _ => true, findings);
        _language = TranslationSet.Named(_set.Languages, language);
        _texts = LanguageTexts.Read(new Repository(root), _set, [_language], _ => true, findings);
        Assert.DoesNotContain(findings.All, f => f.Level == FindingLevel.Error);
    }

    private TranslationSet Translations => _texts.Files[0];

    /// <summary>The languages that people can choose, or every one that has translation files.</summary>
    public static IReadOnlyList<string> Languages(string root, bool all)
    {
        var list = SourceSet.Read(new Repository(root), _ => false, new Findings()).Languages;
        return [.. TranslationSet.Translated(list).Where(l => (all || l.Enabled) && l.State != tool::FileCat.Core.Localization.LanguageState.Test).Select(l => l.Id)];
    }

    public IEnumerable<string> MissingEntries() => Tiers.Translated(_set).Where(m => Translations.StateOf(_set, m) == EntryState.Missing).Select(m => m.Id);

    public IEnumerable<string> SafetyEntriesWithoutSecondPass()
    {
        var ledger = SecondPassLedger.Read(new Repository(_root), _language.Id, new Findings());
        return SecondPassLedger.EntriesOf(Translations).Where(e => !ledger.Has(e)).Select(e => e.Id);
    }

    /// <summary>What <c>validate --release</c> reports by a rule.</summary>
    public IEnumerable<string> ErrorsOf(string rule) => FixtureRepository.Run("validate", "--root", _root, "--language", _language.Id, "--release")
        .Findings.Where(f => f.Rule == rule && f.Level == "error").Select(f => $"{f.File}({f.Line}): {f.Message}");

    /// <summary>Renders every text of the components that .NET code shows, in the language, for each plural category.</summary>
    public IEnumerable<string> TextsThatDoNotRender()
    {
        var registry = RegistryWriter.Write([.. _set.Languages!.Languages.Select(l => RegistryWriter.Entry(l with { Enabled = true }, _set.Plurals!, _set.KeyNames!))]);
        var language = LanguageRegistry.Parse(registry).Single(l => l.Id == _language.Id);
        var messages = CatalogForTests.Read(_root).ToLookup(m => m.Component);
        foreach (string component in _set.Translated.Select(c => c.Component).Distinct().Where(_set.ComponentsWithCode.Contains))
        {
            var index = new ComponentIndex(component, [.. _set.CatalogsOf(component)]);
            var catalogs = new[] { _language, _set.English }.ToDictionary(l => l.Id, l => CatalogWriter.Write(index, l, l == _language ? _texts.Of(l) : (_, _, _, _) => null));
            var table = MessageTable.ForTest(component, catalogs, index.ShapeHash, index.Layouts, index.Descriptors);
            var positions = index.Messages.Index().ToDictionary(m => m.Item.Id, m => m.Index);
            foreach (var message in messages[component])
                foreach (string variant in message.VariantKeys)
                    for (int step = 1; step <= message.Steps; step++)
                        foreach (long? count in message.Plural is null ? [null] : Counts.Select(c => (long?)c))
                            if (ProblemOf(table, positions[message.Id], message, variant, step, count, language) is { } problem)
                                yield return $"{message.Id}{variant}{(message.Steps > 1 ? $"@{step}" : "")}{(count is null ? "" : $" for {count.Value.ToString(CultureInfo.InvariantCulture)}")}: {problem}";
        }
    }

    private static string? ProblemOf(MessageTable table, int position, MessageInfo message, string variant, int step, long? count, UiLanguage language)
    {
        using var scope = Loc.UseForTest(language);
        string text;
        try
        {
            text = CatalogForTests.Sample(table, position, message, variant, step, count).ToString()!;
        }
        catch (Exception problem)
        {
            return problem.GetType().Name;
        }
        return Loc.PendingDiagnostics.Count > 0 ? Loc.PendingDiagnostics[0] : string.IsNullOrWhiteSpace(text) ? "it is empty"
            : message.Placeholders.FirstOrDefault(p => text.Contains($"{{{p.Name}}}", StringComparison.Ordinal)) is { } unfilled ? $"{{{unfilled.Name}}} has no value" : null;
    }
}
