using System.Globalization;
using FileCat.Core.Commands;

namespace FileCat.Localization.Tool;

/// <summary>
/// Reads one source catalog and applies the rules of its shape: V-01, V-02 (the members of <c>CATALOG_FORMAT.md</c> §4 and
/// §5.2) and V-06 (which texts a message with a selector, a plural or width steps holds). A message with an error is kept as
/// far as it can be read, so that one run shows what else is wrong with it.
/// </summary>
internal sealed class SourceCatalogReader
{
    private const string Schema = "V-02";
    private const string Variants = "V-06";

    private readonly SourceText _source;
    private readonly SourceCatalog _catalog;
    private readonly ComponentKind _kind;
    private readonly Findings _findings;

    private SourceCatalogReader(SourceText source, CatalogFile file, ComponentKind kind, Findings findings)
    {
        (_source, _kind, _findings) = (source, kind, findings);
        _catalog = new SourceCatalog { Source = source, Component = file.Component, Area = file.Area };
    }

    /// <summary>Null, with a finding, when the file is no JSON object.</summary>
    /// <param name="kind">What the component's texts are read by.</param>
    public static SourceCatalog? Read(SourceText source, CatalogFile file, ComponentKind kind, Findings findings)
    {
        var root = JsonValue.Parse(source, findings);
        return root is null ? null : new SourceCatalogReader(source, file, kind, findings).Read(root, file);
    }

    private SourceCatalog? Read(JsonValue root, CatalogFile file)
    {
        var fields = new Fields(root, "the catalog", _source, _findings);
        if (!fields.IsObject) return null;
        fields.Any("$schema");
        MustBe(fields.Any("component", required: true), file.Component, "component", "its folder");
        var area = fields.Any("area", required: true);
        MustBe(area, file.Area, "area", "its file");
        if (!CatalogSchema.IsPascalName(file.Area, CatalogSchema.LongestAreaName))
            Error(area?.Offset ?? 0, Schema, $"the area name {Findings.Quote(file.Area)} is not PascalCase ASCII of at most {CatalogSchema.LongestAreaName} characters");
        var messages = fields.Object("messages", required: true);
        fields.Done();
        if (messages is null) return _catalog;
        if (messages.Members.Count > CatalogSchema.MostMessagesInAnArea)
            Error(messages.Offset, Schema, string.Create(CultureInfo.InvariantCulture,
                $"the area holds {messages.Members.Count} messages; the most is {CatalogSchema.MostMessagesInAnArea}"));
        _catalog.Messages = [.. messages.Members.Select(Message).OfType<SourceMessage>()];
        return _catalog;
    }

    private void MustBe(JsonValue? value, string expected, string name, string where)
    {
        if (value is not null && (value.Kind != JsonKind.String || value.Text != expected))
            Error(value.Offset, Schema, $"{Findings.Quote(name)} is {Findings.Quote(value.Text)}, but {where} says {Findings.Quote(expected)}");
    }

