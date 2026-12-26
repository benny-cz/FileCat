// l10n-file: technical (the localization runtime itself: names in the stored form of a message)
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>
/// The form in which a record keeps a text: the English, and the message with its values, from which a later start renders the
/// text for its own language and region (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.12.1).
/// </summary>
internal static class StoredText
{
    private const int MostBytes = 16 << 10;

    /// <summary>A text, a text inside it, and so on.</summary>
    private const int MostLevels = 4;

    private const string DateFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";
    private const string Windows = "windows", Slash = "slash";
    private static readonly JsonWriterOptions PlainJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(LocalizedText text, bool withRendering)
    {
        var stored = Json(json => WriteText(json, text, withRendering, 1));
        if (stored.Length <= MostBytes) return Encoding.UTF8.GetString(stored);

        // Too long for a record, which then holds the beginning of the English.
        string english = text.ToEnglish();
        int fits = 0;
        for (int above = english.Length + 1; above - fits > 1;)
        {
            int length = (fits + above) / 2;
            if (EnglishAlone(length).Length <= MostBytes) fits = length;
            else above = length;
        }
        return Encoding.UTF8.GetString(EnglishAlone(fits));

        ReadOnlySpan<byte> EnglishAlone(int length)
        {
            if (length < english.Length && length > 0 && char.IsSurrogatePair(english[length - 1], english[length])) length--;
            return Json(json =>
            {
                json.WriteStartObject();
                json.WriteString("en", english.AsSpan(0, length));
                json.WriteEndObject();
            });
        }
    }

