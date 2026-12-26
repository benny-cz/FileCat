using System.Globalization;
using System.Text;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Commands;

/// <summary>
/// A person's own titles of commands and labels of the function-key bar: <c>lang/&lt;culture&gt;.json</c> in the settings
/// folder, an object that gives a text to a command's ID and to "ID#bar". The desktop application reads it, and no process
/// that is elevated does. It is no translation: a command that the file does not name keeps the text that FileCat has for it.
/// </summary>
public static class CommandLabelFile
{
    [Technical]
    public const string FolderName = "lang";

    /// <summary>What a command's ID ends with where the text is the label of its function key.</summary>
    [Technical]
    internal const string KeyBarEnding = "#bar";

    private const int MostBytes = 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    // As every settings file: a person may have written it.
    private static readonly JsonDocumentOptions Leniently = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The texts of the closest file, "cs-CZ" before "cs"; none for a file that cannot be read. It never throws.</summary>
    /// <param name="culture">The system's language (<see cref="Loc.SystemUICulture"/>), whatever language FileCat runs in.</param>
    public static IReadOnlyDictionary<string, string> Read(string settingsDirectory, CultureInfo culture)
    {
        string folder = Path.Combine(settingsDirectory, FolderName);
        if (ProcessAuthority.IsElevatedOrRoot || !Directory.Exists(folder)) return None;
        for (var closest = culture; closest.Name.Length > 0; closest = closest.Parent)
        {
            string file = Path.Combine(folder, closest.Name + ".json");
            try
            {
                if (JsonFileStore.ReadPrimary(file, MostBytes) is not { } bytes) continue;
                if (TextsOf(bytes) is { } texts) return texts;
                Diagnostics.AppLog.Warn($"{FolderName}/{Path.GetFileName(file)} was not read: it is not a JSON object");
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Diagnostics.AppLog.Warn($"{FolderName}/{Path.GetFileName(file)} was not read: {Fault.English(ex)}");
            }
            return None;
        }
        return None;
    }

    /// <summary>The texts, or null when the file holds no JSON object.</summary>
    private static Dictionary<string, string>? TextsOf(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var file = JsonDocument.Parse(reader.ReadToEnd(), Leniently);
        if (file.RootElement.ValueKind != JsonValueKind.Object) return null;
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in file.RootElement.EnumerateObject())
            if (member.Value.ValueKind == JsonValueKind.String && member.Value.GetString() is { } text && IsLabel(text)) texts[member.Name] = text;
        return texts;
    }

    /// <summary>A label shows something, in one line, and does not turn the direction of what stands around it.</summary>
    private static bool IsLabel(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (char c in text)
            if (char.IsControl(c) || c is (char)0x2028 or (char)0x2029 || TextDirection.IsControl(c)) return false;
        return true;
    }
}
