using System.Globalization;
using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>
/// The spaces that a language's typography asks for (<c>FORMATTING.md</c> §10, the points marked "normalized"). They follow
/// from the letters, so an import writes them and rule V-11 only compares.
/// </summary>
internal sealed class Spacing(Language language, Glossary glossary)
{
    private const char NoBreakSpace = '\u00A0', NarrowNoBreakSpace = '\u202F';
    private const string FullWidthMarks = "，。、：；？！（）《》【】“”";
    private static readonly string[] WordRoles = ["keywords", "typedWord", "proposedName"];
    private readonly Typography _typography = language.Typography;

    /// <summary>The text with the spaces of the language. One with broken braces stays as it is.</summary>
    public string Normalize(SourceMessage message, string raw)
    {
        var text = MessageText.Parse(raw);
        if (text.Problem is not null || WordRoles.Contains(message.Role)) return raw;
        var flat = new FlatText(message, text);
        if (_typography.SpaceBefore.Length > 0 && message.Role != "keyBar") flat = flat.With(WithSpaceBeforeMarks(flat.Value));
        if (_typography.Quotes is [{ Length: 2 } opening, { Length: 2 } closing]) flat = flat.With(WithSpaceInQuotes(flat.Value, opening[0], closing[1]));
        if (_typography.OneLetterWords.Length > 0 && message.Role != "hint") flat = flat.With(WithTiedWords(flat));
        if (language.HanSpacing) flat = flat.With(WithHanSpaces(flat.Value));
        return flat.Raw;
    }

    /// <summary>
    /// A text of a right-to-left language with <c>{ltr:…}</c> around each name and option that begins or ends with a sign.
    /// Bare, the sign would be drawn at the other end.
    /// </summary>
    public string WithDirectives(string raw)
    {
        var text = MessageText.Parse(raw);
        if (text.Problem is not null || !language.RightToLeft) return raw;
        return MessageText.Write(text.Parts.SelectMany(p => p.Kind == PartKind.Literal ? Wrapped(p.Value) : [p]));
    }

    public static bool IsNoBreakSpace(char c) => c is NoBreakSpace or NarrowNoBreakSpace;

    private IEnumerable<TextPart> Wrapped(string literal)
    {
        var terms = glossary.DoNotTranslate.Select(t => t.Text).Where(t => !char.IsLetterOrDigit(t[0]) || !char.IsLetterOrDigit(t[^1]))
            .Concat(TermFinder.OptionsIn(literal).Distinct()).OrderByDescending(t => t.Length).ToList();
        int start = 0;
        while (terms.SelectMany(t => WholeWords.Find(literal[start..], t).Take(1).Select(at => (At: at + start, Term: t))).OrderBy(f => f.At).Take(1).ToList() is [var (at, term)])
        {
            if (at > start) yield return new TextPart(PartKind.Literal, literal[start..at]);
            yield return new TextPart(PartKind.LeftToRight, term);
            start = at + term.Length;
        }
        if (start < literal.Length) yield return new TextPart(PartKind.Literal, literal[start..]);
    }

    /// <summary>French: "Fichier : {name}", "Continuer ?".</summary>
    private string WithSpaceBeforeMarks(string text)
    {
        var spaced = new StringBuilder(text.Length + 4);
        for (int i = 0; i < text.Length; i++)
        {
            if (_typography.SpaceBefore.Contains(text[i]) && EndsWords(text, i))
            {
                char before = spaced.Length > 0 ? spaced[^1] : '\n';
                if (before == ' ') spaced[^1] = NoBreakSpace;
                else if (!IsNoBreakSpace(before) && before != '\n' && !_typography.SpaceBefore.Contains(before) && !IsOpening(before)) spaced.Append(NoBreakSpace);
            }
            spaced.Append(text[i]);
        }
        return spaced.ToString();
    }

    /// <summary>The mark belongs to a sentence, and not to a path, a time or an address.</summary>
    private bool EndsWords(string text, int at)
    {
        // "C:" is a drive.
        if (text[at] == ':' && at > 0 && char.IsAsciiLetterUpper(text[at - 1]) && WholeWords.IsEdge(text, at - 2)) return false;
        if (at + 1 == text.Length) return true;
        char next = text[at + 1];
        return char.IsWhiteSpace(next) || next == '…' || _typography.SpaceBefore.Contains(next)
            || char.GetUnicodeCategory(next) is UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation;
    }

    private static bool IsOpening(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation;

    /// <summary>French: a space inside each quotation mark.</summary>
    private static string WithSpaceInQuotes(string text, char opening, char closing)
    {
        var spaced = new StringBuilder(text.Length + 4);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == closing && spaced.Length > 0 && !IsNoBreakSpace(spaced[^1]))
            {
                if (spaced[^1] == ' ') spaced[^1] = NoBreakSpace;
                else spaced.Append(NoBreakSpace);
            }
            spaced.Append(text[i]);
            if (text[i] != opening || i + 1 == text.Length || IsNoBreakSpace(text[i + 1])) continue;
            spaced.Append(NoBreakSpace);
            if (text[i + 1] == ' ') i++;
        }
        return spaced.ToString();
    }

    /// <summary>Czech, Slovak and Polish: a word of one letter stays on the line of the next word, and a number on that of its noun.</summary>
    private string WithTiedWords(FlatText flat)
    {
        char[] text = flat.Value.ToCharArray();
        for (int i = 0; i + 2 < text.Length; i++)
        {
            if (text[i + 1] != ' ' || char.IsWhiteSpace(text[i + 2])) continue;
            bool isWord = _typography.OneLetterWords.Contains(char.ToLowerInvariant(text[i])) && (i == 0 || char.IsWhiteSpace(text[i - 1]) || IsOpening(text[i - 1]));
            bool isNumber = flat.PlaceholderAt(i) is { Kind: PlaceholderKind.Count or PlaceholderKind.Number } && char.IsLetter(text[i + 2]);
            if (isWord || isNumber) text[i + 1] = NoBreakSpace;
        }
        return new string(text);
    }

    /// <summary>Chinese: a space between a Han character and a Latin letter or a digit, and none beside a full-width mark.</summary>
    private static string WithHanSpaces(string text)
    {
        var spaced = new StringBuilder(text.Length + 4);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ' ')
            {
                // Two spaces separate the items of a row.
                bool isSingle = (i == 0 || text[i - 1] != ' ') && (i + 1 == text.Length || text[i + 1] != ' ');
                if (isSingle && (i > 0 && FullWidthMarks.Contains(text[i - 1]) || i + 1 < text.Length && FullWidthMarks.Contains(text[i + 1]))) continue;
            }
            else if (i > 0 && (IsHan(text[i - 1]) && IsLatinOrDigit(c) || IsLatinOrDigit(text[i - 1]) && IsHan(c))) spaced.Append(' ');
            spaced.Append(c);
        }
        return spaced.ToString();
    }

    public static bool IsHan(char c) => !char.IsSurrogate(c) && Scripts.Of(new Rune(c)) == Script.Han;

    private static bool IsLatinOrDigit(char c) => !char.IsSurrogate(c) && Scripts.Of(new Rune(c)) is Script.Latin or Script.Digit;
}
