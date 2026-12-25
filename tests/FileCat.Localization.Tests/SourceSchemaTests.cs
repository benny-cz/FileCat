extern alias tool;

using System.Text.Json;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Core.Localization;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

public sealed class SourceSchemaTests : IDisposable
{
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    private SourceCatalog ReadEvery()
    {
        var findings = new Findings();
        var repository = new Repository(_repository.Root);
        var source = SourceText.Read(repository, FixtureRepository.Every, findings)!;
        var catalog = SourceCatalogReader.Read(source, new CatalogFile(FixtureRepository.Every, "FileCat.Core", "Every"), ComponentKind.Managed, findings)!;
        Assert.Empty(findings.All);
        return catalog;
    }

    [Fact]
    public void Reads_every_field()
    {
        var catalog = ReadEvery();
        Assert.Equal(("FileCat.Core", "Core", "Every"), (catalog.Component, catalog.ShortName, catalog.Area));
        Assert.Equal(["AskReplace", "ReplacingMoves", "StayOrGoBack", "ComparedSources", "EveryValue", "Finished"], catalog.Messages.Select(m => m.Name));

        var button = catalog.Messages[0];
        Assert.Equal(("Core.Every.AskReplace", "button", "The button that replaces the existing file."), (button.Id, button.Role, button.Note));
        Assert.Equal(["dialog.ConflictDialog", "dialog.ReviewDialog"], button.Mnemonics);
        Assert.Equal("Replace…", button.Shown(Assert.Single(button.Variants).Text.Raw));
        Assert.False(button.Safety || button.Deferred || button.English || button.Sides);

        var question = catalog.Messages[1];
        Assert.Equal(("count", "bin"), (question.Plural!.Name, question.Select!.Name));
        Assert.Equal("FileCat.Core.Jobs.BinKind", question.Select.EnumType);
        Assert.Equal(["recycleBin", "trash"], question.Select.Members);
        Assert.Equal(["[recycleBin]#one", "[recycleBin]#other", "[trash]#one", "[trash]#other"], question.Variants.Select(v => v.Key));
        Assert.Equal((200, "CAB-RO-01", true, true), (question.Max, question.Reference, question.Safety, question.Deferred));
        Assert.Equal(["Core.Every.AskReplace"], question.Quotes.Select(q => q.Text));

        var row = catalog.Messages[2];
        Assert.Equal((2, 59), (row.Steps, row.Cells));
        Assert.Equal(["@1", "@2"], row.Variants.Select(v => v.Key));
        Assert.Equal(["enter", "clear", "esc"], row.Variants[1].Text.Placeholders);
        Assert.Equal([["Enter"], ["Ctrl+U"], ["Escape", "F10"]], row.Args.Select(a => a.Chords));

        var pair = catalog.Messages[3];
        Assert.True(pair.Sides && pair.English);
        Assert.Equal((PlaceholderKind.Path, "quoted", 60, @"C:\Work"), (pair.Args[0].Kind, pair.Args[0].Style, pair.Args[0].Max, pair.Args[0].Example));
        Assert.Equal((PlaceholderKind.Path, null, null), (pair.Args[1].Kind, pair.Args[1].Style, pair.Args[1].Max));

        var values = catalog.Messages[4];
        Assert.Equal("file.copy", values.Arg("command")!.CommandId);
        Assert.Empty(values.Arg("phrase")!.Chords);
        Assert.True(catalog.Messages[5].Args[0].IsPhrase);
        Assert.False(values.Arg("msg")!.IsPhrase);
        var used = catalog.Messages.SelectMany(m => m.Args).Select(a => a.Kind).ToHashSet();
        Assert.Equal(Enum.GetValues<PlaceholderKind>().Order(), used.Order());
    }

