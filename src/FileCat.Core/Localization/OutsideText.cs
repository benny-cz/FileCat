using System.Text.Json;
using FileCat.Core.Resources;

namespace FileCat.Core.Localization;

/// <summary>
/// Names, paths and texts from outside FileCat, as a person can read them safely: every character that hides something is
/// written out, and a long one is shortened (<c>docs/design/localization/FORMATTING.md</c> §9.1).
/// </summary>
internal static class OutsideText
{
    private const string Omission = "…";

    // The least that is worth showing of a path's last name beside the path's root: a character at each end.
    private const int ShortestName = 3;

    /// <summary>A name with both its ends. A cut never falls into a character or into a written-out one.</summary>
    public static string Name(string? value, int max) => Shorten(DisplayNameEscaping.Escape(value ?? ""), max);

    /// <summary>Any other text, on one line and with its beginning.</summary>
    public static string Text(string? value, int max)
    {
        string text = Escaped(value);
        return text.Length <= max ? text : string.Concat(text.AsSpan(0, HeadOf(text, max - Omission.Length)), Omission);
    }

    /// <summary>A text for programs, whole. One in ASCII stays as it is.</summary>
    public static string Code(string? value) =>
        value is null || value.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0 ? value ?? "" : Escaped(value);

    /// <summary>A path as a report writes it for programs: whole, between quotation marks and with the escapes of JSON.</summary>
    public static string Quoted(string? path) => JsonSerializer.Serialize(path ?? "");

    /// <summary>
    /// A path with its root and as many of its last names as there is room for. Each name is a part of its own, so that one in
    /// Hebrew letters does not change the order of its neighbours.
    /// </summary>
    public static TextSegment Path(PathValue path, int max)
    {
        var tokens = TokensOf(path, out int root);
        if (Length(tokens) > max) tokens = Shorten(tokens, root, max);
        return new TextSegment(string.Concat(tokens.Select(t => t.Text)), SegmentKind.Path, PlaceholderType.Of(PlaceholderKind.Path).Name, null, tokens);
    }

    private static string Escaped(string? value) =>
        DisplayNameEscaping.Escape((value ?? "").Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' '));

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        int head = (max - Omission.Length) / 2, tail = max - Omission.Length - head;
        return string.Concat(text.AsSpan(0, HeadOf(text, head)), Omission, text.AsSpan(TailOf(text, tail)));
    }

    /// <summary>The end of the last whole displayed character within the first <paramref name="most"/> units.</summary>
    private static int HeadOf(string text, int most)
    {
        int end = 0;
        while (end < text.Length)
        {
            int next = end + DisplayNameEscaping.DisplayedUnit(text.AsSpan(end));
            if (next > most) break;
            end = next;
        }
        return end;
    }

    /// <summary>The start of the first whole displayed character within the last <paramref name="most"/> units.</summary>
    private static int TailOf(string text, int most)
    {
        int start = 0;
        while (start < text.Length && text.Length - start > most) start += DisplayNameEscaping.DisplayedUnit(text.AsSpan(start));
        return start;
    }

    /// <summary>Splits a path into its names, which are <see cref="SegmentKind.LeftToRight"/>, and what stands between them.</summary>
    /// <param name="root">
    /// The number of tokens of the drive, of the server and its share or of the leading separator; the last name is never
    /// one of them.
    /// </param>
    private static List<TextSegment> TokensOf(PathValue path, out int root)
    {
        string text = path.Text ?? "";
        bool isWindows = path.Syntax == PathSyntax.Windows;
        ReadOnlySpan<char> separators = isWindows ? @"\/" : "/";
        var tokens = new List<TextSegment>();
        int at = 0;
        if (isWindows && text is [var drive, ':', ..] && char.IsAsciiLetter(drive)) tokens.Add(Between(text[..(at = 2)]));
        bool hasDrive = at > 0;
        while (at < text.Length)
        {
            var rest = text.AsSpan(at);
            bool isSeparator = separators.Contains(rest[0]);
            int length = isSeparator ? rest.IndexOfAnyExcept(separators) : rest.IndexOfAny(separators);
            string token = length < 0 ? rest.ToString() : rest[..length].ToString();
            tokens.Add(isSeparator ? Between(token) : new TextSegment(DisplayNameEscaping.Escape(token), SegmentKind.LeftToRight, null, null));
            at += token.Length;
        }

        // "C:" and "\"; "\\", the server, "\", the share and "\"; or the first separator.
        int first = hasDrive ? 1 : 0;
        root = first;
        if (first < tokens.Count && tokens[first].Kind == SegmentKind.Literal)
            root = isWindows && !hasDrive && tokens[first].Text.Length == 2 ? 5 : first + 1;
        root = Math.Min(root, Math.Max(LastNameOf(tokens), 0));
        return tokens;
    }

    private static List<TextSegment> Shorten(List<TextSegment> tokens, int root, int max)
    {
        int last = LastNameOf(tokens);
        if (last < 0) return tokens;
        int start = last - 1; // the separator before the first name that stays
        var end = tokens[last..];
        if (start < root) return [.. Fitted(tokens[..root], [], end)];

        // The root, the mark and the last names, more of them for as long as they fit.
        int used = Length(tokens[..root]) + Omission.Length + Length(tokens[start..]);
        if (used > max) return [.. Fitted(tokens[..root], [Between(Omission), tokens[start]], end)];
        while (start - 2 >= root && used + Length(tokens[(start - 2)..start]) <= max)
        {
            start -= 2;
            used += Length(tokens[start..(start + 2)]);
        }
        return [.. tokens[..root], Between(Omission), .. tokens[start..]];

        // One name is longer than the room for it. When hardly anything of it would be left, the root goes.
        IEnumerable<TextSegment> Fitted(List<TextSegment> before, List<TextSegment> mark, List<TextSegment> after)
        {
            var (name, trailing) = (after[0], after[1..]);
            int room = max - Length(before) - Length(mark) - Length(trailing);
            if (room < ShortestName && before.Count > 0)
            {
                (before, mark) = ([], [Between(Omission), tokens[start]]);
                room = max - Length(mark) - Length(trailing);
            }
            return [.. before, .. mark, name with { Text = Shorten(name.Text, Math.Max(room, Omission.Length)) }, .. trailing];
        }
    }

    private static int LastNameOf(List<TextSegment> tokens) => tokens.FindLastIndex(t => t.Kind == SegmentKind.LeftToRight);

    private static int Length(List<TextSegment> tokens) => tokens.Sum(t => t.Text.Length);

    private static TextSegment Between(string text) => new(text, SegmentKind.Literal, null, null);
}
