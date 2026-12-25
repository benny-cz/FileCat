using System.Text;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>Finds terms that stand in a text as words of their own.</summary>
internal static class WholeWords
{
    /// <summary>The places of a term in its exact spelling, from left to right.</summary>
    public static IEnumerable<int> Find(string text, string term)
    {
        for (int at = text.IndexOf(term, StringComparison.Ordinal); at >= 0; at = at < text.Length ? text.IndexOf(term, at, StringComparison.Ordinal) : -1)
        {
            bool isWhole = IsEdge(text, at - 1) && IsEdge(text, at + term.Length);
            if (isWhole) yield return at;
            at += isWhole ? term.Length : 1;
        }
    }

    /// <summary>
    /// No letter and no digit stands at a place. Chinese has no spaces between words, and Hebrew joins short words to the next
    /// one, so a letter of theirs can touch a term.
    /// </summary>
    public static bool IsEdge(string text, int at) =>
        at < 0 || at >= text.Length || !char.IsLetterOrDigit(text[at]) || Scripts.Of(new Rune(text[at])) is Script.Han or Script.Hebrew;
}
