extern alias tool;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>draft export</c> and <c>draft import</c> (<c>CONVERSION_RULES.md</c> §8.6).</summary>
public sealed partial class DraftTests : IDisposable
{
    private const string Folder = "work/de/1";
    private readonly FixtureRepository _files = new();
    private readonly TranslationFixture _texts;

    public DraftTests()
    {
        _files.RemoveCatalogs();
        _texts = new TranslationFixture(files: _files);
    }

    public void Dispose() => _files.Dispose();

    private static string Status(string name, string text = "The folder is gone now.") => $$"""    "{{name}}": { "text": {{JsonSerializer.Serialize(text)}}, "role": "status" }""";

    private void Write(params string[] messages)
    {
        _texts.SetMessages(string.Join(",\n", messages));
        _texts.Sync();
    }

    private ToolRun Export(string folder, params string[] options) => _texts.Run("draft export", ["--language", "de", "--out", _files.Full(folder), .. options]);

    /// <summary>Exports into a folder and gives the batches, which have to be there.</summary>
    private IReadOnlyList<JsonObject> Batches(string folder, params string[] options)
    {
        var run = Export(folder, options);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        return Directory.Exists(_files.Full(folder)) ? [.. Directory.EnumerateFiles(_files.Full(folder), "batch-*.json").Order(StringComparer.Ordinal).Select(f => JsonNode.Parse(File.ReadAllText(f))!.AsObject())] : [];
    }

    private static string[] Ids(JsonObject batch) => [.. batch["entries"]!.AsArray().Select(e => ((string)e!["id"]!).Replace("Core.Sample.", "", StringComparison.Ordinal))];

    private static JsonObject Entry(JsonObject batch, string name) => Assert.Single(batch["entries"]!.AsArray(), e => (string)e!["id"]! == $"Core.Sample.{name}")!.AsObject();

    private string ResultPath(string folder = Folder, int batch = 1) => _files.Full($"{folder}/batch-{batch:0000}.result.json");

    /// <summary>Writes the result beside a batch.</summary>
    /// <param name="change">Changes what a drafter would have written.</param>
    private void Answer(string folder, IEnumerable<JsonObject> entries, Action<JsonObject>? change = null, int batch = 1)
    {
        var original = JsonNode.Parse(File.ReadAllText(_files.Full($"{folder}/batch-{batch:0000}.json")))!;
        var result = new JsonObject { ["version"] = 1, ["batchId"] = (string)original["batchId"]!, ["language"] = (string)original["language"]!, ["entries"] = new JsonArray([.. entries]) };
        change?.Invoke(result);
        File.WriteAllText(ResultPath(folder, batch), result.ToJsonString());
    }

    private static JsonObject Text(string name, JsonNode? translation) => new() { ["id"] = $"Core.Sample.{name}", ["translation"] = translation };

    private ToolRun Import(string folder = Folder, string model = "model-1") => _texts.Run("draft import", ["--language", "de", "--model", model, "--date", "2027-02-03", ResultPath(folder)]);

    private void Imports(string folder, params JsonObject[] entries)
    {
        Answer(folder, entries);
        var run = Import(folder);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
    }

