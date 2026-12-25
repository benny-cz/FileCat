using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>What code is written with: the names of the messages and the room on the line.</summary>
/// <param name="NameOf">The name that a message has in its catalog.</param>
/// <param name="Indent">The spaces before the statement.</param>
/// <param name="Room">How many characters the first line has left.</param>
internal sealed record CodeStyle(Func<MessageDraft, string> NameOf, string Indent, int Room)
{
    public CodeStyle Deeper => this with { Indent = Indent + "    " };
}

/// <summary>The code that takes the place of a text.</summary>
internal abstract partial record NewCode
{
    /// <summary>In the order in which their texts stood.</summary>
    public abstract IEnumerable<MessageDraft> Messages { get; }

    /// <summary>Namespaces that the code needs besides those of its messages.</summary>
    public virtual IEnumerable<string> Namespaces => Messages.SelectMany(m => m.Namespaces);

    /// <param name="deferred">The code gives a <c>LocalizedText</c>, not a string.</param>
    public abstract string Write(CodeStyle style, bool deferred);

    /// <summary>Code that stood on several lines, on one. Code with a comment or a text over several lines stays as it is.</summary>
    protected static string OneLine(string code) =>
        !code.Contains('\n') || code.Contains("//", StringComparison.Ordinal) || code.Contains("/*", StringComparison.Ordinal) || code.Contains("\"\"\"", StringComparison.Ordinal)
        || code.Contains("@\"", StringComparison.Ordinal) ? code : LineBreak().Replace(code, " ");

    protected static bool Fits(string code, CodeStyle style) => !code.Contains('\n') && code.Length <= style.Room;

    [GeneratedRegex(@"\s*\r?\n\s*")]
    private static partial Regex LineBreak();
}

/// <summary>A message and the values that go into it.</summary>
internal sealed record MessageCode(MessageDraft Message) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => [Message];

    public override string Write(CodeStyle style, bool deferred) => OneLine(Message.Call(style.NameOf(Message), deferred));
}

/// <summary>A value that stands between two joints without a word of its own.</summary>
internal sealed record ValueCode(string Code) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => [];
    public override IEnumerable<string> Namespaces => [DisplayText.Runtime];

    public override string Write(CodeStyle style, bool deferred) => OneLine(Code);
}

/// <summary>The case in which a section of a text, or the text itself, is not there.</summary>
internal sealed record NoCode : NewCode
{
    public override IEnumerable<MessageDraft> Messages => [];

    public override string Write(CodeStyle style, bool deferred) => deferred ? "null" : "\"\"";
}

/// <summary>A choice that stays in the code.</summary>
internal sealed record ChoiceCode(string Condition, NewCode WhenTrue, NewCode WhenFalse) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => WhenTrue.Messages.Concat(WhenFalse.Messages);
    public override IEnumerable<string> Namespaces => WhenTrue.Namespaces.Concat(WhenFalse.Namespaces);

    public override string Write(CodeStyle style, bool deferred)
    {
        var (condition, whole) = (OneLine(Condition), style with { Room = int.MaxValue });
        string first = WhenTrue is ChoiceCode ? $"({WhenTrue.Write(whole, deferred)})" : WhenTrue.Write(whole, deferred);
        string line = $"{condition} ? {first} : {WhenFalse.Write(whole, deferred)}";
        if (Fits(line, style)) return line;
        var deeper = style.Deeper;
        return $"{condition}\n{deeper.Indent}? {first}\n{deeper.Indent}: {WhenFalse.Write(style with { Room = CodeLine.Longest - deeper.Indent.Length - 2 }, deferred)}";
    }
}

/// <summary>A <c>switch</c> that stays in the code. An arm without a text keeps its <c>throw</c>.</summary>
internal sealed record SwitchCode(string Subject, IReadOnlyList<(string Pattern, NewCode? Text, string? Throw)> Arms) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => Arms.SelectMany(a => a.Text?.Messages ?? []);
    public override IEnumerable<string> Namespaces => Arms.SelectMany(a => a.Text?.Namespaces ?? []);

    public override string Write(CodeStyle style, bool deferred)
    {
        var inner = style.Deeper with { Room = CodeLine.Longest - style.Indent.Length - 4 };
        var arms = Arms.Select(a => $"{inner.Indent}{OneLine(a.Pattern)} => {a.Text?.Write(inner, deferred) ?? a.Throw},\n");
        return $"{OneLine(Subject)} switch\n{style.Indent}{{\n{string.Concat(arms)}{style.Indent}}}";
    }
}

/// <summary>Texts that a joiner of <c>Fmt</c> puts side by side. The result is a <c>LocalizedText</c>.</summary>
internal sealed record JoinedCode(string Joiner, IReadOnlyList<NewCode> Sections) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => Sections.SelectMany(s => s.Messages);
    public override IEnumerable<string> Namespaces => Sections.SelectMany(s => s.Namespaces).Append(DisplayText.Runtime);

    public override string Write(CodeStyle style, bool deferred)
    {
        var whole = style with { Room = int.MaxValue };
        string line = $"Fmt.{Joiner}({string.Join(", ", Sections.Select(s => s.Write(whole, deferred: true)))})";
        if (Fits(line, style)) return line;
        var inner = style.Deeper with { Room = CodeLine.Longest - style.Indent.Length - 4 };
        return $"Fmt.{Joiner}(\n{inner.Indent}{string.Join(",\n" + inner.Indent, Sections.Select(s => s.Write(inner, deferred: true)))})";
    }
}

/// <summary>A text with spaces around it that place it on the screen.</summary>
internal sealed record SpacedCode(string Before, NewCode Text, string After) : NewCode
{
    public override IEnumerable<MessageDraft> Messages => Text.Messages;
    public override IEnumerable<string> Namespaces => Text.Namespaces;

    public override string Write(CodeStyle style, bool deferred)
    {
        string text = Text.Write(style, deferred: false);
        if (Text is ChoiceCode or SwitchCode) text = $"({text})";
        return (Before.Length > 0 ? $"\"{Before}\" + " : "") + text + (After.Length > 0 ? $" + \"{After}\"" : "");
    }
}

internal static class CodeLine
{
    /// <summary>What the repository's longer lines have.</summary>
    public const int Longest = 150;
}
