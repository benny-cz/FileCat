using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FileCat.Localization.Tool;

internal enum JsonKind { Object, Array, String, Number, Boolean, Null }

internal readonly record struct JsonMember(string Name, int Offset, JsonValue Value);

/// <summary>
/// A JSON value that knows its place in the file, so that a finding can name it. Comments, trailing commas and a member
/// that stands twice in one object are errors of rule V-01.
/// </summary>
internal sealed class JsonValue
{
    private const int DeepestLevel = 32;

    private JsonValue(JsonKind kind, int offset) => (Kind, Offset) = (kind, offset);

    public JsonKind Kind { get; }
    public int Offset { get; }

    /// <summary>A string's value; a number or a literal as the file writes it.</summary>
    public string Text { get; private init; } = "";

    public IReadOnlyList<JsonMember> Members { get; private init; } = [];
    public IReadOnlyList<JsonValue> Items { get; private init; } = [];

    public JsonValue? this[string name]
    {
        get
        {
            foreach (var member in Members)
                if (member.Name == name) return member.Value;
            return null;
        }
    }

    /// <summary>Null, with one finding, when the file is not JSON.</summary>
    public static JsonValue? Parse(SourceText source, Findings findings)
    {
        try
        {
            var reader = new Utf8JsonReader(source.Bytes, new JsonReaderOptions { MaxDepth = DeepestLevel });
            reader.Read();
            var value = Read(ref reader, source, findings);
            reader.Read(); // anything but the end of the file throws
            return value;
        }
        catch (JsonException problem)
        {
            string message = problem.Message;
            int place = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
            findings.Error(source, source.Offset(problem.LineNumber ?? 0, problem.BytePositionInLine ?? 0), "V-01",
                "not valid JSON: " + (place < 0 ? message : message[..place]));
            return null;
        }
    }

    private static JsonValue Read(ref Utf8JsonReader reader, SourceText source, Findings findings)
    {
        int offset = (int)reader.TokenStartIndex;
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                var members = new List<JsonMember>();
                var names = new HashSet<string>(StringComparer.Ordinal);
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    int nameOffset = (int)reader.TokenStartIndex;
                    string name = String(ref reader);
                    reader.Read();
                    var value = Read(ref reader, source, findings);
                    if (names.Add(name)) members.Add(new JsonMember(name, nameOffset, value));
                    else findings.Error(source, nameOffset, "V-01", $"the member {Findings.Quote(name)} stands twice in one object");
                }
                return new JsonValue(JsonKind.Object, offset) { Members = members };
            case JsonTokenType.StartArray:
                var items = new List<JsonValue>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) items.Add(Read(ref reader, source, findings));
                return new JsonValue(JsonKind.Array, offset) { Items = items };
            case JsonTokenType.String:
                return new JsonValue(JsonKind.String, offset) { Text = String(ref reader) };
            default:
                var kind = reader.TokenType switch
                {
                    JsonTokenType.Number => JsonKind.Number,
                    JsonTokenType.True or JsonTokenType.False => JsonKind.Boolean,
                    _ => JsonKind.Null,
                };
                return new JsonValue(kind, offset) { Text = Encoding.ASCII.GetString(reader.ValueSpan) };
        }
    }

    private static string String(ref Utf8JsonReader reader)
    {
        try { return reader.GetString()!; }
        catch (InvalidOperationException) { return WithLoneSurrogates(Encoding.UTF8.GetString(reader.ValueSpan)); }
    }

    // The reader refuses an escape that is half of a surrogate pair. The text is decoded all the same, because the rule that
    // forbids such a character (V-07) names it and its place.
    private static string WithLoneSurrogates(string escaped)
    {
        var text = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] != '\\') { text.Append(escaped[i]); continue; }
            char kind = escaped[++i];
            if (kind == 'u')
            {
                text.Append((char)ushort.Parse(escaped.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                i += 4;
            }
            else text.Append(kind switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', _ => kind });
        }
        return text.ToString();
    }
}
