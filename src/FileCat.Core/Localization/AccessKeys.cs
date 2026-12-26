namespace FileCat.Core.Localization;

/// <summary>
/// The access key of a text: the character after its first single underscore. Two underscores are one of the text's own.
/// Chinese has a Latin letter in parentheses after its text ("文件(_F)").
/// </summary>
public static class AccessKeys
{
    private const char Marker = '_';

    /// <summary>The text as a place shows it that has no access keys: without the marker, and without a letter in parentheses.</summary>
    public static string Strip(string text) => WithoutMarker(text).Replace("__", "_", StringComparison.Ordinal);

    /// <summary>The marked character, or null.</summary>
    public static char? KeyOf(string text) => MarkerOf(text) is >= 0 and var marker ? text[marker + 1] : null;

    /// <summary>
    /// The text for a control of the desktop application, which reads the marker itself. macOS has no access keys, so a letter
    /// that stands there only as one is left out.
    /// </summary>
    public static string ForAvalonia(string text) => ForAvalonia(text, OperatingSystem.IsMacOS(), Loc.Language.LatinAccessKeys);

    internal static string ForAvalonia(string text, bool macOS, bool latinInParentheses) => macOS && latinInParentheses ? WithoutMarker(text) : text;

    private static string WithoutMarker(string text)
    {
        int marker = MarkerOf(text);
        if (marker < 0) return text;
        var around = text.AsSpan(Math.Max(marker - 1, 0));
        return around is ['(', Marker, var letter, ')', ..] && char.IsAsciiLetter(letter) ? text.Remove(marker - 1, 4) : text.Remove(marker, 1);
    }

    private static int MarkerOf(string text)
    {
        for (int i = text.IndexOf(Marker); i >= 0 && i + 1 < text.Length; i = text.IndexOf(Marker, i + 2))
            if (text[i + 1] != Marker) return i;
        return -1;
    }
}
