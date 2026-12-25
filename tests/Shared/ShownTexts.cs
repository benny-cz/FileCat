namespace FileCat.Tests;

/// <summary>
/// The file <c>texts.tsv</c> of a sweep of the desktop application and of a frame run of the terminal application: one line
/// per shown text, in the form of docs/design/localization/TESTS.md §5.1, which one check reads for both.
/// </summary>
internal static class ShownTexts
{
    public const string FileName = "texts.tsv";

    /// <param name="shot">The picture or the scenario.</param>
    /// <param name="size">The size of the window or of the terminal, for example <c>1280x720</c>.</param>
    /// <param name="place">The control's ID, or the row and the column of a frame, for example <c>22,0</c>.</param>
    /// <param name="isMessage">Whether the text is FileCat's wording; else it is a name, a path, a number or a value.</param>
    public static string Line(string shot, string size, string place, bool isMessage, string text) =>
        string.Join('\t', shot, size, place, HasBrackets(text) ? "1" : "0", isMessage ? "message" : "data", Escaped(text));

    /// <summary>What a run says at its end: how many texts it has seen, and how many of FileCat's own have no brackets.</summary>
    public static string Totals(IReadOnlyCollection<string> lines) =>
        $"texts: {lines.Count}, interface texts without brackets: {lines.Count(line => line.Contains("\t0\tmessage\t", StringComparison.Ordinal))}";

    /// <summary>
    /// Whether the text stands in the brackets that a test language puts around each message. An access-key marker before or
    /// after them and an ellipsis or a colon behind them do not count.
    /// </summary>
    public static bool HasBrackets(string text)
    {
        string inside = text.Trim();
        while (true)
        {
            string shorter = inside.TrimEnd('…', ':', '：', ' ').TrimStart('_');
            if (shorter is [.., '(' or '（', _, ')' or '）'] && shorter.Length > 3) shorter = shorter[..^3];
            else if (shorter is [.., '(' or '（', '_', _, ')' or '）'] && shorter.Length > 4) shorter = shorter[..^4];
            if (shorter.Length == inside.Length) break;
            inside = shorter;
        }
        return inside is ['[', .., ']'] or ['［', .., '］'];
    }

    /// <summary>A tab and a line break in their written forms, so that a text stays on its line.</summary>
    public static string Escaped(string text) => text.Replace("\t", "\\t").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");
}
