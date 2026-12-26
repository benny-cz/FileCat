namespace FileCat.Localization.Tool;

/// <summary>What the place of a text says about it.</summary>
internal sealed record TextContext(AreaRow Area, string Role, bool IsRoleKnown)
{
    /// <summary>The place takes a <c>LocalizedText</c>.</summary>
    public bool IsDeferred { get; init; }

    /// <summary>The member that does nothing but return the text.</summary>
    public string? MemberName { get; init; }

    /// <summary>The group in which an access key of the text is unique.</summary>
    public string? Mnemonics { get; init; }

    /// <summary>The text belongs to an exception, or to a method that makes one.</summary>
    public bool IsException { get; init; }

    /// <summary>How the code there writes a class of the localization runtime.</summary>
    public Func<string, string> ClassName { get; init; } = name => name;
}

/// <summary>What becomes of one text: messages and the code that calls them, or the reason why a person has to write both.</summary>
internal sealed class TextPlan
{
    /// <summary>Null when a person has to convert the text.</summary>
    public NewCode? Code { get; set; }

    /// <summary>Why the tool cannot convert the text, beginning with the rule.</summary>
    public string? Problem { get; set; }

    /// <summary>What a person has to read the conversion for, each beginning with its rule. A text without any is converted at once.</summary>
    public List<string> Doubts { get; } = [];

    /// <summary>The rules of <c>CONVERSION_RULES.md</c> §3 that made the conversion.</summary>
    public SortedSet<string> Rules { get; } = new(StringComparer.Ordinal);

    public List<EnglishChange> Changes { get; } = [];

    /// <summary>Names of keys that were left as words.</summary>
    public List<string> KeyWords { get; } = [];

    public IEnumerable<MessageDraft> Messages => Code?.Messages ?? [];

    public void Doubt(string doubt)
    {
        if (!Doubts.Contains(doubt)) Doubts.Add(doubt);
    }
}
