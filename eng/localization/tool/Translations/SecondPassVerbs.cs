using System.Globalization;
using System.Text.Json.Nodes;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>secondpass export</c> and <c>secondpass record</c>: a reader who has never seen the English says what each critical text
/// means, another one compares that with the English, and the ledger keeps what agreed (<c>TRANSLATION_GUIDE.md</c> §7.5).
/// </summary>
internal static class SecondPassVerbs
{
    private const string LanguageOption = "--language", Out = "--out", Key = "--key", Reader = "--model-back", Comparer = "--model-compare";
    private const string Rule = "L10N-SECONDPASS", KeyFile = "key.json", IdField = "exportId";
    private const int Version = 1, ItemsPerFile = 150;

    public static Verb Export { get; } = new("secondpass export", $"{LanguageOption} <id> {Out} <folder>", [LanguageOption, Out], [], RunExport);

    public static Verb Record { get; } = new("secondpass record", $"{LanguageOption} <id> {Key} <{KeyFile}> {Reader} <name> {Comparer} <name> <verdict file>…", [LanguageOption, Key, Reader, Comparer], [], RunRecord);

    /// <summary>What a number of the export stands for.</summary>
    private sealed record KeyEntry(string Id, string Source, string Translation);

    private sealed record Verdict(int Number, bool IsPass, IReadOnlyList<string> Points, string? Remark);

