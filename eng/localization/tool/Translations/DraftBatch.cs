using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>What a batch says about one of its entries: the English that was exported, and what the translation file had then.</summary>
internal sealed record BatchEntry(string Id, string Source, string Prior);

/// <summary>
/// One file of <c>draft export</c> as an import needs it (<c>CONVERSION_RULES.md</c> §8.6). The file does not change after its
/// export: the results that belong to it are judged by it.
/// </summary>
/// <param name="Glossary">The revision of the glossary that the drafter has seen.</param>
/// <param name="Entries">In the order of the file.</param>
internal sealed record DraftBatch(string Id, string Language, string Glossary, IReadOnlyList<BatchEntry> Entries)
{
    public const int Version = 1;
    public const string Rule = "L10N-DRAFT";
    private const string IdField = "batchId", FilePrefix = "batch-";

    /// <summary>The name of a language's glossary revision: the first digits of the fingerprint of the file.</summary>
    public const int RevisionLength = 12;

    public static string NameOf(int number) => string.Create(CultureInfo.InvariantCulture, $"{FilePrefix}{number:0000}.json");

    public static bool IsBatch(string fileName) => fileName.StartsWith(FilePrefix, StringComparison.Ordinal);

    public static string RevisionOf(Repository repository) => Fingerprint.Of(File.ReadAllBytes(repository.Full(Repository.Glossary)))[..RevisionLength];

    /// <summary>Gives a batch its ID: the fingerprint of everything else in it.</summary>
    public static JsonObject WithId(JsonObject batch)
    {
        batch.Insert(1, IdField, Fingerprint.Of(batch));
        return batch;
    }

    /// <summary>The fingerprint of what a language has for an entry: how far it is, its texts, the English that they were made for, and the comments of people.</summary>
    public static string PriorOf(TranslatedEntry entry) => Fingerprint.Of(new JsonObject
    {
        ["state"] = entry.State.ToString(),
        ["texts"] = List(entry.Entry.Texts),
        ["previous"] = entry.Entry.Previous is { } previous ? List(previous) : null,
        ["comments"] = List(entry.Entry.Comments),
    });

    /// <summary>Null, with a finding, when the file is missing or is not as it was exported.</summary>
    public static DraftBatch? Read(Repository repository, string path, Findings findings)
    {
        int before = findings.Errors;
        if (WorkFile.Read(repository, path, Rule, findings) is not var (source, root)) return null;
        var entries = (root["entries"]?.Items ?? []).Select(e => new BatchEntry(e["id"]?.Text ?? "", e["sourceFingerprint"]?.Text ?? "", e["priorFingerprint"]?.Text ?? "")).ToList();
        if (before == findings.Errors && JsonNode.Parse(source.Text) is JsonObject batch)
        {
            batch.Remove(IdField);
            if (root["version"]?.Text == Version.ToString(CultureInfo.InvariantCulture) && root[IdField] is { Kind: JsonKind.String, Text: var id } && id == Fingerprint.Of(batch))
                return new DraftBatch(id, root["language"]?.Text ?? "", root["glossary"]?.Text ?? "", entries);
        }
        findings.Error(source, 0, Rule, "the file is not as “draft export” wrote it");
        return null;
    }

    private static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);
}

/// <summary>Writes the batches of one language: each entry with everything that a drafter may know about it.</summary>
internal sealed class BatchWriter(Repository repository, SourceSet set, TranslationSet translations, string guide)
{
    private readonly Language _language = translations.Language;
    private readonly EntryNotes _notes = new(set, translations.Language);
    private readonly Measure _measure = new(set, set.English);
    private readonly TermFinder _terms = new(set.Glossary);
    private readonly string _glossary = DraftBatch.RevisionOf(repository);
    private readonly ILookup<(string Component, string Group), (string Message, string Key)> _accessKeys = TranslationRules.AccessKeysOf(translations)
        .SelectMany(t => t.Message.Mnemonics.Select(g => (Place: (t.Message.Catalog.Component, g), Key: (t.Message.Id, char.ToUpperInvariant(t.Key).ToString())))).ToLookup(k => k.Place, k => k.Key);

    public JsonObject Write(IReadOnlyList<TranslatedEntry> entries)
    {
        var messages = entries.Select(e => e.Source.Message).Distinct().ToList();
        var english = entries.Select(e => _terms.In(e.Source)).ToList();
        var types = entries.SelectMany(e => e.Source.Placeholders).Select(p => p.Kind).Distinct().Order();
        return DraftBatch.WithId(new JsonObject
        {
            ["version"] = DraftBatch.Version,
            ["language"] = _language.Id,
            ["glossary"] = _glossary,
            ["guide"] = guide,
            ["plural"] = new JsonObject { ["categories"] = List(_language.Plural), ["samples"] = Object(_language.Plural, c => c, SampleOf) },
            ["roles"] = Object(CatalogSchema.Roles.Where(r => messages.Any(m => m.Role == r)), r => r, r => RoleNotes.Of(r)),
            ["placeholderTypes"] = Object(types, t => PlaceholderType.Of(t).Name, t => PlaceholderNotes.Of(t)),
            ["areas"] = Object(messages.Select(m => m.Catalog).Distinct(), c => $"{c.ShortName}.{c.Area}", c => DescriptionOf(c)),
            ["terms"] = new JsonArray([.. english.SelectMany(e => e.Terms).SelectMany(t => t).Distinct().OrderBy(t => t.Id, StringComparer.Ordinal).Select(Term)]),
            ["doNotTranslate"] = List(english.SelectMany(e => e.Fixed).Select(f => f.Key).Distinct().Order(StringComparer.Ordinal)),
            ["entries"] = new JsonArray([.. entries.Select(Entry)]),
        });
    }

