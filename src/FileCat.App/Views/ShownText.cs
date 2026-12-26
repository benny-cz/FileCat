using FileCat.App.ViewModels;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>How a part of a review's line stands out.</summary>
internal enum LineEmphasis : byte
{
    None,
    /// <summary>The words before a value, with their colon.</summary>
    Label,
    /// <summary>The folders of a path, up to the last separator.</summary>
    Folder,
    /// <summary>The last name of a path.</summary>
    Name,
}

/// <summary>
/// A text as it is shown that still knows what each of its characters is: a word of FileCat's own, a part of a path or of
/// another value. So a review finds its labels and paths in every language, whatever words, quotation marks and arrows the
/// language has around them.
/// </summary>
internal sealed class ShownText
{
    private enum Part : byte { Words, Value, Name, Path }

    // Marks around a value, not words: a translation has the ones of its language.
    private const string Colons = ":：", Arrows = "→←", QuotationMarks = "\"“”„‟«»‹›「」『』‘’‚‛";
    private const string PartsSeparator = " · ";
    private const char Bullet = '•';

    private readonly string _text;
    private readonly Part[] _parts;

    private ShownText(string text, Part[] parts) => (_text, _parts) = (text, parts);

    internal static ShownText Of(LocalizedText text)
    {
        string shown = text.ToString();
        var parts = new Part[shown.Length];
        int at = 0;
        foreach (var segment in text.ToSegments())
        {
            var part = segment.Kind == SegmentKind.Path ? Part.Path
                : segment.PlaceholderType is null ? Part.Words
                : segment.PlaceholderType == "name" ? Part.Name : Part.Value;
            foreach (char c in segment.Text)
            {
                // The string has isolates around and inside its values, which the segments leave out.
                while (at < shown.Length && shown[at] != c && IsIsolate(shown[at])) parts[at++] = part;
                // A command got another key between the two: no part is known then.
                if (at == shown.Length || shown[at] != c) return new ShownText(shown, new Part[shown.Length]);
                parts[at++] = part;
            }
        }
        return new ShownText(shown, parts);
    }

    [DisplayText]
    internal string Text => _text;
    internal bool IsEmpty => _text.Length == 0;
    internal bool IsBlank => string.IsNullOrWhiteSpace(_text);

    /// <summary>It names what the lines below it hold.</summary>
    internal bool IsHeading => _text.Length is > 0 and < 180 && Colons.Contains(_text[^1]);

    /// <summary>Its lines, whichever line break the text has.</summary>
    internal IReadOnlyList<ShownText> Lines()
    {
        var lines = new List<ShownText>();
        int start = 0;
        for (int at = 0; at < _text.Length; at++)
        {
            if (_text[at] is not ('\r' or '\n')) continue;
            lines.Add(Slice(start, at));
            if (_text[at] == '\r' && at + 1 < _text.Length && _text[at + 1] == '\n') at++;
            start = at + 1;
        }
        lines.Add(Slice(start, _text.Length));
        return lines;
    }

    /// <summary>
    /// The parts of this line with what stands out in it: its labels; a path after the label at its start, a whole path between
    /// quotation marks, and what stands beside an arrow in a list or in a line of that kind.
    /// </summary>
    internal IReadOnlyList<(string Text, LineEmphasis Emphasis)> Emphasized(OverlayLineKind kind)
    {
        var emphasis = new LineEmphasis[_text.Length];
        MarkLabels(emphasis);
        if (kind == OverlayLineKind.Source && _text.AsSpan().IndexOfAny(Colons) is >= 0 and var colon) MarkPath(emphasis, colon + 1, _text.Length);
        bool isListed = _text.AsSpan().TrimStart(" [").StartsWith([Bullet]);
        bool hasRoute = isListed || kind == OverlayLineKind.SourceToTargetName;
        for (int start = 0, end; start < _text.Length; start = end)
        {
            end = start + 1;
            while (end < _text.Length && _parts[end] == _parts[start]) end++;
            bool isPath = _parts[start] == Part.Path;
            if (isPath && (Before(start) is > 0 and var before && emphasis[before] == LineEmphasis.Label && IsWords(0, start) ||
                    IsQuoted(start, end) && IsWholePath(start, end)) ||
                (isPath || _parts[start] == Part.Name) && hasRoute && IsBesideArrow(start, end))
                MarkPath(emphasis, start, end);
        }

        var parts = new List<(string, LineEmphasis)>();
        for (int start = 0, end; start < _text.Length; start = end)
        {
            end = start + 1;
            while (end < _text.Length && emphasis[end] == emphasis[start]) end++;
            parts.Add((_text[start..end], emphasis[start]));
        }
        return parts;
    }