    private static int RunExport(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"secondpass export takes no argument {options.Plain[0]}");
        string folder = options.Needed(Out);
        if (File.Exists(Path.Combine(folder, KeyFile))) throw new UsageException($"{folder} has another export; it stays as it is");
        var findings = new Findings();
        var (set, translations, ledger) = Read(repository, options.Needed(LanguageOption), findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var open = SecondPassLedger.EntriesOf(translations).Where(e => !ledger.Has(e)).ToList();
        foreach (var file in open.Where(e => !e.IsInStep).Select(e => e.File).Distinct())
            findings.Error(file.Source.Path, Rule, $"the file is not in step with the English texts; run {ToolMain.Name} sync");
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        string language = translations.Language.Id;
        var key = new JsonObject
        {
            ["version"] = Version,
            ["language"] = language,
            ["entries"] = new JsonArray([.. open.Select((e, i) => new JsonObject
            {
                ["n"] = i + 1, ["msgctxt"] = e.Id, ["english"] = SourceEntry.ToJson(e.Source.English), ["sourceFingerprint"] = e.Source.Contract, ["translationFingerprint"] = Fingerprint.Of(e.Entry.Texts),
            })]),
        };
        string exportId = Fingerprint.Of(key);
        key.Insert(2, IdField, exportId);

        var notes = new EntryNotes(set, translations.Language);
        foreach (var (number, items) in open.Select(Item).Chunk(ItemsPerFile).Index())
            Write(string.Create(CultureInfo.InvariantCulture, $"items-{number + 1:0000}.json"), new JsonObject { ["version"] = Version, [IdField] = exportId, ["language"] = language, ["items"] = new JsonArray(items) });
        if (open.Count > 0) Write(KeyFile, key);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{open.Count} entries need a second pass"));
        return ToolMain.Success;

        void Write(string name, JsonObject content) => repository.Write(repository.Relative(Path.Combine(folder, name)), JsonText.File(content), output);

        // The reader gets nothing that tells the English: no ID, no note and no name of the area.
        JsonObject Item(TranslatedEntry entry, int index) => new()
        {
            ["n"] = index + 1,
            ["role"] = entry.Source.Message.Role,
            ["placeholders"] = new JsonObject(entry.Source.Placeholders.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)new JsonObject
            {
                ["type"] = PlaceholderType.Of(p.Kind).Name, ["example"] = notes.ExampleOf(entry.Source.Message, p),
            }))),
            ["translation"] = entry.Source.IsPlural ? new JsonObject(translations.Language.Plural.Zip(entry.Entry.Texts, (c, t) => KeyValuePair.Create(c, (JsonNode?)t))) : entry.Entry.Texts[0],
        };
    }

    private static int RunRecord(Repository repository, Options options, TextWriter output)
    {
        string id = options.Needed(LanguageOption), reader = Model(Reader), comparer = Model(Comparer);
        if (options.Plain.Count == 0) throw new UsageException("secondpass record needs the files with the verdicts");
        var findings = new Findings();
        var (set, translations, ledger) = Read(repository, id, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var (exportId, keys) = KeyOf(repository, options.Needed(Key), id, findings);
        var verdicts = new Dictionary<int, Verdict>();
        if (exportId is not null)
            foreach (string path in options.Plain) ReadVerdicts(repository, path, exportId, keys, verdicts, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        int passed = 0, unchanged = 0, failed = 0, stale = 0;
        var noted = new List<PoEntry>();
        foreach (var verdict in verdicts.Values.OrderBy(v => v.Number))
        {
            var (entryId, source, translation) = keys[verdict.Number];
            if (!verdict.IsPass)
            {
                output.WriteLine($"{entryId} failed: {string.Join(", ", verdict.Points)}{(verdict.Remark is null ? "" : $" ({verdict.Remark})")}");
                failed++;
            }
            else if (translations.Find(entryId) is not { } entry || entry.Source.Contract != source || Fingerprint.Of(entry.Entry.Texts) != translation)
            {
                findings.Error(repository.Relative(options.Needed(Key)), Rule, $"{entryId}: the texts have changed since the export; export the entry again");
                stale++;
            }
            else
            {
                if (ledger.Has(entry)) unchanged++;
                else
                {
                    ledger.Set(new SecondPassLine(entryId, source, translation, ReviewLedger.Today, reader, comparer));
                    passed++;
                }
                if (verdict.Remark is { } remark && $"{TranslatorNote.Draft} {remark}" is var note && !entry.Entry.Comments.Contains(note)) noted.Add(entry.Entry with { Comments = [.. entry.Entry.Comments, note] });
            }
        }

        var files = translations.With(set, noted, translations.Ledger).Files.Zip(translations.Files).Where(f => !f.First.Po.Entries.SequenceEqual(f.Second.Po.Entries))
            .Select(f => (f.Second.Source.Path, (SourceText?)f.Second.Source, PoWriter.Write(f.First.Po))).ToList();
        if (passed > 0) files.Add((SecondPassLedger.PathOf(id), ledger.Source, ledger.Text));
        repository.Replace(files, Rule, findings, output);
        findings.WriteTo(output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{passed} passed, {unchanged} had passed before, {failed} failed, {stale} changed since the export, {keys.Count - verdicts.Count} without a verdict"));
        return findings.Errors == 0 ? ToolMain.Success : ToolMain.CheckFailed;

        string Model(string name) => options.Needed(name) is var model && !model.Any(char.IsControl) ? model : throw new UsageException($"{name} has a tab or a line break");
    }

    private static (SourceSet Set, TranslationSet Translations, SecondPassLedger Ledger) Read(Repository repository, string id, Findings findings)
    {
        var set = SourceSet.Read(repository, _ => true, findings);
        var translations = TranslationSet.Read(repository, set, TranslationSet.Named(set.Languages, id), _ => true, findings);
        return (set, translations, SecondPassLedger.Read(repository, id, findings));
    }

    /// <summary>The numbers of an export. The ID is null, with a finding, when the file is not as the export wrote it.</summary>
    private static (string? ExportId, IReadOnlyDictionary<int, KeyEntry> Entries) KeyOf(Repository repository, string path, string language, Findings findings)
    {
        int before = findings.Errors;
        if (WorkFile.Read(repository, path, Rule, findings) is not var (source, root)) return (null, new Dictionary<int, KeyEntry>());
        if (findings.Errors == before && JsonNode.Parse(source.Text) is JsonObject key)
        {
            key.Remove(IdField);
            if (root[IdField]?.Text is { } id && id == Fingerprint.Of(key) && root["language"]?.Text == language)
                return (id, (root["entries"]?.Items ?? []).ToDictionary(e => int.Parse(e["n"]!.Text, CultureInfo.InvariantCulture), e => new KeyEntry(e["msgctxt"]!.Text, e["sourceFingerprint"]!.Text, e["translationFingerprint"]!.Text)));
        }
        findings.Error(source, 0, Rule, $"the file is not the key that “secondpass export” wrote for the language {language}");
        return (null, new Dictionary<int, KeyEntry>());
    }

    private static void ReadVerdicts(Repository repository, string path, string exportId, IReadOnlyDictionary<int, KeyEntry> keys, Dictionary<int, Verdict> verdicts, Findings findings)
    {
        if (WorkFile.Read(repository, path, Rule, findings) is not var (source, root)) return;
        var fields = new Fields(root, "the file", source, findings);
        fields.Integer("version", Version, Version, required: true);
        if (fields.Text(IdField, required: true) is { } id && id != exportId) findings.Error(source, root[IdField]!.Offset, Rule, "the verdicts are for another export");
        foreach (var item in fields.List("items", required: true)?.Items ?? [])
        {
            var verdict = new Fields(item, "a verdict", source, findings);
            int? number = verdict.Integer("n", 1, int.MaxValue, required: true);
            bool isPass = verdict.Choice("verdict", ["pass", "fail"], required: true) == "pass";
            string[] points = [.. (verdict.Texts("points", required: true) ?? []).Select(p => p.Text)];
            string remark = string.Join(' ', (verdict.Text("remark") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            verdict.Done();
            if (number is not { } n) continue;
            if (!keys.ContainsKey(n)) findings.Error(source, item.Offset, Rule, string.Create(CultureInfo.InvariantCulture, $"the export has no number {n}"));
            else if (!verdicts.TryAdd(n, new Verdict(n, isPass, points, remark.Length == 0 ? null : remark))) findings.Error(source, item.Offset, Rule, string.Create(CultureInfo.InvariantCulture, $"the number {n} has two verdicts"));
            else if (isPass != (points.Length == 0)) findings.Error(source, item.Offset, Rule, string.Create(CultureInfo.InvariantCulture, $"the number {n} {(isPass ? "passes and names a point on which it fails" : "fails and names no point")}"));
        }
        fields.Done();
    }
}
