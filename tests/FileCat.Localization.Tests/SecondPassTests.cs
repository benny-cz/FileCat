extern alias tool;

using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>secondpass export</c> and <c>secondpass record</c> (<c>TRANSLATION_GUIDE.md</c> §7.5).</summary>
public sealed class SecondPassTests : IDisposable
{
    private const string Folder = "work/second", Files =
        """    "Files": { "text": { "one": "Delete {count} file now and for ever?", "other": "Delete {count} files now and for ever?" }, "args": { "count": "count" }, "plural": "count", "role": "question", "safety": true }""";

    private readonly FixtureRepository _files = new();
    private readonly TranslationFixture _texts;

    public SecondPassTests()
    {
        _files.RemoveCatalogs();
        _texts = new TranslationFixture(files: _files);
    }

    public void Dispose() => _files.Dispose();

    private static string Ask(string name, string text = "Delete “{name}” now and for ever?", bool safety = true) =>
        $$"""    "{{name}}": { "text": {{JsonSerializer.Serialize(text)}}, "args": { "name": { "type": "name", "example": "Photos" } }, "role": "question"{{(safety ? ", \"safety\": true" : "")}} }""";

    private void Write(params string[] messages)
    {
        _texts.SetMessages(string.Join(",\n", messages));
        _texts.Sync();
    }

    private ToolRun Export(string folder = Folder) => _texts.Run("secondpass export", "--language", "de", "--out", _files.Full(folder));

    private JsonNode Json(string path) => JsonNode.Parse(_texts.Text(path))!;

    private ToolRun Record(string folder = Folder, params string[] verdicts) =>
        _texts.Run("secondpass record", ["--language", "de", "--key", _files.Full($"{folder}/key.json"), "--model-back", "reader-1", "--model-compare", "comparer-1", .. verdicts.DefaultIfEmpty($"{folder}/verdicts.json").Select(_files.Full)]);

    private static JsonObject Pass(int number, string? remark = null) => remark is null ? new() { ["n"] = number, ["verdict"] = "pass", ["points"] = new JsonArray() }
        : new() { ["n"] = number, ["verdict"] = "pass", ["points"] = new JsonArray(), ["remark"] = remark };

    private static JsonObject Fail(int number, params string[] points) => new() { ["n"] = number, ["verdict"] = "fail", ["points"] = new JsonArray([.. points.Select(p => (JsonNode)p)]) };

    private void Judge(string folder, params JsonObject[] items) =>
        _files.Write($"{folder}/verdicts.json", new JsonObject { ["version"] = 1, ["exportId"] = (string)Json($"{folder}/key.json")["exportId"]!, ["items"] = new JsonArray([.. items]) }.ToJsonString());

