extern alias tool;

using System.Security.Cryptography;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The data files that the tool reads beside the catalogs: the CLDR rules, the registration list and the names of the keys.</summary>
public sealed class ToolDataTests : IDisposable
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");
    private readonly FixtureRepository _repository = new();

    public void Dispose() => _repository.Dispose();

    [Theory]
    [InlineData("eng/localization/cldr/plurals.json", 76_770, "166cc4c4d7f45a3888c781e4e48974aab40f50bd42e592eacdcc79419f280353")]
    [InlineData("licenses/cldr/LICENSE", 3_193, "65eb33419e22a297550a811b5b535f5e532f9a7e0114b516c0ea18afd53c3804")]
    public void Cldr_file_has_the_recorded_hash(string path, int length, string hash)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Root, path));

        Assert.Equal(length, bytes.Length);
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Contains(hash, File.ReadAllText(Path.Combine(Root, "licenses/cldr/README.md")), StringComparison.Ordinal);
    }

    /// <summary>The repository's own files, not those of a fixture.</summary>
    [Fact]
    public void Repository_passes_its_own_rules()
    {
        var run = FixtureRepository.Run("validate", "--root", Root);

        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output));
    }

    /// <summary>One change of the fixture's list per rule of <c>CATALOG_FORMAT.md</c> §7.1; the finding stands in the changed line.</summary>
    [Theory]
    [InlineData("\"cldr\": \"49\"", "\"cldr\": \"48\"", "“cldr” is “48”, but eng/localization/cldr/plurals.json is version “49”")]
    [InlineData("\"source\": \"en\"", "\"source\": \"de\"", "the source language is en")]
    [InlineData("\"name\": \"German\", ", "", "the language de has no “name”")]
    [InlineData("\"name\": \"German\"", "\"name\": 7", "“name” of the language de is not a string")]
    [InlineData("\"name\": \"German\"", "\"name\": \" \"", "“name” is empty")]
    [InlineData("\"name\": \"German\"", "\"name\": \"German\", \"colour\": \"red\"", "the language de has the unknown member “colour”")]
    [InlineData("\"id\": \"de\"", "\"id\": \"d!\"", "“d!” is no language ID")]
    [InlineData("\"id\": \"de\"", "\"id\": \"abcdefgh-abcdefgh-abcdefgh\"", "is no language ID")]
    [InlineData("\"id\": \"sk\"", "\"id\": \"CS\"", "the language CS stands twice in the list")]
    [InlineData("\"endonym\": \"עברית\", \"direction\": \"rtl\"", "\"endonym\": \"עברית\", \"direction\": \"up\"", "“up” is no value of “direction”")]
    [InlineData("\"pluralRule\": \"de\"", "\"pluralRule\": \"xx\"", "CLDR has no plural rules for “xx”")]
    [InlineData("\"plural\": [\"one\", \"few\", \"other\"], \"pluralRule\": \"cs\"", "\"plural\": [\"one\", \"few\", \"many\", \"other\"], \"pluralRule\": \"cs\"",
        "whole numbers reach the categories one, few, other under the rules of cs, in this order")]
    [InlineData("\"plural\": [\"one\", \"few\", \"other\"], \"pluralRule\": \"cs\"", "\"plural\": [\"few\", \"one\", \"other\"], \"pluralRule\": \"cs\"", "in this order")]
    [InlineData("\"state\": \"preview\", \"enabled\": false, \"match\": [\"de\"]", "\"state\": \"ready\", \"enabled\": false, \"match\": [\"de\"]", "“ready” is no value of “state”")]
    [InlineData("\"match\": [\"de\"]", "\"match\": [\"de\"], \"pseudo\": \"expand\"", "de has “pseudo”, which only a language of the state “test” has")]
    [InlineData("\"match\": [\"de\"]", "\"match\": [\"d\"]", "“d” is no language tag")]
    [InlineData("\"exclude\": [\"zh-Hant\"", "\"exclude\": [\"zh_Hant\"", "“zh_Hant” is no language tag")]
    [InlineData("\"match\": [\"sk\"]", "\"match\": [\"sk\", \"CS\"]", "the tag CS selects cs and sk")]
    [InlineData("\"windows\": \"de-DE\"", "\"windows\": \"de_DE\"", "“de_DE” is no language tag")]
    [InlineData("\"keyNames\": \"de\", \"accessKeys\": \"letter\"", "\"keyNames\": \"de\", \"accessKeys\": \"digit\"", "“digit” is no value of “accessKeys”")]
    [InlineData("xyzäöüß\"", "xyzäöüß1\"", "“typedLetters” holds “1”, which is no letter")]
    [InlineData("xyzäöüß\"", "xyzäöüßa\"", "“typedLetters” holds a twice")]
    [InlineData("\"asciiApostrophe\": \"forbidden\", \"accessKeyLast\": \"äöüß\"", "\"asciiApostrophe\": \"allowed\", \"accessKeyLast\": \"äöüß\"", "“allowed” is no value of “asciiApostrophe”")]
    [InlineData("\"quotes\": [\"„\", \"“\"], \"asciiApostrophe\"", "\"quotes\": [\"„\"], \"asciiApostrophe\"", "“quotes” of de is a list of two marks")]
    [InlineData("\"ы\": \"s\"", "\"y\": \"s\"", "maps one character outside ASCII to one of a to z, not “y” to “s”")]
    [InlineData("\"ы\": \"s\"", "\"ы\": \"S\"", "not “ы” to “S”")]
    [InlineData("\"pseudo\": \"mirror\", \"match\": []", "\"pseudo\": \"mirror\", \"match\": [\"en-XB\"]", "the test language qps-plocm has a “match” entry")]
    [InlineData("\"pseudo\": \"mirror\"", "\"pseudo\": \"mirror\", \"windows\": \"he-IL\"", "the test language qps-plocm has “windows”")]
    [InlineData("\"pseudo\": \"mirror\"", "\"pseudo\": \"mirror\", \"posix\": [\"he\"]", "the test language qps-plocm has “posix”")]
    [InlineData("\"pseudo\": \"mirror\"", "\"pseudo\": \"mirror\", \"apple\": \"he\"", "the test language qps-plocm has “apple”")]
    [InlineData("\"pseudo\": \"mirror\"", "\"pseudo\": \"mirror\", \"inno\": { \"name\": \"he\", \"file\": \"compiler:Languages/Hebrew.isl\" }", "the test language qps-plocm has “inno”")]
    [InlineData("\"pseudo\": \"mirror\"", "\"pseudo\": \"mirror\", \"admit\": [\"policy\"]", "the test language qps-plocm has “admit”")]
    public void Registration_list_rules(string old, string replacement, string words)
    {
        var (findings, line) = _repository.Try(FixtureRepository.Languages, old, replacement);

        Assert.True(findings.Count == 1, string.Join('\n', findings));
        Assert.Equal((FixtureRepository.Languages, line, "error", "V-02"), (findings[0].File, findings[0].Line, findings[0].Level, findings[0].Rule));
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    /// <summary>The finding stands where the language or the list begins, because nothing in the changed line is wrong.</summary>
    [Theory]
    [InlineData("\"state\": \"source\", \"match\"", "\"state\": \"reviewed\", \"match\"", 1, "exactly one language has the state “source”, and it is en; here: none")]
    [InlineData("\"state\": \"preview\", \"enabled\": false, \"match\": [\"cs\"]", "\"state\": \"source\", \"enabled\": false, \"match\": [\"cs\"]", 1, "here: en, cs")]
    [InlineData("\"enabled\": false, \"match\": [\"cs\"]", "\"match\": [\"cs\"]", 12, "the language cs has no “enabled”")]
    [InlineData("\"windows\": \"cs-CZ\", ", "", 12, "the language cs has no “windows”")]
    public void Registration_list_rules_about_a_whole_entry(string old, string replacement, int line, string words)
    {
        var (findings, _) = _repository.Try(FixtureRepository.Languages, old, replacement);

        Assert.True(findings.Count == 1, string.Join('\n', findings));
        Assert.Equal((FixtureRepository.Languages, line, "error", "V-02"), (findings[0].File, findings[0].Line, findings[0].Level, findings[0].Rule));
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Test_language_has_a_pseudo_kind_or_a_folder()
    {
        const string old = "\"state\": \"test\", \"pseudo\": \"expand\"";
        var (findings, _) = _repository.Try(FixtureRepository.Languages, old, "\"state\": \"test\"");
        Assert.Contains("the test language qps-ploc has neither “pseudo” nor a folder under lang/", Assert.Single(findings).Message, StringComparison.Ordinal);

        // With the folder it is a language like another, whose texts come from its files.
        _repository.Write("lang/qps-ploc/README.md", "");
        var (missing, _) = _repository.Try(FixtureRepository.Languages, old, "\"state\": \"test\"");
        Assert.NotEmpty(missing);
        Assert.All(missing, f => Assert.Equal("V-03", f.Rule));
    }

    [Fact]
    public void Layout_twins_map_a_character_once_and_alike_in_every_language()
    {
        var (twice, line) = _repository.Try(FixtureRepository.Languages, "\"ы\": \"s\"", "\"ы\": \"s\", \"ы\": \"s\"");
        Assert.Equal((line, "error", "V-01"), (Assert.Single(twice).Line, twice[0].Level, twice[0].Rule));

        (var other, line) = _repository.Try(FixtureRepository.Languages, "\"і\": \"s\"", "\"і\": \"s\", \"ы\": \"x\"");
        Assert.Equal((line, "warning", "V-02"), (Assert.Single(other).Line, other[0].Level, other[0].Rule));
        Assert.Contains("ы types x in uk and s in ru", other[0].Message, StringComparison.Ordinal);
    }

    /// <summary>The rules of <c>FORMATTING.md</c> §11.5; the finding stands in the changed line, or where the object begins that has a member too few.</summary>
    [Theory]
    [InlineData("\"version\": 1", "\"version\": 2", "“version” is not a whole number from 1 to 1: 2")]
    [InlineData("\"Alt\": { \"name\": \"Alt\" },\n        \"Shift\"", "\"Shift\"", "“modifiers” of en has no “Alt”")]
    [InlineData("\"Back\": { \"name\": \"Backspace\", \"terminal\": \"Bksp\" }", "\"Back\": { \"terminal\": \"Bksp\" }", "Back of en has no “name”")]
    [InlineData("\"terminal\": \"Bksp\"", "\"tui\": \"Bksp\"", "Back of en has the unknown member “tui”")]
    [InlineData("\"terminal\": \"Bksp\"", "\"terminal\": 7", "“terminal” of Back of en is not a string")]
    [InlineData("\"Back\":", "\"Backspace\":", "“Backspace” is not the name that KeyChord has for a key")]
    [InlineData("\"Back\":", "\"Ctrl\":", "“Ctrl” is not the name that KeyChord has for a key")]
    [InlineData("\"Back\":", "\"Ctrl+Back\":", "“Ctrl+Back” is not the name that KeyChord has for a key")]
    [InlineData("\"Bksp\"", "\"\"", "is no key name: 1 to 24 characters")]
    [InlineData("\"Bksp\"", "\"A name of 25 characters..\"", "is no key name: 1 to 24 characters")]
    [InlineData("\"Bksp\"", "\"Bk\\u0007sp\"", "none of them a control character")]
    [InlineData("\"Bksp\"", "\"Bk+sp\"", "“+” only as the last one")]
    public void Keynames_file_rules(string old, string replacement, string words)
    {
        var (findings, line) = _repository.Try(FixtureRepository.KeyNames, old, replacement);

        Assert.True(findings.Count == 1, string.Join('\n', findings));
        Assert.Equal((FixtureRepository.KeyNames, "error", "V-02"), (findings[0].File, findings[0].Level, findings[0].Rule));
        Assert.InRange(findings[0].Line, line - 2, line);
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Language_needs_its_key_name_table()
    {
        var (findings, line) = _repository.Try(FixtureRepository.Languages, "\"keyNames\": \"de\"", "\"keyNames\": \"at\"");

        Assert.Equal((line, "error", "V-02", "lang/keynames.json has no table “at”"),
            (Assert.Single(findings).Line, findings[0].Level, findings[0].Rule, findings[0].Message));
    }

    /// <summary>The proof over a million numbers finds what no look at the categories would.</summary>
    [Theory]
    [InlineData("\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;\"", "\"nplurals=2; plural=(n != 1);\"", "he: it has 2 forms, but the language has 3 plural categories")]
    [InlineData("\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;\"", "\"nplurals=3; plural=(n == 1) ? 0 : (n == 2 || n == 1000002) ? 1 : 2;\"", "he: it gives 1000002 the form 1, but the language's rule gives it the form 2")]
    [InlineData("\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;\"", "\"nplurals=3; plural=(n == 1) ? 0 : f(n);\"", "“n”, a number or “(” is expected at character 35")]
    [InlineData("\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;\"", "\"nplurals=3; plural=n % 0;\"", "a number above 0 is expected at character 25")]
    [InlineData("\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;\"", "\"nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2\"", "“;” is expected at character 51")]
    public void Plural_forms_agree_with_the_rule(string old, string replacement, string words)
    {
        var (findings, line) = _repository.Try(FixtureRepository.Languages, old, replacement);

        Assert.Equal((line, "error", "V-02"), (Assert.Single(findings).Line, findings[0].Level, findings[0].Rule));
        Assert.Contains(words, findings[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FixtureRepository.Languages)]
    [InlineData(FixtureRepository.KeyNames)]
    [InlineData("lang/glossary.json")]
    [InlineData("eng/localization/parts.json")]
    [InlineData("eng/localization/cldr/plurals.json")]
    public void Missing_file_is_a_finding(string path)
    {
        File.Delete(_repository.Full(path));
        var run = _repository.Validate();

        Assert.Equal(1, run.ExitCode);
        Assert.Equal((path, "error", "V-02", "the file is missing"), (Assert.Single(run.Findings).File, run.Findings[0].Level, run.Findings[0].Rule, run.Findings[0].Message));
    }
}