    private ShownText Slice(int start, int end) => new(_text[start..end], _parts[start..end]);

    /// <summary>The words before a colon, at the start of the line and after each middle dot that parts its facts.</summary>
    private void MarkLabels(LineEmphasis[] emphasis)
    {
        for (int start = 0; start < _text.Length;)
        {
            int colon = _text.AsSpan(start).IndexOfAny(Colons) + start;
            if (colon < start) return;
            int separator = _text.LastIndexOf(PartsSeparator, colon, colon - start + 1, StringComparison.Ordinal);
            int labelStart = separator < 0 ? start : separator + PartsSeparator.Length;
            // The test language stands in brackets.
            var label = _text.AsSpan(labelStart, colon - labelStart).TrimStart('[');
            if (label.Length is >= 2 and <= 48 && char.IsLetter(label[0]) && label.IndexOfAny('\\', '/', '.') < 0 &&
                !(char.IsDigit(label[^1]) && label.Contains(' ')) && IsWords(labelStart, colon + 1))
                emphasis.AsSpan(labelStart..(colon + 1)).Fill(LineEmphasis.Label);
            int next = _text.IndexOf(PartsSeparator, colon + 1, StringComparison.Ordinal);
            if (next < 0) return;
            start = next + PartsSeparator.Length;
        }
    }

    private void MarkPath(LineEmphasis[] emphasis, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(_text[start])) start++;
        while (end > start && char.IsWhiteSpace(_text[end - 1])) end--;
        if (start == end) return;
        int slash = _text.LastIndexOfAny(['\\', '/'], end - 1, end - start);
        for (int index = start; index < end; index++) emphasis[index] = slash < start || index > slash ? LineEmphasis.Name : LineEmphasis.Folder;
    }


    private bool IsQuoted(int start, int end)
    {
        int before = Before(start), after = end;
        while (after < _text.Length && IsUnseen(_text[after])) after++;
        return before >= 0 && after < _text.Length && QuotationMarks.Contains(_text[before]) && QuotationMarks.Contains(_text[after]);
    }

    /// <summary>A path from its root on. A name inside an archive between quotation marks is a name in a sentence.</summary>
    private bool IsWholePath(int start, int end)
    {
        string path = TextDirection.StripIsolates(_text[start..end]);
        return path.StartsWith('/') || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
    }

    private bool IsBesideArrow(int start, int end)
    {
        int before = start, after = end;
        while (before > 0 && _parts[before - 1] == Part.Words) before--;
        while (after < _text.Length && _parts[after] == Part.Words) after++;
        return _text.AsSpan(before..start).ContainsAny(Arrows) || _text.AsSpan(end..after).ContainsAny(Arrows);
    }

    /// <summary>The place of the last character before <paramref name="start"/> that a person sees; -1 without one.</summary>
    private int Before(int start)
    {
        int before = start - 1;
        while (before >= 0 && IsUnseen(_text[before])) before--;
        return before;
    }

    private bool IsWords(int start, int end) => Array.TrueForAll(_parts[start..end], part => part == Part.Words);
    private static bool IsUnseen(char c) => char.IsWhiteSpace(c) || IsIsolate(c);
    private static bool IsIsolate(char c) => c is >= (char)0x2066 and <= (char)0x2069;
}