    private string[] Ledger() => File.Exists(_files.Full(SecondPassLedger.PathOf("de"))) ? _texts.Text(SecondPassLedger.PathOf("de")).Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];

    [Fact]
    public void Export_numbers_the_items_and_keeps_IDs_and_English_in_the_key_file_only()
    {
        Write(Ask("Ask"), Files);
        _texts.Draft("de", "Ask", "„{name}“ für immer löschen?");
        _texts.Draft("de", "Files", "{count} Datei für immer löschen?", "{count} Dateien für immer löschen?");
        var run = Export();
        Assert.Equal(["written: work/second/items-0001.json", "written: work/second/key.json", "2 entries need a second pass"], run.Output);
        Assert.Equal(0, run.ExitCode);

        var key = Json(Folder + "/key.json");
        Assert.Equal(["version", "language", "exportId", "entries"], key.AsObject().Select(m => m.Key));
        Assert.Equal(["n", "msgctxt", "english", "sourceFingerprint", "translationFingerprint"], key["entries"]![0]!.AsObject().Select(m => m.Key));
        Assert.Equal((1, "Core.Sample.Ask", "Delete “{name}” now and for ever?"), ((int)key["entries"]![0]!["n"]!, (string)key["entries"]![0]!["msgctxt"]!, (string)key["entries"]![0]!["english"]!));
        Assert.Equal(EntryNotes.ContractOf(_texts.Entry("de", "Files")), (string)key["entries"]![1]!["sourceFingerprint"]!);
        Assert.Equal(Fingerprint.Of(_texts.Entry("de", "Files").Texts), (string)key["entries"]![1]!["translationFingerprint"]!);

        var items = Json(Folder + "/items-0001.json");
        Assert.Equal(["version", "exportId", "language", "items"], items.AsObject().Select(m => m.Key));
        Assert.Equal((string)key["exportId"]!, (string)items["exportId"]!);
        Assert.Equal("""{"n":1,"role":"question","placeholders":{"name":{"type":"name","example":"Photos"}},"translation":"„{name}“ für immer löschen?"}""", Plain(items["items"]![0]!));
        Assert.Equal("""{"n":2,"role":"question","placeholders":{"count":{"type":"count","example":"3"}},"translation":{"one":"{count} Datei für immer löschen?","other":"{count} Dateien für immer löschen?"}}""", Plain(items["items"]![1]!));
        foreach (string hidden in new[] { "Sample", "Ask", "Delete", "msgctxt", "Fingerprint" }) Assert.DoesNotContain(hidden, _texts.Text(Folder + "/items-0001.json"), StringComparison.Ordinal);

        // Another export does not change what a reader has.
        Assert.Equal(2, Export().ExitCode);

        static string Plain(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    [Fact]
    public void Export_takes_safety_entries_without_a_valid_line()
    {
        Write(Ask("Draft"), Ask("Empty"), Ask("Harmless", safety: false), Ask("Passed"), Ask("Approved"));
        foreach (string name in new[] { "Harmless", "Draft", "Passed" }) _texts.Draft("de", name, "„{name}“ für immer löschen?");
        _texts.Review("de", "Approved", "„{name}“ für immer löschen?");
        var passed = _texts.Entry("de", "Passed");
        _files.Write(SecondPassLedger.PathOf("de"), $"Core.Sample.Passed\t{EntryNotes.ContractOf(passed)}\t{Fingerprint.Of(passed.Texts)}\tpass\t2027-02-03\ta\tb\n");

        Export();
        Assert.Equal(["Core.Sample.Approved", "Core.Sample.Draft"], Json(Folder + "/key.json")["entries"]!.AsArray().Select(e => (string)e!["msgctxt"]!));

        Judge(Folder, Pass(1), Pass(2));
        Assert.Equal(0, Record().ExitCode);
        var rest = Export("nothing");
        Assert.Equal((0, "0 entries need a second pass"), (rest.ExitCode, Assert.Single(rest.Output)));
        Assert.False(Directory.Exists(_files.Full("nothing")));

        // The texts have to be those of the present English.
        _texts.SetMessages(Ask("Draft", "Delete the folder “{name}”?"));
        Assert.Equal("the file is not in step with the English texts; run filecat-l10n sync", Assert.Single(Export("later").Findings, f => f.Rule == "L10N-SECONDPASS").Message);
    }

    [Fact]
    public void Record_writes_a_line_per_passed_item_in_the_seven_columns()
    {
        Write(Ask("Second"), Ask("First"), Ask("Third"), Ask("Unread"));
        foreach (string name in new[] { "First", "Second", "Third", "Unread" }) _texts.Draft("de", name, "„{name}“ für immer löschen?");
        Export();
        Judge(Folder, Pass(2, "“für immer” could also\n be read as “always”"), Pass(1));
        _files.Write(Folder + "/more.json", new JsonObject { ["version"] = 1, ["exportId"] = (string)Json(Folder + "/key.json")["exportId"]!, ["items"] = new JsonArray(Fail(3, "action", "reversibility")) }.ToJsonString());
        var run = Record(Folder, Folder + "/verdicts.json", Folder + "/more.json");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Core.Sample.Third failed: action, reversibility", run.Output);
        Assert.Equal("2 passed, 0 had passed before, 1 failed, 0 changed since the export, 1 without a verdict", run.Output[^1]);
        var first = _texts.Entry("de", "First");
        Assert.Equal(["Core.Sample.First", "Core.Sample.Second"], Ledger().Select(l => l.Split('\t')[0])); // sorted
        Assert.Equal($"Core.Sample.First\t{EntryNotes.ContractOf(first)}\t{Fingerprint.Of(first.Texts)}\tpass\t{ReviewLedger.Today}\treader-1\tcomparer-1", Ledger()[0]);
        Assert.Contains("Draft note: “für immer” could also be read as “always”", _texts.Entry("de", "Second").Comments);
        Assert.DoesNotContain(first.Comments, c => c.StartsWith("Draft note", StringComparison.Ordinal));
        Assert.Empty(_files.Validate().Findings);
        Assert.Equal(0, _texts.Run("sync", "--check").ExitCode);
    }

    [Fact]
    public void Changed_source_contract_or_translation_makes_the_line_stale()
    {
        Write(Ask("Words"), Ask("Contract"), Ask("Translation"), Ask("Same"));
        foreach (string name in new[] { "Words", "Contract", "Translation", "Same" }) _texts.Draft("de", name, "„{name}“ für immer löschen?");
        Export();
        Judge(Folder, [.. Enumerable.Range(1, 4).Select(n => Pass(n))]);
        Assert.Equal(0, Record().ExitCode);
        Assert.Equal(4, Ledger().Length);

        Write(Ask("Words", "Delete the folder “{name}” for ever?"), Ask("Contract").Replace("\"role\"", "\"note\": \"Asked before a wipe.\", \"role\"", StringComparison.Ordinal), Ask("Translation"), Ask("Same"));
        _texts.Draft("de", "Translation", "„{name}“ endgültig löschen?");
        Export("again");
        Assert.Equal(["Core.Sample.Contract", "Core.Sample.Translation", "Core.Sample.Words"], Json("again/key.json")["entries"]!.AsArray().Select(e => (string)e!["msgctxt"]!));

        // The verdicts of the first export are about texts that are gone.
        var run = Record();
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(["Contract", "Translation", "Words"], run.Findings.Select(f => f.Message.Split(':')[0].Replace("Core.Sample.", "", StringComparison.Ordinal)));
        Assert.Equal("0 passed, 1 had passed before, 0 failed, 3 changed since the export, 0 without a verdict", run.Output[^1]);
        Assert.Equal(4, Ledger().Length); // the old lines stay and count for nothing
    }

    [Fact]
    public void Rejects_a_wrong_export_unknown_or_duplicate_number()
    {
        Write(Ask("One"), Ask("Two"));
        foreach (string name in new[] { "One", "Two" }) _texts.Draft("de", name, "„{name}“ für immer löschen?");
        Export();
        string key = _texts.Text(Folder + "/key.json");

        Rejects("the export has no number 3", () => Judge(Folder, Pass(1), Pass(3)));
        Rejects("the number 1 has two verdicts", () => Judge(Folder, Pass(1), Pass(1)));
        Rejects("the number 1 fails and names no point", () => Judge(Folder, Fail(1)));
        Rejects("the number 1 passes and names a point on which it fails", () => Judge(Folder, new JsonObject { ["n"] = 1, ["verdict"] = "pass", ["points"] = new JsonArray("action") }));
        Rejects("“maybe” is no value of “verdict”: pass, fail", () => Judge(Folder, new JsonObject { ["n"] = 1, ["verdict"] = "maybe", ["points"] = new JsonArray("action") }));
        Rejects("a verdict has no “points”", () => Judge(Folder, new JsonObject { ["n"] = 1, ["verdict"] = "pass" }));
        Rejects("the verdicts are for another export", () => _files.Write(Folder + "/verdicts.json", $$"""{ "version": 1, "exportId": "{{new string('0', 64)}}", "items": [] }"""));
        Rejects("the file is missing", () => File.Delete(_files.Full(Folder + "/verdicts.json")));
        Rejects("the file is not the key that “secondpass export” wrote for the language de", () =>
        {
            Judge(Folder, Pass(1));
            _files.Write(Folder + "/key.json", key.Replace("for ever", "for now", StringComparison.Ordinal));
        });
        _files.Write(Folder + "/key.json", key);
        Assert.Equal(1, _texts.Run("secondpass record", "--language", "cs", "--key", _files.Full(Folder + "/key.json"), "--model-back", "a", "--model-compare", "b", _files.Full(Folder + "/verdicts.json")).ExitCode);
        Assert.Equal(2, _texts.Run("secondpass record", "--language", "de", "--key", _files.Full(Folder + "/key.json"), "--model-back", "a", _files.Full(Folder + "/verdicts.json")).ExitCode);
        Assert.Empty(Ledger());

        void Rejects(string problem, Action write)
        {
            write();
            var run = Record();
            Assert.Equal(1, run.ExitCode);
            Assert.Equal(problem, Assert.Single(run.Findings).Message);
            Assert.Empty(Ledger());
        }
    }

    [Fact]
    public void Human_safety_edit_requires_a_new_pass()
    {
        Write(Ask("Ask"));
        _texts.Draft("de", "Ask", "„{name}“ für immer löschen?");
        Export();
        Judge(Folder, Pass(1));
        Record();
        _texts.Review("de", ["Ask"]); // a reviewer approves the text that has passed
        Assert.Equal("0 entries need a second pass", Assert.Single(Export("approved").Output));
        _texts.Review("de", "Ask", "„{name}“ endgültig löschen?"); // and then writes a better one
        Assert.Equal("1 entries need a second pass", Export("edited").Output[^1]);
    }

    [Fact]
    public void Repeated_record_is_a_no_op()
    {
        Write(Ask("Ask"));
        _texts.Draft("de", "Ask", "„{name}“ für immer löschen?");
        Export();
        Judge(Folder, Pass(1, "a second reading"));
        Assert.Equal(2, Record().Output.Count(l => l.StartsWith("written", StringComparison.Ordinal)));
        string ledger = _texts.Text(SecondPassLedger.PathOf("de")), texts = _texts.Text(TranslationFixture.PathOf("de"));
        var run = Record();
        Assert.Equal((0, "0 passed, 1 had passed before, 0 failed, 0 changed since the export, 0 without a verdict"), (run.ExitCode, Assert.Single(run.Output)));
        Assert.Equal((ledger, texts), (_texts.Text(SecondPassLedger.PathOf("de")), _texts.Text(TranslationFixture.PathOf("de"))));
    }

    [Fact]
    public void Damaged_line_of_the_ledger_is_a_finding()
    {
        Write(Ask("Ask"));
        string print = new('a', 64);
        foreach (var (line, problem) in new[]
                 {
                     ($"X\t{print}\t{print[1..]}\tpass\t2027-02-03\ta\tb", "the line of X has no two fingerprints"),
                     ($"X\t{print}\t{print}\tfail\t2027-02-03\ta\tb", "the line of X does not say “pass”"),
                     ($"X\t{print}\t{print}\tpass\t2027-02-30\ta\tb", "the line of X has no date: “2027-02-30”"),
                     ($"X\t{print}\t{print}\tpass\t2027-02-03\t\tb", "the line of X does not name the two models"),
                 })
        {
            _files.Write(SecondPassLedger.PathOf("de"), line + "\n");
            var finding = Assert.Single(_files.Validate().Findings);
            Assert.Equal(("lang/de/SECOND_PASS.tsv", "V-02", "error", problem), (finding.File, finding.Rule, finding.Level, finding.Message));
        }
    }
}
