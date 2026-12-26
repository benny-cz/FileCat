using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>Rule V-04: a translation shows the values that its English text shows.</summary>
internal static class PlaceholderCheck
{
    /// <summary>What is wrong with one text of a translation, or null.</summary>
    /// <param name="hasOneNumber">Only one whole number has this plural form, so the text can say the number in a word.</param>
    public static string? Problem(SourceEntry source, MessageText text, bool hasOneNumber)
    {
        var (english, own) = (Count(source.Main), Count(text));
        foreach (string name in own.Keys)
            if (!english.ContainsKey(name)) return $"the text holds {{{name}}}, which the English text does not have";
        foreach (var (name, times) in english)
        {
            int found = own.GetValueOrDefault(name);
            if (found == 0 && !(hasOneNumber && name == source.Message.Plural?.Name)) return $"the text leaves out {{{name}}}";
            if (found > times + 1) return string.Create(CultureInfo.InvariantCulture, $"the text holds {{{name}}} {found} times, the English text {times} times");
        }
        return null;
    }

    private static Dictionary<string, int> Count(MessageText text) => text.Placeholders.CountBy(p => p, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
}
