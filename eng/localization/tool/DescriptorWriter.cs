using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using FileCat.Core.Commands;

namespace FileCat.Localization.Tool;

/// <summary>
/// Writes what the runtime needs to render a stored reference to a message (<c>CATALOG_FORMAT.md</c> §10.2): a table of the
/// deferred messages in the order of their IDs.
/// </summary>
internal static class DescriptorWriter
{
    private const int FingerprintVersion = 1;
    private const int NoPlural = 255;
    private static readonly JsonWriterOptions PlainJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="messages">A component's messages in the order of its index.</param>
    public static byte[] Write(IReadOnlyList<SourceMessage> messages)
    {
        var deferred = messages.Index().Where(m => m.Item.IsDeferred).OrderBy(m => m.Item.Id, StringComparer.Ordinal).ToList();
        var table = new ByteWriter();
        table.Int32(deferred.Count);
        foreach (var (position, message) in deferred)
        {
            table.Text(message.Id);
            table.Int32(position);
            table.Byte(message.Plural is null ? NoPlural : message.PositionOf(message.Plural));
            table.Byte(message.Steps);
            table.Raw(FingerprintOf(message));
            table.List(message.Args, arg =>
            {
                table.Byte((int)arg.Kind);
                table.Byte(arg.Style is null ? 0 : PlaceholderType.Of(arg.Kind).StyleCode(arg.Style));
                table.UInt16(arg.Max ?? 0);
                if (arg.Kind == PlaceholderKind.Enum) table.List(arg.Members, table.Text);
                if (arg.Kind == PlaceholderKind.Key) table.List([.. InvariantChords(arg)], table.Text);
                if (arg.Kind == PlaceholderKind.Command) table.Text(arg.CommandId!);
            });
        }
        return table.ToArray();
    }

    /// <summary>
    /// What the values of a stored reference were written for. A message that takes other values later has another
    /// fingerprint, and an old reference to it shows the text that was saved with it.
    /// </summary>
    private static byte[] FingerprintOf(SourceMessage message)
    {
        var bytes = new MemoryStream();
        using (var json = new Utf8JsonWriter(bytes, PlainJson))
        {
            json.WriteStartArray();
            json.WriteNumberValue(FingerprintVersion);
            json.WriteStartArray();
            foreach (var arg in message.Args) WriteArgument(json, arg);
            json.WriteEndArray();
            json.WriteStringValue(message.Plural?.Name);
            if (message.Select is { } select)
            {
                json.WriteStartArray();
                json.WriteStringValue(select.EnumType);
                WriteTexts(json, select.Members);
                json.WriteEndArray();
            }
            else json.WriteNullValue();
            json.WriteEndArray();
        }
        return SHA256.HashData(bytes.ToArray());
    }

    /// <summary>The argument's name, its type and, in the order of their names, the options that say what its value is.</summary>
    private static void WriteArgument(Utf8JsonWriter json, Placeholder arg)
    {
        var type = PlaceholderType.Of(arg.Kind);
        json.WriteStartArray();
        json.WriteStringValue(arg.Name);
        json.WriteStringValue(type.Name);
        json.WriteStartObject();
        switch (arg.Kind)
        {
            case PlaceholderKind.Key:
                json.WritePropertyName("chords");
                WriteTexts(json, InvariantChords(arg));
                break;
            case PlaceholderKind.Command:
                json.WriteString("id", arg.CommandId);
                break;
            case PlaceholderKind.Enum:
                json.WritePropertyName("members");
                WriteTexts(json, arg.Members);
                json.WriteString("type", arg.EnumType);
                break;
            default:
                if (type.Max > 0) json.WriteNumber("max", arg.Max ?? type.Max);
                if (type.Styles.Length > 0) json.WriteString("style", arg.Style ?? (type.HasSwitch ? null : type.Styles[0]));
                break;
        }
        json.WriteEndObject();
        json.WriteEndArray();
    }

    private static IEnumerable<string> InvariantChords(Placeholder arg) => arg.Chords.Select(c => KeyChord.Parse(c).ToInvariantString());

    private static void WriteTexts(Utf8JsonWriter json, IEnumerable<string> texts)
    {
        json.WriteStartArray();
        foreach (string text in texts) json.WriteStringValue(text);
        json.WriteEndArray();
    }
}
