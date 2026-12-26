using System.Globalization;
using Wcwidth;

namespace FileCat.Terminal;

/// <summary>
/// The cells that a text takes on a terminal. The localization tool compiles this file too, to measure texts as filecat-tui
/// does, so it uses nothing of the terminal: what only a running terminal knows is a parameter.
/// </summary>
internal static class CellWidth
{
    /// <summary>The elements that a terminal draws one by one: a character with the marks that belong to it.</summary>
    internal static IEnumerable<string> Graphemes(string text)
    {
        var iterator = StringInfo.GetTextElementEnumerator(text);
        while (iterator.MoveNext()) yield return iterator.GetTextElement();
    }

    /// <summary>The cells of one element, at least one.</summary>
    /// <param name="isAmbiguousWide">The element is an East Asian Ambiguous character, and the terminal draws those in two cells.</param>
    internal static int ElementWidth(string element, bool isAmbiguousWide = false)
    {
        int cells = Math.Max(1, UnicodeCalculator.GetWidth(element));
        return cells == 1 && isAmbiguousWide ? 2 : cells;
    }

    /// <summary>The cells of a text.</summary>
    /// <param name="elementWidth">The cells of an element on this terminal; without it, those where ambiguous characters are narrow.</param>
    internal static int Width(string text, Func<string, int>? elementWidth = null)
    {
        int cells = 0;
        foreach (string element in Graphemes(text)) cells += elementWidth?.Invoke(element) ?? ElementWidth(element);
        return cells;
    }
}