    [Fact]
    public void Export_writes_batches_in_catalog_order_with_the_terms_that_occur()
    {
        _files.WriteGlossary(["NTFS", "ReFS"],
            FixtureRepository.Term("folder", "folder", "\"de\": [{ \"text\": \"Ordner\", \"vendor\": true }, { \"text\": \"Verzeichnis\" }, { \"text\": \"Ord.\", \"short\": true }]"),
            FixtureRepository.Term("archive", "archive", "\"de\": [{ \"text\": \"Archiv\" }]"),
            FixtureRepository.Term("recycle-bin", "Recycle Bin", "\"cs\": [{ \"text\": \"Koš\" }]", "\"platform\": \"windows\","));
        _files.WriteMessages("""
            "Zip": { "text": "The folder “{name}” is on an NTFS volume.", "args": { "name": { "type": "name", "example": "Photos" } }, "role": "status", "max": 200, "safety": true },
            "Ask": { "text": "_Open", "role": "button", "note": "A button.", "mnemonics": ["ask"] },
            "Close": { "text": "_Close", "role": "button", "note": "A button.", "mnemonics": ["ask"] }
            """);
        _files.WriteMessages("""
            "Bin": { "text": "It is in the Recycle Bin.", "role": "status" },
            "Keys": { "fit": ["{enter} Open the folder   {esc} Back to the list", "{enter} Open  {esc} Back"], "args": { "enter": { "type": "key", "chord": "Enter" }, "esc": { "type": "key", "chord": "Delete" } }, "role": "hint", "note": "Keys of the page." }
            """, "FileCat.Terminal", "src/FileCat.Terminal/Messages");
        _files.Change("eng/localization/parts.json", "\"areas\": []", "\"areas\": [{ \"files\": [\"src/**\"], \"component\": \"FileCat.Core\", \"area\": \"Sample\", \"context\": \"none\", \"where\": \"messages of folders\" }]");
        _texts.Sync();
        _texts.Draft("de", "Close", "_Schließen");

        var batch = Assert.Single(Batches(Folder));
        Assert.Equal(["version", "batchId", "language", "glossary", "guide", "plural", "roles", "placeholderTypes", "areas", "terms", "doNotTranslate", "entries"], batch.Select(m => m.Key));
        Assert.Equal((1, "de"), ((int)batch["version"]!, (string)batch["language"]!));
        Assert.Equal(["Zip", "Ask", "Terminal.Sample.Bin", "Terminal.Sample.Keys@1", "Terminal.Sample.Keys@2"], Ids(batch));
        Assert.Equal(Fingerprint.Of(File.ReadAllBytes(_files.Full("lang/glossary.json")))[..12], (string)batch["glossary"]!);

        var folder = Assert.Single(batch["terms"]!.AsArray(), t => (string)t!["id"]! == "folder")!;
        Assert.Equal(["folder", "recycle-bin"], batch["terms"]!.AsArray().Select(t => (string)t!["id"]!)); // no text has an archive
        Assert.Equal("""{"id":"folder","en":"folder","pos":"noun","forms":["Ordner","Verzeichnis"],"vendorForms":["Ordner"],"shortForms":["Ord."],"platform":null,"note":"A term of a test."}""", folder.ToJsonString());
        Assert.Equal("[]", batch["terms"]![1]!["forms"]!.ToJsonString()); // the drafter has to choose a word and say so
        Assert.Equal("""["NTFS"]""", batch["doNotTranslate"]!.ToJsonString());
        Assert.Equal(["button", "status", "hint"], batch["roles"]!.AsObject().Select(r => r.Key));
        Assert.Equal(["name", "key"], batch["placeholderTypes"]!.AsObject().Select(r => r.Key));
        Assert.Equal("""{"Core.Sample":"messages of folders","Terminal.Sample":"texts of FileCat.Terminal"}""", batch["areas"]!.ToJsonString());

        var zip = Entry(batch, "Zip");
        Assert.Equal(
            ["id", "role", "note", "placeholders", "pluralBy", "max", "cells", "safety", "mnemonics", "usedAccessKeys", "english", "forms", "translation", "sourceFingerprint", "priorFingerprint"],
            zip.Select(m => m.Key));
        Assert.Equal(("status", 200, true), ((string)zip["role"]!, (int)zip["max"]!, (bool)zip["safety"]!));
        Assert.Equal("""{"name":{"type":"name","example":"Photos"}}""", zip["placeholders"]!.ToJsonString());
        Assert.Equal(EntryNotes.ContractOf(_texts.Entry("de", "Zip")), (string)zip["sourceFingerprint"]!);
        Assert.Null(zip["translation"]);
        Assert.Equal(("[\"ask\"]", "[\"S\"]"), (Entry(batch, "Ask")["mnemonics"]!.ToJsonString(), Entry(batch, "Ask")["usedAccessKeys"]!.ToJsonString()));
        var row = batch["entries"]!.AsArray()[^1]!;
        Assert.Equal((59, "2 of 2, each no wider than the one before", "Entf"), ((int)row["cells"]!, (string)row["step"]!, (string)row["placeholders"]!["esc"]!["example"]!));
        Assert.Null(batch["entries"]!.AsArray()[^2]!["cells"]); // only the last step has to fit
    }

