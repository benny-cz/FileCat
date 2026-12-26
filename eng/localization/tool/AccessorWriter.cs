using System.Text;
using FileCat.Core.Commands;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes an area's accessor file: a class with one member per message, which product code calls instead of holding text
/// (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.2). Whatever the catalog fixes stands in the calls, so the
/// signatures hold the values that only the caller knows.
/// </summary>
internal sealed class AccessorWriter
{
    private const string Runtime = "FileCat.Core.Localization";
    private const string Commands = "FileCat.Core.Commands";
    private const string Body = "        ";
    private const string Deeper = "\n" + Body + "    ";

    private readonly SourceCatalog _catalog;
    private readonly SortedSet<string> _namespaces = new(StringComparer.Ordinal) { Runtime };
    private readonly List<string> _chords = [];

    private AccessorWriter(SourceCatalog catalog) => _catalog = catalog;

    public static string Write(SourceCatalog catalog) => new AccessorWriter(catalog).Write();

    private string Write()
    {
        var members = _catalog.Messages.Select(Accessors).ToList();
        if (_chords.Count > 0)
            members.Add(string.Concat(_chords.Index().Select(c => $"    private static readonly KeyChord Key{c.Index} = KeyNames.Chord({Generated.Literal(c.Item)});\n")));

        var file = new StringBuilder(Generated.CheckedInHeader);
        foreach (string name in _namespaces) file.Append($"using {name};\n");
        file.Append($"namespace {_catalog.Component}.Messages;\n\ninternal static partial class {_catalog.Area}Msg\n{{\n");
        return file.AppendJoin('\n', members).Append("}\n").ToString();
    }

    private string Accessors(SourceMessage message)
    {
        string summary = $"    /// <summary>{SummaryOf(message)}</summary>\n";
        if (message.Steps > 0)
            return $"{summary}    public static IReadOnlyList<LocalizedText> {message.Name}({Parameters(message)}) =>\n    [\n"
                + string.Concat(Enumerable.Range(0, message.Steps).Select(step => $"{Body}{Call(message, step)},\n")) + "    ];\n";

        string accessor = summary + Accessor(message, "string", "", deferred: false);
        return message.IsDeferred ? accessor + summary + Accessor(message, "LocalizedText", "Text", deferred: true) : accessor;
    }

    private string Accessor(SourceMessage message, string type, string suffix, bool deferred)
    {
        string name = $"    public static {type} {message.Name}{suffix}", call = Call(message, deferred ? 0 : null);
        return message.Args.Count == 0 ? $"{name} => {call};\n" : $"{name}({Parameters(message)}) =>\n{Body}{call};\n";
    }

    /// <param name="step">The width step of a text that is rendered later, or null for one that is rendered now.</param>
    private string Call(SourceMessage message, int? step)
    {
        string text = $"MessageIndex.Table, MessageIndex.{_catalog.Area}_{message.Name}";
        if (message.Args.Count == 0 && step is null) return $"Loc.Text({text})";

        string variant = message.Select is null ? " 0" : Deeper + SwitchOver(message.Select, text);
        string count = message.Plural is null ? "0, false" : $"{Identifier(message.Plural.Name)}, true";
        string values = message.Args.Count switch
        {
            0 => "",
            1 => ", " + Value(message.Args[0]),
            _ => "," + Deeper + string.Join(", ", message.Args.Select(Value)),
        };
        return $"Loc.{(step is null ? "Format" : "Defer")}({text},{variant}, {count}{(step is null ? "" : $", {step}")}{values})";
    }

    private string SwitchOver(Placeholder select, string text)
    {
        string type = EnumOf(select);
        var arms = select.Members.Index().Select(m => $"{type}.{Pascal(m.Item)} => {m.Index}, ");
        return $"{Identifier(select.Name)} switch {{ {string.Concat(arms)}_ => Loc.MissingVariant({text}) }}";
    }

