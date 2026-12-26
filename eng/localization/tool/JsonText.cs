using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes the JSON files that people read and merge: two spaces of indentation, LF line ends, members in the order given,
/// and an object or a list on one line where it fits.
/// </summary>
internal static class JsonText
{
    private const int LineLength = 150;

    // Letters of every script stand in the file as themselves.
    private static readonly JsonSerializerOptions s_options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A whole file. Its top object and what stands directly in it are never on one line.</summary>
    public static string File(JsonObject root)
    {
        var text = new StringBuilder();
        Write(text, root, level: 0, lead: 0, mustBreak: 1);
        return text.Append('\n').ToString();
    }

    /// <summary>A value that stands in a file with some levels around it, after <paramref name="lead"/> characters on its line.</summary>
    public static string Value(JsonNode? value, int level, int lead)
    {
        var text = new StringBuilder();
        Write(text, value, level, lead, mustBreak: -1);
        return text.ToString();
    }

    public static string Quote(string text) => JsonSerializer.Serialize(text, s_options);

    private static void Write(StringBuilder text, JsonNode? value, int level, int lead, int mustBreak)
    {
        string line = OnOneLine(value);
        bool isEmpty = value is JsonObject { Count: 0 } or JsonArray { Count: 0 };
        if (isEmpty || value is not (JsonObject or JsonArray) || level > mustBreak && lead + line.Length <= LineLength)
        {
            text.Append(line);
            return;
        }
        string indent = new(' ', 2 * (level + 1));
        text.Append(value is JsonObject ? "{\n" : "[\n");
        bool isFirst = true;
        foreach (var (name, member) in value is JsonObject o ? o.Select(m => ((string?)m.Key, m.Value)) : ((JsonArray)value).Select(i => ((string?)null, i)))
        {
            if (!isFirst) text.Append(",\n");
            isFirst = false;
            string key = name is null ? "" : Quote(name) + ": ";
            text.Append(indent).Append(key);
            // A comma follows most values.
            Write(text, member, level + 1, indent.Length + key.Length + 1, mustBreak);
        }
        text.Append('\n').Append(' ', 2 * level).Append(value is JsonObject ? '}' : ']');
    }

    private static string OnOneLine(JsonNode? value) => value switch
    {
        JsonObject { Count: 0 } => "{}",
        JsonObject o => "{ " + string.Join(", ", o.Select(m => Quote(m.Key) + ": " + OnOneLine(m.Value))) + " }",
        JsonArray list => "[" + string.Join(", ", list.Select(OnOneLine)) + "]",
        null => "null",
        _ => value.ToJsonString(s_options),
    };
}
