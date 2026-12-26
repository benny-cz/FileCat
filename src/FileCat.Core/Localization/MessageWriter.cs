using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>
/// Writes messages with their values, as one string or as segments. It never throws, whatever the texts and the values are.
/// </summary>
internal ref struct MessageWriter
{
    private const char FirstStrongIsolate = (char)0x2068;

    private Rendering _rendering;
    private DefaultInterpolatedStringHandler _text;

    // The segments, and FileCat's own words since the last one. Both are null when a string is written.
    private readonly StringBuilder? _words;
    private List<TextSegment>? _segments;
    private bool _isKeyRow;

    // The script of the character before, and whether a value begins or ends here.
    private Script _last;
    private bool _isEdge;

    /// <summary>Writes a string.</summary>
    /// <param name="buffer">Room for a text of usual length.</param>
    public MessageWriter(Rendering rendering, Span<char> buffer)
    {
        _rendering = rendering;
        _text = new DefaultInterpolatedStringHandler(0, 0, CultureInfo.InvariantCulture, buffer);
    }

    /// <summary>Writes segments.</summary>
    public MessageWriter(Rendering rendering) => (_rendering, _segments, _words) = (rendering.Bare, [], new StringBuilder());

    /// <summary>A value could not be written in its own form.</summary>
    public bool FellBack { get; private set; }

    public string ToStringAndClear() => _text.ToStringAndClear();

    public TextSegments ToSegments()
    {
        EndWords();
        return (_segments is [{ Kind: SegmentKind.LeftToRight, Parts: { } parts }] ? new TextSegments(parts, true) : new TextSegments(_segments!, false))
            with { IsKeyRow = _isKeyRow };
    }

    /// <summary>Writes a message. A placeholder beyond the last value is written as nothing.</summary>
    public void Message(MessageTemplate template, scoped ReadOnlySpan<MessageArg> args)
    {
        var outside = Begin(template);
        foreach (var part in template.Parts)
        {
            if (part.Kind != CompiledPartKind.Placeholder) Fixed(part);
            else if (part.Position < args.Length) Value(args[part.Position]);
        }
        End(outside);
    }

    /// <summary>
    /// Writes a text with the texts inside it. The rest of a list stands inside its first joint, so the texts of a long list
    /// lie deep in one another: those that are begun wait on the heap and not on the stack.
    /// </summary>
    /// <param name="isInside">The text is a value of another one.</param>
    public void Text(LocalizedText text, bool isInside = false)
    {
        var begun = new Stack<Begun>();
        Enter(text, begun, isInside);
        while (begun.TryPeek(out var current))
        {
            if (current.Next == current.Template.Parts.Length)
            {
                End(current.Outside);
                begun.Pop();
                continue;
            }
            var part = current.Template.Parts[current.Next++];
            if (part.Kind != CompiledPartKind.Placeholder) Fixed(part);
            else if (part.Position < current.Args.Length)
            {
                ref readonly var value = ref current.Args[part.Position];
                if (value.Message is { } inner) Enter(inner, begun, isInside: true);
                else Value(value);
            }
        }
    }

    /// <summary>Writes words of FileCat's own.</summary>
    private void Words(string text)
    {
        if (text.Length == 0) return;
        Space(text);
        if (_words is null) _text.AppendLiteral(text);
        else _words.Append(text);
    }

    /// <summary>
    /// Writes a part that has a direction of its own. In a string a pair of marks keeps it: always where the language reads from
    /// right to left, elsewhere around a part with such letters.
    /// </summary>
    private void Segment(in TextSegment segment, bool isAlwaysMarked = false)
    {
        if (segment.Text.Length == 0) return;
        Space(segment.Text);
        if (_segments is null)
        {
            Marked(segment, _rendering.Isolates && (isAlwaysMarked || _rendering.Language.IsRightToLeft || TextDirection.HasRightToLeft(segment.Text)));
            return;
        }
        EndWords();
        _segments.Add(segment);
    }

    /// <summary>Writes a value as its type has it.</summary>
    public void Value(scoped in MessageArg value)
    {
        if (value.IsNone) return;
        _isEdge = true;
        switch (value.Kind)
        {
            case PlaceholderKind.Enum:
                break;
            case PlaceholderKind.Msg:
                if (value.Message is { } text) Text(text, isInside: true);
                break;
            case PlaceholderKind.Path when value.Style == 0:
                Segment(OutsideText.Path(value.PathValue, value.Max));
                break;
            case PlaceholderKind.Key when value.Chords is [var chord]:
                Key(chord, value.Kind);
                break;
            case PlaceholderKind.Key:
                Text(Fmt.OneOf(value.Chords ?? [], _rendering), isInside: true);
                break;
            case PlaceholderKind.Command:
                Command(value.String);
                break;
            default:
                Segment(value.Kind, Fmt.TextOf(_rendering.Bare, value, out bool fellBack));
                FellBack |= fellBack;
                break;
        }
        _isEdge = true;
    }

    private void Command(string? id)
    {
        var source = Loc.CommandKeys ?? DefaultCommandKeys.Instance;
        if (id is not null && source.FirstChord(id) is { } chord) Key(chord, PlaceholderKind.Command);
        else if (id is not null && source.Title(id) is { } title) Segment(PlaceholderKind.Command, title.Render(_rendering.Bare));
        else FellBack = true;
    }

    private void Key(KeyChord chord, PlaceholderKind kind) => Segment(kind, KeyNames.Display(chord, _rendering.Language, _rendering.KeyNames), chord);

    private void Segment(PlaceholderKind kind, string text, KeyChord? key = null) =>
        Segment(new TextSegment(text, KindOf(kind), PlaceholderType.Of(kind).Name, key));

    private static SegmentKind KindOf(PlaceholderKind kind) => kind switch
    {
        PlaceholderKind.Path or PlaceholderKind.Code or PlaceholderKind.Count or PlaceholderKind.Number or PlaceholderKind.Ordinal or PlaceholderKind.Percent
            => SegmentKind.LeftToRight,
        _ => SegmentKind.FirstStrong,
    };

    private void Fixed(CompiledPart part)
    {
        switch (part.Kind)
        {
            case CompiledPartKind.Literal:
                Words(part.Text);
                break;
            case CompiledPartKind.Key:
                Segment(PlaceholderKind.Key, part.Text);
                break;
            default:
                var kind = part.Kind == CompiledPartKind.RightToLeft ? SegmentKind.RightToLeft : SegmentKind.LeftToRight;
                Segment(new TextSegment(part.Text, kind, null, null), isAlwaysMarked: true);
                break;
        }
    }

    /// <summary>Begins a message, or writes a text that is none.</summary>
    private void Enter(LocalizedText text, Stack<Begun> begun, bool isInside)
    {
        _isEdge = true;
        switch (text.ContentFor(_rendering))
        {
            case MessageContent message:
                var template = message.TemplateFor(_rendering).For(_rendering, isInside);
                _isKeyRow |= template.IsKeyRow;
                begun.Push(new Begun(template, message.Args, Begin(template)));
                return;
            case ValueContent value:
                Value(value.Value);
                break;
            case RenderedContent { IsEnglish: true } english:
                var outside = Begin(isLeftToRight: true, _rendering);
                Words(english.Text);
                End(outside);
                break;
            case RenderedContent rendered:
                Words(_rendering.Isolates ? rendered.Text : TextDirection.StripIsolates(rendered.Text));
                break;
            case TerminalEvidence evidence:
                Segment(new TextSegment(evidence.Text, SegmentKind.OrderedTerminalEvidence, null, null));
                break;
            case FirstSentence sentence:
                Segments(sentence.Of(_rendering));
                break;
        }
        _isEdge = true;
    }

    /// <summary>Writes segments that were made before.</summary>
    private void Segments(TextSegments segments)
    {
        var outside = Begin(segments.LeftToRightBase, _rendering);
        _isKeyRow |= segments.IsKeyRow;
        foreach (var segment in segments)
        {
            if (segment.Kind == SegmentKind.Literal) Words(segment.Text);
            else Segment(segment);
        }
        End(outside);
    }

    private Outside Begin(MessageTemplate template) =>
        Begin(template.IsLeftToRight, template.IsSpoken ? _rendering.Spoken : template.IsUnmarked ? _rendering.Bare : _rendering);

    private Outside Begin(bool isLeftToRight, Rendering inside)
    {
        var outside = new Outside(_rendering, _segments, isLeftToRight && _rendering.Language.IsRightToLeft);
        _rendering = inside;
        if (!outside.IsIsolated) return outside;
        if (_segments is not null)
        {
            EndWords();
            _segments = [];
        }
        else if (_rendering.Isolates) _text.AppendFormatted(CompiledText.LeftToRight);
        return outside;
    }

    private void End(in Outside outside)
    {
        if (outside.IsIsolated && _segments is { } parts)
        {
            EndWords();
            _segments = outside.Segments!;
            if (parts.Count > 0) _segments.Add(new TextSegment(string.Concat(parts.Select(p => p.Text)), SegmentKind.LeftToRight, null, null, parts));
        }
        else if (outside.IsIsolated && _rendering.Isolates) _text.AppendFormatted(CompiledText.EndOfIsolate);
        _rendering = outside.Rendering;
        _isEdge = true;
    }

    /// <summary>Writes a part into the string. The names of a path have marks of their own when they need them.</summary>
    private void Marked(in TextSegment segment, bool isMarked)
    {
        if (!isMarked)
        {
            _text.AppendLiteral(segment.Text);
            return;
        }
        _text.AppendFormatted(segment.Kind switch
        {
            SegmentKind.FirstStrong => FirstStrongIsolate,
            SegmentKind.RightToLeft => CompiledText.RightToLeft,
            _ => CompiledText.LeftToRight,
        });
        if (segment.Parts is null) _text.AppendLiteral(segment.Text);
        else
        {
            foreach (var part in segment.Parts)
                Marked(part, part.Kind != SegmentKind.Literal && TextDirection.HasRightToLeft(part.Text));
        }
        _text.AppendFormatted(CompiledText.EndOfIsolate);
    }

    /// <summary>Chinese has a space where one of its characters and a Latin letter or a digit meet at the edge of a value.</summary>
    private void Space(string next)
    {
        if (!_rendering.Language.HanSpacing) return;
        Rune.DecodeFromUtf16(next, out var first, out _);
        Rune.DecodeLastFromUtf16(next, out var last, out _);
        if (_isEdge && (Scripts.Of(first), _last) is (Script.Han, Script.Latin or Script.Digit) or (Script.Latin or Script.Digit, Script.Han))
        {
            if (_words is null) _text.AppendFormatted(' ');
            else _words.Append(' ');
        }
        (_last, _isEdge) = (Scripts.Of(last), false);
    }

    private void EndWords()
    {
        if (_words is not { Length: > 0 }) return;
        _segments!.Add(new TextSegment(_words.ToString(), SegmentKind.Literal, null, null));
        _words.Clear();
    }

    /// <summary>What a text's end restores.</summary>
    private readonly record struct Outside(Rendering Rendering, List<TextSegment>? Segments, bool IsIsolated);

    /// <summary>A message that is written up to its next part.</summary>
    private sealed class Begun(MessageTemplate template, MessageArg[] args, Outside outside)
    {
        public MessageTemplate Template { get; } = template;
        public MessageArg[] Args { get; } = args;
        public Outside Outside { get; } = outside;
        public int Next { get; set; }
    }
}
