using System.Collections;
using System.Net;
using System.Text;
using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>What a part of a rendered text is, which decides the direction that it is laid out in.</summary>
public enum SegmentKind
{
    /// <summary>FileCat's own words. They follow the direction of the text.</summary>
    Literal,

    /// <summary>A number, a code or a text in English.</summary>
    LeftToRight,

    /// <summary>Words that a catalog marks so.</summary>
    RightToLeft,

    /// <summary>A name, or a value that holds words. Its first letter decides.</summary>
    FirstStrong,

    /// <summary>A path: the names stand from left to right, and each decides for itself.</summary>
    Path,

    /// <summary>Cells that filecat-tui has put into order already.</summary>
    OrderedTerminalEvidence,
}

/// <summary>A part of a rendered text. It never holds an isolate.</summary>
/// <param name="PlaceholderType">The type of the value, for example "size"; null for FileCat's own words.</param>
/// <param name="Key">The chord that the part names.</param>
/// <param name="Parts">The names of a path and what stands between them, or the parts of a text in English.</param>
public readonly record struct TextSegment(string Text, SegmentKind Kind, string? PlaceholderType, KeyChord? Key, IReadOnlyList<TextSegment>? Parts = null);

/// <summary>A rendered text in its parts, for what lays them out itself.</summary>
public readonly struct TextSegments : IReadOnlyList<TextSegment>
{
    private readonly IReadOnlyList<TextSegment>? _segments;

    public TextSegments(IReadOnlyList<TextSegment> segments, bool leftToRightBase) => (_segments, LeftToRightBase) = (segments, leftToRightBase);

    /// <summary>
    /// The text reads from left to right although the language does not: it is in English, or it names two things in the order
    /// of their places on the screen.
    /// </summary>
    public bool LeftToRightBase { get; }

    /// <summary>The text is a row of keys and their labels, or holds one: its items have the same places from the left in every language.</summary>
    public bool IsKeyRow { get; init; }

    /// <summary>The texts that the parts were taken from.</summary>
    public IReadOnlyList<LocalizedText> Sources { get => field ?? []; init; }

    /// <summary>The same text with other parts: what fits of it, or keys that something else takes.</summary>
    public TextSegments With(IReadOnlyList<TextSegment> segments) => new(segments, LeftToRightBase) { IsKeyRow = IsKeyRow, Sources = Sources };

    public int Count => _segments?.Count ?? 0;
    public TextSegment this[int index] => (_segments ?? [])[index];

    public IEnumerator<TextSegment> GetEnumerator() => (_segments ?? []).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The text as one string.</summary>
    public override string ToString() => string.Concat((_segments ?? []).Select(s => s.Text));

    /// <summary>
    /// The text in HTML. What keeps the order of its words in a string is an element here: each value stands in one, and in a path
    /// each name too.
    /// </summary>
    public string ToHtml()
    {
        // l10n: technical (the elements of a page)
        const string firstStrong = "<bdi>", rightToLeft = "<bdi dir=\"rtl\">", leftToRight = "<bdi dir=\"ltr\">", end = "</bdi>";
        var html = new StringBuilder();
        // Texts can lie deep in one another, so those that are begun wait on the heap.
        var begun = new Stack<(IReadOnlyList<TextSegment> Segments, int Next)>();
        begun.Push((LeftToRightBase ? [new TextSegment(ToString(), SegmentKind.LeftToRight, null, null, _segments)] : _segments ?? [], 0));
        while (begun.TryPop(out var current))
        {
            if (current.Next == current.Segments.Count)
            {
                if (begun.Count > 0) html.Append(end);
                continue;
            }
            begun.Push((current.Segments, current.Next + 1));
            var segment = current.Segments[current.Next];
            if (segment.Kind == SegmentKind.Literal)
            {
                html.Append(WebUtility.HtmlEncode(segment.Text));
                continue;
            }
            html.Append(segment.Kind switch { SegmentKind.FirstStrong => firstStrong, SegmentKind.RightToLeft => rightToLeft, _ => leftToRight });
            if (segment.Parts is { } parts) begun.Push((parts, 0));
            else html.Append(WebUtility.HtmlEncode(segment.Text)).Append(end);
        }
        return html.ToString();
    }
}

