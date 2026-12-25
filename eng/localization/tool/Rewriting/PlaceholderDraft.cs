using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>What stands for a value in a message that the rewriter makes, and what the call passes for it.</summary>
/// <param name="Type">The placeholder's type (<c>CATALOG_FORMAT.md</c> §5.2).</param>
/// <param name="Name">Its name, as long as no other placeholder of the message asks for the same.</param>
/// <param name="Code">The argument of the call. Null for a key or a command, which the catalog fixes.</param>
/// <param name="About">What a translator reads about the value.</param>
internal sealed record PlaceholderDraft(string Type, string Name, string? Code, string About)
{
    /// <summary>The name of the value in the code, for a message with several values of one type.</summary>
    public string? OwnName { get; init; }

    public string? Style { get; init; }
    public string? Chord { get; init; }
    public string? CommandId { get; init; }
    public string? EnumType { get; init; }
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>A namespace that the argument needs.</summary>
    public string? Namespace { get; init; }

    /// <summary>How many characters before and after the value its type writes: <c>0x</c>, <c> bytes</c>.</summary>
    public int Before { get; init; }

    /// <inheritdoc cref="Before"/>
    public int After { get; init; }

    /// <summary>Why a person has to read the conversion; null where the rule decides.</summary>
    public string? Doubt { get; init; }

    /// <summary>Why the value cannot stand in a message as it is.</summary>
    public string? Problem { get; init; }

    /// <summary>The note says what the placeholder holds, because its name and type do not.</summary>
    public bool NeedsNote => Type is "text" or "msg" or "code" or "command" || Type == "number" && Style is "decimal1" or "decimal2" or "fixed1" or "fixed2";

    /// <summary>The value as a text of its own, for a joiner of <c>Fmt</c>; null for one that only a catalog can name.</summary>
    public string? AsText => Type == "msg" ? Code : Code is null ? null
        : $"LocalizedText.Of(MessageArg.{(Type == "dateTime" ? "DateAndTime" : char.ToUpperInvariant(Type[0]) + Type[1..])}({Code}{(StyleType is { } style ? $", {style}.{char.ToUpperInvariant(Style![0])}{Style[1..]}" : "")}))";

    private string? StyleType => Style is null ? null : Type switch
    {
        "size" => "SizeStyle",
        "number" => "NumberStyle",
        "duration" => "DurationStyle",
        _ => "DateStyle",
    };

    /// <summary>The value of the placeholder's entry in <c>args</c>.</summary>
    public JsonNode ToJson()
    {
        var options = new JsonObject { ["type"] = Type };
        if (Chord is not null) options["chord"] = Chord;
        if (CommandId is not null) options["id"] = CommandId;
        if (EnumType is not null) options["of"] = EnumType;
        if (Members.Count > 0) options["members"] = new JsonArray([.. Members.Select(m => (JsonNode)m)]);
        if (Style is not null) options["style"] = Style;
        return options.Count == 1 ? Type : options;
    }
}
