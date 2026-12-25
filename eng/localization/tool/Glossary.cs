using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>A name that no translation changes, in its exact spelling.</summary>
internal sealed record FixedTerm(string Text, string? Note);

/// <summary>One approved translation of a term.</summary>
/// <param name="Stem">What a translation is searched for; null for the one that the language's rule makes of the text.</param>
/// <param name="IsShort">The form is for the rows that count cells, and for nothing else.</param>
internal sealed record TermForm(string Text, string? Stem, bool IsVendors, bool IsShort);

/// <summary>A word of FileCat's texts that each language translates in the same way everywhere (<c>GLOSSARY.md</c> §1).</summary>
internal sealed record GlossaryTerm
{
    public required string Id { get; init; }
    public required string English { get; init; }

    /// <summary>Other spellings, and forms that no regular ending makes.</summary>
    public IReadOnlyList<string> EnglishAlso { get; init; } = [];

    /// <summary>Phrases in which the word is another one: "back up" for the command Back.</summary>
    public IReadOnlyList<string> EnglishNot { get; init; } = [];

    public string PartOfSpeech { get; init; } = "";
    public string Note { get; init; } = "";

    /// <summary>The roles whose texts the entry is for; none for all of them.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary><c>windows</c>, <c>macos</c> or <c>linux</c> for a thing that only one system has under this name.</summary>
    public string? Platform { get; init; }

    /// <summary>The approved forms by language, the preferred one first.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<TermForm>> Forms { get; init; } = new Dictionary<string, IReadOnlyList<TermForm>>();
}

/// <summary><c>lang/glossary.json</c>: the names that stay as they are, and the approved translations of the others.</summary>
internal sealed class Glossary
{
    private const string Rule = "V-02";
    private const int Version = 1;
    private const int LargestCut = 9;
    private const int ShortestStem = 3;
    private const char HebrewArticle = 'ה';

    private static readonly string[] Kinds = ["product", "system", "format", "protocol", "technology", "identifier"];
    private static readonly string[] PartsOfSpeech = ["noun", "verb", "adjective", "phrase"];
    private Dictionary<string, int> _cuts = [];

    public static IReadOnlyList<string> Platforms { get; } = ["windows", "macos", "linux"];

    public IReadOnlyList<FixedTerm> DoNotTranslate { get; init; } = [];
    public IReadOnlyList<GlossaryTerm> Terms { get; init; } = [];

    /// <summary>A file with an error is read as far as it goes.</summary>
    /// <param name="languages">The registered languages, each of which needs its length of the stems when there are terms.</param>
    public static Glossary Read(Repository repository, LanguageList? languages, Findings findings)
    {
        var (source, root) = repository.ReadJson(Repository.Glossary, findings);
        if (source is null || root is null) return new Glossary();
        var fields = new Fields(root, "the glossary", source, findings);
        fields.Integer("version", Version, Version, required: true);
        var cuts = Cuts(fields.Object("stemCut", required: true), source, findings);
        var names = (fields.List("doNotTranslate", required: true)?.Items ?? []).Select(e => FixedTermOf(e, source, findings)).OfType<FixedTerm>().ToList();
        var terms = new List<GlossaryTerm>();
        foreach (var entry in fields.List("terms", required: true)?.Items ?? [])
        {
            if (TermOf(entry, source, findings) is not { } term) continue;
            if (terms.Any(t => t.Id == term.Id)) findings.Error(source, entry.Offset, Rule, $"two terms have the ID {Findings.Quote(term.Id)}");
            terms.Add(term);
        }
        fields.Done();
        foreach (var language in terms.Count == 0 ? [] : TranslationSet.Translated(languages).Where(l => !cuts.ContainsKey(l.Id)))
            findings.Error(source, root["stemCut"]?.Offset ?? 0, Rule, $"“stemCut” has no number for the language {language.Id}");
        return new Glossary { DoNotTranslate = names, Terms = terms, _cuts = cuts };
    }

    /// <summary>The text starts with one of the names that stay as they are.</summary>
    public bool StartsWithFixedTerm(string text) => DoNotTranslate.Any(t => text.StartsWith(t.Text, StringComparison.Ordinal) && WholeWords.IsEdge(text, t.Text.Length));

