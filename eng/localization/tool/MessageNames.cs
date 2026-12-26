using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>The algorithm that names a message by its English text (<c>CONVERSION_RULES.md</c> §2.2).</summary>
internal static class MessageNames
{
    private const int MostWords = 6, MoreWords = 8;
    private const string WithoutWords = "Text", BeforeDigit = "N";

    private static readonly HashSet<string> s_smallWords = new(StringComparer.OrdinalIgnoreCase)
        { "a", "an", "the", "of", "is", "are", "was", "were", "be", "been", "in", "on", "for", "and", "or" };

    /// <summary>The name of a text that no other message of the area has.</summary>
    /// <param name="text">The text as a catalog holds it, with its placeholders.</param>
    public static string Of(string text, Func<string, bool> isTaken)
    {
        var words = WordsOf(text);
        string name = Joined(words.Take(MostWords));
        for (int count = MostWords + 1; isTaken(name) && count <= Math.Min(MoreWords, words.Count) && string.Concat(words.Take(count)).Length <= CatalogSchema.LongestMessageName; count++)
            name = Joined(words.Take(count));
        return Free(name, isTaken);
    }

    /// <summary>A name that the text does not decide, such as that of the member which returns it, or the next free one with a number.</summary>
    public static string Free(string name, Func<string, bool> isTaken)
    {
        if (!isTaken(name)) return name;
        for (int number = 2; ; number++)
        {
            string end = number.ToString(CultureInfo.InvariantCulture);
            string numbered = name[..Math.Min(name.Length, CatalogSchema.LongestMessageName - end.Length)] + end;
            if (!isTaken(numbered)) return numbered;
        }
    }

    /// <summary>A member's name as a message's name.</summary>
    public static string OfMember(string member)
    {
        string letters = string.Concat(member.Where(char.IsAsciiLetterOrDigit));
        return letters.Length == 0 ? WithoutWords : Joined([Capital(letters)]);
    }

    private static List<string> WordsOf(string text)
    {
        var words = new List<(string Word, bool IsSmall)>();
        foreach (var part in MessageText.Parse(text).Parts)
            if (part.Kind == PartKind.Placeholder) words.Add((Capital(part.Value), false));
            else
                foreach (string piece in part.Value.Split([' ', '-', '/', '\n', '\t', '\u00A0'], StringSplitOptions.RemoveEmptyEntries))
                {
                    // Quotation marks and punctuation are gone before a word is compared; so are letters that a name cannot hold.
                    string word = string.Concat(piece.Where(char.IsAsciiLetterOrDigit));
                    if (word.Length == 0) continue;
                    bool isInCapitals = !word.Any(char.IsAsciiLetterLower);
                    words.Add((Capital(isInCapitals ? word.ToLowerInvariant() : word), s_smallWords.Contains(word)));
                }
        var kept = words.Where(w => !w.IsSmall).ToList();
        return [.. (kept.Count < 2 ? words : kept).Select(w => w.Word)];
    }

    private static string Joined(IEnumerable<string> words)
    {
        var kept = words.ToList();
        while (kept.Count > 1 && kept.Sum(w => w.Length) > CatalogSchema.LongestMessageName) kept.RemoveAt(kept.Count - 1);
        string name = string.Concat(kept);
        if (name.Length == 0) return WithoutWords;
        if (char.IsAsciiDigit(name[0])) name = BeforeDigit + name;
        return name.Length <= CatalogSchema.LongestMessageName ? name : name[..CatalogSchema.LongestMessageName];
    }

    private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word[1..];
}
