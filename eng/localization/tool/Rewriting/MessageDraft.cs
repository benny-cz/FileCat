using System.Text;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>One English text of a message that the rewriter makes.</summary>
/// <param name="Member">The enum member of a selector, as the catalog spells it.</param>
/// <param name="Category"><c>one</c> or <c>other</c> of a plural message.</param>
internal sealed record TextDraft(string? Member, string? Category, int Step, string Text);

/// <summary>A message that the rewriter makes from code.</summary>
internal sealed class MessageDraft
{
    public const string One = "one", Other = "other";

    private const int WordsWithoutNote = 4;

    public required AreaRow Area { get; init; }
    public required string Role { get; init; }

    /// <summary>The role follows from what takes the text, not from how the text reads.</summary>
    public required bool IsRoleKnown { get; init; }

    /// <summary>By member, category and step. A message with one step is no row of width steps.</summary>
    public required IReadOnlyList<TextDraft> Texts { get; init; }

    /// <summary>In the order of the accessor's parameters.</summary>
    public required IReadOnlyList<(string Name, PlaceholderDraft Draft)> Placeholders { get; init; }

    public string? Plural { get; init; }
    public string? Select { get; init; }

    /// <summary>The caller takes a <c>LocalizedText</c>.</summary>
    public required bool IsDeferred { get; init; }

    /// <summary>The member that does nothing but return the text; it gives the message its name (§2.2, rule 0).</summary>
    public string? MemberName { get; init; }

    public string? Mnemonics { get; init; }

    /// <summary>The width of a row of keys, for one whose area gives no other.</summary>
    public int? Cells { get; set; }

    public int Steps => Texts.Max(t => t.Step);

    /// <summary>The text that a name is made from: the first member's, the category <c>other</c>, the widest step.</summary>
    public string MainText => Texts.First(t => t.Member == Texts[0].Member && t.Category is null or Other && t.Step == 1).Text;

    /// <summary>The call of the accessor. It is a property only when the catalog declares no placeholder at all.</summary>
    /// <param name="deferred">The member that gives a <c>LocalizedText</c>.</param>
    public string Call(string name, bool deferred)
    {
        string member = $"{Area.Area}Msg.{name}{(deferred && Steps == 1 ? "Text" : "")}";
        return Placeholders.Count == 0 && Steps == 1 ? member : $"{member}({string.Join(", ", Placeholders.Select(p => p.Draft.Code).OfType<string>())})";
    }

    /// <summary>The namespaces that the call needs.</summary>
    public IEnumerable<string> Namespaces => Placeholders.Select(p => p.Draft.Namespace).OfType<string>().Append(Area.Component + ".Messages");

    /// <summary>The entry of the catalog, with its fields in the order of the schema.</summary>
    public JsonObject ToJson()
    {
        var entry = new JsonObject { [Steps > 1 ? "fit" : "text"] = Variants(Texts) };
        if (Placeholders.Count > 0) entry["args"] = new JsonObject(Placeholders.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Draft.ToJson())));
        if (Plural is not null) entry["plural"] = Plural;
        if (Select is not null) entry["select"] = Select;
        entry["role"] = Role;
        if (Note() is { } note) entry["note"] = note;
        if (Area.Max is not null) entry["max"] = Area.Max;
        if ((Area.Cells ?? Cells) is { } cells) entry["cells"] = cells;
        if (Mnemonics is not null) entry["mnemonics"] = Mnemonics;
        if (IsDeferred && !(Steps > 1 || Role is "error" or "notification" || Area.Component == "FileCat.Terminal")) entry["deferred"] = true;
        if (Texts.Any(t => t.Text.Contains('↔'))) entry["sides"] = true;
        return entry;
    }

    private JsonNode Variants(IReadOnlyList<TextDraft> texts)
    {
        if (texts.Any(t => t.Member is not null))
            return new JsonObject(texts.GroupBy(t => t.Member!).Select(m => KeyValuePair.Create(m.Key, (JsonNode?)Variants([.. m.Select(t => t with { Member = null })]))));
        if (texts.Any(t => t.Category is not null))
            return new JsonObject(texts.GroupBy(t => t.Category!).Select(c => KeyValuePair.Create(c.Key, (JsonNode?)Variants([.. c.Select(t => t with { Category = null })]))));
        return Steps == 1 ? texts[0].Text : new JsonArray([.. texts.OrderBy(t => t.Step).Select(t => (JsonNode)t.Text)]);
    }

    /// <summary>The first note (§2.5), for a message that has to have one.</summary>
    private string? Note()
    {
        bool isNeeded = Texts.Any(t => WordsIn(t.Text) < WordsWithoutNote || t.Text.Length > 0 && char.IsLower(t.Text[0])) || Placeholders.Any(p => p.Draft.NeedsNote);
        if (!isNeeded) return null;
        var note = new StringBuilder(RolePhrases.Of(Role)).Append(Area.Where.Contains("messages", StringComparison.Ordinal) ? ", one of the " : " in ").Append(Area.Where).Append('.');
        foreach (var (name, draft) in Placeholders)
        {
            string about = $" {{{name}}}: {draft.About}.";
            if (draft.EnumType is null && note.Length + about.Length <= CatalogSchema.LongestNote) note.Append(about);
        }
        return note.ToString();
    }

    private static int WordsIn(string text) => MessageText.Parse(text).Parts.Where(p => p.Kind != PartKind.Placeholder).Sum(p => SourceRules.Words.Count(p.Value));
}

/// <summary>How a first note calls a role.</summary>
internal static class RolePhrases
{
    private static readonly Dictionary<string, string> s_phrases = new(StringComparer.Ordinal)
    {
        ["button"] = "Button", ["menuHeader"] = "Menu", ["menuItem"] = "Menu item", ["commandTitle"] = "Title of a command", ["commandDescription"] = "Description of a command",
        ["keywords"] = "Search words of a command", ["keyBar"] = "Label of a function key", ["title"] = "Title", ["label"] = "Label", ["column"] = "Column header", ["choice"] = "Choice",
        ["placeholderText"] = "Text in an empty field", ["tooltip"] = "Tooltip", ["status"] = "Status text", ["notification"] = "Notification", ["dialogBody"] = "Text of a dialog",
        ["question"] = "Question", ["error"] = "Error message", ["report"] = "Line of a report", ["inspectorLabel"] = "Name of a property", ["inspectorValue"] = "Value of a property",
        ["accessibleName"] = "Name for screen readers", ["accessibleHelp"] = "Help for screen readers", ["announcement"] = "Announcement of a screen reader", ["help"] = "Help text",
        ["hint"] = "Row of keys", ["typedWord"] = "Word that a person types", ["proposedName"] = "Proposed name", ["consoleHelp"] = "Console text", ["installer"] = "Text of the installer",
        ["native"] = "Message", ["system"] = "Text for the operating system",
    };

    public static string Of(string role) => s_phrases[role];
}