    /// <summary>
    /// What a translation holds that uses a form: the form's own stem, or its longest word without the last letters, which the
    /// language's endings change.
    /// </summary>
    public string StemOf(TermForm form, Language language)
    {
        if (form.Stem is not null) return form.Stem;
        string word = WordsOf(form.Text).DefaultIfEmpty(form.Text).MaxBy(w => w.Length)!;
        if (Scripts.Of(language.Script) == Script.Hebrew && word.Length > ShortestStem && word[0] == HebrewArticle) word = word[1..];
        int kept = Math.Max(Math.Max(word.Length - _cuts.GetValueOrDefault(language.Id), ShortestStem), (word.Length + 1) / 2);
        return word[..Math.Min(kept, word.Length)];
    }

    private static IEnumerable<string> WordsOf(string text)
    {
        var word = new StringBuilder();
        foreach (char c in text)
            if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) word.Append(c);
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        if (word.Length > 0) yield return word.ToString();
    }

    private static Dictionary<string, int> Cuts(JsonValue? value, SourceText source, Findings findings)
    {
        var cuts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (value is null) return cuts;
        var fields = new Fields(value, "“stemCut”", source, findings);
        foreach (var member in value.Members)
        {
            CheckTag(member, source, findings);
            if (fields.Integer(member.Name, 0, LargestCut) is { } cut) cuts[member.Name] = cut;
        }
        return cuts;
    }

    private static FixedTerm? FixedTermOf(JsonValue entry, SourceText source, Findings findings)
    {
        var fields = new Fields(entry, "a do-not-translate term", source, findings);
        string? text = fields.Text("term", required: true);
        fields.Choice("kind", Kinds, required: true);
        string? note = fields.Text("note");
        fields.Done();
        return string.IsNullOrEmpty(text) ? null : new FixedTerm(text, note);
    }

    private static GlossaryTerm? TermOf(JsonValue entry, SourceText source, Findings findings)
    {
        var fields = new Fields(entry, "a term", source, findings);
        string? id = fields.Text("id", required: true), english = fields.Text("en", required: true);
        if (id is not null && (id.Length == 0 || !id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')))
            findings.Error(source, entry["id"]!.Offset, Rule, $"{Findings.Quote(id)} is no ID of a term: lower-case letters, digits and hyphens");
        var roles = Texts("roles");
        foreach (var role in fields.Texts("roles") ?? [])
            if (!CatalogSchema.Roles.Contains(role.Text)) findings.Error(source, role.Offset, Rule, $"{Findings.Quote(role.Text)} is no role of a message");
        var term = new GlossaryTerm
        {
            Id = id ?? "",
            English = english ?? "",
            EnglishAlso = Texts("enAlso"),
            EnglishNot = Texts("enNot"),
            PartOfSpeech = fields.Choice("pos", PartsOfSpeech, required: true) ?? "",
            Note = fields.Text("note", required: true) ?? "",
            Roles = roles,
            Platform = fields.Choice("platform", Platforms),
            Forms = Forms(fields.Object("forms", required: true), source, findings),
        };
        fields.Done();
        return string.IsNullOrEmpty(id) || string.IsNullOrEmpty(english) ? null : term;

        IReadOnlyList<string> Texts(string name) => [.. (fields.Texts(name) ?? []).Select(t => t.Text).Where(t => t.Length > 0)];
    }

    private static Dictionary<string, IReadOnlyList<TermForm>> Forms(JsonValue? value, SourceText source, Findings findings)
    {
        var forms = new Dictionary<string, IReadOnlyList<TermForm>>(StringComparer.Ordinal);
        if (value is null) return forms;
        var fields = new Fields(value, "“forms”", source, findings);
        foreach (var member in value.Members)
        {
            CheckTag(member, source, findings);
            var own = new List<TermForm>();
            foreach (var item in fields.List(member.Name)?.Items ?? [])
            {
                var form = new Fields(item, $"a form for {member.Name}", source, findings);
                string? text = form.Text("text", required: true), stem = form.Text("stem");
                own.Add(new TermForm(text ?? "", string.IsNullOrEmpty(stem) ? null : stem, form.Boolean("vendor") == true, form.Boolean("short") == true));
                form.Done();
            }
            own.RemoveAll(f => f.Text.Length == 0);
            if (own.Count > 0) forms[member.Name] = own;
        }
        return forms;
    }

    private static void CheckTag(JsonMember member, SourceText source, Findings findings)
    {
        if (!LanguageTag.IsWellFormed(member.Name)) findings.Error(source, member.Offset, Rule, $"{Findings.Quote(member.Name)} is no language");
    }
}