    private SourceMessage? Message(JsonMember member)
    {
        string name = member.Name;
        if (!CatalogSchema.IsPascalName(name, CatalogSchema.LongestMessageName))
            Error(member.Offset, Schema, $"the message name {Findings.Quote(name)} is not PascalCase ASCII of at most {CatalogSchema.LongestMessageName} characters");
        var fields = new Fields(member.Value, $"the message {name}", _source, _findings);
        if (!fields.IsObject) return null;

        var text = fields.Any("text");
        var fit = fields.Any("fit");
        if ((text is null) == (fit is null))
            Error(member.Offset, Schema, $"the message {name} has {(text is null ? "neither" : "both")} “text” {(text is null ? "nor" : "and")} “fit”");

        var argsValue = fields.Object("args");
        var args = argsValue is null ? [] : argsValue.Members.Select(Arg).OfType<Placeholder>().ToList();
        if (args.Count > CatalogFormat.MostPlaceholders)
            Error(argsValue!.Offset, Schema, $"the message {name} has more than {CatalogFormat.MostPlaceholders} placeholders");
        var plural = Selecting(fields, "plural", args, PlaceholderKind.Count, "count");
        var select = Selecting(fields, "select", args, PlaceholderKind.Enum, "enum");
        foreach (var arg in args)
            if (arg.Kind == PlaceholderKind.Enum && arg != select)
                Error(arg.Offset, Schema, $"the placeholder {arg.Name} is an enum, but “select” does not name it");

        string role = fields.Choice("role", CatalogSchema.Roles, required: true) ?? "";
        if (role is not ("report" or ""))
            foreach (var arg in args)
                if (arg.Style is "invariant" or "quoted")
                    Error(arg.Offset, Schema, $"the style {arg.Style} of {arg.Name} is for the role report, not {role}");

        var message = new SourceMessage
        {
            Catalog = _catalog,
            Name = name,
            Offset = member.Offset,
            Role = role,
            Args = args,
            Plural = plural,
            Select = select,
            Note = Note(fields, name),
            Max = fields.Integer("max", 1, 100_000),
            Cells = fields.Integer("cells", 1, 10_000),
            Safety = fields.True("safety"),
            Mnemonics = AccessKeyGroups(fields, role, name),
            Deferred = fields.True("deferred"),
            Reference = fields.Text("ref"),
            English = fields.True("english"),
            Sides = fields.True("sides"),
            Quotes = fields.Texts("quotes") ?? [],
            Variants = Texts(fit ?? text, fit is not null, name, plural, select, out int steps),
            Steps = steps,
        };
        fields.Done();
        CheckComponent(message);
        return message;
    }

    private string? Note(Fields fields, string name)
    {
        var note = fields.Any("note");
        string? text = fields.Text("note");
        if (note is null || text is null) return null;
        if (text.Length > CatalogSchema.LongestNote)
            Error(note.Offset, Schema, $"the note of {name} has more than {CatalogSchema.LongestNote} characters");
        if (text.Contains('\n')) Error(note.Offset, Schema, $"the note of {name} has a line break; a translation file writes it on one line");
        return text;
    }

    private IReadOnlyList<string> AccessKeyGroups(Fields fields, string role, string name)
    {
        var groups = fields.TextOrTexts("mnemonics");
        if (groups is null) return [];
        if (role.Length > 0 && !CatalogSchema.AccessKeyRoles.Contains(role))
            Error(fields.Any("mnemonics")!.Offset, Schema, $"the message {name} has “mnemonics”, but a text of the role {role} has no access key");
        return [.. groups.Select(g => g.Text)];
    }

    private Placeholder? Selecting(Fields fields, string field, IReadOnlyList<Placeholder> args, PlaceholderKind kind, string type)
    {
        string? name = fields.Text(field);
        if (name is null) return null;
        var arg = args.FirstOrDefault(a => a.Name == name);
        if (arg?.Kind == kind) return arg;
        Error(fields.Any(field)!.Offset, Schema, $"{Findings.Quote(field)} names {Findings.Quote(name)}, which is no placeholder of the type {type}");
        return null;
    }

    private Placeholder? Arg(JsonMember member)
    {
        string name = member.Name;
        if (!CatalogSchema.IsPlaceholderName(name))
            Error(member.Offset, Schema, $"the placeholder name {Findings.Quote(name)} is not a lower-case letter and up to 23 ASCII letters or digits");
        if (member.Value.Kind == JsonKind.String)
        {
            var type = Type(member.Value.Text, member.Value.Offset);
            if (type is null) return null;
            if (type.Kind is PlaceholderKind.Command or PlaceholderKind.Enum)
                Error(member.Value.Offset, Schema, $"the placeholder {name} needs an object with {string.Join(" and ", CatalogSchema.OptionsOf(type).Select(Findings.Quote))}");
            return new Placeholder { Name = name, Kind = type.Kind, Offset = member.Offset };
        }

        var fields = new Fields(member.Value, $"the placeholder {name}", _source, _findings);
        if (!fields.IsObject || fields.Text("type", required: true) is not { } typeName || Type(typeName, member.Value.Offset) is not { } kind) return null;
        bool Takes(string option) => CatalogSchema.OptionsOf(kind).Contains(option);
        string? style = Takes("style") ? fields.Choice("style", kind.Styles) : null;
        var arg = new Placeholder
        {
            Name = name,
            Kind = kind.Kind,
            Offset = member.Offset,
            Style = style,
            Max = Takes("max") ? fields.Integer("max", 1, ushort.MaxValue) : null,
            Example = fields.Text("example"),
            Chords = Takes("chord") ? Chords(fields, name) : [],
            CommandId = Takes("id") ? fields.Text("id", required: true) : null,
            EnumType = Takes("of") ? EnumType(fields, name) : null,
            Members = Takes("members") ? Members(fields, name) : [],
            IsPhrase = Takes("phrase") ? fields.Choice("phrase", ["counted"]) is not null : kind.Kind == PlaceholderKind.Duration && style == "long",
        };
        fields.Done();
        return arg;
    }

