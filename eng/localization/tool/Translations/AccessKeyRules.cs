using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>A text with an access key, and the groups in which no other text may have the same one.</summary>
/// <param name="Item">The text as the caller knows it.</param>
internal readonly record struct KeyedText<T>(T Item, SourceMessage Message, string? Member, char Key);

/// <summary>Rule V-10: the access keys of a language's texts (<c>UI_AND_PLATFORMS.md</c> §3.1).</summary>
internal static partial class AccessKeyRules
{
    /// <summary>
    /// The texts whose access key another text of the same group has too, each with that text. Variants of one message are never
    /// shown together.
    /// </summary>
    public static IEnumerable<(T Item, char Key, string Group, SourceMessage Other)> Duplicates<T>(IEnumerable<KeyedText<T>> texts)
    {
        var first = new Dictionary<(string Group, char Key), SourceMessage>();
        foreach (var text in texts)
            foreach (string group in text.Message.Mnemonics)
            {
                char key = char.ToUpperInvariant(text.Key);
                if (first.TryAdd((group, key), text.Message) || first[(group, key)] == text.Message) continue;
                yield return (text.Item, text.Key, group, first[(group, key)]);
                break;
            }
    }

    /// <summary>What is wrong with the mark in a translation, or null.</summary>
    /// <param name="isTaken">Another text of the message's groups has this access key, which is given in upper case.</param>
    public static string? Problem(Language language, SourceEntry source, MessageText text, Func<char, bool> isTaken)
    {
        string english = AccessKeyMarker.KeysOf(source.Main.Raw), keys = AccessKeyMarker.KeysOf(text.Raw);
        if (keys.Length != english.Length)
            return english.Length == 0 ? "the text marks an access key and the English one does not" : keys.Length == 0 ? "the text marks no access key and the English one does" : "the text marks more than one access key";
        if (keys.Length == 0 || char.IsDigit(keys[0]) && keys[0] == english[0]) return null; // a numbered choice keeps its digit
        char key = keys[0];
        if (language.LatinAccessKeys)
            return LatinKey.IsMatch(new FlatText(source.Message, text).Value) ? null : $"the access key “{key}” is no Latin capital in parentheses after the text: “文件(_F)”";
        if (!IsKey(key)) return $"“{key}” is no letter that the language's keyboard types, so it cannot be an access key";
        var typography = language.Typography;
        if (typography.AccessKeyAvoid.Contains(key)) return $"“{key}” is never an access key in this language";
        if (!typography.AccessKeyLast.Contains(key)) return null;
        var literals = text.Parts.Where(p => p.Kind == PartKind.Literal).SelectMany(p => AccessKeyMarker.Strip(p.Value));
        char free = literals.FirstOrDefault(c => IsKey(c) && !typography.AccessKeyLast.Contains(c) && !typography.AccessKeyAvoid.Contains(c) && !isTaken(char.ToUpperInvariant(c)));
        return free == '\0' ? null : $"“{key}” is an access key only when no other letter is free, and “{free}” is";

        bool IsKey(char c) => char.IsLetter(c) && !char.IsSurrogate(c) && Scripts.Of(new Rune(c)) == Scripts.Of(language.Script);
    }

    /// <summary>Nothing but marks and spaces follows the letter: "另存为(_A)…", "名称(_N)：".</summary>
    [GeneratedRegex(@"\(_[A-Z]\)[^\p{L}\p{N}\uFFFC]*\z")]
    private static partial Regex LatinKey { get; }
}