    private JsonNode? SampleOf(string category) => set.Plurals?.Rules(_language.PluralRule)?.FirstOrDefault(r => r.Category == category)?.Integers;

    /// <summary>What <c>parts.json</c> says about an area: where its texts are shown.</summary>
    private string DescriptionOf(SourceCatalog catalog) =>
        string.Join("; ", set.Parts.Areas.Where(a => a.Component == catalog.Component && a.Area == catalog.Area).Select(a => a.Where).Distinct()) is { Length: > 0 } where ? where : $"texts of {catalog.Component}";

    private JsonObject Term(GlossaryTerm term)
    {
        var forms = term.Forms.GetValueOrDefault(_language.Id) ?? [];
        var json = new JsonObject { ["id"] = term.Id, ["en"] = term.English, ["pos"] = term.PartOfSpeech, ["forms"] = List(forms.Where(f => !f.IsShort).Select(f => f.Text)) };
        if (forms.Any(f => f.IsVendors)) json["vendorForms"] = List(forms.Where(f => f.IsVendors).Select(f => f.Text));
        if (forms.Any(f => f.IsShort)) json["shortForms"] = List(forms.Where(f => f.IsShort).Select(f => f.Text));
        json["platform"] = term.Platform;
        json["note"] = term.Note;
        return json;
    }

    private JsonObject Entry(TranslatedEntry entry)
    {
        var (source, message) = (entry.Source, entry.Source.Message);
        var json = new JsonObject
        {
            ["id"] = source.Id,
            ["role"] = message.Role,
            ["note"] = message.Note,
            ["placeholders"] = Object(source.Placeholders, p => p.Name, p => PlaceholderOf(message, p)),
            ["pluralBy"] = message.Plural?.Name,
            ["max"] = message.Max,
            ["cells"] = (source.Step ?? message.Steps) == message.Steps ? _measure.WidthLimit(message) : null,
            ["safety"] = message.Safety,
            ["mnemonics"] = message.Mnemonics.Count == 0 ? null : List(message.Mnemonics),
            ["usedAccessKeys"] = List(message.Mnemonics.SelectMany(g => _accessKeys[(message.Catalog.Component, g)]).Where(k => k.Message != message.Id).Select(k => k.Key).Distinct().Order(StringComparer.Ordinal)),
        };
        if (source.Step is { } step) json["step"] = string.Create(CultureInfo.InvariantCulture, $"{step} of {message.Steps}, each no wider than the one before");
        json["english"] = SourceEntry.ToJson(source.English);
        if (message.Quotes.Count > 0)
            json["quotes"] = new JsonArray([.. message.Quotes.Select(q => set.Find(q.Text)).OfType<SourceMessage>().SelectMany(set.EntriesOf)
                .Select(q => new JsonObject { ["id"] = q.Id, ["english"] = SourceEntry.ToJson(q.English), ["translation"] = translations.Find(q.Id) is { } quoted ? TextsOf(quoted) : null })]);
        json["forms"] = List(source.IsPlural ? _language.Plural : [CatalogSchema.EnglishCategories[^1]]);
        json["translation"] = TextsOf(entry);
        if (entry.State == EntryState.NeedsReview) json["previousEnglish"] = SourceEntry.ToJson(entry.Entry.Previous!);
        json["sourceFingerprint"] = source.Contract;
        json["priorFingerprint"] = DraftBatch.PriorOf(entry);
        return json;
    }

    private JsonObject PlaceholderOf(SourceMessage message, Placeholder placeholder)
    {
        var json = SourceEntry.ToJson(placeholder);
        if (_notes.ExampleOf(message, placeholder) is { } example) json["example"] = example;
        return json;
    }

    /// <summary>The present translation in the form in which a drafter gives one: a text, or an object with one per plural category.</summary>
    private JsonNode? TextsOf(TranslatedEntry entry) => entry.State == EntryState.Missing ? null
        : entry.Source.IsPlural ? Object(_language.Plural.Zip(entry.Entry.Texts), t => t.First, t => t.Second) : entry.Entry.Texts[0];

    private static JsonObject Object<T>(IEnumerable<T> items, Func<T, string> name, Func<T, JsonNode?> value) => new(items.Select(i => KeyValuePair.Create(name(i), value(i))));

    private static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);
}
