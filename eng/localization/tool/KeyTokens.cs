using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Localization.Tool;

internal enum KeyDecision
{
    /// <summary>The token names a key.</summary>
    Key,

    /// <summary>The token is a word of the sentence: "Enter a name".</summary>
    Word,

    /// <summary>A person has to decide.</summary>
    Ambiguous,
}

/// <param name="Start">Where the token begins in its text.</param>
/// <param name="IsWord">The token is an English word too: "Enter", "Space", or a single letter.</param>
internal readonly record struct KeyToken(int Start, string Text, KeyDecision Decision, bool IsWord)
{
    public int End => Start + Text.Length;
}

/// <summary>Finds what may name a key in an English text (<c>CONVERSION_RULES.md</c> §8.3, "Key tokens").</summary>
internal static partial class KeyTokens
{
    private enum Certainty { Always, WhereAsked }

    /// <summary>The tokens in the order of the text.</summary>
    /// <param name="isHint">The text is a row of keys and what they do, with two or more spaces between its items.</param>
    public static IReadOnlyList<KeyToken> Find(string text, bool isHint)
    {
        var found = Token().Matches(text)
            .Where(m => m.Groups["word"] is not { Success: true, Index: var at } || (at == 0 || text[at - 1] != '-') && !IsInputOutput(at))
            .Select(m => (m.Index, m.Value, Certainty: m.Groups["word"].Success ? Certainty.WhereAsked : Certainty.Always)).ToArray();
        var tokens = new List<KeyToken>(found.Length);
        for (int first = 0; first < found.Length;)
        {
            // The tokens of a list are decided together: "Enter or F3", "Up/Down".
            int last = first;
            bool isJoinedBySlash = false;
            while (last + 1 < found.Length && Between(found[last], found[last + 1]) is var joint && Joint().IsMatch(joint))
            {
                isJoinedBySlash |= joint == "/";
                last++;
            }
            var list = found[first..(last + 1)];
            var (start, end) = (list[0].Index, list[^1].Index + list[^1].Value.Length);
            bool isKey = list.Any(t => t.Certainty == Certainty.Always) || isJoinedBySlash
                || AsksForKey().IsMatch(text.AsSpan(0, start)) || NamesKey().IsMatch(text.AsSpan(end)) || isHint && IsAtStartOfItem(start) && !IsArticle(list);
            bool isUnclear = isHint || list.Length > 1 || start == 0 && end == text.Length;
            foreach (var token in list)
            {
                var decision = token.Certainty == Certainty.Always || isKey ? KeyDecision.Key : isUnclear ? KeyDecision.Ambiguous : KeyDecision.Word;
                tokens.Add(new KeyToken(token.Index, token.Value, decision, token.Certainty == Certainty.WhereAsked));
            }
            first = last + 1;
        }
        return tokens;

        string Between((int Index, string Value, Certainty) one, (int Index, string Value, Certainty) next) => text[(one.Index + one.Value.Length)..next.Index];

        // "I/O" is a word and no choice between two keys, as "Y/N" is one.
        bool IsInputOutput(int at) => text.AsSpan(at).StartsWith("I/O") || at > 1 && text.AsSpan(at - 2).StartsWith("I/O");

        bool IsAtStartOfItem(int at) => at == 0 || at > 1 && text[at - 1] == ' ' && text[at - 2] == ' ';

        // "A folder   Esc Back" and "I agree" begin with a word that is one letter long.
        bool IsArticle((int Index, string Value, Certainty)[] list) => list is [(_, "A" or "I", _)]
            && list[0].Index + 2 < text.Length && text[list[0].Index + 1] == ' ' && char.IsAsciiLetterLower(text[list[0].Index + 2]);
    }

    /// <summary>The chord that a token names, in the spelling that a catalog holds.</summary>
    public static string ChordOf(string token) => KeyChord.Parse(token.Replace(" ", "", StringComparison.Ordinal)).ToInvariantString();

    /// <summary>The name of the placeholder for a chord: <c>f5</c>, <c>esc</c>, <c>ctrlJ</c>.</summary>
    public static string NameOf(string token)
    {
        var chord = KeyChord.Parse(token.Replace(" ", "", StringComparison.Ordinal));
        var name = new StringBuilder();
        foreach (var (mod, word) in ((KeyMods, string)[])[(KeyMods.Ctrl, "Ctrl"), (KeyMods.Alt, "Alt"), (KeyMods.Shift, "Shift"), (KeyMods.Meta, "Meta")])
            if (chord.Mods.HasFlag(mod)) name.Append(word);
        name.Append(chord.Key switch
        {
            "Escape" => "Esc",
            "Delete" => "Del",
            "Insert" => "Ins",
            "PageUp" => "PgUp",
            "PageDown" => "PgDn",
            "Back" => "Backspace",
            ['D', >= '0' and <= '9' and var digit] => $"Digit{digit}",
            var key => key.All(char.IsAsciiLetterOrDigit) ? key : "Key",
        });
        name[0] = char.ToLowerInvariant(name[0]);
        return name.ToString();
    }

    [GeneratedRegex("""
        (?<![\p{L}\p{N}_+])
        (?:(?:(?:Ctrl|Control|Alt|Shift|Meta|Cmd|Win|Super)\+)+
              (?:F(?:1\d|2[0-4]|[1-9])|PgUp|PgDn|PageUp|PageDown|Delete|Del|Insert|Ins|Escape|Esc|Backspace|NumLock|Num[+\-*/]|Enter|Return|Tab|Space|Home|End|Up|Down|Left|Right|[A-Za-z0-9]|[\\`~=.,/])
          |F(?:1\d|2[0-4]|[1-9])|Esc|PgUp|PgDn|Page\ Up|Page\ Down|Del|Ins|Backspace|NumLock|Num[+\-*/]
          |(?<word>Enter|Tab|Space|Home|End|Delete|Insert|Escape|Up|Down|Left|Right|Return|[A-Z]))
        (?![\p{L}\p{N}_])
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Token();

    /// <summary>What stands between two keys of a list.</summary>
    [GeneratedRegex(@"\A(?:/|, |,? (?:or|and) )\z")]
    private static partial Regex Joint();

    [GeneratedRegex(@"(?<!\p{L})(?:press|pressing|hold|holding|use|with|type) \z", RegexOptions.IgnoreCase)]
    private static partial Regex AsksForKey();

    [GeneratedRegex(@"\A keys?(?!\p{L})")]
    private static partial Regex NamesKey();
}
