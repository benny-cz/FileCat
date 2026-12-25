using System.Globalization;
using System.Text.RegularExpressions;

namespace FileCat.Tests;

/// <summary>
/// The texts of FileCat's cabinet support by the IDs of <c>docs/design/cab/UI_TEXT.md</c>. The source catalogs hold them. The
/// document's own rows, those outside the comments of <c>filecat-l10n docs</c>, hold the others: the whole texts that the
/// program puts together from several messages, and the texts that no catalog has yet. The largest lengths are the document's.
/// </summary>
internal static class CabUiText
{
    internal const string IdPattern = @"CAB-(?:[A-Z0-9]+-)+[A-Z0-9]+[a-z]*";

    /// <summary>A row of the document. Without a text of its own its cell shows what the catalogs say.</summary>
    private sealed record Row(string? OwnText, int? Maximum);

    private static readonly Regex Placeholder = new(@"\{([A-Za-z0-9]+)\}");
    private static readonly Lazy<Dictionary<string, Row>> Rows = new(ReadRows);

    internal static string RepositoryRoot => CatalogForTests.Root;

    /// <summary>The text of an ID. Its placeholders stay, except those that always stand for the same value.</summary>
    /// <param name="count">The number that the text follows; 1 gives the text for one.</param>
    /// <param name="choice">The member of the text's selector; without it the first one.</param>
    internal static string Text(string id, long? count = null, string? choice = null)
    {
        if (OwnText(id) is { } own) return own;
        var messages = MessagesOf(id);
        if (choice is not null && !messages.Any(m => m.VariantKeys.Contains($"[{choice}]"))) throw new ArgumentException($"{id} has no text for {choice}.");
        return string.Join(' ', messages.Select(message =>
        {
            string variant = $"[{choice}]" is var chosen && message.VariantKeys.Contains(chosen) ? chosen : message.VariantKeys[0];
            if (message.Plural is not { } plural) return WithConstants(id, message.Texts[variant]);
            string text = count == 1 ? message.Texts[variant + "#one"].Replace("{" + plural.Name + "}", Number(1), StringComparison.Ordinal) : message.Texts[variant + "#other"];
            return WithConstants(id, text);
        }));
    }

    internal static string Title(string id) => TextOf(id + "/Title");

    internal static string Action(string id) => TextOf(id + "/Proceed label");

    /// <summary>What a refused cabinet says: why FileCat does not change it, and what a person can do instead.</summary>
    internal static string Refusal(string id) => Text(id) + " " + Text("CAB-RO-NEXT");

    /// <summary>The text with a value for each placeholder. A value that the text does not have is a mistake of the test.</summary>
    internal static string Fill(string id, IEnumerable<KeyValuePair<string, object>> values, long? count = null, string? choice = null)
    {
        var markers = values.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var names = OwnText(id) is { } own ? Placeholder.Matches(own).Select(match => match.Groups[1].Value) : MessagesOf(id).SelectMany(m => m.Placeholders).Select(p => p.Name);
        if (markers.Keys.Except(names).FirstOrDefault() is { } unknown) throw new ArgumentException($"{id} has no placeholder {unknown}.");
        return Placeholder.Replace(Text(id, count, choice), match => markers[match.Groups[1].Value] switch
        {
            int number => Number(number),
            long number => Number(number),
            var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        });
    }

    /// <summary>The IDs with a largest length. A text can consist of several sentences, and each can have several forms.</summary>
    internal static IEnumerable<(string Id, IReadOnlyList<IReadOnlyCollection<string>> Sentences, int Maximum)> WithMaximums => Rows.Value
        .Where(row => row.Value.Maximum.HasValue).Select(row => (row.Key, Forms(row.Key), row.Value.Maximum!.Value));

    /// <summary>The IDs whose text the document has itself.</summary>
    internal static IEnumerable<string> OwnToDocument => Rows.Value.Where(row => row.Value.OwnText is not null).Select(row => row.Key);

    /// <summary>Whether the document gives this ID to a text.</summary>
    internal static bool IsAssigned(string id) => Rows.Value.ContainsKey(id) || CatalogForTests.ByRef(id).Count > 0;

