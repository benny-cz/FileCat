using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>An installer language: Inno Setup's name for it, and its messages file.</summary>
internal sealed record InnoLanguage(string Name, string File);

/// <summary>The marks and letters that the rules about typography and access keys use.</summary>
internal sealed record Typography
{
    /// <summary>The opening and the closing mark around a name; none when the entry gives none.</summary>
    public IReadOnlyList<string> Quotes { get; init; } = [];

    public IReadOnlyList<string> QuotesAlso { get; init; } = [];
    public bool ForbidsAsciiApostrophe { get; init; }
    public bool InvertedMarks { get; init; }
    public string ClauseDash { get; init; } = "";
    public string SpaceBefore { get; init; } = "";
    public string OneLetterWords { get; init; } = "";
    public bool NoPoints { get; init; }
    public string AccessKeyAvoid { get; init; } = "";
    public string AccessKeyLast { get; init; } = "";
}

/// <summary>One entry of the registration list; <c>CATALOG_FORMAT.md</c> §7.1 says what each field means.</summary>
internal sealed record Language
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Endonym { get; init; } = "";
    public bool RightToLeft { get; init; }
    public string Script { get; init; } = "";
    public IReadOnlyList<string> Plural { get; init; } = [];
    public string PluralRule { get; init; } = "";
    public string PoPluralForms { get; init; } = "";
    public LanguageState State { get; init; }
    public bool Enabled { get; init; }

    /// <summary><c>expand</c>, <c>wide</c> or <c>mirror</c>: the tool makes the language's texts. Null for every other language.</summary>
    public string? Pseudo { get; init; }

    public IReadOnlyList<string> Match { get; init; } = [];
    public IReadOnlyList<string> Exclude { get; init; } = [];
    public string KeyNames { get; init; } = "";

    /// <summary>An access key is a Latin capital in parentheses after the text, not a letter of the text.</summary>
    public bool LatinAccessKeys { get; init; }

    /// <summary>The Latin letter on the key of each letter of the language's standard keyboard layout.</summary>
    public IReadOnlyList<KeyValuePair<char, char>> LayoutTwins { get; init; } = [];

    /// <summary>The letters a typed confirmation word may hold; empty for a language that keeps the English words.</summary>
    public string TypedLetters { get; init; } = "";

    public string Sample { get; init; } = "";
    public bool HanSpacing { get; init; }
    public bool ApostropheBreaks { get; init; }
    public IReadOnlyList<string> Abbreviations { get; init; } = [];
    public IReadOnlyList<string> Reviewers { get; init; } = [];
    public Typography Typography { get; init; } = new();
    public string? Windows { get; init; }
    public IReadOnlyList<string> Posix { get; init; } = [];
    public string? Apple { get; init; }
    public InnoLanguage? Inno { get; init; }

    /// <summary>The kinds of platform file that may carry the language.</summary>
    public IReadOnlyList<string> Admit { get; init; } = [];
}

/// <summary>
/// Reads the registration list, <c>lang/languages.json</c>, and applies its rules, which are a part of V-02. A language with
/// an error is kept as far as it can be read.
/// </summary>
internal sealed partial class LanguageList
{
    private const string Rule = "V-02";
    private const string English = "en";
    private const string Latin = "Latn";
    private static readonly string[] States = ["source", "preview", "reviewed", "test"];
    private static readonly string[] ScriptCodes = [Latin, "Cyrl", "Grek", "Hebr", "Hans"];
    private static readonly string[] PseudoKinds = ["expand", "wide", "mirror"];
    private static readonly string[] AdmitKinds = ["installer", "desktopEntry", "appstream", "policy", "winget"];
    private static readonly string[] NotForTest = ["windows", "posix", "apple", "inno", "admit"];

    private readonly Repository _repository;
    private readonly CldrPlurals? _cldr;
    private readonly KeyNameTables? _keyNames;
    private readonly SourceText _source;
    private readonly Findings _findings;
    private readonly Dictionary<string, string> _matched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<char, (char Letter, string Language)> _twins = [];
    private readonly List<(JsonValue Value, Language Language)> _entries = [];

    private LanguageList(Repository repository, CldrPlurals? cldr, KeyNameTables? keyNames, SourceText source, Findings findings) =>
        (_repository, _cldr, _keyNames, _source, _findings) = (repository, cldr, keyNames, source, findings);

    /// <summary>In the file's order, which is the order of the language list people see.</summary>
    public IReadOnlyList<Language> Languages => [.. _entries.Select(e => e.Language)];

    /// <summary>The language that the source catalogs are written in.</summary>
    public Language Source => Languages.FirstOrDefault(l => l.State == LanguageState.Source) ?? new Language { Id = English };

