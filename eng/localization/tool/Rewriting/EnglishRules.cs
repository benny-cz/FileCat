using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// The changes of an English text on its way into a catalog (<c>CONVERSION_RULES.md</c> §6). A value stands in the text as one
/// character of a private range, so that a rule sees where values are.
/// </summary>
internal static partial class EnglishRules
{
    private const char FirstValue = '\uE000';
    private const int MostValues = 0x800;

    public static char Mark(int value) => value < MostValues ? (char)(FirstValue + value) : throw new ToolFailure("a text has too many values");

    public static int? ValueOf(char character) => character is >= FirstValue and < (char)(FirstValue + MostValues) ? character - FirstValue : null;

    /// <summary>Applies the rules that need no decision, and names each that changed the text.</summary>
    /// <param name="isHint">The text is a row of keys, whose items stand two or more spaces apart.</param>
    public static string Apply(string text, bool isHint, ICollection<string> applied)
    {
        text = Changed("E-01", QuotedValue().Replace(text, m => $"“{m.Groups["value"].Value}”"));
        if (!isHint) text = Changed("E-02", DoubledSpace().Replace(text, " "));
        text = Changed("E-07", Periods().Replace(text, "…"));
        return Changed("E-14", ForExample().Replace(text, m => char.IsUpper(m.Value[0]) ? "For example" : "for example"));

        string Changed(string rule, string after)
        {
            if (after != text) applied.Add(rule);
            return after;
        }
    }

    /// <summary>Straight marks around a value, or around values with nothing but punctuation between them.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<mark>[""'])(?<value>[^\p{L}\p{N}\uE000-\uE7FF""']*[\uE000-\uE7FF][^\p{L}\p{N}""']*)\k<mark>(?![\p{L}\p{N}])")]
    private static partial Regex QuotedValue();

    [GeneratedRegex(@"(?<=\S)  +(?=\S)")]
    private static partial Regex DoubledSpace();

    [GeneratedRegex(@"(?<!\.)\.\.\.(?!\.)")]
    private static partial Regex Periods();

    [GeneratedRegex(@"(?<!\p{L})[Ee]\.g\.")]
    private static partial Regex ForExample();
}
