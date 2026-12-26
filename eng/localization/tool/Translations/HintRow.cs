using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>One item of a row of keys and what they do.</summary>
/// <param name="Marks">The placeholders, the keys written as text and the signs "/" and "&amp;", in their order.</param>
/// <param name="Codes">The words of capitals, digits and signs that hold a digit: "SHA-256".</param>
internal sealed record HintItem(IReadOnlyList<string> Marks, IReadOnlyList<string> Codes);

/// <summary>
/// The items of a text with the role <c>hint</c>, which two or more spaces separate. A translation has the same items with the
/// same keys, because the terminal lays the row out by them (rule V-08).
/// </summary>
internal sealed partial class HintRow
{
    private readonly List<HintItem> _items = [];
    private readonly List<int> _gaps = [];

    private HintRow(MessageText text)
    {
        var (item, marks) = (new StringBuilder(), new List<string>());
        foreach (var part in text.Parts)
        {
            if (part.Kind != PartKind.Literal)
            {
                if (part.Kind is PartKind.Placeholder or PartKind.Key) marks.Add(part.Kind == PartKind.Key ? "{key:…}" : $"{{{part.Value}}}");
                item.Append(MessageText.Hole);
                continue;
            }
            for (int i = 0; i < part.Value.Length; i++)
            {
                int spaces = part.Value.AsSpan(i).IndexOfAnyExcept(' ');
                if (spaces < 0) spaces = part.Value.Length - i;
                if (spaces >= 2)
                {
                    Close();
                    _gaps.Add(spaces);
                    i += spaces - 1;
                    continue;
                }
                char c = part.Value[i];
                if (c is '/' or '&') marks.Add(c.ToString());
                item.Append(c);
            }
        }
        Close();

        void Close()
        {
            _items.Add(new HintItem([.. marks], [.. Code.Matches(item.ToString()).Select(m => m.Value)]));
            marks.Clear();
            item.Clear();
        }
    }

    /// <summary>What is wrong with a translation of a row, or null.</summary>
    public static string? Problem(MessageText english, MessageText text)
    {
        var (row, own) = (new HintRow(english), new HintRow(text));
        if (own._items.Count != row._items.Count) return $"the row has {own._items.Count} items, the English one {row._items.Count}; two or more spaces separate them";
        for (int i = 0; i < row._gaps.Count; i++)
            if (own._gaps[i] != row._gaps[i]) return $"{own._gaps[i]} spaces stand after item {i + 1} of the row, in the English one {row._gaps[i]}";
        foreach (var (at, item) in row._items.Index())
        {
            if (!own._items[at].Marks.SequenceEqual(item.Marks))
                return $"item {at + 1} of the row has {Listed(own._items[at].Marks)} and not {Listed(item.Marks)} in this order, as the English one";
            if (item.Codes.FirstOrDefault(c => !own._items[at].Codes.Contains(c)) is { } missing) return $"item {at + 1} of the row leaves out {Findings.Quote(missing)}";
        }
        return null;
    }

    private static string Listed(IReadOnlyList<string> marks) => marks.Count == 0 ? "no keys or signs" : string.Join(' ', marks);

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?=[^\s\uFFFC]*[0-9])[A-Z0-9][A-Z0-9.:+*#-]*(?<![.:])(?![\p{L}\p{N}])")]
    private static partial Regex Code { get; }
}
