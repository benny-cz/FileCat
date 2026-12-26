using System.Globalization;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// A text of a source catalog as the translation files have it (<c>CATALOG_FORMAT.md</c> §6.2): one entry for each selector
/// member and width step of a message. The two English forms of a plural message are one entry.
/// </summary>
internal sealed class SourceEntry
{
    private const string EnglishField = "english";
    private string? _contract;

    private SourceEntry(SourceMessage message, string? member, int? step)
    {
        (Message, Member, Step) = (message, member, step);
        Texts = [.. message.Variants.Where(v => v.Member == member && v.Step == step).Select(v => v.Text)];
        English = [.. Texts.Select(t => t.Raw)];
        Key = KeyOf(member, step);
        Id = message.Id + Key;
    }

    public SourceMessage Message { get; }
    public string? Member { get; }

    /// <summary>The width step from 1, or null.</summary>
    public int? Step { get; }

    /// <summary>What follows the message's ID: <c>[trash]@2</c>.</summary>
    public string Key { get; }

    public string Id { get; }

    /// <summary>The English text, or the forms <c>one</c> and <c>other</c> of a plural message.</summary>
    public IReadOnlyList<MessageText> Texts { get; }

    public IReadOnlyList<string> English { get; }

    /// <summary>The English text that a translation is compared with: the one for most numbers, when there are two.</summary>
    public MessageText Main => Texts[^1];

    public bool IsPlural => Message.Plural is not null;

    /// <summary>The placeholders of the English text, in the order of the message's <c>args</c>.</summary>
    public IEnumerable<Placeholder> Placeholders => Message.Args.Where(a => Texts.Any(t => t.Placeholders.Contains(a.Name)));

    /// <summary>
    /// The fingerprint of everything that a translation of the entry answers to: its English, its variant among those of the
    /// message, and every field of the message but the two that only the build reads, <c>deferred</c> and <c>ref</c>.
    /// The ID is not in it, so that a message can get another one.
    /// </summary>
    public string Contract => _contract ??= Fingerprint.Of(ContractOf());

    /// <summary>The entries of a message, in the order of its texts. One that is English in every language has none.</summary>
    public static IReadOnlyList<SourceEntry> Of(SourceMessage message) => message.English ? []
        : [.. message.Variants.Select(v => (v.Member, v.Step)).Distinct().Select(v => new SourceEntry(message, v.Member, v.Step))];

    /// <summary>What differs from another version of the entry besides the English wording, by the names of the contract's fields.</summary>
    public IReadOnlyList<string> ChangesSince(SourceEntry before)
    {
        var (now, then) = (ContractOf(), before.ContractOf());
        return [.. now.Concat(then).Select(f => f.Key).Distinct().Where(f => f != EnglishField && Fingerprint.Canonical(now[f]) != Fingerprint.Canonical(then[f]))];
    }

    /// <summary>The number of texts that a translation has: one, or one for each plural category of the language.</summary>
    public int FormsIn(Language language) => IsPlural ? language.Plural.Count : 1;

    public static string KeyOf(string? member, int? step) => (member is null ? "" : $"[{member}]") + (step is null ? "" : "@" + step.Value.ToString(CultureInfo.InvariantCulture));

    /// <summary>English texts by the names that the files give them: one text, or an object with one per form.</summary>
    public static JsonNode ToJson(IReadOnlyList<string> english) =>
        english.Count == 1 ? english[0] : new JsonObject(CatalogSchema.EnglishCategories.Zip(english, (c, t) => KeyValuePair.Create(c, (JsonNode?)t)));

    private JsonObject ContractOf()
    {
        var contract = new JsonObject { [EnglishField] = ToJson(English), ["role"] = Message.Role };
        if (Message.Args.Count > 0) contract["args"] = new JsonObject(Message.Args.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)ToJson(a))));
        if (Message.Plural is { } plural) contract["plural"] = plural.Name;
        if (Message.Select is { } select) contract["select"] = select.Name;
        if (Message.Note is { } note) contract["note"] = note;
        if (Message.Max is { } max) contract["max"] = max;
        if (Message.Cells is { } cells) contract["cells"] = cells;
        if (Message.Safety) contract["safety"] = true;
        if (Message.Mnemonics.Count > 0) contract["mnemonics"] = List(Message.Mnemonics);
        if (Message.Sides) contract["sides"] = true;
        if (Message.Quotes.Count > 0) contract["quotes"] = List(Message.Quotes.Select(q => q.Text));
        if (Key.Length > 0)
        {
            contract["variant"] = Key;
            contract["variants"] = List(Message.Variants.Select(v => KeyOf(v.Member, v.Step)).Distinct());
        }
        return contract;
    }

    /// <summary>A placeholder's type and options, without those that are the type's own.</summary>
    public static JsonObject ToJson(Placeholder arg)
    {
        var type = PlaceholderType.Of(arg.Kind);
        var json = new JsonObject { ["type"] = type.Name };
        if (arg.Style is { } style && type.StyleCode(style) != 0) json["style"] = style;
        if (arg.Max is { } max && max != type.Max) json["max"] = max;
        if (arg.Example is { } example) json["example"] = example;
        if (arg.Chords.Count > 0) json["chords"] = List(arg.Chords);
        if (arg.CommandId is { } command) json["id"] = command;
        if (arg.EnumType is { } enumType) (json["of"], json["members"]) = (enumType, List(arg.Members));
        if (arg.Kind == PlaceholderKind.Msg && arg.IsPhrase) json["phrase"] = "counted";
        return json;
    }

    private static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);
}
