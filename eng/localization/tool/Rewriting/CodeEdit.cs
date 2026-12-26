using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>New code for a piece of a file.</summary>
internal readonly record struct CodeEdit(TextSpan Span, string Text);

/// <summary>Applies the edits of a file and tells where each one's code is afterwards.</summary>
internal static class CodeEdits
{
    /// <param name="edits">They do not overlap. Of two at one place, the first given stands first.</param>
    /// <returns>The new text, and a function that gives the new place of an old one that no edit cuts through.</returns>
    public static (string Text, Func<TextSpan, TextSpan> Moved) Apply(string text, IEnumerable<CodeEdit> edits)
    {
        var ordered = edits.OrderBy(e => e.Span.Start).ThenBy(e => e.Span.End).ToArray();
        bool hasLongLineEnds = text.Contains("\r\n", StringComparison.Ordinal);
        var result = new System.Text.StringBuilder(text.Length + 256 * ordered.Length);
        var shifts = new List<(int End, int Shift)>();
        int at = 0, shift = 0;
        foreach (var (span, code) in ordered)
        {
            if (span.Start < at) throw new InvalidOperationException($"two edits overlap at {span.Start}: {code}");
            string written = hasLongLineEnds ? code.Replace("\n", "\r\n", StringComparison.Ordinal) : code;
            result.Append(text, at, span.Start - at).Append(written);
            at = span.End;
            shifts.Add((at, shift += written.Length - span.Length));
        }
        result.Append(text, at, text.Length - at);
        return (result.ToString(), old => TextSpan.FromBounds(old.Start + ShiftBefore(old.Start, isEnd: false), old.End + ShiftBefore(old.End, isEnd: true)));

        // An edit that ends at the start of a span belongs before it; one that ends at its end belongs to it.
        int ShiftBefore(int place, bool isEnd)
        {
            int before = 0;
            foreach (var (end, total) in shifts)
                if (end < place || end == place && isEnd) before = total;
                else break;
            return before;
        }
    }
}
