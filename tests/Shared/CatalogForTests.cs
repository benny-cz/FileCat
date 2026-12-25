using System.Reflection;
using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>What a source catalog says about a message.</summary>
internal sealed record MessageInfo(string Component, string Area, string Name, string Role)
{
    /// <summary>The component's name without "FileCat.", the area and the name: <c>Core.Jobs.DeletedItem</c>.</summary>
    public string Id { get; } = $"{Component["FileCat.".Length..]}.{Area}.{Name}";

    /// <summary>The ID that a design document has for the text, or null.</summary>
    public string? Ref { get; init; }

    /// <summary>What follows the ID for each selector member, <c>[trash]</c>; one empty key for a message without a selector.</summary>
    public required IReadOnlyList<string> VariantKeys { get; init; }

    /// <summary>The number of width steps, each narrower than the one before; 1 for a message with one text.</summary>
    public required int Steps { get; init; }

    public required IReadOnlyList<PlaceholderInfo> Placeholders { get; init; }

    /// <summary>The number that chooses between the forms of a plural message, or null.</summary>
    public PlaceholderInfo? Plural { get; init; }

    public bool Safety { get; init; }
    public int? Max { get; init; }
    public int? Cells { get; init; }

    /// <summary>The English texts by their variant keys: <c>""</c>, <c>[trash]#one</c>, <c>@2</c>.</summary>
    public required IReadOnlyDictionary<string, string> Texts { get; init; }
}

/// <summary>A placeholder with what its catalog says about its value.</summary>
internal sealed record PlaceholderInfo(string Name, PlaceholderType Type)
{
    public string? Style { get; init; }
    public int? Max { get; init; }

    /// <summary>The keys that the catalog names; empty when the calling code passes one.</summary>
    public IReadOnlyList<KeyChord> Chords { get; init; } = [];

    public string? CommandId { get; init; }
}

/// <summary>
/// The source catalogs as the tests see them, read from the repository. A test asks here for the text that a design document
/// or a rule means, so that it and the product cannot disagree.
/// </summary>
internal static class CatalogForTests
{
    private const string CatalogEnding = ".messages.json", One = "one", Other = "other";

    /// <summary>The repository that the tests were built from.</summary>
    public static string Root { get; } = FindRoot();

    private static readonly Lazy<IReadOnlyList<MessageInfo>> s_messages = new(() => Read(Root));
    private static readonly Lazy<Dictionary<string, MessageInfo>> s_byId = new(() => s_messages.Value.ToDictionary(m => m.Id, StringComparer.Ordinal));
    private static readonly Lazy<ILookup<string, MessageInfo>> s_byRef = new(() => s_messages.Value.Where(m => m.Ref is not null).ToLookup(m => m.Ref!, StringComparer.Ordinal));

    /// <summary>The messages of a component, by area and in the order of the catalog.</summary>
    public static IEnumerable<MessageInfo> All(string component) => s_messages.Value.Where(m => m.Component == component);

    public static MessageInfo Find(string messageId) => s_byId.Value.TryGetValue(messageId, out var message) ? message : throw new ArgumentException($"No source catalog has the message {messageId}.");

    /// <summary>The English text of a message as the catalog writes it, with its placeholders and marks.</summary>
    /// <param name="messageId">
    /// The ID, with a variant key where the message has several texts. Without one it is the text for the first selector member,
    /// for most numbers and for the widest place.
    /// </param>
    public static string English(string messageId)
    {
        int key = messageId.IndexOfAny(['[', '#', '@']);
        var message = Find(key < 0 ? messageId : messageId[..key]);
        return key < 0 ? EnglishOf(message) : message.Texts.TryGetValue(messageId[key..], out string? text) ? text : throw new ArgumentException($"{message.Id} has no variant {messageId[key..]}.");
    }

    /// <summary>Every message that carries a design document's ID, in the order of the catalogs.</summary>
    public static IReadOnlyList<MessageInfo> ByRef(string reference) => [.. s_byRef.Value[reference]];

    /// <summary>The English texts of those messages with a space between them, as the document's table shows them.</summary>
    public static string EnglishByRef(string reference) => ByRef(reference) is { Count: > 0 } messages ? string.Join(' ', messages.Select(EnglishOf)) : throw new ArgumentException($"No message has the ref {reference}.");