    public static LocalizedText Read(string? stored, string? english)
    {
        try
        {
            if (!string.IsNullOrEmpty(stored) && Encoding.UTF8.GetByteCount(stored) <= MostBytes)
            {
                using var document = JsonDocument.Parse(stored);
                if (LevelsOf(document.RootElement) <= MostLevels && ReadText(document.RootElement) is { } text) return text;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // No JSON, or half a surrogate pair in it. The English serves.
        }
        return new LocalizedText(new StoredContent(null, 1, english ?? ""), english ?? "");
    }

    private static void WriteText(Utf8JsonWriter json, LocalizedText text, bool withRendering, int level)
    {
        // What this process could not resolve another one may.
        if (text.Content is StoredContent { Stored: { } stored } unresolved && level + unresolved.Levels - 1 <= MostLevels)
        {
            json.WriteRawValue(stored);
            return;
        }
        json.WriteStartObject();
        json.WriteString("en", text.ToEnglish());
        if (level < MostLevels || text.Content is not MessageContent { Args: var args } || !Array.Exists(args, a => a.Message is not null))
        {
            WriteContent(json, text.Content, withRendering, level);
            if (withRendering)
            {
                json.WriteString("lang", Loc.Language.Id);
                json.WriteString("ui", text.Render(Loc.Current.Bare));
            }
        }
        json.WriteEndObject();
    }

    private static void WriteContent(Utf8JsonWriter json, TextContent content, bool withRendering, int level)
    {
        if (content is MessageContent message && message.Table.Describe(message.Message) is { } described && Fits(message.Args, described))
        {
            json.WriteString("m", message.Id);
            json.WriteString("sig", described.Signature);
            if (described.Args.All(a => a.IsFixed)) return;
            json.WriteStartArray("a");
            foreach (var (argument, value) in described.Args.Zip(message.Args))
            {
                if (argument.Kind == PlaceholderKind.Enum) json.WriteStringValue(message.MemberOf(described));
                else if (!argument.IsFixed) WriteValue(json, value, withRendering, level);
            }
            json.WriteEndArray();
        }
        else if (content is ValueContent { Value: var value } && IsFinite(value))
        {
            var type = PlaceholderType.Of(value.Kind);
            json.WriteStartObject("v");
            json.WriteString("t", type.Name);
            json.WritePropertyName("a");
            WriteValue(json, value, withRendering, level);
            if (type.StyleName(value.Style) is { } style) json.WriteString("s", style);
            if (type.Max > 0 && value.Max != type.Max) json.WriteNumber("x", value.Max);
            json.WriteEndObject();
        }
    }

    /// <summary>A call from hand-written code could pass other values than the message declares.</summary>
    private static bool Fits(MessageArg[] values, MessageDescriptor described) =>
        values.Length == described.Args.Count && described.Args.Zip(values).All(pair => pair is var (argument, value)
            && (argument.Kind == PlaceholderKind.Enum || !value.IsNone && value.Kind == argument.Kind && value.Style == argument.Style
                && value.Max == argument.Max && IsFinite(value)));

    private static bool IsFinite(in MessageArg value) => !value.IsDouble || double.IsFinite(value.Double);

    private static void WriteValue(Utf8JsonWriter json, in MessageArg value, bool withRendering, int level)
    {
        switch (value.Kind)
        {
            case PlaceholderKind.Name or PlaceholderKind.Text or PlaceholderKind.Code or PlaceholderKind.Command:
                json.WriteStringValue(Whole(value.String));
                break;
            case PlaceholderKind.Path:
                json.WriteStartObject();
                json.WriteString("text", Whole(value.String));
                json.WriteString("syntax", value.PathValue.Syntax == PathSyntax.Windows ? Windows : Slash);
                json.WriteEndObject();
                break;
            case PlaceholderKind.Msg:
                if (value.Message is { } text) WriteText(json, text, withRendering, level + 1);
                else json.WriteNullValue();
                break;
            case PlaceholderKind.TimeLeft:
                json.WriteStartArray();
                json.WriteNumberValue(value.Estimate.Likely.Ticks);
                json.WriteNumberValue(value.Estimate.Pessimistic.Ticks);
                json.WriteEndArray();
                break;
            case PlaceholderKind.Date or PlaceholderKind.Time or PlaceholderKind.DateTime:
                var utc = value.IsUtc ? value.Moment : DateTime.SpecifyKind(value.Moment, DateTimeKind.Local).ToUniversalTime();
                json.WriteStringValue(utc.ToString(DateFormat, CultureInfo.InvariantCulture));
                break;
            case PlaceholderKind.Key when value.Chords is [var chord]:
                json.WriteStringValue(chord.ToInvariantString());
                break;
            case PlaceholderKind.Key:
                json.WriteStartArray();
                foreach (var chord in value.Chords ?? []) json.WriteStringValue(chord.ToInvariantString());
                json.WriteEndArray();
                break;
            default:
                if (value.IsDouble) json.WriteNumberValue(value.Double);
                else json.WriteNumberValue(value.Integer);
                break;
        }
    }

    /// <summary>
    /// JSON cannot hold half a surrogate pair, which a file's name on Windows can. It is written as the escape that FileCat shows
    /// for it, so the text looks the same when it is read back.
    /// </summary>
    private static string? Whole(string? value)
    {
        if (value is null || !value.Any(char.IsSurrogate)) return value;
        var whole = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsSurrogatePair(value, i)) whole.Append(value, i++, 2);
            else if (char.IsSurrogate(value[i])) whole.Append(CultureInfo.InvariantCulture, $"{(char)92}u{(int)value[i]:X4}");
            else whole.Append(value[i]);
        }
        return whole.ToString();
    }

    /// <summary>Counts the text itself and the texts inside it. A path is an object too, but it has no English.</summary>
    private static int LevelsOf(JsonElement text) =>
        1 + (text.ValueKind == JsonValueKind.Object && text.TryGetProperty("a", out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(IsText).Select(LevelsOf).DefaultIfEmpty().Max()
            : 0);

    private static bool IsText(JsonElement json) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty("en", out _);

    /// <summary>The first that is there and fits: the message, the value, the rendering, the English. Null for no stored text at all.</summary>
    private static LocalizedText? ReadText(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "en") is not { } english) return null;
        return new LocalizedText(ReadMessage(json) ?? ReadValue(json) ?? new StoredContent(json.GetRawText(), LevelsOf(json), english, String(json, "lang"), String(json, "ui")),
            english);
    }

    private static TextContent? ReadMessage(JsonElement json)
    {
        if (String(json, "m") is not { } id) return null;
        string? member = null;
        if (id.IndexOf('[') is > 0 and var bracket && id.EndsWith(']')) (id, member) = (id[..bracket], id[(bracket + 1)..^1]);
        if (Loc.FindMessage(id) is not var (table, described) || String(json, "sig") != described.Signature) return null;

        int variant = member is null ? 0 : described.Members.IndexOf(member);
        if (variant < 0 || member is null != (described.Members.Length == 0)) return null;
        var values = json.TryGetProperty("a", out var array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().ToList() : [];
        if (values.Count != described.Args.Count(a => !a.IsFixed)) return null;

        var args = new MessageArg[described.Args.Count];
        for (int i = 0, next = 0; i < args.Length; i++)
        {
            var argument = described.Args[i];
            if (argument.CommandId is { } command) args[i] = MessageArg.Command(command);
            else if (argument.IsFixed) args[i] = MessageArg.Keys(argument.Chords);
            else if (argument.Kind == PlaceholderKind.Enum)
            {
                // The accessor passes no value for the selector either.
                if (values[next++] is not { ValueKind: JsonValueKind.String } key || key.GetString() != member) return null;
            }
            else if (ReadValue(values[next++], argument.Kind, argument.Style, argument.Max) is { } value) args[i] = value;
            else return null;
        }
        bool isPlural = described.Plural >= 0;
        return new MessageContent(table, described.Message, variant, isPlural ? args[described.Plural].Integer : 0, isPlural, 0, args);
    }

    private static TextContent? ReadValue(JsonElement json)
    {
        if (!json.TryGetProperty("v", out var stored) || stored.ValueKind != JsonValueKind.Object || PlaceholderType.Find(String(stored, "t")) is not { } type) return null;
        if (type.Kind is PlaceholderKind.Msg or PlaceholderKind.Enum || !stored.TryGetProperty("a", out var value)) return null;
        byte style = 0;
        if (stored.TryGetProperty("s", out _))
        {
            if (String(stored, "s") is not { } name || !type.Styles.Contains(name)) return null;
            style = type.StyleCode(name);
        }
        int max = type.Max;
        if (stored.TryGetProperty("x", out var longest) && !(max > 0 && longest.ValueKind == JsonValueKind.Number && longest.TryGetInt32(out max) && max is > 0 and <= ushort.MaxValue))
            return null;
        return ReadValue(value, type.Kind, style, max) is { } read ? new ValueContent(read) : null;
    }

    /// <summary>A value of the type, or null when the JSON holds none.</summary>
    private static MessageArg? ReadValue(JsonElement json, PlaceholderKind kind, byte style, int max)
    {
        // Beside a value, the word null would be a text that is null (MessageArg's conversions), and not the absence of a value.
        MessageArg? none = null;
        switch (kind)
        {
            case PlaceholderKind.Name: return IsString(out string? name) ? MessageArg.Name(name, max) : none;
            case PlaceholderKind.Text: return IsString(out string? text) ? MessageArg.Text(text, max) : none;
            case PlaceholderKind.Code: return IsString(out string? code) ? MessageArg.Code(code) : none;
            case PlaceholderKind.Command: return json.ValueKind == JsonValueKind.String ? MessageArg.Command(json.GetString()!) : none;
            case PlaceholderKind.Path:
                if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("text", out var path) || path.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return null;
                return String(json, "syntax") switch
                {
                    Windows => MessageArg.Path(new PathValue(path.GetString(), PathSyntax.Windows), max, quoted: style != 0),
                    Slash => MessageArg.Path(new PathValue(path.GetString(), PathSyntax.Slash), max, quoted: style != 0),
                    _ => none,
                };
            case PlaceholderKind.Msg:
                if (json.ValueKind == JsonValueKind.Null) return MessageArg.Msg(null);
                return ReadText(json) is { } inner ? MessageArg.Msg(inner) : none;

            case PlaceholderKind.Count: return IsInteger(json, out long count) ? MessageArg.Count(count, invariant: style != 0) : none;
            case PlaceholderKind.Ordinal: return IsInteger(json, out long ordinal) ? MessageArg.Ordinal(ordinal) : none;
            case PlaceholderKind.Size: return IsInteger(json, out long bytes) ? MessageArg.Size(bytes, (SizeStyle)style) : none;
            case PlaceholderKind.Duration: return IsInteger(json, out long ticks) ? MessageArg.Duration(new TimeSpan(ticks), (DurationStyle)style) : none;
            case PlaceholderKind.Number when (NumberStyle)style is NumberStyle.Decimal1 or NumberStyle.Decimal2 or NumberStyle.Fixed1 or NumberStyle.Fixed2:
                return IsFraction(out double number) ? MessageArg.Number(number, (NumberStyle)style) : none;
            case PlaceholderKind.Number: return IsInteger(json, out long integer) ? MessageArg.Number(integer, (NumberStyle)style) : none;
            case PlaceholderKind.Rate: return IsFraction(out double rate) ? MessageArg.Rate(rate, average: style != 0) : none;
            case PlaceholderKind.Percent: return IsFraction(out double fraction) ? MessageArg.Percent(fraction, decimal1: style != 0) : none;
            case PlaceholderKind.TimeLeft:
                return json.ValueKind == JsonValueKind.Array && json.GetArrayLength() == 2 && IsInteger(json[0], out long likely) && IsInteger(json[1], out long pessimistic)
                    ? MessageArg.TimeLeft(new TimeEstimate(new TimeSpan(likely), new TimeSpan(pessimistic)))
                    : none;

            case PlaceholderKind.DateTime: return IsTime(out var moment) ? MessageArg.DateAndTime(moment, (DateStyle)style) : none;
            case PlaceholderKind.Date: return IsTime(out var day) ? MessageArg.Date(day, (DateStyle)style) : none;
            case PlaceholderKind.Time: return IsTime(out var time) ? MessageArg.Time(time, (DateStyle)style) : none;

            case PlaceholderKind.Key:
                var chords = new List<KeyChord>();
                foreach (var one in json.ValueKind == JsonValueKind.Array ? json.EnumerateArray().ToList() : [json])
                {
                    if (one.ValueKind != JsonValueKind.String || !KeyNames.TryChord(one.GetString(), out var chord)) return null;
                    chords.Add(chord);
                }
                return MessageArg.Keys([.. chords]);
            default: return null;
        }

        bool IsString(out string? value)
        {
            value = json.ValueKind == JsonValueKind.String ? json.GetString() : null;
            return json.ValueKind is JsonValueKind.String or JsonValueKind.Null;
        }

        bool IsFraction(out double value)
        {
            value = 0;
            return json.ValueKind == JsonValueKind.Number && json.TryGetDouble(out value) && double.IsFinite(value);
        }

        bool IsTime(out DateTime local)
        {
            bool isTime = DateTime.TryParseExact(json.ValueKind == JsonValueKind.String ? json.GetString() : null, DateFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc);
            local = utc.ToLocalTime();
            return isTime;
        }

        static bool IsInteger(JsonElement json, out long value)
        {
            value = 0;
            return json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out value);
        }
    }

    private static string? String(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static ReadOnlySpan<byte> Json(Action<Utf8JsonWriter> write)
    {
        var bytes = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(bytes, PlainJson)) write(json);
        return bytes.WrittenSpan;
    }
}
