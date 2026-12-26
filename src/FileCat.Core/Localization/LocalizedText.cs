using System.Diagnostics.CodeAnalysis;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Localization;

/// <summary>
/// A text of FileCat's that is not rendered yet: a message with its values, or one value. It is shown in the language of the
/// interface, logged in English, and kept in a record so that another start can show it in another language.
/// </summary>
public sealed class LocalizedText : IEquatable<LocalizedText>
{
    private string? _shown;

    internal LocalizedText(TextContent content, string? english = null) => (Content, English) = (content, english);

    /// <summary>The text that says nothing.</summary>
    public static LocalizedText Empty { get; } = new(new RenderedContent(""));

    internal TextContent Content { get; }

    /// <summary>The English that a record holds beside the text. It stays, whatever the message says in English today.</summary>
    internal string? English { get; }

    /// <summary>
    /// The ID of the message with the member that has chosen its text, for example "Core.JobTitles.MoveName[trash]"; null for a
    /// text that is no deferred message.
    /// </summary>
    public string? MessageId => (Content as MessageContent)?.Id;

    /// <summary>Nothing would be shown, so a joined text leaves it out.</summary>
    internal bool IsEmpty => Content switch
    {
        ValueContent { Value: { IsNone: false, Kind: PlaceholderKind.Name or PlaceholderKind.Path or PlaceholderKind.Text or PlaceholderKind.Code } value } =>
            string.IsNullOrEmpty(value.String),
        RenderedContent rendered => rendered.Text.Length == 0,
        StoredContent stored => stored.English.Length == 0,
        _ => false,
    };

    /// <summary>The text in the language of the interface.</summary>
    public override string ToString()
    {
        if (!Loc.IsFixed) return Render(Loc.Current);
        if (_shown is not null) return _shown;
        string text = Render(Loc.Current);
        if (!NamesCommand()) _shown = text; // A person can give a command another key while FileCat runs.
        return text;
    }

    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator string?(LocalizedText? text) => text?.ToString();

    /// <summary>The same in its parts, for what lays them out itself.</summary>
    public TextSegments ToSegments() => MessageFormatter.Segments(Loc.Current, this) with { Sources = [this] };

    /// <summary>The text for a log or a record: in English, with invariant numbers and ISO dates.</summary>
    public string ToEnglish() => Render(Rendering.Record);

    /// <summary>The text for a member of a record, at most 16 KiB of JSON (<c>FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.12.1).</summary>
    /// <param name="withRendering">
    /// The text goes to another process of FileCat, which may not have its message: it gets the text of this language too.
    /// </param>
    public string ToStored(bool withRendering = false) => StoredText.Write(this, withRendering);

    /// <summary>Reads what <see cref="ToStored"/> wrote. What cannot be read is shown as the English beside it.</summary>
    /// <param name="english">The English of a record that has no stored text, or one that cannot be read.</param>
    public static LocalizedText FromStored(string? stored, string? english = null) => StoredText.Read(stored, english);

    /// <summary>One value, shown as a placeholder of its type shows it.</summary>
    public static LocalizedText Of(MessageArg value) =>
        value.IsNone || value.Kind == PlaceholderKind.Enum ? Empty
        : value.Kind == PlaceholderKind.Msg ? value.Message ?? Empty
        : new LocalizedText(new ValueContent(value));

    /// <summary>A text from outside FileCat, in whatever language it is.</summary>
    public static LocalizedText Foreign(string text) => Of(MessageArg.Text(text));

    /// <summary>
    /// A text that this process has rendered already. It is shown and stored as it is, so it never goes where English is
    /// required.
    /// </summary>
    public static LocalizedText Rendered(string text) => new(new RenderedContent(text));

    /// <summary>A person's own name for what <paramref name="text"/> names: shown instead of it, while logs and records keep its English.</summary>
    internal static LocalizedText Renamed(string name, LocalizedText text) => new(new RenderedContent(name), text.ToEnglish());

    /// <summary>What <see cref="Fault"/> has attached to an exception, or null.</summary>
    public static LocalizedText? Of(Exception exception) => exception.Data[Fault.DataKey] as LocalizedText;

