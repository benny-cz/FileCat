namespace FileCat.Localization.Tool;

/// <summary>What a drafter has written for one entry of a batch.</summary>
/// <param name="Offset">The place in the result file, for a finding.</param>
/// <param name="Translation">As the file has it: a text, or an object with one per plural category. Null when there is none.</param>
internal sealed record DraftedEntry(string Id, SourceText Source, int Offset, JsonValue? Translation, string? Note, bool IsSameAsEnglish, IReadOnlyList<string> GlossaryExceptions, string? WidthException);

/// <summary>A word that the glossary does not have and that a drafter had to choose (<c>TRANSLATION_GUIDE.md</c> §7.3).</summary>
internal sealed record NewTerm(string English, string Form, string Note);

/// <summary>The file that belongs to a batch: <c>batch-0001.result.json</c> beside <c>batch-0001.json</c> (<c>CONVERSION_RULES.md</c> §8.6).</summary>
internal sealed record DraftResult(DraftBatch Batch, SourceText Source, IReadOnlyDictionary<string, DraftedEntry> Entries, IReadOnlyList<NewTerm> NewTerms)
{
    private const string Ending = ".result.json", BatchEnding = ".json";

    /// <summary>Null, with findings, when the file or its batch is not what the export and the drafter should have left.</summary>
    public static DraftResult? Read(Repository repository, string path, string language, Findings findings)
    {
        string shown = repository.Relative(path);
        if (!path.EndsWith(Ending, StringComparison.Ordinal))
        {
            findings.Error(shown, DraftBatch.Rule, $"the name of a result ends with {Ending}");
            return null;
        }
        int before = findings.Errors;
        var batch = DraftBatch.Read(repository, path[..^Ending.Length] + BatchEnding, findings);
        if (WorkFile.Read(repository, path, DraftBatch.Rule, findings) is not var (source, root) || batch is null) return null;

        var fields = new Fields(root, "the result", source, findings);
        fields.Integer("version", DraftBatch.Version, DraftBatch.Version, required: true);
        if (fields.Text("batchId", required: true) is { } id && id != batch.Id) findings.Error(source, root["batchId"]!.Offset, DraftBatch.Rule, "the result is for another batch than the file beside it");
        if (fields.Text("language", required: true) is { } own && (own != language || own != batch.Language))
            findings.Error(source, root["language"]!.Offset, DraftBatch.Rule, $"the language of the result is {own}, that of the batch {batch.Language} and that of the import {language}");
        var known = batch.Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var entries = new Dictionary<string, DraftedEntry>(StringComparer.Ordinal);
        foreach (var item in fields.List("entries", required: true)?.Items ?? [])
            if (EntryOf(item, source, findings) is { } entry)
            {
                if (!known.Contains(entry.Id)) findings.Error(source, item.Offset, DraftBatch.Rule, $"the batch has no entry {entry.Id}");
                else if (!entries.TryAdd(entry.Id, entry)) findings.Error(source, item.Offset, DraftBatch.Rule, $"the entry {entry.Id} stands twice in the result");
            }
        var terms = (fields.List("newTerms")?.Items ?? []).Select(i => TermOf(i, source, findings)).OfType<NewTerm>().ToList();
        fields.Done();
        return findings.Errors == before ? new DraftResult(batch, source, entries, terms) : null;
    }

    private static DraftedEntry? EntryOf(JsonValue item, SourceText source, Findings findings)
    {
        var fields = new Fields(item, "an entry", source, findings);
        string? id = fields.Text("id", required: true);
        var entry = new DraftedEntry(id ?? "", source, item.Offset, fields.Any("translation") is { Kind: not JsonKind.Null } translation ? translation : null, OnOneLine(fields.Text("draftNote")),
            fields.Boolean("sameAsEnglish") == true, [.. (fields.Texts("glossaryExceptions") ?? []).Select(t => t.Text)], OnOneLine(fields.Text("widthException")));
        fields.Done();
        return id is null ? null : entry;
    }

    private static NewTerm? TermOf(JsonValue item, SourceText source, Findings findings)
    {
        var fields = new Fields(item, "a new term", source, findings);
        string? english = fields.Text("en", required: true), form = fields.Text("form", required: true), note = fields.Text("note");
        fields.Done();
        return english is null || form is null ? null : new NewTerm(english, form, note ?? "");
    }

    /// <summary>A comment of a translation file is one line. An empty text says nothing.</summary>
    private static string? OnOneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } line ? WorkFile.Composed(line) : null;
}