    private string Parameters(SourceMessage message) => string.Join(", ", message.Args
        .Where(a => a.Chords.Count == 0 && a.CommandId is null)
        .Select(a => $"{ParameterType(a)} {Identifier(a.Name)}"));

    private string ParameterType(Placeholder arg)
    {
        switch (arg.Kind)
        {
            case PlaceholderKind.Name or PlaceholderKind.Text: return "string";
            case PlaceholderKind.Code: return "[Technical] string";
            case PlaceholderKind.Path: return "PathValue";
            case PlaceholderKind.Msg: return "LocalizedText";
            case PlaceholderKind.Number: return arg.Style is "decimal1" or "decimal2" or "fixed1" or "fixed2" ? "double" : "long";
            case PlaceholderKind.Rate or PlaceholderKind.Percent: return "double";
            case PlaceholderKind.Duration: return "TimeSpan";
            case PlaceholderKind.TimeLeft: return "TimeEstimate";
            case PlaceholderKind.Date or PlaceholderKind.Time or PlaceholderKind.DateTime: return "DateTime";
            case PlaceholderKind.Enum: return EnumOf(arg);
            case PlaceholderKind.Key:
                _namespaces.Add(Commands);
                return "KeyChord";
            default: return "long";
        }
    }

    /// <summary>The value of one placeholder: a call of the factory of <c>MessageArg</c> that its type has.</summary>
    private string Value(Placeholder arg)
    {
        string name = Identifier(arg.Name);
        string max = arg.Max is null ? "" : $", {arg.Max}";
        string style = arg.Style is null ? "" : StyleEnumOf(arg.Kind) is { } type ? $", {type}.{Pascal(arg.Style)}" : $", {arg.Style}: true";
        return "MessageArg." + arg.Kind switch
        {
            PlaceholderKind.Enum => "None",
            PlaceholderKind.Command => $"Command({Generated.Literal(arg.CommandId!)})",
            PlaceholderKind.Key when arg.Chords.Count > 0 => $"{(arg.Chords.Count == 1 ? "Key" : "Keys")}({string.Join(", ", arg.Chords.Select(FieldOf))})",
            PlaceholderKind.DateTime => $"DateAndTime({name}{style})",
            _ => $"{arg.Kind}({name}{max}{style})",
        };
    }

    /// <summary>The C# enum whose members the type's styles are; null for a type whose one style is a Boolean parameter.</summary>
    private static string? StyleEnumOf(PlaceholderKind kind) => kind switch
    {
        PlaceholderKind.Number => "NumberStyle",
        PlaceholderKind.Size => "SizeStyle",
        PlaceholderKind.Duration => "DurationStyle",
        PlaceholderKind.Date or PlaceholderKind.Time or PlaceholderKind.DateTime => "DateStyle",
        _ => null,
    };

    /// <summary>The field that holds a chord of the catalog. They are numbered in the order in which the area first has them.</summary>
    private string FieldOf(string text)
    {
        string chord = KeyChord.Parse(text).ToInvariantString();
        if (!_chords.Contains(chord)) _chords.Add(chord);
        _namespaces.Add(Commands);
        return $"Key{_chords.IndexOf(chord)}";
    }

    private string EnumOf(Placeholder arg)
    {
        int dot = arg.EnumType!.LastIndexOf('.');
        _namespaces.Add(arg.EnumType[..dot]);
        return arg.EnumType[(dot + 1)..];
    }

    // The text that a reader of the calling code most often means: the first variant, "other" and the widest step.
    private static string SummaryOf(SourceMessage message) =>
        message.Text(message.Select?.Members[0], message.Plural is null ? null : "other", message.Steps > 0 ? 1 : null).Raw
            .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace('\n', ' ');

    private static string Pascal(string name) => char.ToUpperInvariant(name[0]) + name[1..];

    private static string Identifier(string name) => Keywords.Contains(name) ? "@" + name : name;

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };
}
