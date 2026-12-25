using System.Text;
using FileCat.Terminal;

namespace FileCat.Localization.Tool;

/// <summary>How long a language's texts get when every placeholder has its longest value (rule V-09).</summary>
/// <param name="translations">The language's texts, which some values are made of; without it the English ones count.</param>
internal sealed class Measure(SourceSet set, Language language, Translation? translations = null)
{
    /// <summary>
    /// The most cells of a row that has no limit of its own: the narrowest terminal that shows pages has 60 columns, and a row
    /// leaves the last one free (<c>CATALOG_FORMAT.md</c> §5.5).
    /// </summary>
    public const int NarrowestRow = 59;

    public Samples Samples { get; } = new(set, language, translations);

    /// <summary>The text with its values, as it is shown. Null when a placeholder has no sample.</summary>
    /// <param name="instead">Gives a placeholder another value than its longest one.</param>
    public string? Longest(SourceMessage message, MessageText text, Func<Placeholder, string?>? instead = null)
    {
        var longest = new StringBuilder();
        foreach (var part in text.Parts)
        {
            if (part.Kind != PartKind.Placeholder) longest.Append(part.Value);
            else if (message.Arg(part.Value) is { } arg && (instead?.Invoke(arg) ?? Samples.Longest(message, arg)) is { } sample) longest.Append(sample);
            else return null;
        }
        return message.Shown(longest.ToString());
    }

    /// <summary>The cells that the longest form of a text takes on a terminal; null when a placeholder has no sample.</summary>
    public int? Cells(SourceMessage message, MessageText text) => Longest(message, text) is { } longest ? CellWidth.Width(longest) : null;

    /// <summary>
    /// The most cells that a message's last step, or its only text, may take: the message's own limit, or for a text in steps
    /// that of <c>CATALOG_FORMAT.md</c> §5.5. Null for a message without a limit. This is a measure of the English texts.
    /// </summary>
    public int? WidthLimit(SourceMessage message) => message.Cells ?? (message.Steps == 0 ? null : Math.Max(NarrowestRow, NarrowestWidth(message) ?? 0));

    /// <summary>The cells of the last step, or of the only text, at its widest. Null when a placeholder has no sample.</summary>
    public int? NarrowestWidth(SourceMessage message)
    {
        int width = 0;
        foreach (var variant in message.Variants.Where(v => v.Step is null || v.Step == message.Steps))
        {
            if (Cells(message, variant.Text) is not { } cells) return null;
            width = Math.Max(width, cells);
        }
        return width;
    }
}
