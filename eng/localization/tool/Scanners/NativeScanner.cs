using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>Rule A-11 for C and C++: the literals that a program writes to its console or shows in a message box.</summary>
internal static partial class NativeScanner
{
    public static string[] Endings { get; } = [".c", ".cpp", ".h", ".m", ".mm"];

    private static readonly HashSet<string> s_shown = new(StringComparer.Ordinal)
        { "MessageBoxW", "MessageBoxA", "fwprintf", "fprintf", "wprintf", "printf", "Refuse", "refuse" };

    public static void Scan(ScannedFile file)
    {
        // The calls that are open around a token: null for a parenthesis of another kind.
        var open = new Stack<string?>();
        var literal = new List<(string Text, int Offset)>();
        string? name = null;
        int statement = 0;
        foreach (Match token in Token().Matches(file.Text))
        {
            string text = token.Value;
            if (token.Groups["comment"].Success)
            {
                file.AddComment(text.StartsWith("//", StringComparison.Ordinal) ? text[2..] : text[2..^2], token.Index);
                continue;
            }
            if (token.Groups["skip"].Success) continue;
            if (statement == 0) statement = file.LineOf(token.Index);
            if (token.Groups["text"].Success)
            {
                // Two literals side by side are one.
                literal.Add((token.Groups["text"].Value, token.Index));
                continue;
            }
            bool isName = char.IsLetter(text[0]) || text[0] == '_';
            // So are two with a macro between them, such as the length modifiers of printf.
            if (literal.Count > 0 && isName) continue;
            Finish();
            if (text == "(") open.Push(name is not null && s_shown.Contains(name) ? name : null);
            else if (text == ")" && open.Count > 0) open.Pop();
            else if (text is ";" or "{" or "}")
            {
                open.Clear();
                statement = 0;
            }
            name = isName ? text : null;
        }

        void Finish()
        {
            if (literal.Count == 0) return;
            string whole = ScannedFile.Unescape(string.Concat(literal.Select(l => l.Text)));
            if (open.FirstOrDefault(o => o is not null) is { } call && ScannedFile.HasTwoWords(Value().Replace(whole, " ")))
                file.Add(OtherText.InOtherFiles, call, whole, literal[0].Offset, statement);
            literal.Clear();
        }
    }

    [GeneratedRegex("""
        (?<skip> ^[\t ]*\#[\t ]*include[^\n]* | '(?:[^'\\\n]|\\.)*' ) |
        (?<comment> //[^\n]* | /\*[\s\S]*?\*/ ) |
        (?:L|u8|u|U)?"(?<text>(?:[^"\\\n]|\\[\s\S])*)" |
        [A-Za-z_]\w* | [0-9][\w.]* | \S
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary>What stands for a value in the text of <c>printf</c>.</summary>
    [GeneratedRegex(@"%[-+ #0]*[\d*]*(?:\.[\d*]+)?(?:hh|h|ll|l|j|z|t|L|w|I64|I32)*[a-zA-Z%]")]
    private static partial Regex Value();
}