/// <summary>A compiled text split into its parts, once for all its uses.</summary>
/// <param name="isLeftToRight">The text is in English, or it names two things in the order of their places on the screen.</param>
/// <param name="isSpoken">A screen reader speaks the text.</param>
/// <param name="isKeyRow">The text is a row of keys and their labels.</param>
/// <param name="isUnmarked">The text becomes a name, or it is compared with typed words.</param>
/// <param name="hasAccessKey">The text marks the letter that reaches its control with Alt.</param>
internal sealed class MessageTemplate
{
    // A text with an access key as a control of a window gets it, and as any other place does.
    private readonly string? _withAccessKey;
    private MessageTemplate? _forControl, _withoutAccessKey;

    // The text as a language with no marks, one from left to right and one from right to left shows it.
    private readonly string?[]? _plain;

    public MessageTemplate(string compiled, bool isLeftToRight = false, bool isSpoken = false, bool isKeyRow = false, bool isUnmarked = false, bool hasAccessKey = false)
    {
        if (hasAccessKey) _withAccessKey = compiled;
        (Parts, IsLeftToRight, IsSpoken, IsKeyRow, IsUnmarked) = (CompiledText.Parse(compiled), isLeftToRight, isSpoken, isKeyRow, isUnmarked);
        if (!HasPlaceholder(Parts)) _plain = new string?[3];
    }

    public CompiledPart[] Parts { get; }
    public bool IsLeftToRight { get; }
    public bool IsSpoken { get; }
    public bool IsKeyRow { get; }
    public bool IsUnmarked { get; }

    /// <summary>
    /// The text for the place where it is shown (<c>UI_AND_PLATFORMS.md</c> §3.1). Only a control in a window reads the mark of
    /// an access key, and only of a text that is the control's whole text.
    /// </summary>
    public MessageTemplate For(Rendering rendering, bool isInside) => _withAccessKey is not { } compiled ? this
        : isInside || !rendering.Isolates ? _withoutAccessKey ??= With(AccessKeys.Strip(compiled))
        : _forControl ??= With(AccessKeys.ForAvalonia(compiled, OperatingSystem.IsMacOS(), rendering.Language.LatinAccessKeys));

    private MessageTemplate With(string compiled) => new(compiled, IsLeftToRight, IsSpoken, IsKeyRow, IsUnmarked);

    /// <summary>The whole text of a message without placeholders, the same instance each time; null for any other.</summary>
    public string? Plain(Rendering rendering)
    {
        if (_plain is null) return null;
        int marks = !rendering.Isolates ? 0 : rendering.Language.IsRightToLeft ? 2 : 1;
        // Nearly every text is one part without any marks.
        return _plain[marks] ??= marks == 0 && Parts is [{ Kind: CompiledPartKind.Literal } words] ? words.Text : MessageFormatter.Write(rendering, this, [], out _);
    }

    private static bool HasPlaceholder(CompiledPart[] parts)
    {
        foreach (var part in parts)
            if (part.Kind == CompiledPartKind.Placeholder) return true;
        return false;
    }
}

/// <summary>
/// Renders a text for a language and a front end. The first number of a process makes the runtime look up its settings for cultures,
/// so whatever writes a value keeps the code of the last system call.
/// </summary>
internal static class MessageFormatter
{
    private const int UsualLength = 256;

    /// <param name="fellBack">A value could not be written in its own form.</param>
    public static string Format(Rendering rendering, MessageTemplate template, ReadOnlySpan<MessageArg> args, out bool fellBack)
    {
        fellBack = false;
        template = template.For(rendering, isInside: false);
        return template.Plain(rendering) ?? Write(rendering, template, args, out fellBack);
    }

    public static string Write(Rendering rendering, MessageTemplate template, ReadOnlySpan<MessageArg> args, out bool fellBack)
    {
        using var kept = new KeptSystemError();
        var writer = new MessageWriter(rendering, stackalloc char[UsualLength]);
        writer.Message(template, args);
        fellBack = writer.FellBack;
        return writer.ToStringAndClear();
    }

    public static string Format(Rendering rendering, in MessageArg value)
    {
        using var kept = new KeptSystemError();
        var writer = new MessageWriter(rendering, stackalloc char[UsualLength]);
        writer.Value(value);
        return writer.ToStringAndClear();
    }

    public static string Format(Rendering rendering, LocalizedText text)
    {
        using var kept = new KeptSystemError();
        var writer = new MessageWriter(rendering, stackalloc char[UsualLength]);
        writer.Text(text);
        return writer.ToStringAndClear();
    }

    public static TextSegments Segments(Rendering rendering, LocalizedText text)
    {
        using var kept = new KeptSystemError();
        var writer = new MessageWriter(rendering);
        writer.Text(text);
        return writer.ToSegments();
    }
}
