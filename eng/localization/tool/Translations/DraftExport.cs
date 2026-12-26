using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary><c>draft export</c>: the entries of a language that need a text, in batches for a drafter (<c>TRANSLATION_GUIDE.md</c> §7.2).</summary>
internal static class DraftExport
{
    private const string LanguageOption = "--language", Out = "--out", Component = "--component", Area = "--area", TierOption = "--tier", Safety = "--safety", State = "--state", Ids = "--ids";
    private const string MostMessages = "--batch", MostWords = "--words";

    /// <summary>A reviewed text is nobody's to draft again.</summary>
    private static readonly IReadOnlyDictionary<string, EntryState> s_states = new Dictionary<string, EntryState>
    {
        ["missing"] = EntryState.Missing, ["needs-review"] = EntryState.NeedsReview, ["draft"] = EntryState.Draft,
    };

    public static Verb Verb { get; } = new("draft export",
        $"{LanguageOption} <id> {Out} <folder> [{Component} <name>]… [{Area} <area>]… [{TierOption} A|B|C] [{Safety}] [{State} {string.Join(',', s_states.Keys)}] [{Ids} <file>] [{MostMessages} 150] [{MostWords} 6000]",
        [LanguageOption, Out, Component, Area, TierOption, State, Ids, MostMessages, MostWords], [Safety], Run);

