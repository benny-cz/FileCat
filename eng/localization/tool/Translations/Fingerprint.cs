using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// The fingerprints of <c>CONVERSION_RULES.md</c> §8.6: the SHA-256 of a JSON value in the one form that RFC 8785 gives it.
/// Members stand in the ordinal order of their names, nothing stands between the tokens, and a string escapes what JSON
/// requires and no more. The form is written here because the JSON library escapes characters by its version of Unicode.
/// </summary>
internal static class Fingerprint
{
    public const int Length = 64;

    /// <summary>In lower-case hexadecimal digits.</summary>
    public static string Of(JsonNode? value) => Of(Encoding.UTF8.GetBytes(Canonical(value)));

    public static string Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The fingerprint of a list of texts in its order.</summary>
    public static string Of(IEnumerable<string> texts) => Of(new JsonArray([.. texts.Select(t => (JsonNode)t)]));

    public static bool IsOne(string text) => text.Length == Length && text.All(char.IsAsciiHexDigitLower);

    public static string Canonical(JsonNode? value)
    {
        var text = new StringBuilder();
        Write(text, value);
        return text.ToString();
    }

    private static void Write(StringBuilder text, JsonNode? value)
    {
        switch (value)
        {
            case JsonObject members:
                text.Append('{');
                foreach (var (i, (name, member)) in members.OrderBy(m => m.Key, StringComparer.Ordinal).Index())
                {
                    if (i > 0) text.Append(',');
                    Write(text, name);
                    text.Append(':');
                    Write(text, member);
                }
                text.Append('}');
                break;
            case JsonArray items:
                text.Append('[');
                foreach (var (i, item) in items.Index())
                {
                    if (i > 0) text.Append(',');
                    Write(text, item);
                }
                text.Append(']');
                break;
            case not null when value.GetValueKind() == JsonValueKind.String: Write(text, value.GetValue<string>()); break;
            // The numbers of these files are whole ones, which have one form.
            default: text.Append(value?.ToJsonString() ?? "null"); break;
        }
    }

    private static void Write(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (char c in value)
            _ = c switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\b' => text.Append("\\b"),
                '\t' => text.Append("\\t"),
                '\n' => text.Append("\\n"),
                '\f' => text.Append("\\f"),
                '\r' => text.Append("\\r"),
                < ' ' => text.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)),
                _ => text.Append(c),
            };
        text.Append('"');
    }
}
