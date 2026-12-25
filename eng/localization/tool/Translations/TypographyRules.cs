using System.Text.RegularExpressions;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>
/// Rule V-11: the marks, dashes and spaces of a language, which its registry entry lists (<c>FORMATTING.md</c> §8 to §10).
/// No language is named here.
/// </summary>
internal sealed partial class TypographyRules(Language language, Glossary glossary)
{
    private const string Rule = "V-11";
    private const char Hole = MessageText.Hole, NoBreakSpace = '\u00A0', NarrowNoBreakSpace = '\u202F';
    private const string QuotationMarks = "\"“”„‟«»「」『』〝〞";
    private const string HalfWidthMarks = ",.:;?!", FullWidthMarks = "，。：；？！、（）《》【】“”";
    private static readonly string[] EnglishQuotes = ["“”", "\"\"", "‘’", "''"];
    private static readonly string[] CategoriesWithMillions = ["one", "many", "other"];

    /// <summary>The comment on an entry whose number stands before a word that is not the counted noun.</summary>
    public const string NoNounAfterNumber = "No noun after the number";

    private readonly Typography _typography = language.Typography;
    private readonly Spacing _spacing = new(language, glossary);
    private readonly string _ownQuotes = string.Concat(language.Typography.Quotes.Concat(language.Typography.QuotesAlso)).Replace(NoBreakSpace.ToString(), "", StringComparison.Ordinal);

    /// <summary>What is wrong with one text of an entry. The text's braces and placeholders are right.</summary>
    public IEnumerable<EntryProblem> Check(SourceEntry source, PoEntry entry, MessageText text, int form)
    {
        var (own, english) = (new FlatText(source.Message, text), new FlatText(source.Message, source.Main));
        foreach (string problem in Directions(source.Message, own, english)) yield return EntryProblem.Error(Rule, form, problem);
        var problems = Quotes(own, english).Concat(Marks(source.Message, own, english)).Concat(Spaces(source.Message, own, text.Raw)).Concat(Words(source, entry, own, form));
        foreach (string problem in problems) yield return EntryProblem.ErrorInReviewed(Rule, form, problem);
    }

    // An arrow that the English text has too is a key's name or a picture, not "becomes".
    private IEnumerable<string> Directions(SourceMessage message, FlatText own, FlatText english)
    {
        foreach (var (wrong, right) in language.RightToLeft ? (ReadOnlySpan<(char, char)>)[('→', '←'), ('▸', '◂')] : [('←', '→'), ('◂', '▸')])
            if (own.Value.Contains(wrong) && !english.Value.Contains(right == '→' || right == '▸' ? wrong : right))
                return [$"the arrow “{wrong}” points against the direction of the language; write “{right}”"];
        return own.Value.Contains('↔') && !message.Sides ? ["“↔” stands only in a message with the field “sides”"] : [];
    }

    private IEnumerable<string> Quotes(FlatText own, FlatText english)
    {
        if (_ownQuotes.Length == 0) yield break;
        if (own.Value.FirstOrDefault(c => QuotationMarks.Contains(c) && !_ownQuotes.Contains(c)) is not '\0' and var wrong)
        {
            yield return $"“{wrong}” is no quotation mark of the language, which writes {Pair(_typography.Quotes)}";
            yield break;
        }
        foreach (var (name, times) in Quoted(english, [.. EnglishQuotes.Select(q => (IReadOnlyList<string>)[q[..1], q[1..]])]))
            if (Quoted(own, [_typography.Quotes, _typography.QuotesAlso]).GetValueOrDefault(name) < times)
                yield return $"{{{name}}} stands between quotation marks in the English text and needs the language's: {Pair(_typography.Quotes)}";

        static string Pair(IReadOnlyList<string> marks) => $"{marks[0]}…{marks[1]}";
    }

