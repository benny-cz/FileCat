using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>One entry of a message's <c>args</c>.</summary>
internal sealed class Placeholder
{
    public required string Name { get; init; }
    public required PlaceholderKind Kind { get; init; }
    public required int Offset { get; init; }

    /// <summary>The value of <c>style</c>, or null when the catalog gives none.</summary>
    public string? Style { get; init; }

    /// <summary>The value of <c>max</c>: the units a name, a path or a text is shortened to.</summary>
    public int? Max { get; init; }

    public string? Example { get; init; }

    /// <summary>The chords a <c>key</c> always shows, in the catalog's spelling; none when the caller passes the chord.</summary>
    public IReadOnlyList<string> Chords { get; init; } = [];

    public string? CommandId { get; init; }

    /// <summary>The full name of a selector's C# enum.</summary>
    public string? EnumType { get; init; }

    /// <summary>The keys of the enum members that the message has a text for.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>A finished phrase whose words cannot take another case: <c>"phrase": "counted"</c>, or a duration in whole words.</summary>
    public bool IsPhrase { get; init; }
}

/// <summary>One text of a message: its only one, or one per selector member, plural category and width step.</summary>
internal sealed class Variant(string? member, string? category, int? step, string text, int offset)
{
    public string? Member { get; } = member;
    public string? Category { get; } = category;

    /// <summary>The width step from 1, or null.</summary>
    public int? Step { get; } = step;

    public int Offset { get; } = offset;
    public MessageText Text { get; } = MessageText.Parse(text);

    /// <summary>What follows the message's ID in this variant's ID: <c>[trash]#few@2</c>.</summary>
    public string Key => (Member is null ? "" : $"[{Member}]") + (Category is null ? "" : $"#{Category}")
        + (Step is null ? "" : "@" + Step.Value.ToString(CultureInfo.InvariantCulture));
}

internal sealed class SourceMessage
{
    public required SourceCatalog Catalog { get; init; }
    public required string Name { get; init; }
    public required int Offset { get; init; }
    public required string Role { get; init; }
    public IReadOnlyList<Placeholder> Args { get; init; } = [];

    /// <summary>The placeholder whose number selects the plural category.</summary>
    public Placeholder? Plural { get; init; }

    /// <summary>The placeholder whose member selects the text.</summary>
    public Placeholder? Select { get; init; }

    /// <summary>The texts in the order of their slots: by selector member, plural category and width step.</summary>
    public IReadOnlyList<Variant> Variants { get; init; } = [];

    /// <summary>The number of width steps, or 0 for a message without <c>fit</c>.</summary>
    public int Steps { get; init; }

    public string? Note { get; init; }
    public int? Max { get; init; }
    public int? Cells { get; init; }
    public bool Safety { get; init; }

    /// <summary>The groups in which the text's access key is unique. A text without one has none.</summary>
    public IReadOnlyList<string> Mnemonics { get; init; } = [];

    public bool Deferred { get; init; }
    public string? Reference { get; init; }
    public bool English { get; init; }
    public bool Sides { get; init; }
    public IReadOnlyList<Located> Quotes { get; init; } = [];

    public string Id => $"{Catalog.ShortName}.{Catalog.Area}.{Name}";

    /// <summary>
    /// The message also exists as a <c>LocalizedText</c>, which can be stored and rendered later. The terminal's texts all
    /// travel in that form, and so do the width steps, which a caller chooses among by their width.
    /// </summary>
    public bool IsDeferred => Deferred || Steps > 0 || Role is "error" or "notification" || Catalog.Component == "FileCat.Terminal";

    public Placeholder? Arg(string name) => Args.FirstOrDefault(a => a.Name == name);

    /// <summary>A placeholder's position in <see cref="Args"/>, which is what a compiled text calls it by.</summary>
    public int PositionOf(Placeholder arg) => Args.Index().First(a => a.Item == arg).Index;

    /// <summary>The English text of a variant.</summary>
    public MessageText Text(string? member, string? category, int? step) =>
        Variants.First(v => v.Member == member && v.Category == category && v.Step == step).Text;

    /// <summary>A text as it is shown: a message with an access-key group marks a letter with "_" and writes "_" as "__".</summary>
    public string Shown(string text) => Mnemonics.Count == 0 ? text : AccessKeyMarker.Strip(text);
}

/// <summary>A message by its component, area and name; written with the component's short name: <c>Core.Jobs.Paused</c>.</summary>
internal sealed record MessageId(string Component, string Area, string Name)
{
    /// <summary>Null for a text that has not the form of an ID, and for a component of no product.</summary>
    public static MessageId? Parse(string id)
    {
        // The short name of a component can have a period: "Platform.Windows".
        if (id.Split('.') is not [_, _, .., var name] parts) return null;
        string component = string.Join('.', parts[..^2]);
        return Repository.Components.Keys.FirstOrDefault(c => SourceCatalog.ShortNameOf(c) == component) is { } known ? new MessageId(known, parts[^2], name) : null;
    }

    public override string ToString() => $"{SourceCatalog.ShortNameOf(Component)}.{Area}.{Name}";
}

/// <summary>One area of a component's messages.</summary>
internal sealed class SourceCatalog
{
    public const string ComponentPrefix = "FileCat.";

    public required SourceText Source { get; init; }
    public required string Component { get; init; }
    public required string Area { get; init; }

    /// <summary>In the file's order.</summary>
    public IReadOnlyList<SourceMessage> Messages { get; set; } = [];

    public string ShortName => ShortNameOf(Component);

    public static string ShortNameOf(string component) =>
        component.StartsWith(ComponentPrefix, StringComparison.Ordinal) ? component[ComponentPrefix.Length..] : component;
}

/// <summary>The underscore that marks an access key (<c>CATALOG_FORMAT.md</c> §5.6).</summary>
internal static class AccessKeyMarker
{
    /// <summary>The marked characters of a text. Two underscores are one of the text's own.</summary>
    public static string KeysOf(string text)
    {
        var keys = new System.Text.StringBuilder();
        for (int i = 0; i + 1 < text.Length; i++)
            if (text[i] == '_' && text[++i] != '_') keys.Append(text[i]);
        return keys.ToString();
    }

    public static string Strip(string text)
    {
        if (!text.Contains('_')) return text;
        var shown = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && ++i == text.Length) break;
            shown.Append(text[i]);
        }
        return shown.ToString();
    }
}