    public Language? Find(string id) => Languages.FirstOrDefault(l => l.Id == id);

    /// <param name="cldr">Null leaves out the rules that need the CLDR file, which has its own finding then.</param>
    /// <param name="keyNames">Null does the same for the key-name tables.</param>
    public static LanguageList? Read(Repository repository, CldrPlurals? cldr, KeyNameTables? keyNames, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.Languages, findings);
        if (source is null || root is null) return null;
        var list = new LanguageList(repository, cldr, keyNames, source, findings);
        list.Read(root);
        return list;
    }

    /// <summary>
    /// Proves that each language's <c>poPluralForms</c> chooses as its plural rule does. This takes a noticeable time, so not
    /// every reader of the list does it.
    /// </summary>
    public void CheckPluralForms()
    {
        foreach (var (value, language) in _entries)
            if (value["poPluralForms"] is { Kind: JsonKind.String } forms && _cldr?.Rules(language.PluralRule) is { } rules
                && PluralForms.Problem(language.PoPluralForms, rules) is { } problem)
                Error(forms, $"“poPluralForms” of {language.Id}: {problem}");
    }

    private void Read(JsonValue root)
    {
        var fields = new Fields(root, "the registration list", _source, _findings);
        string? version = fields.Text("cldr", required: true);
        if (version is not null && _cldr is not null && version != _cldr.Version)
            Error(root["cldr"]!, $"“cldr” is {Findings.Quote(version)}, but {Repository.PluralRules} is version {Findings.Quote(_cldr.Version)}");
        if (fields.Text("source", required: true) is { } sourceId && sourceId != English)
            Error(root["source"]!, $"“source” is {Findings.Quote(sourceId)}; the source language is {English}");
        var entries = fields.List("languages", required: true)?.Items ?? [];
        fields.Done();

        foreach (var entry in entries)
            if (ReadLanguage(entry) is { } language) _entries.Add((entry, language));

        var sources = Languages.Where(l => l.State == LanguageState.Source).Select(l => l.Id).ToList();
        if (sources is not [English])
            Error(root, $"exactly one language has the state “source”, and it is {English}; here: {(sources.Count == 0 ? "none" : string.Join(", ", sources))}");
        foreach (string folder in _repository.FoldersIn("lang"))
            if (Find(folder) is null) _findings.Error($"lang/{folder}", Rule, $"the folder has no entry in {Repository.Languages}; a language's files arrive with its registration");
    }

    private Language? ReadLanguage(JsonValue value)
    {
        string id = value["id"] is { Kind: JsonKind.String } text ? text.Text : "";
        var fields = new Fields(value, id.Length == 0 ? "a language" : $"the language {id}", _source, _findings);
        if (!fields.IsObject) return null;
        fields.Text("id", required: true);
        if (id.Length > 0 && (!IdPattern.IsMatch(id) || !LanguageTag.IsWellFormed(id))) Error(value["id"]!, $"{Findings.Quote(id)} is no language ID");
        if (_entries.Any(e => string.Equals(e.Language.Id, id, StringComparison.OrdinalIgnoreCase))) Error(value["id"]!, $"the language {id} stands twice in the list");

        string state = fields.Choice("state", States, required: true) ?? "";
        bool test = state == "test";
        var language = new Language
        {
            Id = id,
            Name = Words(fields, value, "name"),
            Endonym = Words(fields, value, "endonym"),
            RightToLeft = fields.Choice("direction", ["ltr", "rtl"], required: true) == "rtl",
            Script = fields.Choice("script", ScriptCodes, required: true) ?? "",
            Plural = Texts(fields.Texts("plural", required: true)),
            PluralRule = fields.Text("pluralRule", required: true) ?? "",
            PoPluralForms = fields.Text("poPluralForms", required: true) ?? "",
            State = Array.IndexOf(States, state) is >= 0 and var known ? (LanguageState)known : LanguageState.Preview,
            Enabled = fields.Boolean("enabled", required: !test) ?? false,
            Pseudo = fields.Choice("pseudo", PseudoKinds),
            Match = Tags(fields.Texts("match", required: true)),
            Exclude = Tags(fields.Texts("exclude")),
            KeyNames = fields.Text("keyNames", required: true) ?? "",
            LatinAccessKeys = fields.Choice("accessKeys", ["letter", "latinInParentheses"], required: true) == "latinInParentheses",
            LayoutTwins = Twins(fields.Object("layoutTwins"), id),
            TypedLetters = Letters(fields, value, "typedLetters"),
            Sample = fields.Text("sample") ?? "",
            HanSpacing = fields.Boolean("hanSpacing") ?? false,
            ApostropheBreaks = fields.Choice("apostrophe", ["break"]) is not null,
            Abbreviations = Texts(fields.Texts("abbreviations")),
            Reviewers = Texts(fields.Texts("reviewers")),
            Typography = ReadTypography(fields.Object("typography"), id),
            Windows = Tag(fields, value, "windows", required: !test),
            Posix = Texts(fields.Texts("posix", required: !test)),
            Apple = Tag(fields, value, "apple", required: !test),
            Inno = Inno(fields.Object("inno"), id),
            Admit = Texts(fields.Texts("admit")),
        };
        fields.Done();

        CheckPlural(value, language);
        if (_keyNames is not null && language.KeyNames.Length > 0 && _keyNames.Find(language.KeyNames) is null)
            Error(value["keyNames"]!, $"{Repository.KeyNames} has no table {Findings.Quote(language.KeyNames)}");
        CheckSample(value, language);
        CheckPlatformNames(value, language);
        foreach (string tag in language.Match)
            if (!_matched.TryAdd(tag, id)) Error(value["match"]!, $"the tag {tag} selects {_matched[tag]} and {id}");
        if (test) CheckTestLanguage(value, language);
        else if (language.Pseudo is not null) Error(value["pseudo"]!, $"{id} has “pseudo”, which only a language of the state “test” has");
        return language;
    }

    private void CheckPlural(JsonValue value, Language language)
    {
        if (_cldr is null || language.PluralRule.Length == 0) return;
        if (_cldr.Rules(language.PluralRule) is not { } rules)
        {
            Error(value["pluralRule"]!, $"CLDR has no plural rules for {Findings.Quote(language.PluralRule)}");
            return;
        }
        var reached = CldrPlurals.WithIntegers(rules).Select(r => r.Category).ToList();
        if (value["plural"] is { } plural && !language.Plural.SequenceEqual(reached))
            Error(plural, $"whole numbers reach the categories {string.Join(", ", reached)} under the rules of {language.PluralRule}, in this order");
    }

    // The font check draws the sample, so a sample in another script would prove nothing. Every font has Latin letters.
    private void CheckSample(JsonValue value, Language language)
    {
        if (language.Script.Length == 0) return;
        var sample = value["sample"];
        if (language.Script == Latin)
        {
            if (sample is not null) Error(sample, $"{language.Id} is written in Latin letters and has no “sample”");
        }
        else if (sample is null) Error(value, $"{language.Id} has no “sample”");
        else if (language.Sample.Length == 0 || !language.Sample.EnumerateRunes().All(r => Scripts.Of(r) == Scripts.Of(language.Script)))
            Error(sample, $"the sample {Findings.Quote(language.Sample)} is not written in the script {language.Script}");
    }

    private void CheckPlatformNames(JsonValue value, Language language)
    {
        foreach (string name in language.Posix)
            if (!PosixPattern.IsMatch(name)) Error(value["posix"]!, $"{Findings.Quote(name)} is no POSIX locale name");
        var admitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (string kind in language.Admit)
        {
            if (!AdmitKinds.Contains(kind)) Error(value["admit"]!, $"{Findings.Quote(kind)} is no value of “admit”: {string.Join(", ", AdmitKinds)}");
            if (!admitted.Add(kind)) Error(value["admit"]!, $"“admit” lists {kind} twice");
        }
    }

    private void CheckTestLanguage(JsonValue value, Language language)
    {
        if (language.Pseudo is null && !_repository.FoldersIn("lang").Contains(language.Id))
            Error(value, $"the test language {language.Id} has neither “pseudo” nor a folder under lang/");
        if (language.Match.Count > 0) Error(value["match"]!, $"the test language {language.Id} has a “match” entry; no system selects it");
        foreach (string name in NotForTest)
            if (value[name] is { } found) Error(found, $"the test language {language.Id} has {Findings.Quote(name)}");
    }

    private InnoLanguage? Inno(JsonValue? value, string id)
    {
        if (value is null) return null;
        var fields = new Fields(value, $"“inno” of {id}", _source, _findings);
        string? name = fields.Text("name", required: true), file = fields.Text("file", required: true);
        fields.Done();
        if (name is null || file is null) return null;
        if (!InnoNamePattern.IsMatch(name)) Error(value["name"]!, $"{Findings.Quote(name)} is no Inno Setup language name: letters, digits and underscores");
        if (!file.StartsWith("compiler:", StringComparison.Ordinal))
        {
            string folder = $"lang/{id}/inno/";
            if (!file.StartsWith(folder, StringComparison.Ordinal) || file.Contains("..", StringComparison.Ordinal))
                Error(value["file"]!, $"{Findings.Quote(file)} is neither a file of the compiler (compiler:…) nor one under {folder}");
            else if (!_repository.Has(file)) Error(value["file"]!, $"the file {file} is missing");
        }
        return new InnoLanguage(name, file);
    }

    private IReadOnlyList<KeyValuePair<char, char>> Twins(JsonValue? value, string id)
    {
        var twins = new List<KeyValuePair<char, char>>();
        foreach (var member in value?.Members ?? [])
        {
            if (member.Name.Length != 1 || char.IsAscii(member.Name[0]) || member.Value.Kind != JsonKind.String
                || member.Value.Text.Length != 1 || !char.IsAsciiLetterLower(member.Value.Text[0]))
            {
                Error(member.Value, $"“layoutTwins” of {id} maps one character outside ASCII to one of a to z, not {Findings.Quote(member.Name)} to {Findings.Quote(member.Value.Text)}");
                continue;
            }
            char typed = member.Name[0], letter = member.Value.Text[0];
            twins.Add(new(typed, letter));
            if (!_twins.TryAdd(typed, (letter, id)) && _twins[typed].Letter != letter)
                _findings.Warning(_source, member.Offset, Rule, $"{typed} types {letter} in {id} and {_twins[typed].Letter} in {_twins[typed].Language}");
        }
        return twins;
    }

    private Typography ReadTypography(JsonValue? value, string id)
    {
        if (value is null) return new Typography();
        var fields = new Fields(value, $"“typography” of {id}", _source, _findings);
        var typography = new Typography
        {
            Quotes = Pair("quotes"),
            QuotesAlso = Pair("quotesAlso"),
            ForbidsAsciiApostrophe = fields.Choice("asciiApostrophe", ["forbidden"]) is not null,
            InvertedMarks = fields.Boolean("invertedMarks") ?? false,
            ClauseDash = fields.Text("clauseDash") ?? "",
            SpaceBefore = fields.Text("spaceBefore") ?? "",
            OneLetterWords = fields.Text("oneLetterWords") ?? "",
            NoPoints = fields.Boolean("noPoints") ?? false,
            AccessKeyAvoid = fields.Text("accessKeyAvoid") ?? "",
            AccessKeyLast = fields.Text("accessKeyLast") ?? "",
        };
        fields.Done();
        return typography;

        IReadOnlyList<string> Pair(string name)
        {
            var marks = Texts(fields.Texts(name));
            if (value[name] is { Kind: JsonKind.Array } list && marks.Count != 2) Error(list, $"{Findings.Quote(name)} of {id} is a list of two marks, the opening and the closing one");
            return marks;
        }
    }

    private string Words(Fields fields, JsonValue value, string name)
    {
        string text = fields.Text(name, required: true) ?? "";
        if (value[name] is { Kind: JsonKind.String } found && string.IsNullOrWhiteSpace(text)) Error(found, $"{Findings.Quote(name)} is empty");
        return text;
    }

    private string Letters(Fields fields, JsonValue value, string name)
    {
        string letters = fields.Text(name) ?? "";
        var seen = new HashSet<Rune>();
        foreach (var letter in letters.EnumerateRunes())
        {
            if (!Rune.IsLetter(letter)) Error(value[name]!, $"{Findings.Quote(name)} holds {Findings.Quote(letter.ToString())}, which is no letter");
            if (!seen.Add(letter)) Error(value[name]!, $"{Findings.Quote(name)} holds {letter} twice");
        }
        return letters;
    }

    private string? Tag(Fields fields, JsonValue value, string name, bool required)
    {
        string? tag = fields.Text(name, required);
        if (tag is not null && !LanguageTag.IsWellFormed(tag)) Error(value[name]!, $"{Findings.Quote(tag)} is no language tag");
        return tag;
    }

    private IReadOnlyList<string> Tags(IReadOnlyList<Located>? tags)
    {
        foreach (var tag in tags ?? [])
            if (!LanguageTag.IsWellFormed(tag.Text)) _findings.Error(_source, tag.Offset, Rule, $"{Findings.Quote(tag.Text)} is no language tag");
        return Texts(tags);
    }

    private static IReadOnlyList<string> Texts(IReadOnlyList<Located>? texts) => [.. (texts ?? []).Select(t => t.Text)];

    private void Error(JsonValue at, string message) => _findings.Error(_source, at.Offset, Rule, message);

    [GeneratedRegex(@"^[A-Za-z0-9-]{2,24}\z")]
    private static partial Regex IdPattern { get; }

    [GeneratedRegex(@"^[a-z]{2,3}(_[A-Z]{2})?(@[a-z]+)?\z")]
    private static partial Regex PosixPattern { get; }

    [GeneratedRegex(@"^[A-Za-z0-9_]+\z")]
    private static partial Regex InnoNamePattern { get; }
}