    [Fact]
    public void Batch_closes_at_the_message_or_the_word_limit_and_splits_an_area_only_when_it_alone_is_over()
    {
        foreach (var (area, count) in new[] { ("Alpha", 3), ("Beta", 4), ("Gamma", 7) })
            _files.WriteMessages(string.Join(",\n", Enumerable.Range(1, count).Select(i => Status($"M{i}", "It is gone now."))), area: area);
        _texts.Sync();
        string[] Sizes(string folder, params string[] options) => [.. Batches(folder, options).Select(b => string.Join(' ', b["entries"]!.AsArray().GroupBy(e => ((string)e!["id"]!).Split('.')[1][..1]).Select(g => $"{g.Key}{g.Count()}")))];

        Assert.Equal(["A3 B4 G7"], Sizes("a"));
        Assert.Equal(["A3", "B4 G1", "G5", "G1"], Sizes("b", "--batch", "5"));
        Assert.Equal(["A3 B4", "G7"], Sizes("c", "--batch", "9"));
        Assert.Equal(["A3", "B4 G2", "G5"], Sizes("d", "--batch", "6"));
        Assert.Equal(["A3 B4", "G7"], Sizes("e", "--words", "28")); // four words each

        // Another export does not touch what is there.
        var again = Export("a");
        Assert.Equal(2, again.ExitCode);
        Assert.Contains("has the batches of another export", again.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Quoted_message_comes_no_later_than_the_one_that_quotes_it()
    {
        Write(
            """    "Ask": { "text": "If you choose “Replace”, the old file is gone.", "role": "dialogBody", "quotes": ["Core.Sample.Replace"] }""",
            Status("Between"),
            """    "Replace": { "text": "_Replace", "role": "button", "note": "A button.", "mnemonics": ["ask"] }""");
        var batches = Batches(Folder, "--batch", "2");
        Assert.Equal([["Replace", "Ask"], ["Between"]], batches.Select(Ids));
        Assert.Equal("""[{"id":"Core.Sample.Replace","english":"_Replace","translation":null}]""", Entry(batches[0], "Ask")["quotes"]!.ToJsonString());

        _texts.Draft("de", "Replace", "_Ersetzen");
        Assert.Equal("_Ersetzen", (string)Entry(Batches("later")[0], "Ask")["quotes"]![0]!["translation"]!);
    }

    [Fact]
    public void Export_filters_by_safety_tier_state_and_ID_file()
    {
        Write(Status("Plain"), """    "Failed": { "text": "FileCat could not open the folder.", "role": "error" }""", """    "Ask": { "text": "Delete the folder for ever?", "role": "question", "safety": true }""",
            """    "Moved": { "text": { "windows": "It is in the Recycle Bin.", "linux": "It is in the trash folder." }, "args": { "system": { "type": "enum", "of": "FileCat.Core.Localization.HostSystem", "members": ["windows", "linux"] } }, "select": "system", "role": "status" }""");
        _texts.Draft("de", "Failed", "FileCat konnte den Ordner nicht öffnen.");

        Assert.Equal(["Ask"], Ids(Batches("a", "--safety")[0]));
        Assert.Equal(["Ask"], Ids(Batches("b", "--tier", "A")[0]));
        Assert.Equal(["Plain", "Moved[windows]", "Moved[linux]"], Ids(Batches("c", "--tier", "B")[0]));
        Assert.Empty(Batches("d", "--tier", "C")); // the draft is there already
        Assert.Equal(["Failed"], Ids(Batches("e", "--state", "draft")[0]));
        _files.Write("ids.txt", "Core.Sample.Moved[linux]\n\nCore.Sample.Plain\r\n");
        Assert.Equal(["Plain", "Moved[linux]"], Ids(Batches("f", "--ids", _files.Full("ids.txt"))[0]));
        Assert.Equal(4, Batches("g", "--component", "FileCat.Core", "--area", "Sample")[0]["entries"]!.AsArray().Count);

        _files.Write("ids.txt", "Core.Sample.Other\n");
        foreach (string[] wrong in new string[][] { ["--ids", _files.Full("ids.txt")], ["--ids", _files.Full("none.txt")], ["--tier", "D"], ["--state", "reviewed"], ["--component", "FileCat.Other"], ["--area", "Other"], ["--batch", "0"] })
            Assert.Equal(2, Export("h", wrong).ExitCode);
        Assert.Equal(2, _texts.Run("draft export", "--out", _files.Full("h")).ExitCode);
    }

    [Fact]
    public void Default_states_are_missing_and_needs_review_and_never_Reviewed()
    {
        Write(Status("Missing"), Status("Draft"), Status("Changed"), Status("Reviewed"));
        _texts.Draft("de", "Draft", "Der Ordner ist weg.");
        _texts.Draft("de", "Changed", "Der Ordner ist weg.");
        _texts.Review("de", "Reviewed", "Der Ordner ist weg.");
        Write(Status("Missing"), Status("Draft"), Status("Changed", "The folder is gone for ever."), Status("Reviewed"));

        Assert.Equal(["Missing", "Changed"], Ids(Batches("a")[0]));
        Assert.Equal(["Missing", "Draft", "Changed"], Ids(Batches("b", "--state", "missing,needs-review,draft")[0]));

        // The files have to be in step, or a drafter would work on an English text that is gone.
        _texts.SetMessages(Status("Missing", "The folder is not here."));
        var run = Export("c");
        Assert.Equal((1, "lang/de/FileCat.Core/Sample.po(1,1): error L10N-DRAFT: the file is not in step with the English texts; run filecat-l10n sync"), (run.ExitCode, run.Output[0]));
    }

    [Fact]
    public void Needs_review_entry_carries_its_text_and_previous_English()
    {
        Write(Status("Case"), """    "Files": { "text": { "one": "{count} file is gone now.", "other": "{count} files are gone now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");
        _texts.Draft("de", "Case", "Der Ordner ist weg.");
        _texts.Draft("de", "Files", "{count} Datei ist weg.", "{count} Dateien sind weg.");
        Write(Status("Case", "The folder is gone for ever."), """    "Files": { "text": { "one": "{count} file is lost now.", "other": "{count} files are lost now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");

        var batch = Batches(Folder)[0];
        Assert.Equal(("Der Ordner ist weg.", "The folder is gone now."), ((string)Entry(batch, "Case")["translation"]!, (string)Entry(batch, "Case")["previousEnglish"]!));
        Assert.Equal("""{"one":"{count} Datei ist weg.","other":"{count} Dateien sind weg."}""", Entry(batch, "Files")["translation"]!.ToJsonString());
        Assert.Equal("""{"one":"{count} file is gone now.","other":"{count} files are gone now."}""", Entry(batch, "Files")["previousEnglish"]!.ToJsonString());
    }

    [Fact]
    public void Guide_is_the_common_file_then_the_languages_file()
    {
        Write(Status("Case"));
        var run = Export("a");
        Assert.Equal(["warning: there is no lang/STYLE.md, so the batches do not have its rules", "warning: there is no lang/de/STYLE.md, so the batches do not have its rules"], run.Output.Take(2));
        Assert.Equal("", (string)JsonNode.Parse(_texts.Text("a/batch-0001.json"))!["guide"]!);

        _files.Write("lang/de/STYLE.md", "# Deutsch\n");
        Assert.Equal("# Deutsch\n", (string)Batches("b")[0]["guide"]!);
        _files.Write("lang/STYLE.md", "# Every language\n");
        Assert.Equal("# Every language\n\n# Deutsch\n", (string)Batches("c")[0]["guide"]!);
        Assert.DoesNotContain(Export("d").Output, l => l.StartsWith("warning", StringComparison.Ordinal));
    }

    [Fact]
    public void Plural_entry_lists_the_languages_categories()
    {
        Write("""    "Files": { "text": { "one": "{count} file is gone now.", "other": "{count} files are gone now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""", Status("Case"));
        Assert.Equal(0, _texts.Run("draft export", "--language", "cs", "--out", _files.Full("cs")).ExitCode);
        var batch = JsonNode.Parse(_texts.Text("cs/batch-0001.json"))!.AsObject();

        Assert.Equal("""["one","few","other"]""", batch["plural"]!["categories"]!.ToJsonString()); // no whole number of Czech is “many”
        Assert.Equal("2~4", (string)batch["plural"]!["samples"]!["few"]!);
        var files = Entry(batch, "Files");
        Assert.Equal(("count", """["one","few","other"]"""), ((string)files["pluralBy"]!, files["forms"]!.ToJsonString()));
        Assert.Equal("""{"one":"{count} file is gone now.","other":"{count} files are gone now."}""", files["english"]!.ToJsonString());
        Assert.Equal("""["other"]""", Entry(batch, "Case")["forms"]!.ToJsonString());
    }

    [Fact]
    public void Role_notes_are_those_of_the_translation_guide()
    {
        string guide = File.ReadAllText(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory)!, "docs/design/localization/TRANSLATION_GUIDE.md")).ReplaceLineEndings("\n");
        string table = guide[guide.IndexOf("\n## 4. ", StringComparison.Ordinal)..guide.IndexOf("\n## 5. ", StringComparison.Ordinal)];
        var rows = TableRow.Matches(table).Skip(1).ToList();
        Assert.Equal(CatalogSchema.Roles.Order(StringComparer.Ordinal), rows.SelectMany(r => RoleName.Matches(r.Groups[1].Value)).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        foreach (var row in rows)
            foreach (Match role in RoleName.Matches(row.Groups[1].Value))
                Assert.Equal($"{Plain(row.Groups[2].Value)}. {Plain(row.Groups[3].Value)}.", RoleNotes.Of(role.Groups[1].Value));

        // A batch has no section 5, but the language's own rules.
        static string Plain(string cell) => SectionNote.Replace(cell, "").Replace("`", "", StringComparison.Ordinal).Replace("\\|", "|", StringComparison.Ordinal).Trim();
    }

    [GeneratedRegex(@"^\| (.*?) \| (.*?) \| ((?:[^|\\]|\\.)*) \|$", RegexOptions.Multiline)]
    private static partial Regex TableRow { get; }

    [GeneratedRegex("`([A-Za-z]+)`")]
    private static partial Regex RoleName { get; }

    [GeneratedRegex(@" \((?:§5|section 5[^)]*)\)")]
    private static partial Regex SectionNote { get; }

    [Fact]
    public void Import_writes_drafts_with_the_machine_draft_comment()
    {
        Write(Status("Case"), """    "Files": { "text": { "one": "{count} file is gone now.", "other": "{count} files are gone now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");
        string glossary = (string)Batches(Folder)[0]["glossary"]!;
        Answer(Folder, [Text("Case", "Der Ordner ist weg."), Text("Files", new JsonObject { ["other"] = "{count} Dateien sind weg.", ["one"] = "{count} Datei ist weg." })]);
        var run = Import();

        Assert.Equal((0, "written: lang/de/FileCat.Core/Sample.po"), (run.ExitCode, run.Output[0]));
        Assert.Equal("2 drafts written, 0 unchanged, 0 skipped, 0 refused; 0 errors, 0 warnings, 0 notes", run.Output[^1]);
        var entry = _texts.Entry("de", "Case");
        Assert.Equal(["Der Ordner ist weg.", "fuzzy", $"Machine draft: model-1, 2027-02-03, glossary {glossary}"], [.. entry.Texts, .. entry.Flags, .. entry.Comments]);
        Assert.Equal(["{count} Datei ist weg.", "{count} Dateien sind weg."], _texts.Entry("de", "Files").Texts);
        Assert.Equal(["fuzzy", "python-brace-format"], _texts.Entry("de", "Files").Flags);
        Assert.Empty(_files.Validate().Findings);
        Assert.Equal(0, _texts.Run("sync", "--check").ExitCode);
    }

    [Fact]
    public void Import_writes_the_four_comments_from_the_result_members()
    {
        _files.WriteGlossary([], FixtureRepository.Term("folder", "folder", "\"de\": [{ \"text\": \"Ordner\" }]"));
        Write(Status("Case"), """    "Version": { "text": "Version", "role": "label", "note": "A label." }""", """    "Row": { "text": "Open", "role": "hint", "note": "A row.", "cells": 6 }""");
        _texts.Change("de", "Case", e => e with { Comments = ["Glossary exception: file", "A person's own words", "Draft note: an old one"] });
        Batches(Folder);
        Imports(Folder,
            new JsonObject { ["id"] = "Core.Sample.Case", ["translation"] = "Das Verzeichnis ist weg.", ["draftNote"] = "which\n  folder?", ["glossaryExceptions"] = new JsonArray("folder") },
            new JsonObject { ["id"] = "Core.Sample.Version", ["translation"] = "Version", ["sameAsEnglish"] = true },
            new JsonObject { ["id"] = "Core.Sample.Row", ["translation"] = "Jetzt öffnen", ["widthException"] = "no shorter word is clear" });

        // What came with an older draft goes with it; what a person has written stays.
        Assert.Equal(["Draft note: which folder?", "Glossary exception: folder", "A person's own words"], _texts.Entry("de", "Case").Comments.Skip(1));
        Assert.Equal(["Same as English"], _texts.Entry("de", "Version").Comments.Skip(1));
        Assert.Equal(["Width exception: no shorter word is clear"], _texts.Entry("de", "Row").Comments.Skip(1));
        Assert.Empty(_files.Validate().Findings); // each of them answers the check that it is for
    }

    [Fact]
    public void Import_normalizes_typography()
    {
        Write(Status("Ask", "The folder {name} is gone: try again?").Replace("\"role\"", "\"args\": { \"name\": \"name\" }, \"role\"", StringComparison.Ordinal));
        Assert.Equal(0, _texts.Run("draft export", "--language", "fr", "--out", _files.Full("fr")).ExitCode);
        // "é" comes as a letter and its mark, and the file is written by a program that knows nothing better.
        Answer("fr", [Text("Ask", "Le dossier {name} a e\u0301te\u0301 supprime\u0301 : re\u0301essayer ?")]);
        File.WriteAllText(ResultPath("fr"), File.ReadAllText(ResultPath("fr")).Replace(",", ",\r\n", StringComparison.Ordinal), Encoding.Unicode);
        Assert.Equal(0, _texts.Run("draft import", "--language", "fr", "--model", "model-1", ResultPath("fr")).ExitCode);
        Assert.Equal("Le dossier {name} a \u00E9t\u00E9 supprim\u00E9\u00A0: r\u00E9essayer\u00A0?", _texts.Entry("fr", "Ask").Texts[0]);

        File.WriteAllBytes(ResultPath("fr"), [(byte)'{', 0xE9, (byte)'}']); // a code page of old
        var run = _texts.Run("draft import", "--language", "fr", "--model", "model-1", ResultPath("fr"));
        Assert.Equal((1, "fr/batch-0001.result.json(1,1): error L10N-DRAFT: the file is neither UTF-8 nor UTF-16 with a byte-order mark"), (run.ExitCode, run.Output[0]));
    }

    [Fact]
    public void Import_skips_a_Reviewed_entry_one_a_person_changed_and_one_whose_English_changed()
    {
        Write(Status("Approved"), Status("Edited"), Status("Changed"), Status("Free"));
        Batches(Folder);
        _texts.Review("de", "Approved", "Der Ordner ist fort.");
        _texts.Draft("de", "Edited", "Der Ordner ist verschwunden.");
        Write(Status("Approved"), Status("Edited"), Status("Changed", "The folder is gone for ever."), Status("Free"));
        Answer(Folder, new[] { "Approved", "Edited", "Changed", "Free" }.Select(n => Text(n, "Der Ordner ist weg.")));
        var run = Import();

        Assert.Equal(0, run.ExitCode); // nothing is wrong with that
        Assert.Equal(
            [
                "Core.Sample.Approved is left as it is: a reviewer has approved the present text",
                "Core.Sample.Edited is left as it is: the entry has changed since the export; export it again",
                "Core.Sample.Changed is left as it is: the English text is another one now; export the entry again",
            ],
            run.Findings.Where(f => f.Rule == "L10N-DRAFT").Select(f => f.Message));
        Assert.StartsWith("1 drafts written, 0 unchanged, 3 skipped, 0 refused", run.Output[^1], StringComparison.Ordinal);
        Assert.Equal(["Der Ordner ist fort.", "Der Ordner ist verschwunden.", "", "Der Ordner ist weg."], new[] { "Approved", "Edited", "Changed", "Free" }.Select(n => _texts.Entry("de", n).Texts[0]));
    }

    [Fact]
    public void Import_turns_a_Needs_review_entry_into_a_Draft()
    {
        Write(Status("Case"));
        _texts.Review("de", "Case", "Der Ordner ist weg.");
        Write(Status("Case", "The folder is gone for ever."));
        Assert.NotNull(_texts.Entry("de", "Case").Previous);
        Batches(Folder);
        Imports(Folder, Text("Case", "Der Ordner ist für immer weg."));

        var entry = _texts.Entry("de", "Case");
        Assert.Equal(("Der Ordner ist für immer weg.", null, true), (entry.Texts[0], entry.Previous, entry.IsFuzzy));
        Assert.Contains("| de | all | 1 | 6 | 0 | 1 (6 words) | 0 | 0 |", _texts.Run("stats", "--language", "de").Output);
    }

    [Fact]
    public void Importing_twice_changes_nothing()
    {
        Write(Status("Case"));
        Batches(Folder);
        Imports(Folder, Text("Case", "Der Ordner ist weg."));
        string file = _texts.Text(TranslationFixture.PathOf("de"));
        var run = Import(model: "model-2");
        Assert.Equal((0, "0 drafts written, 1 unchanged, 0 skipped, 0 refused; 0 errors, 0 warnings, 0 notes"), (run.ExitCode, Assert.Single(run.Output)));
        Assert.Equal(file, _texts.Text(TranslationFixture.PathOf("de")));
    }

    [Fact]
    public void Refuses_a_text_with_an_error_and_takes_the_others()
    {
        Write(Status("Good"), Status("Named", "The folder {name} is gone.").Replace("\"role\"", "\"args\": { \"name\": \"name\" }, \"role\"", StringComparison.Ordinal), Status("Left"),
            """    "Files": { "text": { "one": "{count} file is gone now.", "other": "{count} files are gone now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");
        Batches(Folder);
        Refuses(Text("Files", "{count} Dateien sind weg."), "the translation is not an object with the plural forms one, other");
        Refuses(Text("Files", new JsonObject { ["one"] = "{count} Datei ist weg." }), "the plural form other has no text");
        Refuses(Text("Files", new JsonObject { ["one"] = "{count} Datei ist weg.", ["other"] = "" }), "the plural form other has no text");
        Refuses(Text("Files", new JsonObject { ["one"] = "{count} Datei ist weg.", ["few"] = "x", ["other"] = "{count} Dateien sind weg." }), "the language has no plural form “few”, only one, other");
        Assert.Equal("Der Ordner ist weg.", _texts.Entry("de", "Good").Texts[0]);
        Assert.Equal(["", ""], _texts.Entry("de", "Files").Texts);

        Batches("again", "--state", "missing,draft");
        Answer("again", [Text("Good", new JsonObject { ["other"] = "Der Ordner ist weg." }), Text("Named", "Der Ordner ist fort."), Text("Left", ""), Text("Files", null)]);
        var run = Import("again");
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(["Core.Sample.Files: the result has no translation", "Core.Sample.Good: the translation is not a text", "Core.Sample.Left: the translation is empty"],
            run.Findings.Where(f => f.Rule == "L10N-DRAFT").Select(f => f.Message).Order(StringComparer.Ordinal));
        Assert.StartsWith("Core.Sample.Named: ", Assert.Single(run.Findings, f => f.Rule == "V-04").Message, StringComparison.Ordinal);
        Assert.StartsWith("0 drafts written, 0 unchanged, 0 skipped, 4 refused", run.Output[^1], StringComparison.Ordinal);

        void Refuses(JsonObject files, string problem)
        {
            Answer(Folder, [Text("Good", "Der Ordner ist weg."), Text("Named", "Der Ordner {name} ist weg."), Text("Left", "Der Ordner ist fort."), files]);
            var run = Import();
            Assert.Equal(1, run.ExitCode);
            Assert.Equal($"Core.Sample.Files: {problem}", Assert.Single(run.Findings, f => f.Level == "error").Message);
        }
    }

    [Fact]
    public void Rejects_a_missing_or_mismatched_original()
    {
        Write(Status("Case"), Status("Other"));
        Batches(Folder);
        Answer(Folder, [Text("Case", "Der Ordner ist weg."), Text("Other", "Der Ordner ist weg.")]);
        string batch = _files.Full(Folder + "/batch-0001.json"), original = File.ReadAllText(batch), good = File.ReadAllText(ResultPath()), before = _texts.Text(TranslationFixture.PathOf("de"));

        Rejects("the result is for another batch than the file beside it", r => r["batchId"] = new string('0', 64));
        Rejects("the language of the result is cs, that of the batch de and that of the import de", r => r["language"] = "cs");
        Rejects("the batch has no entry Core.Sample.Third", r => r["entries"]!.AsArray().Add(Text("Third", "x")));
        Rejects("the entry Core.Sample.Case stands twice in the result", r => r["entries"]!.AsArray().Add(Text("Case", "x")));
        Rejects("an entry has the unknown member “comment”", r => r["entries"]![0]!["comment"] = "x");
        Rejects("“version” is not a whole number from 1 to 1: 2", r => r["version"] = 2);

        File.WriteAllText(batch, original.Replace("The folder is gone now.", "The folder is gone.", StringComparison.Ordinal));
        Rejects("the file is not as “draft export” wrote it");
        File.Delete(batch);
        Rejects("the file is missing");
        Assert.Equal(before, _texts.Text(TranslationFixture.PathOf("de")));
        File.WriteAllText(batch, JsonNode.Parse(original)!.ToJsonString()); // another layout of the same content is the same batch
        Assert.Equal(0, Import().ExitCode);
        Assert.Equal(1, _texts.Run("draft import", "--language", "de", "--model", "m", batch).ExitCode); // the batch itself is no result
        Assert.Equal(2, _texts.Run("draft import", "--language", "de", "--model", "m").ExitCode);
        Assert.Equal(2, _texts.Run("draft import", "--language", "de", ResultPath()).ExitCode);

        void Rejects(string problem, Action<JsonObject>? change = null)
        {
            var result = JsonNode.Parse(good)!.AsObject();
            change?.Invoke(result);
            File.WriteAllText(ResultPath(), result.ToJsonString());
            var run = Import();
            File.WriteAllText(ResultPath(), good);
            Assert.Equal(1, run.ExitCode);
            Assert.Contains(problem, Assert.Single(run.Findings).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Imports_a_missing_entry_against_its_empty_prior()
    {
        Write(Status("Case"));
        string prior = (string)Entry(Batches(Folder)[0], "Case")["priorFingerprint"]!;
        Assert.Equal(Fingerprint.Of(JsonNode.Parse("""{ "state": "Missing", "texts": [""], "previous": null, "comments": [] }""")), prior);
        Imports(Folder, Text("Case", "Der Ordner ist weg."));

        // The same result fits again when the text is gone, as after a merge that took the other side.
        _texts.Change("de", "Case", e => e with { Texts = [""], Flags = [], Comments = [] });
        Assert.StartsWith("1 drafts written", Import().Output[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_source_metadata_drift_and_concurrent_PO_edits()
    {
        Write(Status("Case"));
        Batches(Folder);
        Answer(Folder, [Text("Case", "Der Ordner ist weg.")]);
        _texts.SetMessages(Status("Case").Replace("\"role\"", "\"note\": \"The folder on the left.\", \"role\"", StringComparison.Ordinal)); // the words are the same
        Assert.StartsWith("0 drafts written, 0 unchanged, 1 skipped", Import().Output[^1], StringComparison.Ordinal);
        _texts.Sync();
        Assert.StartsWith("0 drafts written, 0 unchanged, 1 skipped", Import().Output[^1], StringComparison.Ordinal);

        // A translator's editor saves the file while an import works on it.
        var repository = new Repository(_files.Root);
        string path = TranslationFixture.PathOf("de");
        var read = SourceText.Read(repository, path, new Findings())!;
        _texts.Draft("de", "Case", "Der Ordner ist fort.");
        string edited = _texts.Text(path);
        var (findings, output) = (new Findings(), new StringWriter());
        Assert.False(repository.Replace([(path, read, "x"), ("lang/de/SECOND_PASS.tsv", null, "x")], "L10N-DRAFT", findings, output));
        Assert.Equal("another program has changed the file meanwhile, so nothing is written", Assert.Single(findings.All).Message);
        Assert.Equal((edited, "", 1), (_texts.Text(path), output.ToString(), Directory.EnumerateFiles(_files.Full("lang/de/FileCat.Core")).Count()));
        Assert.False(File.Exists(_files.Full("lang/de/SECOND_PASS.tsv")));
    }

    [Fact]
    public void Partial_seed_only_informs_the_complete_result()
    {
        Write("""    "Size": { "text": { "one": "{count} byte is free now.", "other": "{count} bytes are free now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");
        Assert.Equal(0, _texts.Run("draft export", "--language", "he", "--out", _files.Full("he")).ExitCode);
        string one = "\u05D1\u05D9\u05D9\u05D8 {count} \u05E4\u05E0\u05D5\u05D9.", two = "{count} \u05D1\u05EA\u05D9\u05DD \u05E4\u05E0\u05D5\u05D9\u05D9\u05DD.";
        Answer("he", [Text("Size", new JsonObject { ["one"] = one, ["other"] = two })]); // the table has no form for two
        var run = _texts.Run("draft import", "--language", "he", "--model", "seed", ResultPath("he"));
        Assert.Equal((1, "Core.Sample.Size: the plural form two has no text"), (run.ExitCode, Assert.Single(run.Findings).Message));
        Assert.All(_texts.Entry("he", "Size").Texts, t => Assert.Equal("", t));

        Answer("he", [Text("Size", new JsonObject { ["one"] = one, ["two"] = two, ["other"] = two })]);
        Assert.Equal(0, _texts.Run("draft import", "--language", "he", "--model", "model-1", ResultPath("he")).ExitCode);
        Assert.Equal([one, two, two], _texts.Entry("he", "Size").Texts);
    }

    [Fact]
    public void New_terms_are_collected_for_the_glossary()
    {
        Write(Status("Case"), Status("Other"));
        Batches(Folder);
        Answer(Folder, [Text("Case", "Der Ordner ist weg."), Text("Other", "Der Ordner ist weg.")], r => r["newTerms"] = new JsonArray(
            new JsonObject { ["en"] = "scope", ["form"] = "Bereich", ["note"] = "what a search looks at" }, new JsonObject { ["en"] = "Drive", ["form"] = "Laufwerk" }));
        Assert.Contains("written: artifacts/l10n/draft/de/new-terms.json", Import().Output);
        Answer(Folder, [Text("Case", "Der Ordner ist weg."), Text("Other", "Der Ordner ist weg.")], r => r["newTerms"] = new JsonArray(
            new JsonObject { ["en"] = "scope", ["form"] = "Bereich", ["note"] = "again" }, new JsonObject { ["en"] = "scope", ["form"] = "Umfang" }));
        Assert.Equal(0, Import().ExitCode);
        Assert.Equal(["Drive=Laufwerk", "scope=Bereich", "scope=Umfang"], JsonNode.Parse(_texts.Text("artifacts/l10n/draft/de/new-terms.json"))!["terms"]!.AsArray().Select(t => $"{t!["en"]}={t["form"]}"));
        Assert.DoesNotContain(Import().Output, l => l.Contains("new-terms", StringComparison.Ordinal));
    }
}
