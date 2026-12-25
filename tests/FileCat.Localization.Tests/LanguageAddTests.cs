extern alias tool;

using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>language add</c>: the first entry of a new language (<c>CATALOG_FORMAT.md</c> §7.1).</summary>
public sealed class LanguageAddTests : IDisposable
{
    private readonly FixtureRepository _files = new();

    public void Dispose() => _files.Dispose();

    private ToolRun Add(params string[] arguments) => FixtureRepository.Run(["language", "add", "--root", _files.Root, .. arguments]);

    /// <summary>The entry that stands before the other lines.</summary>
    private static JsonObject Entry(ToolRun run)
    {
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        return JsonNode.Parse(string.Join('\n', run.Output.TakeWhile(l => l != "}").Append("}")))!.AsObject();
    }

    [Theory]
    [InlineData("it", "it", new[] { "one", "many", "other" }, "one: 1")]
    [InlineData("cy", "cy", new[] { "zero", "one", "two", "few", "many", "other" }, "many: 6")]
    [InlineData("ja", "ja", new[] { "other" }, "other: 0~15, 100, 1000, 10000, 100000, 1000000, …")]
    [InlineData("pt-PT", "pt-PT", new[] { "one", "many", "other" }, "one: 1")] // CLDR has rules for Portugal
    [InlineData("zh-Hant", "zh", new[] { "other" }, "other: 0~15, 100, 1000, 10000, 100000, 1000000, …")]
    public void Prints_the_entry_with_the_CLDR_plural_categories(string id, string locale, string[] categories, string line)
    {
        var run = Add(id);
        var entry = Entry(run);
        Assert.Equal((id, locale, "preview", false), ((string)entry["id"]!, (string)entry["pluralRule"]!, (string)entry["state"]!, (bool)entry["enabled"]!));
        Assert.Equal(categories, entry["plural"]!.AsArray().Select(c => (string)c!));
        Assert.Equal($"""["{id}"]""", entry["match"]!.ToJsonString());
        Assert.Contains("  " + line, run.Output);

        // A person changes the values of English, so each field stands there to be seen.
        var english = JsonNode.Parse(File.ReadAllText(_files.Full(FixtureRepository.Languages)))!["languages"]![0]!.AsObject();
        Assert.Equal(english.Select(m => m.Key), entry.Select(m => m.Key));
        Assert.Equal("English", (string)entry["name"]!);
    }

    [Theory]
    [InlineData("it", "es")]
    [InlineData("ja", "zh-Hans")]
    [InlineData("nb", "en")]
    [InlineData("hr", null)] // the forms of Czech, for other numbers
    [InlineData("cy", null)]
    public void Copies_the_plural_expression_of_a_language_with_the_same_rules_or_leaves_it_empty(string id, string? like)
    {
        var run = Add(id);
        var list = JsonNode.Parse(File.ReadAllText(_files.Full(FixtureRepository.Languages)))!["languages"]!.AsArray();
        Assert.Equal(like is null ? "" : (string)list.First(l => (string)l!["id"]! == like)!["poPluralForms"]!, (string)Entry(run)["poPluralForms"]!);
        Assert.Equal(like is null, run.Output[^1].StartsWith("No registered language counts like this one", StringComparison.Ordinal));
    }

    [Fact]
    public void Printed_entry_is_valid_once_its_values_are_the_languages_own()
    {
        var entry = Entry(Add("it"));
        entry["name"] = "Italian";
        entry["endonym"] = "Italiano";
        entry["windows"] = "it-IT";
        entry["posix"] = new JsonArray("it");
        entry["apple"] = "it";
        entry.Remove("inno");
        var file = JsonNode.Parse(File.ReadAllText(_files.Full(FixtureRepository.Languages)))!.AsObject();
        file["languages"]!.AsArray().Add(entry.DeepClone());
        _files.Write(FixtureRepository.Languages, file.ToJsonString());
        Assert.Empty(_files.Validate().Findings);
    }

    [Theory]
    [InlineData("i", "i is no language tag")]
    [InlineData("it_IT", "it_IT is no language tag")]
    [InlineData("abcdefgh-abcdefgh-abcdefgh", "abcdefgh-abcdefgh-abcdefgh is no language tag")]
    [InlineData("IT", "IT is written it")]
    [InlineData("zh-hant-tw", "zh-hant-tw is written zh-Hant-TW")]
    [InlineData("de", "de is registered already")]
    public void Refuses_a_malformed_tag(string id, string problem)
    {
        var run = Add(id);
        Assert.Equal((2, 0), (run.ExitCode, run.Output.Count));
        Assert.Contains(problem, run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Language_without_rules_of_CLDR_is_a_finding_and_a_pseudo_language_has_those_of_its_entry()
    {
        var unknown = Add("tlh");
        Assert.Equal(1, unknown.ExitCode);
        Assert.StartsWith("CLDR has no plural rules for tlh", Assert.Single(unknown.Findings).Message, StringComparison.Ordinal);

        foreach (var (id, rule, plural) in new[] { ("qps-ploc", "en", """["one","other"]"""), ("qps-ploca", "zh", """["other"]""") })
        {
            var pseudo = Add(id);
            Assert.Equal((rule, plural), ((string)Entry(pseudo)["pluralRule"]!, Entry(pseudo)["plural"]!.ToJsonString()));
            Assert.Equal("}", pseudo.Output[^1]);
        }
    }
}
