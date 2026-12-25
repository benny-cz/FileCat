using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// Values from outside FileCat inside its own sentences: each is escaped and put into the order of its cells by
/// <see cref="TerminalText"/>, once, and stands in the sentence as one part. Such a text is for the screen alone: what is
/// stored, compared or handed to an operation is the value itself.
/// </summary>
internal static class TerminalEvidence
{
    /// <summary>One name in quotes, as <see cref="TerminalText.NameEvidence"/> writes it.</summary>
    internal static LocalizedText Name(string name, bool twin = false, bool readable = false) =>
        LocalizedText.OfTerminalEvidence(TerminalText.NameEvidence(name, twin, readable));

    /// <summary>A local path in quotes, as <see cref="TerminalText.PathEvidence(string)"/> writes it.</summary>
    internal static LocalizedText Path(string path) => LocalizedText.OfTerminalEvidence(TerminalText.PathEvidence(path));

    internal static LocalizedText Path(string path, TerminalText.PathStyle style, bool twin = false) =>
        LocalizedText.OfTerminalEvidence(TerminalText.PathEvidence(path, style, twin));

    /// <summary>A container's path and one name that may hold its separator, as
    /// <see cref="TerminalText.PathEvidence(string, char, string)"/> writes them.</summary>
    internal static LocalizedText Path(string parent, char separator, string name) =>
        LocalizedText.OfTerminalEvidence(TerminalText.PathEvidence(parent, separator, name));

    /// <summary>A path inside an archive or on a device, without quotes, as <see cref="TerminalText.MemberPathEvidence"/> writes it.</summary>
    internal static LocalizedText MemberPath(string memberPath, char separator) =>
        LocalizedText.OfTerminalEvidence(TerminalText.MemberPathEvidence(memberPath, separator));

    /// <summary>Any other text, as <see cref="TerminalText.Evidence(string)"/> writes it.</summary>
    internal static LocalizedText OutsideText(string value) => LocalizedText.OfTerminalEvidence(TerminalText.Evidence(value));

    internal static LocalizedText OutsideText(string value, bool readable) =>
        LocalizedText.OfTerminalEvidence(TerminalText.Evidence(value, readable));

    /// <summary>
    /// A sentence that FileCat has received as a finished string. What it holds from outside is not marked, so all of it is
    /// escaped, but for the space or the apostrophe with which a region groups the digits of a number.
    /// </summary>
    internal static LocalizedText Finished(string sentence) => LocalizedText.OfTerminalEvidence(TerminalText.SentenceEvidence(sentence));

    /// <summary>A finished text of several lines: its own line breaks begin new lines, and each line is escaped alone.</summary>
    internal static IEnumerable<LocalizedText> Lines(string value)
    {
        var lines = value.Split(["\r\n", "\n", "\r"], StringSplitOptions.None).ToList();
        while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Select(Finished);
    }

    /// <summary>
    /// A sentence of another layer that says where something is: each path in it stands as every path of a page does, and
    /// <paramref name="path"/> whole, also where the sentence shortened it.
    /// </summary>
    internal static LocalizedText WithPath(LocalizedText sentence, string path) =>
        sentence.WithTerminalEvidence((type, value) => type != "path" ? null : TerminalText.PathEvidence(IsShortened(value, path) ? path : value));

    private static bool IsShortened(string shown, string path) => shown.IndexOf('…') is >= 0 and var cut &&
        path.StartsWith(shown[..cut], StringComparison.Ordinal) && path.EndsWith(shown[(cut + 1)..], StringComparison.Ordinal);

    /// <summary>
    /// A text of another layer: each value from outside in it stands as <paramref name="shown"/> writes it, and its own words
    /// and numbers stay as they are.
    /// </summary>
    internal static LocalizedText WithValues(LocalizedText text, Func<string, string> shown) => text.WithTerminalEvidence((_, value) => shown(value));

    /// <summary>What a person has typed, as <see cref="TerminalText.FieldEvidence"/> shows it once nobody edits it.</summary>
    internal static LocalizedText Typed(string text) => LocalizedText.OfTerminalEvidence(TerminalText.FieldEvidence(text));

    /// <summary>What a helper of <see cref="TerminalText"/> has escaped already: a name that was cut to its cell, a title that joins two names.</summary>
    internal static LocalizedText Escaped(string evidence) => LocalizedText.OfTerminalEvidence(evidence);
}
