namespace FileCat.Localization.Tool;

/// <summary>What a source catalog may hold (<c>CATALOG_FORMAT.md</c> §3 and §4).</summary>
internal static class CatalogSchema
{
    public const int LongestAreaName = 40;
    public const int LongestMessageName = 48;
    public const int MostMessagesInAnArea = 1_500;
    public const int LongestNote = 400;
    public const int LeastSteps = 2;
    public const int MostSteps = 12;
    public const int LeastChords = 2;
    public const int MostChords = 4;

    /// <summary>The most selector members times plural categories that one message has in English.</summary>
    public const int MostVariants = 24;

    /// <summary>The members a catalog file begins with. <c>$schema</c> is for editors; the tool ignores it.</summary>
    public static IReadOnlyList<string> CatalogFields { get; } = ["$schema", "component", "area", "messages"];

    /// <summary>A message's members, in the order a catalog file writes them.</summary>
    public static IReadOnlyList<string> MessageFields { get; } =
    [
        "text", "fit", "args", "plural", "select", "role", "note", "max", "cells", "safety", "mnemonics", "deferred", "ref",
        "english", "sides", "quotes",
    ];

    public static IReadOnlyList<string> Roles { get; } =
    [
        "button", "menuHeader", "menuItem", "commandTitle", "commandDescription", "keywords", "keyBar", "title", "label",
        "column", "choice", "placeholderText", "tooltip", "status", "notification", "dialogBody", "question", "error",
        "report", "inspectorLabel", "inspectorValue", "accessibleName", "accessibleHelp", "announcement", "help", "hint",
        "typedWord", "proposedName", "consoleHelp", "installer", "native", "system",
    ];

    /// <summary>The roles whose texts may mark an access key with an underscore (§5.6).</summary>
    public static IReadOnlyList<string> AccessKeyRoles { get; } = ["menuHeader", "menuItem", "button", "choice", "label"];

    /// <summary>The roles whose texts are sentences, so that an English one starts with a capital (rule V-17).</summary>
    public static IReadOnlyList<string> SentenceRoles { get; } =
    [
        "commandDescription", "tooltip", "accessibleHelp", "help", "status", "notification", "announcement", "dialogBody",
        "question", "error", "consoleHelp", "installer", "native", "system",
    ];

    /// <summary>The members that a placeholder's object may have besides <c>type</c> and <c>example</c>.</summary>
    public static IReadOnlyList<string> OptionsOf(PlaceholderType type) => type.Kind switch
    {
        PlaceholderKind.Name or PlaceholderKind.Text => ["max"],
        PlaceholderKind.Path => ["max", "style"],
        PlaceholderKind.Msg => ["phrase"],
        PlaceholderKind.Key => ["chord", "chords"],
        PlaceholderKind.Command => ["id"],
        PlaceholderKind.Enum => ["of", "members"],
        _ => type.Styles.Length > 0 ? ["style"] : [],
    };

    /// <summary>English's plural categories, which the texts of a source catalog's plural message are named by.</summary>
    public static IReadOnlyList<string> EnglishCategories { get; } = ["one", "other"];

    /// <summary>An area's or a message's name: PascalCase in ASCII.</summary>
    public static bool IsPascalName(string name, int longest) =>
        name.Length > 0 && name.Length <= longest && char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    /// <summary>A placeholder's name: <c>[a-z][A-Za-z0-9]{0,23}</c>.</summary>
    public static bool IsPlaceholderName(string name) =>
        name.Length is > 0 and <= 24 && char.IsAsciiLetterLower(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    /// <summary>A C# enum's full name, or a namespace.</summary>
    public static bool IsTypeName(string name) =>
        name.Split('.') is { Length: > 1 } parts && parts.All(p => p.Length > 0 && !char.IsAsciiDigit(p[0]) && p.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'));
}