    private PlaceholderType? Type(string name, int offset)
    {
        var type = PlaceholderType.Find(name);
        if (type is null)
            Error(offset, Schema, $"{Findings.Quote(name)} is no placeholder type: {string.Join(", ", PlaceholderType.All.Select(t => t.Name))}");
        return type;
    }

    private IReadOnlyList<string> Chords(Fields fields, string name)
    {
        var one = fields.Any("chord");
        var several = fields.Texts("chords");
        if (one is not null && several is not null) Error(one.Offset, Schema, $"the placeholder {name} has both “chord” and “chords”");
        if (several is not null && several.Count is < CatalogSchema.LeastChords or > CatalogSchema.MostChords)
            Error(fields.Any("chords")!.Offset, Schema, $"“chords” of {name} holds {CatalogSchema.LeastChords} to {CatalogSchema.MostChords} chords");
        IReadOnlyList<Located> all = several ?? (fields.Text("chord") is { } chord ? [new Located(chord, one!.Offset)] : []);
        foreach (var text in all)
            if (!KeyChord.TryParse(text.Text, out var parsed)) Error(text.Offset, Schema, $"{Findings.Quote(text.Text)} is no key chord");
            else if (parsed.ToInvariantString() is var stored && stored != text.Text) Error(text.Offset, Schema, $"the chord {Findings.Quote(text.Text)} is written {Findings.Quote(stored)}");
        return [.. all.Select(c => c.Text)];
    }

    private string? EnumType(Fields fields, string name)
    {
        string? type = fields.Text("of", required: true);
        if (type is not null && !CatalogSchema.IsTypeName(type))
            Error(fields.Any("of")!.Offset, Schema, $"“of” of {name} is not the full name of a C# enum: {Findings.Quote(type)}");
        return type;
    }