    /// <summary>What filecat-tui has escaped and put into the order of its cells.</summary>
    public static LocalizedText OfTerminalEvidence(string text) => new(new TerminalEvidence(text));

    /// <summary>
    /// The same text for filecat-tui: each value from outside stands in it as <paramref name="shown"/> writes it, which gets the
    /// value's placeholder type ("name", "path" or "text") and the value, or null to leave it. The words keep their order.
    /// </summary>
    public LocalizedText WithTerminalEvidence(Func<string, string, string?> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return Content switch
        {
            MessageContent message => new LocalizedText(message with { Args = Array.ConvertAll(message.Args, value => Shown(value, shown)) }),
            ValueContent { Value: var value } => Of(Shown(value, shown)),
            FirstSentence { Text: var text } => new LocalizedText(new FirstSentence(text.WithTerminalEvidence(shown))),
            _ => this,
        };
    }

    private static MessageArg Shown(MessageArg value, Func<string, string, string?> shown)
    {
        if (value.Message is { } text) return MessageArg.Msg(text.WithTerminalEvidence(shown));
        if (value.IsNone || value.Kind is not (PlaceholderKind.Name or PlaceholderKind.Path or PlaceholderKind.Text)) return value;
        return shown(PlaceholderType.Of(value.Kind).Name, Of(value).ToSegments().ToString()) is { } evidence ? MessageArg.Msg(OfTerminalEvidence(evidence)) : value;
    }

    /// <summary>
    /// Whether a person has to read all of it before acting: it is or holds a question, the text of a dialog, or a text about what
    /// an action changes, deletes or keeps. No interface cuts it as long as there is room for it.
    /// </summary>
    public bool IsReadBeforeActing => Content switch
    {
        MessageContent message => message.Table.IsReadBeforeActing(message.Message) || Array.Exists(message.Args, value => value.Message is { IsReadBeforeActing: true }),
        ValueContent { Value.Message: { } text } => text.IsReadBeforeActing,
        FirstSentence { Text: var text } => text.IsReadBeforeActing,
        _ => false,
    };

    /// <summary>
    /// Whether the text says this path already: one of its values is the path or the path's last part, or its words hold the
    /// whole path.
    /// </summary>
    internal bool NamesPath(string path) => path.Length > 0 && Content switch
    {
        MessageContent message => Array.Exists(message.Args, value => Names(value, path)),
        ValueContent { Value: var value } => Names(value, path),
        FirstSentence { Text: var text } => text.NamesPath(path),
        _ => ToString().Contains(path, StringComparison.Ordinal),
    };

    private static bool Names(MessageArg value, string path) => value.Kind switch
    {
        PlaceholderKind.Msg => value.Message?.NamesPath(path) == true,
        PlaceholderKind.Name or PlaceholderKind.Path => value.String is { } name && (name == path || name == PathUtil.LastPart(path)),
        PlaceholderKind.Text or PlaceholderKind.Code => value.String?.Contains(path, StringComparison.Ordinal) == true,
        _ => false,
    };

    /// <summary>The same message with equal values, or an equal value. How the two would be rendered does not count.</summary>
    public bool Equals(LocalizedText? other) => other is not null && Content.Equals(other.Content);

    public override bool Equals(object? obj) => Equals(obj as LocalizedText);

    public override int GetHashCode() => Content.GetHashCode();

    public static bool operator ==(LocalizedText? left, LocalizedText? right) => left is null ? right is null : left.Equals(right);
    public static bool operator !=(LocalizedText? left, LocalizedText? right) => !(left == right);

    internal string Render(Rendering rendering) =>
        ContentFor(rendering) is MessageContent message ? message.Format(rendering) : MessageFormatter.Format(rendering, this);

    /// <summary>The text, or one inside it, shows the key of a command. A long list lies deep in itself, so the texts to look at wait on the heap.</summary>
    private bool NamesCommand()
    {
        var waiting = new Stack<TextContent>();
        waiting.Push(Content);
        while (waiting.TryPop(out var content))
        {
            if (content is ValueContent { Value: { IsNone: false, Kind: PlaceholderKind.Command } }) return true;
            if (content is not MessageContent message) continue;
            foreach (var value in message.Args)
            {
                if (value is { IsNone: false, Kind: PlaceholderKind.Command }) return true;
                if (value.Message is { } inner) waiting.Push(inner.Content);
            }
        }
        return false;
    }

