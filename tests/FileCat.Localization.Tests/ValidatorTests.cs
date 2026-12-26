extern alias tool;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Core.Localization;
using tool::FileCat.Localization.Tool;
using HostSystem = FileCat.Core.Localization.HostSystem;
using KeyNames = FileCat.Core.Localization.KeyNames;
using KeyNameUse = FileCat.Core.Localization.KeyNameUse;

namespace FileCat.Localization.Tests;

/// <summary>The rules of <c>docs/design/localization/CATALOG_FORMAT.md</c> §8, each with texts that pass and texts that fail.</summary>
public sealed partial class ValidatorTests : IDisposable
{
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    /// <summary>What <c>validate</c> finds in a catalog with one message, whose body stands in line 5.</summary>
    private IReadOnlyList<ReportedFinding> Check(string body)
    {
        _repository.WriteMessages($"\"Case\": {body}");
        return _repository.Validate().Findings;
    }

    private void Passes(string body)
    {
        var findings = Check(body);
        Assert.True(findings.Count == 0, $"{body}\n{string.Join('\n', findings)}");
    }

    /// <summary>The message has one finding.</summary>
    private void Fails(string rule, string words, string body, string level = "error")
    {
        var findings = Check(body);
        Assert.True(findings.Count == 1, $"{body}\n{string.Join('\n', findings)}");
        Assert.Equal((FixtureRepository.Sample, 5, level, rule), (findings[0].File, findings[0].Line, findings[0].Level, findings[0].Rule));
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    /// <summary>For a mistake that has consequences elsewhere in the message: the finding is among others.</summary>
    private void FailsAmongOthers(string rule, string words, string body)
    {
        var findings = Check(body);
        Assert.True(findings.Any(f => f.Rule == rule && f.Message.Contains(words, StringComparison.Ordinal)), $"{body}\n{string.Join('\n', findings)}");
    }

    private void PassesInRegistry(string old, string replacement) =>
        Assert.Empty(_repository.Try(FixtureRepository.Languages, old, replacement).Findings);

    private void FailsInRegistry(string old, string replacement, string words)
    {
        var (findings, line) = _repository.Try(FixtureRepository.Languages, old, replacement);
        Assert.True(findings.Count == 1, $"{replacement}\n{string.Join('\n', findings)}");
        Assert.Equal((FixtureRepository.Languages, line, "error", "V-02"), (findings[0].File, findings[0].Line, findings[0].Level, findings[0].Rule));
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    /// <summary>A message with this English text and a note. A placeholder is written <c>name: type</c> or <c>name: { … }</c>.</summary>
    private static string Text(string text, string role = "label", params string[] args)
    {
        var types = args.Select(a => a.Split(": ", 2)).Select(a => $"\"{a[0]}\": {(a[1].StartsWith('{') ? a[1] : $"\"{a[1]}\"")}");
        return $"{{ \"text\": {JsonSerializer.Serialize(text)}, \"args\": {{ {string.Join(", ", types)} }}, \"role\": \"{role}\", \"note\": \"A text of a test.\" }}";
    }

    [Fact]
    public void Finding_line_has_the_level_and_the_canonical_form()
    {
        _repository.WriteMessages("""
            "Good": { "text": "The folder is gone now.", "role": "status" },
            "Doubled": { "text": "Größe:  the folder", "role": "label", "note": "A label." },
            "Lower": { "text": "the folder is gone now", "role": "status", "note": "A status." }
            """);
        var output = _repository.Validate().Output;

        Assert.Equal(
            [
                "src/FileCat.Core/Messages/Sample.messages.json(6,22): error V-08: Core.Sample.Doubled: two spaces stand side by side",
                "src/FileCat.Core/Messages/Sample.messages.json(7,20): warning V-17: Core.Sample.Lower: the text of the role status starts with a lower-case letter",
            ],
            output.Take(2));
        Assert.Equal("1 errors, 1 warnings, 0 notes", Assert.Single(output.Skip(2)));
    }

    [Fact]
    public void V01_bytes_of_a_file()
    {
        foreach (string path in new[] { FixtureRepository.Every, FixtureRepository.Languages, "lang/glossary.json", "eng/localization/parts.json" })
        {
            byte[] good = File.ReadAllBytes(_repository.Full(path));
            Reports([0xEF, 0xBB, 0xBF, .. good], 1, "byte-order mark");
            Reports(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).ReplaceLineEndings("\r\n")), 1, "CR LF");
            Reports([(byte)'{', (byte)'\n', 0xC3, .. good], 2, "not UTF-8");
            _repository.Write(path, good);

            void Reports(byte[] bytes, int line, string words)
            {
                _repository.Write(path, bytes);
                var finding = _repository.Validate().Findings.First(f => f.File == path);
                Assert.Equal((line, "error", "V-01"), (finding.Line, finding.Level, finding.Rule));
                Assert.Contains(words, finding.Message, StringComparison.Ordinal);
            }
        }
        Assert.Empty(_repository.Validate().Findings);
    }

    [Fact]
    public void V01_normalization_and_duplicate_members()
    {
        string composed = "é", decomposed = composed.Normalize(NormalizationForm.FormD);
        Passes($$"""{ "text": "Caf{{composed}} menu for four", "role": "label" }""");
        Fails("V-01", "Normalization Form C", $$"""{ "text": "Caf{{decomposed}} menu for four", "role": "label" }""");
        Fails("V-01", "“role” stands twice", """{ "text": "The folder is gone now.", "role": "status", "role": "label" }""");

        _repository.WriteMessages("""
            "Case": { "text": "The folder is gone now.", "role": "status" },
            "Case": { "text": "The file is gone now.", "role": "status" }
            """);
        var finding = Assert.Single(_repository.Validate().Findings);
        Assert.Equal((6, "V-01"), (finding.Line, finding.Rule));
    }

    [Fact]
    public void V02_fields_of_a_message()
    {
        Fails("V-02", "has no “role”", """{ "text": "The folder is gone now." }""");
        Fails("V-02", "“headline” is no value of “role”", """{ "text": "The folder is gone now.", "role": "headline" }""");
        Fails("V-02", "neither “text” nor “fit”", """{ "role": "status", "note": "A status." }""");
        Fails("V-02", "both “text” and “fit”", """{ "text": "The folder is gone now.", "fit": ["The folder is gone now.", "It is gone."], "role": "status" }""");
        Fails("V-02", "“max” is not a whole number", """{ "text": "The folder is gone now.", "role": "status", "max": 0 }""");
        Fails("V-02", "“cells” of the message Case is not a number", """{ "text": "The folder is gone now.", "role": "status", "cells": "59" }""");
        Fails("V-02", "“safety” is written only when it is true", """{ "text": "The folder is gone now.", "role": "status", "safety": false }""");
        Fails("V-02", "has no access key", """{ "text": "The folder is gone now.", "role": "status", "mnemonics": "mainMenu" }""");
        Fails("V-02", "is not a string", """{ "text": 7, "role": "status", "note": "A status." }""");
        Fails("V-02", "is empty", """{ "text": "", "role": "status", "note": "A status." }""");
        Fails("V-02", "is not an object", "\"The folder is gone now.\"");

        string note = new('n', 400);
        Passes($$"""{ "text": "Gone", "role": "status", "note": "{{note}}" }""");
        Fails("V-02", "more than 400 characters", $$"""{ "text": "Gone", "role": "status", "note": "{{note}}n" }""");
        Fails("V-02", "line break", """{ "text": "Gone", "role": "status", "note": "One\ntwo" }""");
    }

    [Fact]
    public void V02_placeholders_are_declared_and_used()
    {
        Passes(Text("Deleted the item “{name}”.", args: "name: name"));
        Fails("V-02", "{name} is not declared", Text("Deleted the item “{name}”."));
        Fails("V-02", "{name} is declared, but no text uses it", Text("Deleted the whole item.", args: "name: name"));

        string longest = new('n', 24);
        Passes(Text($"Deleted the item “{{{longest}}}”.", args: $"{longest}: name"));
        foreach (string name in new[] { "Name", "file name", "file_name", "2nd", longest + "n" })
            FailsAmongOthers("V-02", $"the placeholder name “{name}”", Text("Deleted the whole item.", args: $"{name}: name"));
    }

    [Fact]
    public void V02_placeholder_types_and_their_options()
    {
        foreach (var type in PlaceholderType.All.Where(t => t.Kind is not (PlaceholderKind.Enum or PlaceholderKind.Command)))
        {
            // Two styles are for reports alone, so a type that has one of them is tried in a report.
            string role = type.Styles.Any(s => s is "invariant" or "quoted") ? "report" : "label";
            Passes(Text("The value is: {value}.", role, $"value: {type.Name}"));
            foreach (string style in type.Styles) Passes(Text("The value is: {value}.", role, Styled(style)));
            if (type.Styles.Length > 0) Fails("V-02", "is no value of “style”", Text("The value is: {value}.", role, Styled("wrong")));

            string Styled(string style) => $$"""value: { "type": "{{type.Name}}", "style": "{{style}}" }""";
        }
        Fails("V-02", "“colour” is no placeholder type", Text("The value is not known.", args: "value: colour"));

        Passes(Key("\"chord\": \"Ctrl+Shift+F12\""));
        Fails("V-02", "“Strg+F12” is no key chord", Key("\"chord\": \"Strg+F12\""));
        Fails("V-02", "the chord “Shift+Ctrl+PgUp” is written “Ctrl+Shift+PageUp”", Key("\"chord\": \"Shift+Ctrl+PgUp\""));
        Passes(Key("\"chords\": [\"Enter\", \"F3\"]"));
        Passes(Key("\"chords\": [\"Enter\", \"F3\", \"F4\", \"F5\"]"));
        Fails("V-02", "2 to 4 chords", Key("\"chords\": [\"Enter\"]"));
        Fails("V-02", "2 to 4 chords", Key("\"chords\": [\"Enter\", \"F3\", \"F4\", \"F5\", \"F6\"]"));
        Fails("V-02", "both “chord” and “chords”", Key("\"chord\": \"Enter\", \"chords\": [\"Enter\", \"F3\"]"));

        Passes(Text("Press {key} to go on.", args: """key: { "type": "command", "id": "file.copy" }"""));
        Fails("V-02", "needs an object with “id”", Text("Press {key} to go on.", args: "key: command"));

        static string Key(string options) => Text("Press {key} to go on.", args: $"key: {{ \"type\": \"key\", {options} }}");
    }

    [Theory]
    [InlineData("count", "invariant")]
    [InlineData("number", "invariant")]
    [InlineData("path", "quoted")]
    public void V02_styles_for_reports_stand_in_reports_alone(string type, string style)
    {
        string arg = $$"""value: { "type": "{{type}}", "style": "{{style}}" }""";

        Passes(Text("The value is {value}.", "report", arg));
        Fails("V-02", $"the style {style} of value is for the role report, not status", Text("The value is {value}.", "status", arg));
    }

    [Fact]
    public void V02_selector_and_plural_placeholders()
    {
        Passes(Selecting("""["recycleBin", "trash"]"""));
        Fails("V-02", "the member trash of bin is listed twice", Selecting("""["recycleBin", "trash", "trash"]"""));
        Fails("V-02", "“of” of bin is not the full name of a C# enum", Selecting("""["recycleBin", "trash"]""", of: "Bin Kind"));
        FailsAmongOthers("V-02", "“members” of bin is empty", Selecting("[]"));
        FailsAmongOthers("V-02", "“RecycleBin” is not an enum member's name", Selecting("""["RecycleBin", "trash"]"""));
        Fails("V-02", "{bin} is an enum: it selects the text and never stands in it", Selecting("""["recycleBin", "trash"]""", trash: "Move it to the {bin}"));

        Fails("V-02", "“select” names “name”, which is no placeholder of the type enum",
            """{ "text": "Move {name} to the Trash", "args": { "name": "name" }, "select": "name", "role": "label" }""");
        Fails("V-02", "“plural” names “total”, which is no placeholder of the type count",
            """{ "text": "Move {number} items away now", "args": { "number": "number" }, "plural": "total", "role": "label" }""");
        FailsAmongOthers("V-02", "bin is an enum, but “select” does not name it",
            """{ "text": "Move it to the Trash", "args": { "bin": { "type": "enum", "of": "FileCat.Core.BinKind", "members": ["trash"] } }, "role": "label" }""");

        static string Selecting(string members, string of = "FileCat.Core.BinKind", string trash = "Move it to the Trash") => $$"""
            { "text": { "recycleBin": "Move it to the Recycle Bin", "trash": "{{trash}}" }, "args": { "bin": { "type": "enum", "of": "{{of}}", "members": {{members}} } }, "select": "bin", "role": "label" }
            """;
    }

    [Fact]
    public void V02_sizes_of_a_message()
    {
        Passes(Placeholders(16));
        Fails("V-02", "more than 16 placeholders", Placeholders(17));
        Passes(Members(12));
        Fails("V-02", "26 texts; the most is 24", Members(13));
        foreach (int steps in new[] { 2, 12 }) Passes(Steps(steps));
        foreach (int steps in new[] { 0, 1, 13 }) Fails("V-02", "2 to 12 texts", Steps(steps));

        static IEnumerable<int> To(int count) => Enumerable.Range(1, count);

        static string Placeholders(int count) => Text(string.Join(' ', To(count).Select(n => $"{{v{n}}}")), args: [.. To(count).Select(n => $"v{n}: count")]);

        static string Members(int count)
        {
            string texts = string.Join(", ", To(count).Select(n => $$"""
                "m{{n}}": { "one": "Moved {count} item just now", "other": "Moved {count} items just now" }
                """));
            string members = string.Join(", ", To(count).Select(n => $"\"m{n}\""));
            return $$"""{ "text": { {{texts}} }, "args": { "count": "count", "kind": { "type": "enum", "of": "FileCat.Core.Kind", "members": [{{members}}] } }, "plural": "count", "select": "kind", "role": "label" }""";
        }

        static string Steps(int count) => $$"""{ "fit": [{{string.Join(", ", To(count).Select(_ => "\"The folder is gone now.\""))}}], "role": "status", "note": "A status." }""";
    }

    [Theory]
    [InlineData("FileCat.Native", "native", new[] { "text", "path", "name", "code", "{ \"type\": \"number\", \"style\": \"plain\" }" }, new[] { "count", "number", "size", "key", "msg" })]
    [InlineData("FileCat.Setup", "installer", new[] { "text", "code" }, new[] { "path", "name", "{ \"type\": \"number\", \"style\": \"plain\" }" })]
    [InlineData("FileCat.System", "system", new string[0], new[] { "text", "code", "name" })]
    public void V02_components_without_a_runtime(string component, string role, string[] allowed, string[] refused)
    {
        Assert.Empty(In($$"""{ "text": "The folder is gone now.", "role": "{{role}}" }"""));
        foreach (string type in allowed) Assert.Empty(In(Text("The value is {value}.", role, $"value: {type}")));
        foreach (string type in refused)
        {
            var finding = Assert.Single(In(Text("The value is {value}.", role, $"value: {type}")));
            Assert.Equal(("V-02", 5), (finding.Rule, finding.Line));
            Assert.Contains($"a message of {component} has", finding.Message, StringComparison.Ordinal);
        }

        var steps = Assert.Single(In($$"""{ "fit": ["The folder is gone now.", "It is gone."], "role": "{{role}}" }"""));
        Assert.Contains("no plural, no selector and no width steps", steps.Message, StringComparison.Ordinal);
        Assert.Contains(In($$"""{ "text": { "one": "Moved {n} item just now", "other": "Moved {n} items just now" }, "args": { "n": "count" }, "plural": "n", "role": "{{role}}" }"""),
            f => f.Rule == "V-02" && f.Message.Contains("no plural, no selector and no width steps", StringComparison.Ordinal));

        IReadOnlyList<ReportedFinding> In(string body)
        {
            _repository.WriteMessages($"\"Case\": {body}", component, $"eng/localization/messages/{component}");
            return _repository.Validate().Findings;
        }
    }

    [Fact]
    public void V02_catalog_stands_in_the_folder_of_its_component()
    {
        const string body = "\"Case\": { \"text\": \"The folder is gone now.\", \"role\": \"status\" }";
        string[] wrong =
        [
            _repository.WriteMessages(body, "FileCat.App", "eng/localization/messages/FileCat.App"),
            _repository.WriteMessages(body, "FileCat.Native", "src/FileCat.Native/Messages"),
            _repository.WriteMessages(body, "FileCat.Nonsense", "src/FileCat.Nonsense/Messages"),
        ];
        var findings = _repository.Validate().Findings;
        Assert.Equal(wrong, findings.Select(f => f.File));
        Assert.All(findings, f => Assert.Equal("V-02", f.Rule));
        foreach (string path in wrong) File.Delete(_repository.Full(path));

        _repository.WriteMessages(body, "FileCat.App");
        var other = Assert.Single(_repository.Validate().Findings);
        Assert.Equal((FixtureRepository.Sample, 2), (other.File, other.Line));
        Assert.Contains("“component” is “FileCat.App”, but its folder says “FileCat.Core”", other.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V02_extra_component_has_its_own_folder()
    {
        const string folder = "tests/FileCat.Bench/Messages";
        Assert.Equal(0, FixtureRepository.Run("generate", "--root", _repository.Root).ExitCode);
        _repository.Change("eng/localization/parts.json", "\"extraComponents\": []", $"\"extraComponents\": [{{ \"component\": \"FileCat.Bench\", \"messages\": \"{folder}\" }}]");
        Assert.Contains($"the folder {folder} of the extra component FileCat.Bench is missing", Assert.Single(_repository.Validate().Findings).Message, StringComparison.Ordinal);
        // The product is built without it, as from sources that come without the tests.
        Assert.Equal(0, FixtureRepository.Run("compile", "--root", _repository.Root, "--component", "FileCat.Core", "--out", _repository.Full("compiled")).ExitCode);

        string path = _repository.WriteMessages("\"Case\": { \"text\": \"The folder  is gone.\", \"role\": \"status\" }", "FileCat.Bench", folder);
        var finding = Assert.Single(_repository.Validate("--component", "FileCat.Bench").Findings);
        Assert.Equal((path, "V-08"), (finding.File, finding.Rule));
        Assert.StartsWith("Bench.Sample.Case: ", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Arab")]
    [InlineData("Jpan")]
    [InlineData("Hant")]
    [InlineData("latn")]
    [InlineData("")]
    public void V02_script_outside_the_supported_list_is_refused(string script) =>
        FailsInRegistry("\"endonym\": \"Čeština\", \"direction\": \"ltr\", \"script\": \"Latn\"", $"\"endonym\": \"Čeština\", \"direction\": \"ltr\", \"script\": \"{script}\"",
            $"“{script}” is no value of “script”: Latn, Cyrl, Grek, Hebr, Hans");

    [Fact]
    public void V02_sample_is_written_in_the_declared_script()
    {
        const string chinese = "\"sample\": \"中文简体\"";
        foreach (string sample in new[] { "Chinese", "Жщюя", "中文a", "" })
            FailsInRegistry(chinese, $"\"sample\": \"{sample}\"", $"the sample “{sample}” is not written in the script Hans");
        FailsInRegistry("\"windows\": \"de-DE\"", "\"sample\": \"Ä\", \"windows\": \"de-DE\"", "de is written in Latin letters and has no “sample”");

        var (missing, _) = _repository.Try(FixtureRepository.Languages, ", " + chinese, "");
        Assert.Contains("zh-Hans has no “sample”", Assert.Single(missing).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V02_admit_kinds_and_posix_names()
    {
        const string apple = "\"apple\": \"de\"";
        PassesInRegistry(apple, apple + ", \"admit\": [\"installer\", \"desktopEntry\", \"appstream\", \"policy\", \"winget\"]");
        FailsInRegistry(apple, apple + ", \"admit\": [\"brochure\"]", "“brochure” is no value of “admit”");
        FailsInRegistry(apple, apple + ", \"admit\": [\"policy\", \"policy\"]", "“admit” lists policy twice");

        const string posix = "\"posix\": [\"de\"]";
        PassesInRegistry(posix, "\"posix\": [\"de\", \"de_AT\", \"nds\", \"sr_RS@latin\", \"de@euro\"]");
        foreach (string name in new[] { "DE", "de-DE", "de_de", "de_DE.UTF-8", "d", "de_DE@", "de\\n" })
            FailsInRegistry(posix, $"\"posix\": [\"{name}\"]", "is no POSIX locale name");
    }

    [Fact]
    public void V02_language_folder_without_an_entry()
    {
        _repository.Write("lang/de/FileCat.Core.po", "");
        Assert.Empty(_repository.Validate().Findings);

        _repository.Write("lang/it/FileCat.Core.po", "");
        var finding = Assert.Single(_repository.Validate().Findings);
        Assert.Equal(("lang/it", "error", "V-02"), (finding.File, finding.Level, finding.Rule));
        Assert.Contains("the folder has no entry in lang/languages.json", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V02_vendored_inno_file_must_exist()
    {
        const string file = "\"file\": \"lang/zh-Hans/inno/ChineseSimplified.isl\"";
        foreach (string outside in new[] { "lang/he/inno/ChineseSimplified.isl", "lang/zh-Hans/inno/../../glossary.json", "C:/ChineseSimplified.isl" })
            FailsInRegistry(file, $"\"file\": \"{outside}\"", "is neither a file of the compiler (compiler:…) nor one under lang/zh-Hans/inno/");
        FailsInRegistry("\"name\": \"zh_Hans\"", "\"name\": \"zh-Hans\"", "“zh-Hans” is no Inno Setup language name");

        File.Delete(_repository.Full("lang/zh-Hans/inno/ChineseSimplified.isl"));
        Assert.Contains("the file lang/zh-Hans/inno/ChineseSimplified.isl is missing", Assert.Single(_repository.Validate().Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V05_brace_syntax()
    {
        Passes(Text("A {{literal}} brace, {name} and {{{name}}}", args: "name: name"));
        Passes(Text("Run {rtl:abc} now, or press {key:1-9} instead"));
        Passes(Text($"Type {{key:{new string('A', 32)}}} right now"));
        foreach (var (text, words) in new[]
        {
            ("Deleted the {name item", "is not closed"),
            ("Deleted the {na{me} item", "is not closed"),
            ("Deleted the name} item", "closes nothing"),
            ("Deleted the {} item now", "holds no placeholder name"),
            ("Deleted the {Name} item", "holds no placeholder name"),
            ("Deleted the {name:0} item", "is no directive"),
            ("Deleted the {rtl:} item", "or nothing"),
            ("Deleted the {key:a\nb} item", "a line break"),
            ($"Deleted {{key:{new string('A', 33)}}} right now", "more than 32 characters"),
            ("Deleted the {ltr:C++} item", "only in the catalog of a right-to-left language"),
        }) Fails("V-05", words, Text(text));

        // The rest of the message is judged when its braces are right.
        Fails("V-05", "is not closed", """{ "text": "the item  {name and", "args": { "name": "name" }, "role": "status" }""");
    }

    [Fact]
    public void V06_plural_categories()
    {
        Passes(Plural("""{ "one": "Moved {count} item", "other": "Moved {count} items" }"""));
        Fails("V-06", "no text for the plural category “one”", Plural("""{ "other": "Moved {count} items" }"""));
        Fails("V-06", "“few” of Case is no plural category", Plural("""{ "one": "Moved {count} item", "few": "Moved {count} items", "other": "Moved {count} items" }"""));
        Fails("V-06", "a text of Case is empty", Plural("""{ "one": "", "other": "Moved {count} items" }"""));
        Fails("V-06", "needs one text per plural category", Plural("\"Moved {count} items\""));
        Fails("V-06", "holds several texts where one stands", """{ "text": { "one": "Moved the item", "other": "Moved the items" }, "role": "label", "note": "A text of a test." }""");

        static string Plural(string text) => $$"""{ "text": {{text}}, "args": { "count": "count" }, "plural": "count", "role": "label", "note": "A text of a test." }""";
    }

    [Fact]
    public void V06_selector_members_and_width_steps()
    {
        Passes(Selector("text", """{ "recycleBin": "To the Recycle Bin", "trash": "To the Trash" }"""));
        Fails("V-06", "no text for the member of its “select” placeholder “trash”", Selector("text", """{ "recycleBin": "To the Recycle Bin" }"""));
        Fails("V-06", "“macTrash” of Case is no member", Selector("text", """{ "recycleBin": "To the Recycle Bin", "macTrash": "To the Trash", "trash": "To the Trash" }"""));

        Passes(Selector("fit", """{ "recycleBin": ["To the Recycle Bin", "To the bin"], "trash": ["To the Trash", "To it"] }"""));
        Fails("V-06", "2 width steps in one text and 3 in another", Selector("fit", """{ "recycleBin": ["To the Recycle Bin", "To the bin"], "trash": ["To the Trash", "To it", "It"] }"""));

        static string Selector(string field, string texts) =>
            $$"""{ "{{field}}": {{texts}}, "args": { "bin": { "type": "enum", "of": "FileCat.Core.BinKind", "members": ["recycleBin", "trash"] } }, "select": "bin", "role": "label", "note": "A text of a test." }""";
    }

    [Fact]
    public void V07_every_forbidden_range()
    {
        int[] forbidden =
        [
            0x00, 0x09, 0x0B, 0x0D, 0x1F, 0x7F, 0x85, 0x9F, 0xAD, 0x061C, 0x180B, 0x180F, 0x200B, 0x200E, 0x200F, 0x2028, 0x2029, 0x202A, 0x202E, 0x2060, 0x2064,
            0x2066, 0x2069, 0x206F, 0xE000, 0xE100, 0xF8FF, 0xFDD0, 0xFDEF, 0xFE00, 0xFE0F, 0xFEFF, 0xFFF9, 0xFFFB, 0xFFFC, 0xFFFD, 0xFFFE, 0xFFFF, 0x0378,
            0x1FFFE, 0xE0001, 0xE007F, 0xE0100, 0xE01EF, 0xF0000, 0x10FFFF,
        ];
        foreach (int code in forbidden)
            Assert.Equal($"the text holds the forbidden character {Findings.CodePoint(code)}", CharacterRules.Forbidden($"a{new Rune(code)}b"));
        foreach (int code in new[] { 0x0A, 0x20, 0x7E, 0xA0, 0xAC, 0xAE, 0x0410, 0x05D0, 0x05F3, 0x061B, 0x2010, 0x2013, 0x201C, 0x2026, 0x202F, 0x2192, 0x2194, 0x25B8, 0x4E2D, 0xFF0C, 0x1F600, 0x20000 })
            Assert.Null(CharacterRules.Forbidden($"a{new Rune(code)}b"));
    }

    [Fact]
    public void V07_in_a_text_and_beside_it()
    {
        Passes("""{ "text": "The folder\u00A0is gone\u202Fnow.", "role": "status" }""");
        Fails("V-07", "U+202E", """{ "text": "The folder \u202Eis gone now.", "role": "status" }""");
        Fails("V-07", "half of a surrogate pair, U+D83D", """{ "text": "The folder \ud83d is gone now.", "role": "status" }""");
        Fails("V-07", "“$(”", Text("The folder $(user) is gone now."));
        Fails("V-07", "in its note", """{ "text": "The folder is gone now.", "role": "status", "note": "Left\u200Eto right" }""");
        Fails("V-07", "an example", Text("The folder {name} is gone.", args: """name: { "type": "name", "example": "a\u200Fb" }"""));
    }

    [Fact]
    public void V08_white_space()
    {
        Passes(Text("The folder is gone.\nThe file is not."));
        Passes(Text("The folder is gone.\n\nThe file is not."));
        foreach (var (text, words) in new[]
        {
            (" The folder is gone now.", "starts with white space"),
            ("The folder is gone now. ", "ends with white space"),
            ("The folder is gone now.\n", "ends with white space"),
            ("The folder  is gone now.", "two spaces"),
            ($"The folder {(char)0xA0}is gone now.", "two spaces"),
            ("The folder is gone \nnow, it seems.", "a space stands before a line break"),
        }) Fails("V-08", words, Text(text));

        const string row = "Next row   {key:1-9} Choose  Go back";
        Passes(Text(row, "hint"));
        Fails("V-08", "two spaces", Text(row, "status"));
        Fails("V-08", "two spaces", Text($"Next row {(char)0xA0}Go back again", "hint"));
        Fails("V-08", "starts with white space", Text("  Next row   Go back again", "hint"));
    }

    [Theory]
    [InlineData("\"name\"", 80)]
    [InlineData("{ \"type\": \"name\", \"max\": 40 }", 40)]
    [InlineData("\"path\"", 160)]
    [InlineData("{ \"type\": \"path\", \"max\": 30 }", 30)]
    [InlineData("\"text\"", 256)]
    [InlineData("{ \"type\": \"text\", \"max\": 12 }", 12)]
    [InlineData("\"code\"", 16)]
    [InlineData("{ \"type\": \"code\", \"example\": \"NTFS\" }", 4)]
    [InlineData("\"count\"", 13)]
    [InlineData("\"number\"", 13)]
    [InlineData("\"ordinal\"", 13)]
    [InlineData("\"percent\"", 5)]
    [InlineData("\"date\"", 10)]
    [InlineData("\"time\"", 11)]
    [InlineData("\"dateTime\"", 22)]
    [InlineData("\"msg\"", 60)]
    [InlineData("{ \"type\": \"msg\", \"example\": \"Yes\" }", 3)]
    public void V09_measures_with_the_longest_sample(string type, int longest)
    {
        int length = "The value is .".Length + longest;
        Passes(With(length));
        Fails("V-09", $"the text has {length} characters with its placeholders at their longest; the most is {length - 1}", With(length - 1));

        string With(int max) => $$"""{ "text": "The value is {value}.", "args": { "value": {{type}} }, "role": "status", "note": "A text of a test.", "max": {{max}} }""";
    }

    [Fact]
    public void V09_length_is_that_of_the_shown_text()
    {
        Passes("""{ "text": "_Save", "role": "button", "note": "A button.", "mnemonics": "dialog.Case", "max": 4 }""");
        Fails("V-09", "the text has 4 characters", """{ "text": "_Save", "role": "button", "note": "A button.", "mnemonics": "dialog.Case", "max": 3 }""");
    }

    [Theory]
    [InlineData("\"size\"", "1,023 bytes")]
    [InlineData("\"rate\"", "1,023 bytes/s")]
    [InlineData("\"duration\"", "59 min 59 s")]
    [InlineData("\"timeLeft\"", "about 59 min 59 s")]
    [InlineData("{ \"type\": \"duration\", \"style\": \"padded\", \"example\": \"1234 min 59 s\" }", "1234 min 59 s")]
    [InlineData("{ \"type\": \"size\", \"example\": \"5 bytes\" }", "1,023 bytes")]
    [InlineData("{ \"type\": \"count\", \"example\": \"12,345,678,901,234\" }", "12,345,678,901,234")]
    [InlineData("\"key\"", "Ctrl+Alt+Shift+Backspace")]
    [InlineData("{ \"type\": \"key\", \"chord\": \"Enter\" }", "Enter")]
    [InlineData("{ \"type\": \"key\", \"chord\": \"Ctrl+Meta+PageUp\" }", "Ctrl+Meta+PgUp")]
    [InlineData("{ \"type\": \"key\", \"chords\": [\"F10\", \"Ctrl+Q\"] }", "F10 or Ctrl+Q")]
    [InlineData("{ \"type\": \"key\", \"chords\": [\"F8\", \"PageUp\", \"D\", \"Ctrl+D\"] }", "F8, PgUp, D, or Ctrl+D")]
    [InlineData("{ \"type\": \"command\", \"id\": \"file.copy\" }", "Ctrl+Shift+F12")]
    [InlineData("{ \"type\": \"command\", \"id\": \"file.copy\", \"example\": \"F5\" }", "F5")]
    public void V09_measures_with_the_units_and_the_key_names(string type, string longest)
    {
        _repository.AddUnitsAndLists();
        int length = "The value is .".Length + longest.Length;
        Passes(With(length));
        Fails("V-09", $"the text has {length} characters with its placeholders at their longest; the most is {length - 1}", With(length - 1));

        string With(int max) => $$"""{ "text": "The value is {value}.", "args": { "value": {{type}} }, "role": "report", "note": "A text of a test.", "max": {{max}} }""";
    }

    /// <summary>The product's catalogs have these texts. A repository without them can say nothing about the length.</summary>
    [Theory]
    [InlineData("\"size\"")]
    [InlineData("\"rate\"")]
    [InlineData("\"duration\"")]
    [InlineData("\"timeLeft\"")]
    [InlineData("{ \"type\": \"key\", \"chords\": [\"F10\", \"Ctrl+Q\"] }")]
    public void V09_value_without_its_texts_is_not_measured(string type) =>
        Passes($$"""{ "text": "The one value is {value}.", "args": { "value": {{type}} }, "role": "status", "max": 1 }""");

    /// <summary>One message serves every confirmation, so the longest of the words counts, not the one of the example.</summary>
    [Fact]
    public void V09_word_that_people_type_is_the_longest_one()
    {
        foreach (var (example, longest) in new[] { ("delete", "move and replace".Length), ("deleted", "deleted".Length) })
        {
            int length = "Type , then go on".Length + longest;
            Assert.Empty(With(length));
            Assert.Contains($"the text has {length} characters", Assert.Single(With(length - 1)).Message, StringComparison.Ordinal);

            IReadOnlyList<ReportedFinding> With(int max)
            {
                _repository.WriteMessages($$"""
                    "Case": { "text": "Type {word}, then go on", "args": { "word": { "type": "msg", "example": "{{example}}" } }, "role": "hint", "note": "A hint.", "max": {{max}} }
                    """, "FileCat.Terminal", "src/FileCat.Terminal/Messages", "Rows");
                return _repository.Validate().Findings;
            }
        }
    }

    /// <summary>The tool measures a key by the name that the product shows for it, in the place and on the system where that is longest.</summary>
    [Fact]
    public void V09_key_names_are_those_of_the_product()
    {
        // A name that a language does not give is the product's English one.
        var tables = JsonNode.Parse(File.ReadAllText(_repository.Full(FixtureRepository.KeyNames)))!;
        tables["tables"]!["en"] = JsonNode.Parse(File.ReadAllText(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory)!, FixtureRepository.KeyNames)))!["tables"]!["en"]!.DeepClone();
        _repository.Write(FixtureRepository.KeyNames, tables.ToJsonString());

        var catalogs = new FixtureCatalogs(_repository);
        var languages = catalogs.Set.Languages!.Languages;
        var keys = languages.SelectMany(l => catalogs.Set.KeyNames!.Find(l.KeyNames)!).Select(k => k.Key).Except(KeyNameTables.Modifiers).Append("F5").ToList();
        Assert.True(keys.Count > 30, string.Join(", ", keys));
        foreach (var language in languages)
        {
            var samples = new Samples(catalogs.Set, language);
            foreach (var (component, role, use) in new[] { ("FileCat.Core", "status", KeyNameUse.Display), ("FileCat.Core", "announcement", KeyNameUse.Spoken), ("FileCat.Terminal", "hint", KeyNameUse.Terminal) })
                foreach (string key in keys)
                {
                    string chord = "Ctrl+Meta+" + key;
                    var longest = Enum.GetValues<HostSystem>().Select(s => KeyNames.Display(KeyNames.Chord(chord), catalogs.Language(language.Id), use, s).Length).Max();
                    Assert.Equal((language.Id, use, chord, longest), (language.Id, use, chord, samples.Longest(Message(component, role), Key(chord))!.Length));
                }
        }

        static Placeholder Key(string chord) => new() { Name = "key", Kind = PlaceholderKind.Key, Offset = 0, Chords = [chord] };

        SourceMessage Message(string component, string role) =>
            new() { Catalog = new SourceCatalog { Source = catalogs.Set.Catalogs[0].Source, Component = component, Area = "Sample" }, Name = "Case", Offset = 0, Role = role };
    }

    [Fact]
    public void V17_closed_list_of_source_style_checks()
    {
        foreach (var (text, words) in new[]
        {
            ("Deleted the {count} item(s) now", "“(s)”"),
            ("Deleted the {count} box(es) now", "“(es)”"),
            ("Delete the {count} files and/or folders", "“and/or”"),
            ("Delete {count} files, e.g. the old ones", "“e.g.”"),
            ("Delete {count} files, I.e. all of them", "“I.e.”"),
            ("Delete {count} files, folders, etc. at once", "“etc.”"),
            ("Deleted {count} files,, and more", "“,,”"),
            ("Deleted {count} files;; and more", "“;;”"),
            ("Deleted {count} files and more!!", "“!!”"),
            ("Delete {count} files and more??", "“??”"),
            ("Deleted {count} files and more..", "two periods"),
            ("Deleting {count} files and more...", "write “…”"),
        }) Fails("V-17", words, Text(text, args: "count: count"));

        foreach (string text in new[] { "Copied /etc. Go to .. or to “..” now", "..", "Use std::vector and a :: b instead", "Delete the brand/orange (S) files…" })
            Passes(Text(text));
    }

    [Fact]
    public void V17_note_is_present_where_it_is_required()
    {
        Passes("""{ "text": "The folder is gone.", "role": "status" }""");
        Fails("V-17", "fewer than 4 words", """{ "text": "The folder is {name}", "args": { "name": "name" }, "role": "label" }""");
        Fails("V-17", "fewer than 4 words", """{ "text": "The folder is", "role": "label", "note": " " }""");
        Fails("V-17", "the placeholder {reason}", """{ "text": "The folder is gone: {reason}", "args": { "reason": "text" }, "role": "status" }""");
        Fails("V-17", "the placeholder {code}", """{ "text": "The folder is gone: {code}", "args": { "code": "code" }, "role": "status" }""");
        Fails("V-17", "the placeholder {list}", """{ "text": "The folder is gone: {list}", "args": { "list": "msg" }, "role": "status" }""");
        Fails("V-17", "starts with a lower-case letter", """{ "text": "the folder is gone", "role": "label" }""");

        // The longest text of a message counts.
        Passes("""{ "text": { "one": "{count} item", "other": "All {count} items are gone" }, "args": { "count": "count" }, "plural": "count", "role": "label" }""");
        Fails("V-17", "fewer than 4 words", """{ "text": { "one": "{count} item", "other": "All {count} items" }, "args": { "count": "count" }, "plural": "count", "role": "label" }""");
    }

    [Fact]
    public void V17_lower_case_start_is_a_warning()
    {
        foreach (string role in CatalogSchema.SentenceRoles) Fails("V-17", "starts with a lower-case letter", Text("the folder is gone now", role), level: "warning");
        foreach (string role in CatalogSchema.Roles.Except(CatalogSchema.SentenceRoles).Except(["typedWord"])) Passes(Text("the folder is gone now", role));
        Passes(Text("{name} is gone now, it seems", "status", "name: name"));
        Passes(Text("filecat-tui is gone now, it seems", "status")); // a do-not-translate term of the fixture
        Fails("V-17", "starts with a lower-case letter", Text("filecat-tuition is gone now", "status"), level: "warning");
    }

    [Fact]
    public void V17_quoted_message_stands_in_the_text()
    {
        const string quotes = "\"role\": \"question\", \"quotes\": [\"Core.Every.AskReplace\"]"; // whose text is "_Replace…"
        Passes($$"""{ "text": "Choose Replace to go on.", {{quotes}} }""");
        Fails("V-17", "does not contain that of Core.Every.AskReplace, which it quotes: “Replace”", $$"""{ "text": "Choose Overwrite to go on.", {{quotes}} }""");
        Fails("V-17", "quotes Core.Every.Nothing, which is no message", """{ "text": "Choose Replace to go on.", "role": "question", "quotes": ["Core.Every.Nothing"] }""");
        Passes($$"""{ "fit": ["Choose Replace to go on.", "Go on now?"], {{quotes}} }""");
        Fails("V-17", "Core.Sample.Case#other: the text does not contain",
            $$"""{ "text": { "one": "Replace {count} item right now?", "other": "Overwrite {count} items right now?" }, "args": { "count": "count" }, "plural": "count", {{quotes}} }""");
    }

    [Theory]
    [InlineData("value: { \"type\": \"msg\", \"phrase\": \"counted\" }", true)]
    [InlineData("value: { \"type\": \"duration\", \"style\": \"long\" }", true)]
    [InlineData("value: duration", false)]
    [InlineData("value: msg", false)]
    public void V17_finished_phrase_keeps_its_place(string arg, bool isPhrase)
    {
        foreach (string text in new[] { "{value} went by just now", "It took this long: {value}", "Finished (in the end, {value}) just now" }) Passes(Text(text, "status", arg));
        foreach (string text in new[] { "Finished after {value} just now", "Finished (at last) after {value}" })
        {
            if (isPhrase) Fails("V-17", "{value} is a finished phrase", Text(text, "status", arg));
            else Passes(Text(text, "status", arg));
        }
    }

    [Theory]
    [InlineData("\"delete\"", "\"erase\"")]
    [InlineData("\"PLAIN\"", "\"plain\"")]
    [InlineData("\"move and replace\"", "\"move and swap\"")]
    public void V18_words_of_the_action_table_are_fixed(string word, string wrong)
    {
        const string session = "src/FileCat.Terminal/Messages/Session.messages.json";
        var (findings, line) = _repository.Try(session, word, wrong);

        var finding = Assert.Single(findings);
        Assert.Equal((session, line, "error", "V-18"), (finding.File, finding.Line, finding.Level, finding.Rule));
        Assert.Contains($"the word is “{word.Trim('"')}” in English, not “{wrong.Trim('"')}”", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V18_letters_come_from_typedLetters()
    {
        foreach (string word in new[] { "yes", "abcdefghijkl" }) Passes(Text(word, "typedWord"));
        foreach (string word in new[] { "no", "abcdefghijklm", "Yes", "yes now", "naïve", "abc1" })
            Fails("V-18", $"“{word}” is no word of 3 to 12 lower-case letters", Text(word, "typedWord"));

        const string english = "\"state\": \"source\", \"match\": [\"en\"], \"keyNames\": \"en\", \"accessKeys\": \"letter\",\n      \"typedLetters\": \"abcdefghijklmnopqrstuvwx";
        _repository.Change(FixtureRepository.Languages, english + "yz\"", english + "ï\"");
        Passes(Text("naïve", "typedWord"));
        Fails("V-18", "“yes”", Text("yes", "typedWord"));
    }

    [Fact]
    public void V18_one_word_confirms_one_action()
    {
        _repository.WriteMessages("""
            "Sure": { "text": "sure", "role": "typedWord", "note": "A word that confirms." },
            "Agreed": { "text": "sure", "role": "typedWord", "note": "A word that confirms something else." }
            """);
        var finding = Assert.Single(_repository.Validate().Findings);

        Assert.Equal((6, "V-18"), (finding.Line, finding.Rule));
        Assert.Contains("“sure” confirms Core.Sample.Sure too", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V20_proposed_name_is_a_valid_file_name()
    {
        const string name = """name: { "type": "name", "max": 100 }""";
        foreach (string text in new[] { "New folder", "Console", "COM10", "LPT" }) Passes(Text(text, "proposedName"));
        Passes(Text("{name} - copy", "proposedName", name));
        Passes(Text("Page {number}", "proposedName", "number: number"));

        foreach (var (text, words) in new[]
        {
            ("Copies/{name}", "holds “/”"), ("What? {name}", "holds “?”"), ("a|b {name}", "holds “|”"), ("{name}\nof two", "holds a control character"),
            (".hidden {name}", "starts or ends with a space or a period"), ("{name}.", "starts or ends with a space or a period"),
        }) Fails("V-20", words, Text(text, "proposedName", name));
        foreach (string device in new[] { "CON", "nul.txt", "Com1", "LPT9.tar.gz", "COM¹", "aux .txt" }) Fails("V-20", "is a device name of Windows", Text(device, "proposedName"));

        Fails("V-20", "holds “/”", Text("Report of {day}", "proposedName", "day: date"));
        Fails("V-20", "holds “:”", Text("Report of {moment}", "proposedName", "moment: time"));
        Passes(Text("Report of {name}", "proposedName", """name: { "type": "name", "max": 110 }"""));
        Fails("V-20", "has 121 characters", Text("Report of {name}", "proposedName", """name: { "type": "name", "max": 111 }"""));
    }
}