    /// <summary>A whole number as a person sees it. The product follows the regional format of the test too.</summary>
    internal static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>What a placeholder always stands for: a limit of the format or a key. The product takes them from constants of its own.</summary>
    private static string? Constant(string id, string name) => (name, id) switch
    {
        ("f3", _) => "F3",
        ("f5", _) => "F5",
        ("limit", "CAB-OP-01") => Number(65_535),
        ("limit", "CAB-RO-07" or "CAB-OP-05") => Number(1_024),
        ("limit", "CAB-OP-03" or "CAB-OP-04" or "CAB-OP-11") => "2 GiB",
        ("margin", "CAB-OP-03" or "CAB-OP-11") => "32 KiB",
        ("largest", "CAB-P-05") => "2 MiB",
        _ => null,
    };

    private static string WithConstants(string id, string text) => Placeholder.Replace(text, match => Constant(id, match.Groups[1].Value) ?? match.Value);

    private static string? OwnText(string id) => Rows.Value.TryGetValue(id, out var row) ? row.OwnText : null;

    private static IReadOnlyList<IReadOnlyCollection<string>> Forms(string id) => OwnText(id) is { } own
        ? [[own]] : [.. MessagesOf(id).Select(message => (IReadOnlyCollection<string>)[.. message.Texts.Values.Select(text => WithConstants(id, text))])];

    /// <summary>The messages of a text, one for each sentence that is a message of its own.</summary>
    private static IReadOnlyList<MessageInfo> MessagesOf(string id) =>
        CatalogForTests.ByRef(id) is { Count: > 0 } messages ? messages
        : CatalogForTests.ByRef(id + "/Text") is { Count: > 0 } texts ? texts : throw new KeyNotFoundException($"No text has the ID {id}.");

    private static string TextOf(string reference) =>
        CatalogForTests.ByRef(reference) is [var message] ? message.Texts[""] : throw new KeyNotFoundException($"No text has the reference {reference}.");

    private static Dictionary<string, Row> ReadRows()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "design", "cab", "UI_TEXT.md"));
        string[] sections = Regex.Split(source, @"(?m)^## [1-8]\. ");
        if (sections.Length != 9) throw new InvalidDataException("Expected CAB text sections 1 through 8.");
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (string section in sections[2..]) ReadTables(section, rows);

        AddDefinition(4, "CAB-D-01", "Format line \\(CAB-D-01\\): `([^`]+)`");
        foreach (string id in new[] { "CAB-S-08a", "CAB-S-08c", "CAB-S-08d" })
            AddDefinition(5, id, $"{id} \"([^\"]+)\"");
        return rows;

        void AddDefinition(int section, string id, string pattern)
        {
            var matches = Regex.Matches(string.Join(' ', sections[section].Split('\n').Select(line => line.Trim())), pattern);
            if (matches.Count != 1) throw new InvalidDataException($"Expected one definition for {id}.");
            rows.Add(id, new(matches[0].Groups[1].Value, null));
        }
    }

    private static void ReadTables(string section, Dictionary<string, Row> rows)
    {
        bool fromCatalogs = false;
        string[]? header = null;
        string? row = null;
        foreach (string line in section.Split('\n').Select(line => line.Trim()))
        {
            if (row is null && !line.StartsWith('|'))
            {
                if (line.StartsWith("<!-- l10n:", StringComparison.Ordinal)) fromCatalogs = line.StartsWith("<!-- l10n:begin ", StringComparison.Ordinal);
                continue;
            }
            row = row is null ? line : row + " " + line;
            if (!line.EndsWith('|')) continue;
            string[] cells = Regex.Split(row[1..^1], @"(?<!\\)\|").Select(cell => cell.Trim()).ToArray();
            row = null;
            if (cells[0] == "ID") header = cells;
            // A table of the tool's own has a row for each form of a message, and a column with the notes for the translators.
            else if (header is not null && !(fromCatalogs && header.Contains("Notes")) && Regex.Match(cells[0], "^(" + IdPattern + @")(?: \(.+\))?$") is { Success: true } match)
            {
                string id = match.Groups[1].Value;
                if (cells.Length != header.Length) throw new InvalidDataException($"Incomplete definition for {id}.");
                int text = Array.FindIndex(header, cell => cell is "Text" or "Field" or "Line" or "Format"), maximum = Array.IndexOf(header, "Max");
                if (text < 0) throw new InvalidDataException($"No text column for {id}.");
                rows.Add(id, new(fromCatalogs ? null : cells[text], maximum >= 0 && int.TryParse(cells[maximum], CultureInfo.InvariantCulture, out int longest) ? longest : null));
            }
        }
        if (row is not null) throw new InvalidDataException("The last table row has no closing bar.");
    }
}
