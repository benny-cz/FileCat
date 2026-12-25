using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// The words that confirm an action when they are typed (<c>UI_AND_PLATFORMS.md</c> §5.6; rule V-18). The English word is
/// accepted in every language, so it is fixed here and a catalog cannot change it.
/// </summary>
internal static class TypedWords
{
    public const string Role = "typedWord";
    private const int Shortest = 3, Longest = 12, LongestPhrase = 16;
    private const string Prefix = "Terminal.Session.TypedWord", Phrase = "MoveAndReplace";

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["Delete"] = "delete",
        ["Replace"] = "replace",
        ["Discard"] = "discard",
        ["Rebase"] = "rebase",
        ["Finish"] = "finish",
        ["Rollback"] = "rollback",
        ["Plain"] = "PLAIN",
        ["Move"] = "move",
        [Phrase] = "move and replace",
        ["Create"] = "create",
        ["Overwrite"] = "overwrite",
        ["Trust"] = "trust",
        ["Change"] = "CHANGE",
    };

    /// <summary>The fixed English word of an action; null for a message that the table does not have.</summary>
    public static string? EnglishOf(SourceMessage message) =>
        message.Id.StartsWith(Prefix, StringComparison.Ordinal) ? English.GetValueOrDefault(message.Id[Prefix.Length..]) : null;

    /// <summary>What is wrong with the English word of a message, or null.</summary>
    public static string? Problem(SourceMessage message, string word, Language english) =>
        EnglishOf(message) is { } alias ? word == alias ? null : $"the word is {Findings.Quote(alias)} in English, not {Findings.Quote(word)}" : Untypeable(message, word, english);

    /// <summary>The language has the English word: one in capitals is the same everywhere, and some keyboards type no word directly.</summary>
    public static bool IsFixed(string english, Language language) => IsCapital(english) || language.TypedLetters.Length == 0;

    /// <summary>What is wrong with a language's word for a message, or null.</summary>
    /// <param name="english">The English word, which confirms the action in every language.</param>
    public static string? Problem(SourceMessage message, string word, string english, Language language) =>
        !IsFixed(english, language) ? Untypeable(message, word, language)
        : word == english ? null
        : IsCapital(english) ? $"the word is {Findings.Quote(english)} in every language"
        : $"the keyboard of the language types no letters of its own, so the word stays {Findings.Quote(english)}";

    /// <summary>
    /// The words of one language that confirm two actions, each with the ID of the action that has the word already. The English
    /// ones count for every language.
    /// </summary>
    /// <param name="words">What each message is confirmed with.</param>
    public static IEnumerable<(T Item, string Other)> Shared<T>(IEnumerable<(T Item, string Id, string Word)> words)
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, id, word) in words)
            if (!owners.TryAdd(word.Normalize(NormalizationForm.FormC), id) && owners[word.Normalize(NormalizationForm.FormC)] is var other && other != id) yield return (item, other);
    }

    private static bool IsCapital(string english) => english.All(char.IsAsciiLetterUpper);

    private static string? Untypeable(SourceMessage message, string word, Language language)
    {
        bool isPhrase = message.Id == Prefix + Phrase;
        string[] words = isPhrase ? word.Split(' ') : [word];
        bool isRight = word.Length >= Shortest && word.Length <= (isPhrase ? LongestPhrase : Longest)
            && words.All(w => w.Length > 0 && w.EnumerateRunes().All(r => language.TypedLetters.Contains(r.ToString(), StringComparison.Ordinal)));
        return isRight ? null : $"{Findings.Quote(word)} is no word of {Shortest} to {(isPhrase ? LongestPhrase : Longest)} lower-case letters that the keyboard layout types directly"
            + (isPhrase ? ", or several with one space between them" : "");
    }
}
