using System.Text;

namespace FileCat.Core.Localization;

/// <summary>The scripts that FileCat's lists and spacing tell apart, digits among them.</summary>
internal enum Script { Other, Latin, Greek, Cyrillic, Hebrew, Han, Digit }

/// <summary>
/// The script of a character, by fixed ranges (<c>docs/design/localization/FORMATTING.md</c> §8.3), so that a text is the same
/// on every system.
/// </summary>
internal static class Scripts
{
    public static Script Of(Rune character) => character.Value switch
    {
        >= '0' and <= '9' => Script.Digit,
        >= 'A' and <= 'Z' or >= 'a' and <= 'z' => Script.Latin,
        0x00D7 or 0x00F7 => Script.Other, // the multiplication and the division sign
        >= 0x00C0 and <= 0x024F or >= 0x1E00 and <= 0x1EFF => Script.Latin,
        >= 0x0370 and <= 0x03FF => Script.Greek,
        >= 0x0400 and <= 0x052F => Script.Cyrillic,
        >= 0x05D0 and <= 0x05EA or >= 0x05EF and <= 0x05F2 => Script.Hebrew,
        >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF => Script.Han,
        _ => Script.Other,
    };

    /// <param name="code">The ISO 15924 code of a language's script, for example "Cyrl".</param>
    public static Script Of(string code) => code switch
    {
        "Latn" => Script.Latin,
        "Grek" => Script.Greek,
        "Cyrl" => Script.Cyrillic,
        "Hebr" => Script.Hebrew,
        "Hans" => Script.Han,
        _ => Script.Other,
    };
}