    private IReadOnlyList<string> Members(Fields fields, string name)
    {
        var members = fields.Texts("members", required: true) ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member.Text.Length == 0 || !char.IsAsciiLetterLower(member.Text[0]) || !member.Text.All(char.IsAsciiLetterOrDigit))
                Error(member.Offset, Schema, $"{Findings.Quote(member.Text)} is not an enum member's name with its first letter in lower case");
            if (!seen.Add(member.Text)) Error(member.Offset, Schema, $"the member {member.Text} of {name} is listed twice");
        }
        if (members.Count == 0 && fields.Any("members") is { Kind: JsonKind.Array } empty)
            Error(empty.Offset, Schema, $"“members” of {name} is empty");
        return [.. seen];
    }

    private IReadOnlyList<Variant> Texts(JsonValue? value, bool hasSteps, string name, Placeholder? plural, Placeholder? select, out int steps)
    {
        steps = 0;
        if (value is null) return [];
        var variants = new List<Variant>();
        int? stepsOfAll = null;
        int count = (select?.Members.Count ?? 1) * (plural is null ? 1 : CatalogSchema.EnglishCategories.Count);
        if (count > CatalogSchema.MostVariants)
            Error(value.Offset, Schema, $"the message {name} has {count} texts; the most is {CatalogSchema.MostVariants}");
        foreach (var (member, ofMember) in Split(value, select?.Members, name, "member of its “select” placeholder"))
            foreach (var (category, leaf) in Split(ofMember, plural is null ? null : CatalogSchema.EnglishCategories, name, "plural category"))
            {
                if (!hasSteps)
                {
                    if (TextOf(leaf, member ?? category, name) is { } text) variants.Add(new Variant(member, category, null, text, leaf.Offset));
                    continue;
                }
                if (leaf.Kind != JsonKind.Array || leaf.Items.Count is < CatalogSchema.LeastSteps or > CatalogSchema.MostSteps)
                {
                    Error(leaf.Offset, Schema, $"“fit” of {name} is not a list of {CatalogSchema.LeastSteps} to {CatalogSchema.MostSteps} texts, widest first");
                    continue;
                }
                stepsOfAll ??= leaf.Items.Count;
                if (leaf.Items.Count != stepsOfAll)
                    Error(leaf.Offset, Variants, $"the message {name} has {stepsOfAll} width steps in one text and {leaf.Items.Count} in another");
                for (int step = 0; step < leaf.Items.Count; step++)
                    if (TextOf(leaf.Items[step], "step", name) is { } text) variants.Add(new Variant(member, category, step + 1, text, leaf.Items[step].Offset));
            }
        steps = stepsOfAll ?? 0;
        return variants;
    }

    // One value per key, or the value itself when the message has no such keys.
    private IEnumerable<(string? Key, JsonValue Value)> Split(JsonValue value, IReadOnlyList<string>? keys, string name, string what)
    {
        if (keys is null)
        {
            yield return (null, value);
            yield break;
        }
        if (value.Kind != JsonKind.Object)
        {
            Error(value.Offset, Variants, $"the message {name} needs one text per {what}: {string.Join(", ", keys)}");
            yield break;
        }
        foreach (var member in value.Members)
            if (!keys.Contains(member.Name))
                Error(member.Offset, Variants, $"{Findings.Quote(member.Name)} of {name} is no {what}: {string.Join(", ", keys)}");
        foreach (string key in keys)
        {
            if (value[key] is { } found) yield return (key, found);
            else Error(value.Offset, Variants, $"the message {name} has no text for the {what} {Findings.Quote(key)}");
        }
    }

    private string? TextOf(JsonValue value, string? key, string name)
    {
        if (value.Kind == JsonKind.Object)
            Error(value.Offset, Variants, $"the message {name} holds several texts where one stands; “select” and “plural” say what chooses among them");
        else if (value.Kind != JsonKind.String) Error(value.Offset, Schema, $"a text of {name} is not a string");
        else if (value.Text.Length == 0) Error(value.Offset, key is null ? Schema : Variants, $"a text of {name} is empty");
        else return value.Text;
        return null;
    }

    // What the components without a .NET runtime may hold: their readers know only this much (rule V-02).
    private void CheckComponent(SourceMessage message)
    {
        if (_kind == ComponentKind.Managed) return;
        bool plain = message.Plural is null && message.Select is null && message.Steps == 0;
        if (!plain) Error(message.Offset, Schema, $"a message of {_catalog.Component} has one text: no plural, no selector and no width steps");
        foreach (var arg in message.Args)
        {
            bool allowed = _kind switch
            {
                ComponentKind.Native => arg.Kind is PlaceholderKind.Text or PlaceholderKind.Path or PlaceholderKind.Name or PlaceholderKind.Code
                    || (arg.Kind == PlaceholderKind.Number && arg.Style == "plain"),
                ComponentKind.Setup => arg.Kind is PlaceholderKind.Text or PlaceholderKind.Code,
                _ => false,
            };
            if (!allowed)
                Error(arg.Offset, Schema, _kind switch
                {
                    ComponentKind.Native => $"the placeholder {arg.Name}: a message of FileCat.Native has only text, path, name, code and number with the style plain",
                    ComponentKind.Setup => $"the placeholder {arg.Name}: a message of FileCat.Setup has only text and code",
                    _ => $"the placeholder {arg.Name}: a message of FileCat.System has none",
                });
        }
    }

    private void Error(int offset, string rule, string message) => _findings.Error(_source, offset, rule, message);
}
