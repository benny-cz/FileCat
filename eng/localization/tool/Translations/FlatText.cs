using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// A text as one string that has a <see cref="MessageText.Hole"/> in the place of every part that is no literal text, so that
/// a rule about neighbouring characters sees across the parts.
/// </summary>
internal sealed class FlatText
{
    private readonly List<TextPart> _others;
    private readonly SourceMessage _message;

    public FlatText(SourceMessage message, MessageText text)
    {
        _message = message;
        var flat = new StringBuilder(text.Raw.Length);
        foreach (var part in text.Parts)
            if (part.Kind == PartKind.Literal) flat.Append(part.Value);
            else flat.Append(MessageText.Hole);
        Value = flat.ToString();
        _others = [.. text.Parts.Where(p => p.Kind != PartKind.Literal)];
    }

    private FlatText(SourceMessage message, string value, List<TextPart> others) => (_message, Value, _others) = (message, value, others);

    public string Value { get; }

    /// <summary>The same parts with other literal text between them.</summary>
    public FlatText With(string value) => new(_message, value, _others);

    /// <summary>What stands at a hole; null at any other place.</summary>
    public TextPart? At(int index) => index >= 0 && index < Value.Length && Value[index] == MessageText.Hole ? _others[Value.AsSpan(0, index).Count(MessageText.Hole)] : null;

    /// <summary>The placeholder at a place; null for text and for a directive.</summary>
    public Placeholder? PlaceholderAt(int index) => At(index) is { Kind: PartKind.Placeholder } part ? _message.Arg(part.Value) : null;

    /// <summary>The text as a file holds it.</summary>
    public string Raw
    {
        get
        {
            var parts = new List<TextPart>();
            int start = 0, next = 0;
            for (int hole = Value.IndexOf(MessageText.Hole); hole >= 0; hole = Value.IndexOf(MessageText.Hole, start))
            {
                parts.Add(new TextPart(PartKind.Literal, Value[start..hole]));
                parts.Add(_others[next++]);
                start = hole + 1;
            }
            parts.Add(new TextPart(PartKind.Literal, Value[start..]));
            return MessageText.Write(parts);
        }
    }
}
