using System.Globalization;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>What the tool writes on the entries of one language: the comments for translators, and the flags (<c>CATALOG_FORMAT.md</c> §6.2).</summary>
internal sealed class EntryNotes(SourceSet set, Language language)
{
    private const string Contract = "Source contract: ";
    private const string SampleChord = "Ctrl+C";

    private readonly Measure _measure = new(set, set.English);
    private readonly IReadOnlyDictionary<string, KeyNameEntry> _own = KeyNameTables.ByKey(set.KeyNames, language.KeyNames);
    private readonly IReadOnlyDictionary<string, KeyNameEntry> _english = KeyNameTables.ByKey(set.KeyNames, set.English.KeyNames);

    /// <summary>The comments in the order of the format, each on one line.</summary>
    public IReadOnlyList<string> Comments(SourceEntry entry)
    {
        var message = entry.Message;
        var comments = new List<string>();
        if (message.Note is { } note) comments.Add(note);
        foreach (var placeholder in entry.Placeholders) comments.Add(Comment(message, placeholder));
        comments.Add($"Role: {message.Role}");
        if (message.Max is { } max) comments.Add(Invariant($"Maximum length: {max} characters"));
        if (entry.Step is > 1 and var middle && middle < message.Steps) comments.Add(Invariant($"Not wider than step {middle - 1}"));
        else if ((entry.Step ?? message.Steps) == message.Steps && _measure.WidthLimit(message) is { } cells) comments.Add(Invariant($"Maximum width: {cells} cells"));
        if (message.Safety) comments.Add("Safety-critical: review first");
        foreach (string group in message.Mnemonics) comments.Add($"Access keys must be unique in group {group}");
        if (entry.Step is > 1 and var step) comments.Add(Invariant($"Shorter text for a narrow row (step {step} of {message.Steps})"));
        comments.Add(ContractComment(entry));
        return comments;
    }

    public static string ContractComment(SourceEntry entry) => Contract + entry.Contract;

    /// <summary>The comment that names the source an entry was last matched with; null in an entry that has none.</summary>
    public static string? ContractCommentOf(PoEntry entry) => entry.Extracted.LastOrDefault(c => c.StartsWith(Contract, StringComparison.Ordinal));

    /// <summary>The fingerprint in that comment.</summary>
    public static string? ContractOf(PoEntry entry) => ContractCommentOf(entry)?[Contract.Length..];

    /// <summary>In ordinal order, which is how the files have them.</summary>
    public static IReadOnlyList<string> Flags(SourceEntry entry, bool isFuzzy)
    {
        var flags = new List<string>();
        if (isFuzzy) flags.Add(PoEntry.Fuzzy);
        if (entry.Message.Max is { } max) flags.Add(Invariant($"max-length:{max}"));
        if (entry.Placeholders.Any()) flags.Add("python-brace-format");
        return flags;
    }

    /// <summary>What a placeholder can show: its own example, the names of its keys, or the example of its type. Null when there is none.</summary>
    public string? ExampleOf(SourceMessage message, Placeholder placeholder) =>
        placeholder.Chords.Count > 0 || placeholder is { Kind: PlaceholderKind.Key, Example: null } ? string.Join(" or ", ChordNames(message, placeholder).Distinct())
            : placeholder.Example ?? PlaceholderNotes.ExampleOf(placeholder.Kind);

    private string Comment(SourceMessage message, Placeholder placeholder) =>
        $"{{{placeholder.Name}}}: {PlaceholderNotes.Of(placeholder, ChordNames(message, placeholder))}{(placeholder == message.Plural ? "; selects the plural form" : "")}.";

    /// <summary>The names of the chords that a placeholder always shows, or of one that it could show.</summary>
    private IReadOnlyList<string> ChordNames(SourceMessage message, Placeholder placeholder)
    {
        bool isTerminal = message.Catalog.Component == "FileCat.Terminal";
        return [.. (placeholder.Chords.Count > 0 ? placeholder.Chords : [SampleChord]).Select(c => ChordName(c, isTerminal))];
    }

    /// <summary>A chord in the language's key names; a name that differs between systems is the one of the table itself.</summary>
    private string ChordName(string chord, bool isTerminal) => string.Join('+', chord.Split('+').Select(key =>
    {
        var (own, english) = (_own.GetValueOrDefault(key), _english.GetValueOrDefault(key));
        return (isTerminal ? own?.Terminal ?? english?.Terminal : null) ?? own?.Name ?? english?.Name ?? key;
    }));

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