    [Theory]
    [InlineData("\"Case\": { \"text\": \"The folder is gone now.\", \"role\": \"status\", \"color\": \"red\" }", 5, "unknown member “color”")]
    [InlineData("\"Case\": { \"text\": \"Deleted the whole item “{name}”.\", \"role\": \"status\", \"args\": { \"name\": { \"type\": \"name\", \"style\": \"exact\" } } }", 5, "unknown member “style”")]
    public void Rejects_unknown_field(string messages, int line, string words)
    {
        _repository.WriteMessages(messages);
        var finding = Assert.Single(_repository.Validate().Findings);

        Assert.Equal((FixtureRepository.Sample, line, "error", "V-02"), (finding.File, finding.Line, finding.Level, finding.Rule));
        Assert.Contains(words, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_unknown_field_of_the_catalog_itself()
    {
        int line = _repository.Change(FixtureRepository.Every, "\"area\": \"Every\",", "\"area\": \"Every\", \"author\": \"someone\",");
        var finding = Assert.Single(_repository.Validate().Findings);

        Assert.Equal((line, "V-02"), (finding.Line, finding.Rule));
        Assert.Contains("“author”", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"Case\": { \"text\": \"The folder is gone now.\", \"role\": \"status\" } // gone", 5)]
    [InlineData("\"Case\": { \"text\": \"The folder is gone now.\", \"role\": \"status\" },", 6)]
    [InlineData("/* gone */", 5)]
    public void Rejects_comments_and_trailing_commas(string messages, int line)
    {
        _repository.WriteMessages(messages);
        var run = _repository.Validate();
        var finding = Assert.Single(run.Findings);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal((FixtureRepository.Sample, line, "V-01"), (finding.File, finding.Line, finding.Rule));
        Assert.StartsWith("not valid JSON: ", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Area_and_name_patterns()
    {
        const string text = "{ \"text\": \"The folder is gone now.\", \"role\": \"status\" }";
        foreach (string name in new[] { "A", "Case2", "ABC", new string('N', 48) })
        {
            _repository.WriteMessages($"\"{name}\": {text}");
            Assert.Empty(_repository.Validate().Findings);
        }
        foreach (string name in new[] { "", "lowerCase", "With_underscore", "With.Dot", "2Case", "Über", new string('N', 49) })
        {
            _repository.WriteMessages($"\"{name}\": {text}");
            Assert.Contains("the message name", Assert.Single(_repository.Validate().Findings).Message, StringComparison.Ordinal);
        }

        _repository.WriteMessages("");
        foreach (string area in new[] { "A", new string('N', 40) }) _repository.WriteMessages("", area: area);
        Assert.Empty(_repository.Validate().Findings);
        string[] wrong = ["lower", "With-Hyphen", new string('N', 41)];
        foreach (string area in wrong) _repository.WriteMessages("", area: area);
        var findings = _repository.Validate().Findings;
        Assert.Equal(wrong.Order(StringComparer.Ordinal), findings.Select(f => Path.GetFileName(f.File)[..^Repository.CatalogEnding.Length]));
        Assert.All(findings, f => Assert.Equal((3, "V-02"), (f.Line, f.Rule)));
    }

    [Fact]
    public void Area_larger_than_1500_messages_is_reported()
    {
        static string Messages(int count) => string.Join(",\n", Enumerable.Range(1, count)
            .Select(n => $"\"Case{n}\": {{ \"text\": \"The folder is gone now.\", \"role\": \"status\" }}"));

        _repository.WriteMessages(Messages(1500));
        Assert.Empty(_repository.Validate().Findings);
        _repository.WriteMessages(Messages(1501));
        var finding = Assert.Single(_repository.Validate().Findings);
        Assert.Equal(("V-02", 4), (finding.Rule, finding.Line));
        Assert.Contains("1501 messages; the most is 1500", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_messages_object_is_valid()
    {
        _repository.WriteMessages("");

        Assert.Empty(_repository.Validate().Findings);
    }

    [Fact]
    public void Schema_file_lists_every_field_role_and_type()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory)!;
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "eng/localization/messages.schema.json")));
        var definitions = schema.RootElement.GetProperty("$defs");
        static IEnumerable<string> Names(JsonElement of) => of.GetProperty("properties").EnumerateObject().Select(p => p.Name);
        static IEnumerable<string?> Values(JsonElement of) => of.GetProperty("enum").EnumerateArray().Select(v => v.GetString());

        Assert.Equal(CatalogSchema.CatalogFields, Names(schema.RootElement));
        Assert.Equal(CatalogSchema.MessageFields, Names(definitions.GetProperty("message")));
        Assert.Equal(CatalogSchema.Roles, Values(definitions.GetProperty("role")));
        Assert.Equal(PlaceholderType.All.Select(t => t.Name), Values(definitions.GetProperty("type")));
        var placeholder = definitions.GetProperty("placeholder").GetProperty("oneOf")[1];
        Assert.Equal(PlaceholderType.All.SelectMany(CatalogSchema.OptionsOf).Concat(["type", "example"]).ToHashSet().Order(), Names(placeholder).Order());
        Assert.Equal(PlaceholderType.All.SelectMany(t => t.Styles).ToHashSet().Order(), Values(placeholder.GetProperty("properties").GetProperty("style")).Order());
        Assert.False(schema.RootElement.GetProperty("additionalProperties").GetBoolean());
        Assert.False(definitions.GetProperty("message").GetProperty("additionalProperties").GetBoolean());
        Assert.False(placeholder.GetProperty("additionalProperties").GetBoolean());
    }
}