    /// <summary>The languages that a person can choose, by the language list of the repository.</summary>
    public static IEnumerable<UiLanguage> Shipped
    {
        get
        {
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "lang", "languages.json")));
            return [.. file.RootElement.GetProperty("languages").EnumerateArray()
                .Where(l => l.GetProperty("enabled").GetBoolean() && l.GetProperty("state").GetString() != "test").Select(l => l.GetProperty("id").GetString()!)
                .Select(id => LanguageRegistry.TryGet(id, out var language) ? language : throw new InvalidOperationException($"The build does not know the language {id}; build again."))];
        }
    }

    /// <summary>A message with one fixed value for each placeholder, for a test that needs any text of the message.</summary>
    /// <param name="variantKey">One of its <see cref="MessageInfo.VariantKeys"/>.</param>
    /// <param name="step">The width step, from 1.</param>
    /// <param name="count">The number that chooses the plural form; without it, it is 3.</param>
    public static LocalizedText Sample(MessageInfo message, string variantKey, int step, long? count = null)
    {
        // The application's own assembly has the product's name.
        var index = Assembly.Load(message.Component == "FileCat.App" ? "FileCat" : message.Component).GetType(message.Component + ".Messages.MessageIndex", throwOnError: true)!;
        const BindingFlags Members = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var table = index.GetField("Table", Members)?.GetValue(null) as MessageTable ?? throw new InvalidOperationException($"{index.FullName} has no table.");
        object position = index.GetField($"{message.Area}_{message.Name}", Members)?.GetRawConstantValue() ?? throw new InvalidOperationException($"The build does not know the message {message.Id}; build again.");
        return Sample(table, (int)position, message, variantKey, step, count);
    }

    /// <summary>The same from a table that a test has compiled.</summary>
    public static LocalizedText Sample(MessageTable table, int position, MessageInfo message, string variantKey, int step, long? count = null)
    {
        int variant = message.VariantKeys.Index().First(k => k.Item == variantKey).Index;
        Assert.InRange(step, 1, message.Steps);
        var plural = message.Plural;
        long number = count ?? SampleCount;
        return Loc.Defer(table, position, variant, plural is null ? 0 : number, plural is not null, step - 1, [.. message.Placeholders.Select(p => ValueOf(p, p == plural ? number : SampleCount))]);
    }

    private const long SampleCount = 3;
    private const string FileName = "report-2026.txt", Word = "sample";

    private static MessageArg ValueOf(PlaceholderInfo placeholder, long count)
    {
        var (type, style) = (placeholder.Type, placeholder.Style);
        int longest = placeholder.Max ?? type.Max;
        var minutes = TimeSpan.FromSeconds(90);
        var lastSecond = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Local);
        return type.Kind switch
        {
            PlaceholderKind.Name => MessageArg.Name(FileName, longest),
            PlaceholderKind.Path => MessageArg.Path(new PathValue("/home/reports/" + FileName, PathSyntax.Slash), longest, quoted: style is not null),
            PlaceholderKind.Text => MessageArg.Text(Word, longest),
            PlaceholderKind.Code => MessageArg.Code("0x80070005"),
            PlaceholderKind.Msg => MessageArg.Msg(LocalizedText.Foreign(Word)),
            PlaceholderKind.Count => MessageArg.Count(count, invariant: style is not null),
            PlaceholderKind.Number => StyleOf<NumberStyle>() is NumberStyle.Decimal1 or NumberStyle.Decimal2 or NumberStyle.Fixed1 or NumberStyle.Fixed2
                ? MessageArg.Number((double)SampleCount, StyleOf<NumberStyle>()) : MessageArg.Number(SampleCount, StyleOf<NumberStyle>()),
            PlaceholderKind.Ordinal => MessageArg.Ordinal(SampleCount),
            PlaceholderKind.Size => MessageArg.Size(1536, StyleOf<SizeStyle>()),
            PlaceholderKind.Rate => MessageArg.Rate(1536, average: style is not null),
            PlaceholderKind.Percent => MessageArg.Percent(0.5, decimal1: style is not null),
            PlaceholderKind.Duration => MessageArg.Duration(minutes, StyleOf<DurationStyle>()),
            PlaceholderKind.TimeLeft => MessageArg.TimeLeft(new TimeEstimate(minutes, minutes)),
            PlaceholderKind.Date => MessageArg.Date(lastSecond, StyleOf<DateStyle>()),
            PlaceholderKind.Time => MessageArg.Time(lastSecond, StyleOf<DateStyle>()),
            PlaceholderKind.DateTime => MessageArg.DateAndTime(lastSecond, StyleOf<DateStyle>()),
            PlaceholderKind.Key => placeholder.Chords.Count > 0 ? MessageArg.Keys([.. placeholder.Chords]) : MessageArg.Key(new KeyChord("Escape", KeyMods.None)),
            PlaceholderKind.Command => MessageArg.Command(placeholder.CommandId!),
            PlaceholderKind.Enum => MessageArg.None,
            _ => throw new NotSupportedException($"There is no sample value of the type {type.Name}."),
        };

        T StyleOf<T>() where T : struct, Enum => style is null ? default : Enum.Parse<T>(style, ignoreCase: true);
    }

    private static string EnglishOf(MessageInfo message) => message.Texts[message.VariantKeys[0] + (message.Plural is null ? "" : "#" + Other) + (message.Texts.Keys.First().Contains('@') ? "@1" : "")];

    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "FileCat.slnx"))) return folder.FullName;
        throw new InvalidOperationException($"No folder above {AppContext.BaseDirectory} holds FileCat.slnx.");
    }

    /// <summary>The messages of a repository: by component, by the file names of the areas and in the order of the catalogs.</summary>
    internal static IReadOnlyList<MessageInfo> Read(string root)
    {
        var product = Folders("src").Select(f => (Component: Path.GetFileName(f), Folder: Path.Combine(f, "Messages")));
        var others = Folders("eng", "localization", "messages").Select(f => (Component: Path.GetFileName(f), Folder: f));
        return [.. product.Concat(others).Where(c => Directory.Exists(c.Folder)).OrderBy(c => c.Component, StringComparer.Ordinal)
            .SelectMany(c => Directory.EnumerateFiles(c.Folder, "*" + CatalogEnding).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)).SelectMany(ReadCatalog)];

        IEnumerable<string> Folders(params string[] path) => Path.Combine([root, .. path]) is var folder && Directory.Exists(folder) ? Directory.EnumerateDirectories(folder) : [];
    }

    private static List<MessageInfo> ReadCatalog(string file)
    {
        using var catalog = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = catalog.RootElement;
        string component = root.GetProperty("component").GetString()!, area = root.GetProperty("area").GetString()!;
        return [.. root.GetProperty("messages").EnumerateObject().Select(m => Read(component, area, m.Name, m.Value))];
    }

    private static MessageInfo Read(string component, string area, string name, JsonElement message)
    {
        var placeholders = Members(message, "args").Select(a => Placeholder(a.Name, a.Value)).ToList();
        string? select = TextOf(message, "select"), plural = TextOf(message, "plural");
        var texts = Texts(message.TryGetProperty("fit", out var fit) ? fit : message.GetProperty("text"), select is not null, plural is not null).ToDictionary(t => t.Key, t => t.Text, StringComparer.Ordinal);
        return new MessageInfo(component, area, name, message.GetProperty("role").GetString()!)
        {
            Ref = TextOf(message, "ref"),
            VariantKeys = select is null ? [""] : [.. message.GetProperty("args").GetProperty(select).GetProperty("members").EnumerateArray().Select(m => $"[{m.GetString()}]")],
            Steps = texts.Keys.Max(k => k.Contains('@') ? int.Parse(k[(k.IndexOf('@') + 1)..]) : 1),
            Placeholders = placeholders,
            Plural = placeholders.FirstOrDefault(p => p.Name == plural),
            Safety = message.TryGetProperty("safety", out var safety) && safety.GetBoolean(),
            Max = NumberOf(message, "max"),
            Cells = NumberOf(message, "cells"),
            Texts = texts,
        };
    }

    /// <summary>The texts with their keys. They stand by the selector's members, then by the plural forms, then by the steps.</summary>
    private static IEnumerable<(string Key, string Text)> Texts(JsonElement value, bool hasSelector, bool hasPlural, string key = "") => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Index().Select(s => ($"{key}@{s.Index + 1}", s.Item.GetString()!)),
        JsonValueKind.Object when hasSelector => value.EnumerateObject().SelectMany(m => Texts(m.Value, false, hasPlural, $"[{m.Name}]")),
        JsonValueKind.Object => value.EnumerateObject().SelectMany(m => Texts(m.Value, false, false, $"{key}#{m.Name}")),
        _ => [(key, value.GetString()!)],
    };

    private static PlaceholderInfo Placeholder(string name, JsonElement value)
    {
        bool isShort = value.ValueKind == JsonValueKind.String;
        var type = PlaceholderType.Find(isShort ? value.GetString() : TextOf(value, "type")) ?? throw new InvalidDataException($"The placeholder {name} has no type that FileCat knows.");
        if (isShort) return new PlaceholderInfo(name, type);
        var chords = TextOf(value, "chord") is { } one ? [one] : value.TryGetProperty("chords", out var several) ? several.EnumerateArray().Select(c => c.GetString()!) : [];
        return new PlaceholderInfo(name, type) { Style = TextOf(value, "style"), Max = NumberOf(value, "max"), Chords = [.. chords.Select(KeyNames.Chord)], CommandId = TextOf(value, "id") };
    }

    private static IEnumerable<JsonProperty> Members(JsonElement value, string name) => value.TryGetProperty(name, out var members) ? members.EnumerateObject() : Enumerable.Empty<JsonProperty>();
    private static string? TextOf(JsonElement value, string name) => value.TryGetProperty(name, out var text) ? text.GetString() : null;
    private static int? NumberOf(JsonElement value, string name) => value.TryGetProperty(name, out var number) ? number.GetInt32() : null;
}
