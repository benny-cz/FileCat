namespace FileCat.Localization.Tool;

/// <summary>
/// What a translator is told about a type of placeholder: its description and its example (<c>CATALOG_FORMAT.md</c> §5.2).
/// The comments of the translation files and the batches for drafting take their words from here.
/// </summary>
internal static class PlaceholderNotes
{
    private static readonly (string What, string Example)[] s_notes = [.. PlaceholderType.All.Select(t => Note(t.Kind))];

    /// <summary>The description with the type's example: <c>a file or folder name, for example "report.pdf"</c>.</summary>
    public static string Of(PlaceholderKind kind) => WithExample(s_notes[(int)kind].What, s_notes[(int)kind].Example);

    /// <summary>The type's example alone, without quotation marks; null for a type that has none.</summary>
    public static string? ExampleOf(PlaceholderKind kind) => s_notes[(int)kind].Example is { Length: > 0 } example ? example.Trim('"') : null;

    /// <summary>The description of one placeholder.</summary>
    /// <param name="chordNames">The names of the chords that the placeholder always shows, or of a chord it could show.</param>
    public static string Of(Placeholder placeholder, IReadOnlyList<string> chordNames)
    {
        var (what, standard) = s_notes[(int)placeholder.Kind];
        if (placeholder.CommandId is { } command) what += $", here {command}";
        if (placeholder.Chords.Count > 0) return $"{what}, here {string.Join(" or ", chordNames.Distinct().Select(Quoted))}";
        bool isPlain = standard.Length > 0 && standard[0] != '"'; // a number stands without quotation marks
        return WithExample(what, placeholder.Example is { } own ? (isPlain ? own : Quoted(own)) : placeholder.Kind == PlaceholderKind.Key ? Quoted(chordNames[0]) : standard);
    }

    private static string WithExample(string what, string example) => example.Length == 0 ? what : $"{what}, for example {example}";

    private static string Quoted(string text) => $"\"{text}\"";

    private static (string, string) Note(PlaceholderKind kind) => kind switch
    {
        PlaceholderKind.Name => ("a file or folder name", "\"report.pdf\""),
        PlaceholderKind.Path => ("a path", "\"C:\\Work\\report.pdf\""),
        PlaceholderKind.Text => ("a text from outside FileCat, such as a volume label or a message of the system", "\"Backup\""),
        PlaceholderKind.Code => ("a technical identifier, the same in every language", "\"0x80070005\""),
        PlaceholderKind.Msg => ("another text of FileCat, complete in itself", ""),
        PlaceholderKind.Count => ("a count", "3"),
        PlaceholderKind.Number => ("a number", "2.5"),
        PlaceholderKind.Ordinal => ("a position, counted from 1", "3"),
        PlaceholderKind.Size => ("a size with its unit", "\"1.5 MB\""),
        PlaceholderKind.Rate => ("a data rate with its unit", "\"1.5 MB/s\""),
        PlaceholderKind.Percent => ("a percentage with its sign", "\"45%\""),
        PlaceholderKind.Duration => ("a duration", "\"2 min 30 s\""),
        PlaceholderKind.TimeLeft => ("an estimate of the time left", "\"about 2 min\""),
        PlaceholderKind.Date => ("a date", "\"2026-03-14\""),
        PlaceholderKind.Time => ("a time of day", "\"14:05\""),
        PlaceholderKind.DateTime => ("a date with a time of day", "\"2026-03-14 14:05\""),
        PlaceholderKind.Key => ("a key or a key combination", ""),
        PlaceholderKind.Command => ("the key of a command, or the command's name when it has none", ""),
        PlaceholderKind.Enum => ("selects the text and never stands in it", ""),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "a placeholder type without a description"),
    };
}