    /// <summary>The placeholders that stand between two marks of a pair, with how often each does.</summary>
    private static Dictionary<string, int> Quoted(FlatText text, IReadOnlyList<IReadOnlyList<string>> pairs)
    {
        string value = text.Value.Replace(NarrowNoBreakSpace, NoBreakSpace);
        var quoted = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int hole = value.IndexOf(Hole); hole >= 0; hole = value.IndexOf(Hole, hole + 1))
            if (text.At(hole) is { Kind: PartKind.Placeholder, Value: var name }
                && pairs.Any(p => p.Count == 2 && value.AsSpan(0, hole).EndsWith(p[0]) && value.AsSpan(hole + 1).StartsWith(p[1])))
                quoted[name] = quoted.GetValueOrDefault(name) + 1;
        return quoted;
    }

    private IEnumerable<string> Marks(SourceMessage message, FlatText own, FlatText english)
    {
        string text = own.Value;
        if (text.Contains("...", StringComparison.Ordinal)) yield return "three periods stand for an ellipsis; write “…”";
        if (_typography.ForbidsAsciiApostrophe && text.Contains('\'')) yield return "the apostrophe of the language is “’”, not “'”";
        if (_typography.InvertedMarks && message.Role != "keyBar")
            foreach (var (opening, closing) in ((char, char)[])[('¿', '?'), ('¡', '!')])
                if (text.Count(c => c == opening) is var opened && ClosingMarks(text, closing) is var closed && opened != closed)
                    yield return $"the text has {closed} “{closing}” and {opened} “{opening}”; the language writes one at each end";
        if (_typography.ClauseDash.Length > 0 && OtherDash(text, english.Value) is { } dash)
            yield return $"the dash between clauses is “{_typography.ClauseDash}”, not “{dash}”";
        if (_typography.NoPoints && text.Any(IsHebrewPoint)) yield return "the text has vowel points";
        for (int i = 0; i < text.Length; i++)
        {
            if (own.PlaceholderAt(i) is { Kind: PlaceholderKind.Percent } percent
                && (text.AsSpan(i + 1).TrimStart([' ', NoBreakSpace, NarrowNoBreakSpace]).StartsWith("%") || text.AsSpan(0, i).TrimEnd([' ', NoBreakSpace, NarrowNoBreakSpace]).EndsWith("%")))
                yield return $"“%” stands beside {{{percent.Name}}}, which shows it already";
            // The words of a "keywords" text are separated by ";".
            if (HalfWidthMarks.IndexOf(text[i]) is >= 0 and var mark && message.Role != "keywords" && (IsHan(i - 1) || IsHan(i + 1)))
                yield return $"“{text[i]}” stands beside a Han character; the language writes “{"，。：；？！"[mark]}”";
        }

        bool IsHan(int at) => at >= 0 && at < text.Length && Spacing.IsHan(text[at]);
    }

    /// <summary>The marks that end a sentence. A mark that a text shows as such, "(?)" or "*.?", ends none.</summary>
    private static int ClosingMarks(string text, char closing)
    {
        int marks = 0;
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] != closing) continue;
            int before = i - 1;
            while (before > 0 && text[before] is '?' or '!') before--;
            if (char.IsLetterOrDigit(text[before]) || text[before] is Hole or '”' or ')' or '…' or '%' or '.' && before > 0 && char.IsLetter(text[before - 1])) marks++;
        }
        return marks;
    }

    private char? OtherDash(string text, string english)
    {
        foreach (Match match in SpacedDash.Matches(text))
        {
            char dash = match.Value[0];
            if (dash == _typography.ClauseDash[0] || dash == '-' && english.Contains(" - ", StringComparison.Ordinal)) continue;
            // Between two values it is a range or a pair.
            if (IsValue(match.Index - 2) && IsValue(match.Index + 2)) continue;
            return dash;
        }
        return null;

        bool IsValue(int at) => at >= 0 && at < text.Length && (text[at] == Hole || char.IsDigit(text[at]));
    }

    private IEnumerable<string> Spaces(SourceMessage message, FlatText own, string raw)
    {
        if (_spacing.Normalize(message, raw) is var normalized && normalized != raw) yield return $"with the spaces of the language the text is {Findings.Quote(normalized)}";
        if (_spacing.WithDirectives(raw) is var directed && directed != raw)
            yield return $"a name or an option that begins or ends with a sign stands inside “{{ltr:…}}”, so that the sign keeps its side: {Findings.Quote(directed)}";
        if (!language.HanSpacing) yield break;
        string text = own.Value;
        for (int i = 1; i + 1 < text.Length; i++)
            if (text[i] == ' ' && (own.PlaceholderAt(i - 1) is not null && IsChinese(text[i + 1]) || own.PlaceholderAt(i + 1) is not null && IsChinese(text[i - 1])))
            {
                yield return "a space stands beside a placeholder; FileCat writes one there when the value needs it";
                break;
            }

        static bool IsChinese(char c) => Spacing.IsHan(c) || FullWidthMarks.Contains(c);
    }

    private IEnumerable<string> Words(SourceEntry source, PoEntry entry, FlatText own, int form)
    {
        string text = own.Value;
        for (int hole = text.IndexOf(Hole); hole >= 0; hole = text.IndexOf(Hole, hole + 1))
        {
            if (own.PlaceholderAt(hole) is not { } value) continue;
            if (language.RightToLeft && IsForeign(value) && hole > 0 && !IsListPattern(source.Message)
                && IsHebrew(text[hole - 1] is '-' or '־' && hole > 1 ? text[hole - 2] : text[hole - 1]))
                yield return $"a prefix stands directly before {{{value.Name}}}, whose value can begin with any character; put a word between them";
            if (value.Kind is PlaceholderKind.Count or PlaceholderKind.Number or PlaceholderKind.Ordinal && ChangingWordBefore(text, hole) is { } word)
                yield return $"“{word}” before a number changes with the number as it is spoken; put a word between “{word}” and {{{value.Name}}}";
            if (value == source.Message.Plural && language.Plural.SequenceEqual(CategoriesWithMillions) && language.Plural[form] == "many"
                && !entry.Comments.Contains(NoNounAfterNumber) && NounWithoutPreposition.IsMatch(text.AsSpan(hole + 1)))
                yield return $"a noun after a million takes “de”: the form “many” needs it after {{{value.Name}}}, or the comment “# {NoNounAfterNumber}”";
        }
    }

    private static bool IsForeign(Placeholder value) =>
        value.Kind is PlaceholderKind.Name or PlaceholderKind.Text or PlaceholderKind.Msg or PlaceholderKind.Command or PlaceholderKind.Key
        || value.Kind == PlaceholderKind.Code && value.Example?.StartsWith('-') == true;

    // The two patterns of a list say with a selector which kind of item comes next, so theirs is the one place for a prefix.
    private static bool IsListPattern(SourceMessage message) => message.Select?.EnumType?.EndsWith(".ListNext", StringComparison.Ordinal) == true;

    /// <summary>
    /// The one-letter word before a number that gets a vowel before some numbers: Czech "v 5", but "ve 4". The words that are
    /// vowels stay as they are.
    /// </summary>
    private char? ChangingWordBefore(string text, int hole)
    {
        if (hole < 2 || !char.IsWhiteSpace(text[hole - 1])) return null;
        char word = char.ToLowerInvariant(text[hole - 2]);
        return _typography.OneLetterWords.Contains(word) && !"aeiou".Contains(word) && (hole == 2 || !char.IsLetterOrDigit(text[hole - 3])) ? word : null;
    }

    private static bool IsHebrew(char c) => !char.IsSurrogate(c) && Scripts.Of(new System.Text.Rune(c)) == Script.Hebrew;

    private static bool IsHebrewPoint(char c) => c is >= '\u0591' and <= '\u05BD' or '\u05BF' or '\u05C1' or '\u05C2' or '\u05C4' or '\u05C5' or '\u05C7';

    [GeneratedRegex(@"(?<=[ \u00A0\u202F])[-–—](?=[ \u00A0\u202F])")]
    private static partial Regex SpacedDash { get; }

    [GeneratedRegex(@"\A[ \u00A0\u202F]?(?!(?:de[ \u00A0\u202F]|d’))\p{L}")]
    private static partial Regex NounWithoutPreposition { get; }
}
