using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>A key's name that a text writes itself, so that it would stay when the key has another name.</summary>
/// <param name="IsCertain">The name can be nothing else. Otherwise it is a word too, which stands where a key would.</param>
internal readonly record struct WrittenKey(string Name, bool IsCertain);

/// <summary>
/// Rule V-12 (b): a text names a key through a placeholder, which has the key's name in each language. This finds the names
/// of the English table and of the language's own.
/// </summary>
internal sealed class KeyNamesInText
{
    /// <summary>The keys whose names are ordinary words in English and mostly in the other languages too.</summary>
    private static readonly string[] WordKeys = ["Enter", "Tab", "Space", "Home", "End", "Up", "Down", "Left", "Right"];

    /// <summary>The modifiers whose names are words: "shift", German "alt" (old).</summary>
    private static readonly string[] WordModifiers = ["Alt", "Shift", "Meta"];

    private static readonly string[] OtherModifiers = ["Control", "Cmd", "Win", "Super"];
    private static readonly string[] OtherNames = ["Page Up", "Page Down", "PageUp", "PageDown", "NumLock"];
    private readonly Regex _certain, _words;

    public KeyNamesInText(KeyNameTables? tables, Language language, Language english)
    {
        var keys = KeyNameTables.ByKey(tables, english.KeyNames).Values.Concat(KeyNameTables.ByKey(tables, language.KeyNames).Values).ToList();
        var modifiers = keys.Where(k => KeyNameTables.Modifiers.Contains(k.Key)).SelectMany(NamesOf).Concat(OtherModifiers).Concat(KeyNameTables.Modifiers).Distinct().ToList();
        var (words, certain) = (new List<string>(WordKeys), new List<string>(OtherNames));
        foreach (var key in keys)
            foreach (string name in NamesOf(key).Where(n => n.Length > 1 && n.Any(char.IsLetter)))
                (WordKeys.Contains(key.Key) && !name.Any(char.IsDigit) || WordModifiers.Contains(name) ? words : certain).Add(name);
        certain.RemoveAll(words.Contains);
        // A letter of Chinese or Hebrew can touch a name, as in WholeWords.
        const string before = @"(?<![_+\p{L}\p{N}-[\p{IsHebrew}\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}]])";
        const string after = @"(?![_\p{L}\p{N}-[\p{IsHebrew}\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}]])";
        _certain = new Regex($@"{before}(?:(?:(?:{Any(modifiers)})\+)+[^\s\uFFFC]+|(?:F(?:1[0-9]|2[0-4]|[1-9])|{Any(certain)}){after})", RegexOptions.CultureInvariant);
        _words = new Regex($@"{before}(?:{Any(words)}|[A-Z]){after}", RegexOptions.CultureInvariant);

        static IEnumerable<string> NamesOf(KeyNameEntry entry) => ((string?[])[entry.Name, entry.Windows, entry.Linux, entry.MacOS, entry.Terminal]).OfType<string>();
        static string Any(IEnumerable<string> names) => string.Join('|', names.Distinct().OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).Select(Regex.Escape));
    }

    /// <param name="role">The role of the message. A <c>hint</c> is a row of keys and what they do. In the <c>keyBar</c>, whose labels
    /// say what a key does and name none, "Cmd" by itself is short for "command". A <c>menuItem</c> "Page Up" scrolls: it is the whole
    /// text of an item in the menu of a scroll bar.</param>
    public IEnumerable<WrittenKey> Find(FlatText text, string role)
    {
        bool isHint = role == "hint";
        var certain = _certain.Matches(text.Value);
        foreach (Match key in certain)
            if (!(role == "keyBar" && key.Value == "Cmd" || role == "menuItem" && key.Length == text.Value.Length && key.Value is "Page Up" or "Page Down"))
                yield return new WrittenKey(key.Value, IsCertain: true);
        var words = _words.Matches(text.Value).Where(w => !certain.Any(c => c.Index <= w.Index && c.Index + c.Length >= w.Index + w.Length)).ToList();
        foreach (var word in words)
            if (isHint && IsAtStartOfItem(word) || word.Length > 1 && (IsJoined(word.Index - 1, w => w.Index + w.Length) || IsJoined(word.Index + word.Length, w => w.Index - 1)))
                yield return new WrittenKey(word.Value, IsCertain: false);

        bool IsAtStartOfItem(Match word) =>
            (word.Index == 0 || word.Index > 1 && text.Value.AsSpan(word.Index - 2, 2) is "  ") && (word.Index + word.Length == text.Value.Length || text.Value[word.Index + word.Length] is ' ' or '/');

        // "Enter/F3" and "{enter}/Tab": the slash has a key on its other side.
        bool IsJoined(int slash, Func<Match, int> endOf) =>
            slash >= 0 && slash < text.Value.Length && text.Value[slash] == '/'
            && (text.PlaceholderAt(slash - 1) is { Kind: PlaceholderKind.Key } || text.PlaceholderAt(slash + 1) is { Kind: PlaceholderKind.Key }
                || certain.Concat(words.Where(w => w.Length > 1)).Any(w => endOf(w) == slash));
    }
}
