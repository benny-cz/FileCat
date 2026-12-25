using System.Text;

namespace FileCat.Core.Localization;

public static partial class Fmt
{
    /// <summary>
    /// A text of a report broken at its spaces into lines of at most <paramref name="width"/> characters: the first starts
    /// with <paramref name="first"/> ("• "), the others are indented to line up with it. A longer word has a line of its
    /// own. The lines keep the language of the moment, because no line has a meaning of its own that another language
    /// could say.
    /// </summary>
    internal static List<LocalizedText> Wrapped(LocalizedText text, int width, string first)
    {
        var lines = new List<LocalizedText>();
        string indent = new(' ', first.Length);
        var line = new StringBuilder(first);
        [DisplayText] string Written() => line.ToString();
        foreach (string word in text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > first.Length && line.Length + 1 + word.Length > width)
            {
                lines.Add(LocalizedText.Rendered(Written()));
                line.Clear().Append(indent);
            }
            else if (line.Length > first.Length) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > first.Length || lines.Count == 0) lines.Add(LocalizedText.Rendered(Written()));
        return lines;
    }
}
