using System.Globalization;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Core.Commands;

/// <summary>
/// How a person's words are compared with the names of commands. The desktop application and filecat-tui rank what they find by
/// rules of their own; both compare text that this class has prepared.
/// </summary>
public static class CommandSearchMatcher
{
    /// <summary>
    /// The text in lower case and without the marks of its letters, so "soubory" finds "Soubory" and "é", "ё" and "ł" are found
    /// by "e", "е" and "l". Apostrophes are left out, whichever of them a person types; where the language of the interface
    /// separates words by them, they become spaces ("l’action").
    /// </summary>
    /// <param name="keepCase">Capitals stay as they are. Everything else is the same, and so is the length.</param>
    public static string Fold(string? text, bool keepCase = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        bool breaks = Loc.Language.ApostropheBreaks;
        if (Ascii.IsValid(text) && !text.Contains('\'')) return keepCase ? text : text.ToLowerInvariant();
        var folded = new StringBuilder(text.Length + 8);
        foreach (char c in WellFormed(text).Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) continue;
            if (IsApostrophe(c))
            {
                if (breaks) folded.Append(' ');
                continue;
            }
            char letter = keepCase ? c : char.ToLowerInvariant(c);
            switch ((int)letter)
            {
                case 0x0142: folded.Append('l'); break; // Unicode has no decomposition for these.
                case 0x0141: folded.Append('L'); break;
                case 0x00DF: folded.Append('s', 2); break;
                case 0x1E9E: folded.Append(keepCase ? 'S' : 's', 2); break;
                default: folded.Append(letter); break;
            }
        }
        return folded.ToString();
    }

    /// <summary>The words of the folded text: runs of letters and digits ("Ctrl+Shift+P" is ctrl, shift, p).</summary>
    public static List<string> Words(string? text)
    {
        var words = new List<string>();
        string folded = Fold(text);
        for (int i = 0, start = -1; i <= folded.Length; i++)
        {
            if (i < folded.Length && char.IsLetterOrDigit(folded[i])) { if (start < 0) start = i; }
            else if (start >= 0)
            {
                words.Add(folded[start..i]);
                start = -1;
            }
        }
        return words;
    }

    /// <summary>
    /// Whether a typed word may stand anywhere in a word of a name and not only at its beginning: a Chinese title is one run
    /// without spaces, and in Hebrew a word begins with its article or preposition.
    /// </summary>
    public static bool MatchesAnywhere(string typedWord) => typedWord.EnumerateRunes().Any(letter => letter.Value is
        >= 0x05D0 and <= 0x05EA or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF);

    /// <summary>The apostrophe of the keyboard, the typographic one, and the letter that Ukrainian writes with.</summary>
    private static bool IsApostrophe(char c) => (int)c is 0x0027 or 0x2019 or 0x02BC;

    /// <summary>Half of a surrogate pair, which a paste can bring, cannot be normalized.</summary>
    private static string WellFormed(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1])) i++;
            else return string.Concat(text.EnumerateRunes());
        }
        return text;
    }
}
