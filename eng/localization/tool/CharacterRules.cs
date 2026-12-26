using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// The rules about single characters and white space, V-07 and V-08. They hold for English texts and translations alike, so
/// each method takes a text and returns what is wrong with it, or null.
/// </summary>
internal static class CharacterRules
{
    /// <summary>The variable syntax of polkit policy files, which no text may hold.</summary>
    private const string PolicyVariable = "$(";

    /// <summary>No character is half of a surrogate pair.</summary>
    public static bool IsWellFormed(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (char.IsSurrogate(text[i]) && (++i == text.Length || !char.IsSurrogatePair(text[i - 1], text[i]))) return false;
        return true;
    }

    /// <summary>Rule V-07: the first forbidden character.</summary>
    public static string? Forbidden(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune)) return $"the text holds half of a surrogate pair, {Findings.CodePoint(text[i])}";
            if (IsForbidden(rune)) return $"the text holds the forbidden character {Findings.CodePoint(rune.Value)}";
            i += rune.Utf16SequenceLength - 1;
        }
        return text.Contains(PolicyVariable, StringComparison.Ordinal) ? $"the text holds “{PolicyVariable}”, the variable syntax of a polkit policy" : null;
    }

    public static bool IsForbidden(Rune rune) => rune.Value switch
    {
        <= 0x09 or (>= 0x0B and <= 0x1F) or (>= 0x7F and <= 0x9F) => true, // controls, except the line feed
        0xAD or 0x061C or (>= 0x200B and <= 0x200F) or 0x2028 or 0x2029 or (>= 0x202A and <= 0x202E) => true,
        (>= 0x2060 and <= 0x2064) or (>= 0x2066 and <= 0x206F) or 0xFEFF or (>= 0xFFF9 and <= 0xFFFD) => true,
        (>= 0x180B and <= 0x180D) or 0x180F or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) => true, // variation selectors
        >= 0xE0000 and <= 0xE007F => true, // tags
        >= 0xFDD0 and <= 0xFDEF => true, // noncharacters, with the last two of every plane below
        _ => (rune.Value & 0xFFFE) == 0xFFFE
            || Rune.GetUnicodeCategory(rune) is UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned,
    };

    /// <summary>Rule V-08 for one text, given with one character in the place of each placeholder.</summary>
    /// <param name="items">The text is a row of items, which runs of two or more spaces separate (the role <c>hint</c>).</param>
    public static string? WhiteSpace(string skeleton, bool items)
    {
        if (skeleton.Length == 0) return null;
        if (char.IsWhiteSpace(skeleton[0])) return "the text starts with white space";
        if (char.IsWhiteSpace(skeleton[^1])) return "the text ends with white space";
        for (int i = 1; i < skeleton.Length; i++)
        {
            if (!IsSpace(skeleton[i - 1])) continue;
            if (skeleton[i] == '\n') return "a space stands before a line break";
            if (IsSpace(skeleton[i]) && !(items && skeleton[i - 1] == ' ' && skeleton[i] == ' ')) return "two spaces stand side by side";
        }
        return null;
    }

    // The spaces a text may hold: the ordinary one, the no-break space and the narrow no-break space, and every other that
    // Unicode counts as a space.
    private static bool IsSpace(char c) => char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
}