    /// <summary>A message with its entries, after the messages that it quotes and that go into the same batch.</summary>
    private sealed record Unit(SourceCatalog Catalog, IReadOnlyList<SourceMessage> Messages, IReadOnlyList<TranslatedEntry> Entries)
    {
        public int Words { get; } = Messages.Sum(Tiers.WordsOf);
    }

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"draft export takes no argument {options.Plain[0]}");
        string id = options.Needed(LanguageOption), folder = options.Needed(Out);
        int mostMessages = options.Number(MostMessages, 150, 1, 10_000), mostWords = options.Number(MostWords, 6000, 1, 1_000_000);
        var states = (options.One(State) ?? "missing,needs-review").Split(',').Select(s => s_states.TryGetValue(s, out var state) ? state : throw new UsageException($"{State} is a list of {string.Join(", ", s_states.Keys)}: {s}")).ToHashSet();
        if (Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any(f => DraftBatch.IsBatch(Path.GetFileName(f)))) throw new UsageException($"{folder} has the batches of another export; they stay as they are");

        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var translations = TranslationSet.Read(repository, set, TranslationSet.Named(set.Languages, id), _ => true, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var messages = Selected(set, options);
        foreach (var file in messages.GroupBy(m => m.Catalog))
            if (file.SelectMany(set.EntriesOf).Any(e => translations.Find(e.Id)?.IsInStep != true))
                findings.Error(TranslationFile.PathOf(id, file.Key.Component, file.Key.Area), DraftBatch.Rule, $"the file is not in step with the English texts; run {ToolMain.Name} sync");
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var wanted = IdsOf(set, options.One(Ids));
        var units = Units(set, [.. messages.Select(m => (Message: m, Entries: (IReadOnlyList<TranslatedEntry>)[.. set.EntriesOf(m).Where(e => wanted?.Contains(e.Id) != false).Select(e => translations.Find(e.Id)!).Where(e => states.Contains(e.State))])).Where(m => m.Entries.Count > 0)]);
        var writer = new BatchWriter(repository, set, translations, GuideOf(repository, id, output));
        var batches = Batches(units, mostMessages, mostWords).ToList();
        foreach (var (i, batch) in batches.Index())
            repository.Write(repository.Relative(Path.Combine(folder, DraftBatch.NameOf(i + 1))), JsonText.File(writer.Write([.. batch.SelectMany(u => u.Entries)])), output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{batches.Count} batches with {batches.Sum(b => b.Sum(u => u.Messages.Count))} messages, {batches.Sum(b => b.Sum(u => u.Entries.Count))} entries and {batches.Sum(b => b.Sum(u => u.Words))} words"));
        return ToolMain.Success;
    }

    /// <summary>The messages that the options name, in the order of the catalogs.</summary>
    private static IReadOnlyList<SourceMessage> Selected(SourceSet set, Options options)
    {
        var (components, areas, tier) = (options.All(Component), options.All(Area), options.One(TierOption));
        foreach (string component in components)
            if (set.Translated.All(c => c.Component != component)) throw new UsageException($"there is no component {component} with translated texts");
        foreach (string area in areas)
            if (set.Translated.All(c => c.Area != area || components.Count > 0 && !components.Contains(c.Component))) throw new UsageException($"there is no area {area}");
        if (tier is not (null or nameof(Tier.A) or nameof(Tier.B) or nameof(Tier.C))) throw new UsageException($"{TierOption} is neither A nor B nor C: {tier}");
        return
        [
            .. Tiers.Translated(set).Where(m => (components.Count == 0 || components.Contains(m.Catalog.Component)) && (areas.Count == 0 || areas.Contains(m.Catalog.Area))
                && (tier is null || Tiers.Of(m).ToString() == tier) && (!options.Has(Safety) || m.Safety)),
        ];
    }

    /// <summary>The entries of the messages that a file names, one on each line. A line can name one entry too.</summary>
    private static HashSet<string>? IdsOf(SourceSet set, string? file)
    {
        if (file is null) return null;
        if (!File.Exists(file)) throw new UsageException($"there is no file {file}");
        return [.. File.ReadLines(file).Select(l => l.Trim()).Where(l => l.Length > 0)
            .SelectMany(l => set.Find(l) is { } message ? set.EntriesOf(message).Select(e => e.Id) : set.FindEntry(l) is not null ? [l] : throw new UsageException($"{file} names {l}, which is no message"))];
    }

    /// <summary>
    /// The messages in their order, except that one that another quotes comes no later than it: the drafter then has the words
    /// that the sentence has to name.
    /// </summary>
    private static List<Unit> Units(SourceSet set, IReadOnlyList<(SourceMessage Message, IReadOnlyList<TranslatedEntry> Entries)> messages)
    {
        var open = messages.ToDictionary(m => m.Message, m => m.Entries);
        var units = new List<Unit>();
        foreach (var (message, _) in messages)
        {
            var together = new List<(SourceMessage Message, IReadOnlyList<TranslatedEntry> Entries)>();
            Take(message, together);
            if (together.Count > 0) units.Add(new Unit(message.Catalog, [.. together.Select(t => t.Message)], [.. together.SelectMany(t => t.Entries)]));
        }
        return units;

        void Take(SourceMessage message, List<(SourceMessage, IReadOnlyList<TranslatedEntry>)> together)
        {
            if (!open.Remove(message, out var entries)) return;
            foreach (var quoted in message.Quotes.Select(q => set.Find(q.Text)).OfType<SourceMessage>()) Take(quoted, together);
            together.Add((message, entries));
        }
    }

    /// <summary>Closes a batch before the message that would be too much for it, and before an area that fits into one batch but not into what is left of this one.</summary>
    private static IEnumerable<IReadOnlyList<Unit>> Batches(IReadOnlyList<Unit> units, int mostMessages, int mostWords)
    {
        var batch = new List<Unit>();
        foreach (var area in units.GroupBy(u => u.Catalog))
        {
            bool fitsAlone = Fits([], area);
            foreach (var next in fitsAlone ? [area] : area.Select(u => (IEnumerable<Unit>)[u]))
            {
                if (batch.Count > 0 && !Fits(batch, next))
                {
                    yield return batch;
                    batch = [];
                }
                batch.AddRange(next);
            }
        }
        if (batch.Count > 0) yield return batch;

        bool Fits(IEnumerable<Unit> before, IEnumerable<Unit> next) =>
            before.Concat(next).Aggregate((Messages: 0, Words: 0), (sum, u) => (sum.Messages + u.Messages.Count, sum.Words + u.Words)) is var (messages, words) && messages <= mostMessages && words <= mostWords;
    }

    /// <summary>The rules for every language and then the language's own.</summary>
    private static string GuideOf(Repository repository, string language, TextWriter output)
    {
        var guide = new List<string>();
        foreach (string path in new[] { "lang/STYLE.md", $"lang/{language}/STYLE.md" })
            if (repository.Has(path)) guide.Add(File.ReadAllText(repository.Full(path)).ReplaceLineEndings("\n"));
            else output.WriteLine($"warning: there is no {path}, so the batches do not have its rules");
        return string.Join('\n', guide);
    }
}
