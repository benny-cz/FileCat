namespace FileCat.Localization.Tool;

/// <summary>One entry of a translation file (<c>CATALOG_FORMAT.md</c> §6.2).</summary>
internal sealed record PoEntry
{
    public const string Fuzzy = "fuzzy";
    private static readonly IReadOnlyList<string> s_none = [];

    /// <summary>The ID of the message with the variant's key, except a plural category: the entry's <c>msgctxt</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The English text, or the two of a plural entry: the one for the number 1, then the other one.</summary>
    public required IReadOnlyList<string> English { get; init; }

    /// <summary>The translation: one text, or one for each plural category of the language. An entry without one has empty texts.</summary>
    public required IReadOnlyList<string> Texts { get; init; }

    /// <summary>The comments of translators and of the drafting workflow, one per line and without the mark before them.</summary>
    public IReadOnlyList<string> Comments { get; init; } = s_none;

    /// <summary>The comments that the tool writes for translators.</summary>
    public IReadOnlyList<string> Extracted { get; init; } = s_none;

    public IReadOnlyList<string> Flags { get; init; } = s_none;

    /// <summary>The English that the translation was made for, when it has changed since; else null.</summary>
    public IReadOnlyList<string>? Previous { get; init; }

    /// <summary>The message is gone from the source catalogs.</summary>
    public bool IsObsolete { get; init; }

    /// <summary>The line of the ID, and those of the texts, all from 0.</summary>
    public int Line { get; init; }
    public IReadOnlyList<int> TextLines { get; init; } = [];

    public bool IsPlural => English.Count > 1;
    public bool IsFuzzy => Flags.Contains(Fuzzy);

    /// <summary>The entry has a translation. A plural entry in which only some texts are missing has one, with an error.</summary>
    public bool HasText => Texts.Any(t => t.Length > 0);

    /// <summary>What follows the given words in the comments that begin with them.</summary>
    public IEnumerable<string> CommentsWith(string start) => Comments.Where(c => c.StartsWith(start, StringComparison.Ordinal)).Select(c => c[start.Length..].Trim());
}

/// <summary>The first entry of a translation file, whose text is a list of fields.</summary>
internal sealed record PoHeader(IReadOnlyList<KeyValuePair<string, string>> Fields)
{
    /// <summary>Translators' comments at the top of the file.</summary>
    public IReadOnlyList<string> Comments { get; init; } = [];
    public int Line { get; init; }

    public string? this[string field] => Fields.Where(f => string.Equals(f.Key, field, StringComparison.OrdinalIgnoreCase)).Select(f => f.Value).FirstOrDefault();
}

/// <summary>A translation file: one area of a component in one language.</summary>
internal sealed record PoFile
{
    public const string Ending = ".po";

    /// <summary>Null in a file that has no header.</summary>
    public PoHeader? Header { get; init; }

    /// <summary>In the file's order.</summary>
    public IReadOnlyList<PoEntry> Entries { get; init; } = [];
}
