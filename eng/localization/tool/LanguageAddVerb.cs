using System.Text.Json.Nodes;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary><c>language add</c>: prints a first entry of a new language for <c>lang/languages.json</c> (<c>TRANSLATION_GUIDE.md</c> §10.1).</summary>
internal static class LanguageAddVerb
{
    private const int LongestId = 24;

    public static Verb Verb { get; } = new("language add", "<language tag>", [], [], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain is not [var id]) throw new UsageException("language add needs one language tag");
        if (!LanguageTag.IsWellFormed(id) || id.Length > LongestId) throw new UsageException($"{id} is no language tag");

        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        if (findings.Errors > 0 || set.Languages is not { } languages || set.Plurals is not { } plurals) return ToolMain.Report(findings, output);
        var registered = languages.Find(id);
        if (registered is { Pseudo: null }) throw new UsageException($"{id} is registered already");
        // The pseudo-languages have the spelling of Windows (qps-ploc), so an ID of the list is right as it is.
        if (registered is null && Canonical(id) is var canonical && canonical != id) throw new UsageException($"{id} is written {canonical}");
        string? locale = registered?.PluralRule ?? LocaleOf(plurals, id);
        if (locale is null)
        {
            findings.Error(Repository.PluralRules, "V-02", $"CLDR has no plural rules for {id}; add the entry by hand with the “pluralRule” of a language that counts in the same way");
            return ToolMain.Report(findings, output);
        }

        var rules = plurals.Rules(locale)!;
        var categories = CldrPlurals.WithIntegers(rules);
        string forms = languages.Languages.FirstOrDefault(l => l.Plural.SequenceEqual(categories.Select(c => c.Category)) && PluralForms.Problem(l.PoPluralForms, rules) is null)?.PoPluralForms ?? "";
        output.WriteLine(JsonText.Value(Entry(repository, languages, id, locale, [.. categories.Select(c => c.Category)], forms), level: 0, lead: 0));
        if (registered is null)
        {
            output.WriteLine($"The plural forms of {locale} in CLDR {plurals.Version}, with whole numbers that take them:");
            foreach (var category in categories) output.WriteLine($"  {category.Category}: {category.Integers}");
        }
        if (forms.Length == 0) output.WriteLine("No registered language counts like this one, so “poPluralForms” is empty. Its expression gives the position of a number's form in “plural”, from 0.");
        return ToolMain.Success;
    }

    /// <summary>The entry of English with what is known about the new language. A person changes the rest.</summary>
    private static JsonObject Entry(Repository repository, LanguageList languages, string id, string locale, string[] categories, string forms)
    {
        var list = (JsonArray)JsonNode.Parse(File.ReadAllText(repository.Full(Repository.Languages)))!["languages"]!;
        var entry = (JsonObject)list.First(l => (string?)l!["id"] == languages.Source.Id)!.DeepClone();
        entry["id"] = id;
        entry["plural"] = new JsonArray([.. categories.Select(c => (JsonNode)c)]);
        entry["pluralRule"] = locale;
        entry["poPluralForms"] = forms;
        entry["state"] = "preview";
        entry["match"] = new JsonArray(id);
        entry["enabled"] = false;
        return entry;
    }

    /// <summary>The longest beginning of a tag that CLDR has rules for: <c>pt-BR</c> counts like <c>pt</c>, and <c>pt-PT</c> has rules of its own.</summary>
    private static string? LocaleOf(CldrPlurals plurals, string id)
    {
        for (string tag = id; ; tag = tag[..tag.LastIndexOf('-')])
            if (plurals.Rules(tag) is not null) return tag;
            else if (!tag.Contains('-')) return null;
    }

    /// <summary>The usual letters of a tag: <c>zh-Hans</c>, <c>pt-BR</c>.</summary>
    private static string Canonical(string tag) => string.Join('-', tag.ToLowerInvariant().Split('-').Select((part, i) => i == 0 ? part
        : part.Length == 2 ? part.ToUpperInvariant() : part.Length == 4 && char.IsAsciiLetter(part[0]) ? char.ToUpperInvariant(part[0]) + part[1..] : part));
}
