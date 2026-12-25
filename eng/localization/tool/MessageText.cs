using System.Text;

namespace FileCat.Localization.Tool;

internal enum PartKind
{
    /// <summary>Text as it is, with "{{" and "}}" already single braces.</summary>
    Literal,

    /// <summary><c>{name}</c></summary>
    Placeholder,

    /// <summary><c>{ltr:…}</c></summary>
    LeftToRight,

    /// <summary><c>{rtl:…}</c></summary>
    RightToLeft,

    /// <summary><c>{key:…}</c></summary>
    Key,
}

/// <param name="Value">The literal, the placeholder's name or the directive's content.</param>
internal readonly record struct TextPart(PartKind Kind, string Value);

/// <summary>A message text split by the brace syntax of <c>CATALOG_FORMAT.md</c> §5.2 and §5.3.</summary>
internal sealed class MessageText
{
    public const int LongestDirective = 32;

    /// <summary>What stands for a placeholder in <see cref="Skeleton"/>: U+FFFC, which rule V-07 forbids in a text.</summary>
    public const char Hole = '\uFFFC';

    private MessageText(string raw, IReadOnlyList<TextPart> parts, string? problem)
    {
        (Raw, Parts, Problem) = (raw, parts, problem);
        var skeleton = new StringBuilder(raw.Length);
        foreach (var part in parts)
        {
            if (part.Kind == PartKind.Placeholder) skeleton.Append(Hole);
            else skeleton.Append(part.Value);
        }
        Skeleton = skeleton.ToString();
    }

    /// <summary>The text as the file holds it.</summary>
    public string Raw { get; }

    public IReadOnlyList<TextPart> Parts { get; }

    /// <summary>What is wrong with the braces (rule V-05), or null. The parts are then those before the place.</summary>
    public string? Problem { get; }

    /// <summary>The text that a person reads, with one <see cref="Hole"/> in the place of each placeholder.</summary>
    public string Skeleton { get; }

    public IEnumerable<string> Placeholders => Parts.Where(p => p.Kind == PartKind.Placeholder).Select(p => p.Value);

    /// <summary>The text that a file holds for some parts.</summary>
    public static string Write(IEnumerable<TextPart> parts) => string.Concat(parts.Select(p => p.Kind switch
    {
        PartKind.Literal => p.Value.Replace("{", "{{").Replace("}", "}}"),
        PartKind.Placeholder => $"{{{p.Value}}}",
        PartKind.LeftToRight => $"{{ltr:{p.Value}}}",
        PartKind.RightToLeft => $"{{rtl:{p.Value}}}",
        _ => $"{{key:{p.Value}}}",
    }));

    public static MessageText Parse(string raw)
    {
        var parts = new List<TextPart>();
        var literal = new StringBuilder();
        string? problem = null;
        for (int i = 0; i < raw.Length && problem is null; i++)
        {
            char c = raw[i];
            if (c is not ('{' or '}')) literal.Append(c);
            else if (i + 1 < raw.Length && raw[i + 1] == c) { literal.Append(c); i++; }
            else if (c == '}') problem = "a “}” closes nothing; a literal brace is written “}}”";
            else
            {
                int end = raw.AsSpan(i + 1).IndexOfAny('{', '}');
                if (end < 0 || raw[i + 1 + end] == '{') { problem = "a “{” is not closed; a literal brace is written “{{”"; break; }
                string form = raw.Substring(i + 1, end);
                if (Form(form, out var part) is { } wrong) { problem = wrong; break; }
                Flush();
                parts.Add(part);
                i += end + 1;
            }
        }
        Flush();
        return new MessageText(raw, parts, problem);

        void Flush()
        {
            if (literal.Length == 0) return;
            parts.Add(new TextPart(PartKind.Literal, literal.ToString()));
            literal.Clear();
        }
    }

    private static string? Form(string form, out TextPart part)
    {
        part = default;
        int colon = form.IndexOf(':');
        if (colon < 0)
        {
            part = new TextPart(PartKind.Placeholder, form);
            return CatalogSchema.IsPlaceholderName(form) ? null : $"{Findings.Quote("{" + form + "}")} holds no placeholder name; a literal brace is written “{{{{”";
        }

        string directive = form[..colon], content = form[(colon + 1)..];
        PartKind? kind = directive switch { "ltr" => PartKind.LeftToRight, "rtl" => PartKind.RightToLeft, "key" => PartKind.Key, _ => null };
        if (kind is null) return $"{Findings.Quote("{" + form + "}")} is no directive: ltr, rtl or key";
        if (content.Length is 0 or > LongestDirective || content.Contains('\n'))
            return $"{Findings.Quote("{" + form + "}")} holds more than {LongestDirective} characters, a line break or nothing";
        part = new TextPart(kind.Value, content);
        return null;
    }
}