    /// <summary>What is written for a language: another language's text or the stored English has no message.</summary>
    internal TextContent ContentFor(Rendering rendering) =>
        rendering.IsRecord && English is not null ? new RenderedContent(English)
        : Content is StoredContent stored ? stored.For(rendering.Language)
        : Content;
}

/// <summary>What a text consists of.</summary>
internal abstract record TextContent;

/// <summary>A message with its values, as the generated accessors make it.</summary>
/// <param name="Count">The number that chooses the plural form.</param>
internal sealed record MessageContent(MessageTable Table, int Message, int Variant, long Count, bool IsPlural, int Step, MessageArg[] Args) : TextContent
{
    /// <summary>The ID with its member, or null for a message that is not deferred.</summary>
    public string? Id
    {
        get
        {
            if (Table.Describe(Message) is not { } described) return null;
            return MemberOf(described) is { } member ? $"{described.Id}[{member}]" : described.Id;
        }
    }

    // The item after the last joint of a list chooses that joint's text, in the language that the list is rendered in.
    private bool IsChosenByNextItem => ReferenceEquals(Table, Messages.MessageIndex.Table) && Fmt.IsLastJoint(Message);

    public string? MemberOf(MessageDescriptor described) => described.Members.ElementAtOrDefault(VariantFor(Rendering.Record));

    public MessageTemplate TemplateFor(Rendering rendering) => Table.Template(rendering.Language, Message, VariantFor(rendering), Count, IsPlural, Step);

    public string Format(Rendering rendering) => Table.Format(rendering, Message, VariantFor(rendering), Count, IsPlural, Step, Args);

    /// <summary>
    /// The same message with equal values; the width that it was made for does not count. The rest of a list stands inside its
    /// first joint, so the texts that are still to compare wait on the heap and not on the stack.
    /// </summary>
    public bool Equals(MessageContent? other)
    {
        if (other is null) return false;
        var pairs = new Stack<MessageContent>([this, other]);
        while (pairs.TryPop(out var right))
        {
            var left = pairs.Pop();
            if (left.Table.Component != right.Table.Component || left.Args.Length != right.Args.Length
                || (left.Message, left.IsPlural, left.Count) != (right.Message, right.IsPlural, right.Count)
                || left.Variant != right.Variant && !left.IsChosenByNextItem) return false;
            for (int i = 0; i < left.Args.Length; i++)
            {
                if (left.Args[i].Message?.Content is MessageContent inner && right.Args[i].Message?.Content is MessageContent otherInner)
                {
                    pairs.Push(inner);
                    pairs.Push(otherInner);
                }
                else if (left.Args[i] != right.Args[i]) return false;
            }
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Table.Component);
        hash.Add(Message);
        hash.Add(Count);
        foreach (var value in Args)
            if (value.Message is null) hash.Add(value);
        return hash.ToHashCode();
    }

    private int VariantFor(Rendering rendering) => IsChosenByNextItem ? (int)Fmt.NextOf(Args[^1].Message, rendering) : Variant;
}

/// <summary>One typed value.</summary>
internal sealed record ValueContent(MessageArg Value) : TextContent;

/// <summary>A text that was rendered before, in the language of the interface or in English.</summary>
internal sealed record RenderedContent(string Text, bool IsEnglish = false) : TextContent;

/// <summary>Cells that filecat-tui has put into order.</summary>
internal sealed record TerminalEvidence(string Text) : TextContent;

/// <summary>A text of a record that no message of this process fits, or that a record of an older version holds in English alone.</summary>
/// <param name="Stored">The stored form; null when there is none.</param>
/// <param name="Levels">How deep the stored form lies in itself.</param>
/// <param name="Language">The language that the text was rendered in, with <paramref name="Rendered"/>.</param>
internal sealed record StoredContent(string? Stored, int Levels, string English, string? Language = null, string? Rendered = null) : TextContent
{
    public RenderedContent For(UiLanguage language) =>
        Rendered is not null && Language == language.Id ? new RenderedContent(Rendered) : new RenderedContent(English, IsEnglish: true);
}
