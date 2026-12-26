using FileCat.Core.Localization;

namespace FileCat.Core.Metadata;

/// <summary>How a tooltip shows a line of a value's explanation.</summary>
public enum TipLineKind
{
    Text,
    /// <summary>A tag's number and published name: code, in the theme's key color.</summary>
    Code,
    /// <summary>Where and when the value was read: small and quiet.</summary>
    Source,
}

/// <summary>One line of a value's explanation. Whoever writes the line says what it is; a plain text is an ordinary line.</summary>
public sealed record TipLine([DisplayText] string Text, TipLineKind Kind = TipLineKind.Text)
{
    public static implicit operator TipLine(string text) => new(text);
    public static implicit operator TipLine(LocalizedText text) => new(text.ToString());
}
