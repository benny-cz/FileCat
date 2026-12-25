using System.Globalization;
using FileCat.Core.Localization;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>stats</c>: how far each language has come, and the lists that a review works with (<c>CONVERSION_RULES.md</c> §8.6).
/// Its tables are written in Markdown, so that a receipt can hold them.
/// </summary>
internal static class StatsVerb
{
    private const string LanguageOption = "--language", ByComponent = "--by-component";
    private const string Sample = "--sample", Seed = "--seed", TierOption = "--tier", SampleMixed = "--sample-mixed", Samples = "--samples";
    private const string Consistency = "--consistency", Notes = "--notes", Open = "--open", ReleaseTable = "--release-table";
    private const string ReportFolder = "artifacts/l10n";
    private const int MostSampled = 100_000;

    private static readonly (EntryState State, string Name)[] States = [(EntryState.Reviewed, "Reviewed"), (EntryState.Draft, "Draft"), (EntryState.NeedsReview, "Needs review"), (EntryState.Missing, "Missing")];

    public static Verb Verb { get; } = new("stats",
        $"[{LanguageOption} <id>]… [{ByComponent} | {Sample} <n> {Seed} <text> {TierOption} B|C | {SampleMixed} <n> {Seed} <text> | {Samples} | {Consistency} | {Notes} [{Open}] | {ReleaseTable}]",
        [LanguageOption, Sample, Seed, TierOption, SampleMixed], [ByComponent, Samples, Consistency, Notes, Open, ReleaseTable], Run);

    private static int Run(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"stats takes no argument {options.Plain[0]}");
        string[] modes = [.. new[] { ByComponent, Samples, Consistency, Notes, ReleaseTable }.Where(options.Has), .. new[] { Sample, SampleMixed }.Where(o => options.One(o) is not null)];
        if (modes.Length > 1) throw new UsageException($"{modes[0]} and {modes[1]} are given together");

        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var ids = options.All(LanguageOption);
        foreach (string id in ids) TranslationSet.Named(set.Languages, id);
        var languages = LanguageTexts.Read(repository, set, TranslationSet.Translated(set.Languages).Where(l => ids.Count == 0 || ids.Contains(l.Id)), _ => true, findings).Files;
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        switch (modes is [var mode] ? mode : null)
        {
            case Sample: return Draw(repository, set, One(languages, Sample), options.Number(Sample, 0, 0, MostSampled), SeedOf(options), options.Needed(TierOption), output);
            case SampleMixed: DrawMixed(repository, set, One(languages, SampleMixed), options.Number(SampleMixed, 0, 1, MostSampled), SeedOf(options), output); break;
            case Samples: WriteSamples(repository, set, languages, output); break;
            case Consistency: foreach (var language in languages) ConsistencyReport.Write(repository, set, language, $"{ReportFolder}/consistency-{language.Language.Id}.tsv", output); break;
            case Notes: WriteNotes(repository, languages, options.Has(Open), output); break;
            case ReleaseTable: WriteReleaseTable(set, output); break;
            default: WriteStates(set, languages, modes.Length > 0, output); break;
        }
        return ToolMain.Success;
    }

    private static void WriteStates(SourceSet set, IReadOnlyList<TranslationSet> languages, bool byComponent, TextWriter output)
    {
        output.WriteLine($"| Language | Texts | Messages | Words | {string.Join(" | ", States.Select(s => s.Name))} |");
        output.WriteLine($"|---|---|{string.Concat(Enumerable.Repeat("--:|", 2 + States.Length))}");
        var messages = Tiers.Translated(set).Select(m => (Message: m, Tier: Tiers.Of(m), Words: Tiers.WordsOf(m))).ToList();
        foreach (var language in languages)
        {
            var all = messages.Select(m => (m.Message, m.Tier, m.Words, State: language.StateOf(set, m.Message))).ToList();
            if (byComponent) foreach (var component in all.GroupBy(m => m.Message.Catalog.Component)) Line(component.Key, component);
            else
            {
                foreach (var tier in Enum.GetValues<Tier>()) Line($"tier {tier}", all.Where(m => m.Tier == tier));
                Line("safety", all.Where(m => m.Message.Safety));
            }
            Line("all", all);

            void Line(string name, IEnumerable<(SourceMessage Message, Tier Tier, int Words, EntryState State)> texts)
            {
                var counted = texts.ToList();
                var cells = States.Select(s => Cell(counted.Where(t => t.State == s.State)));
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {language.Language.Id} | {name} | {counted.Count} | {counted.Sum(t => t.Words)} | {string.Join(" | ", cells)} |"));
            }

            static string Cell(IEnumerable<(SourceMessage, Tier, int Words, EntryState)> texts) =>
                texts.ToList() is { Count: > 0 } some ? string.Create(CultureInfo.InvariantCulture, $"{some.Count} ({some.Sum(t => t.Words)} words)") : "0";
        }

        var terms = new TermFinder(set.Glossary);
        foreach (var language in languages)
            foreach (var (entry, cells, reason) in new TranslationRules(set, language, terms).WidthExceptions(_ => true).OrderBy(e => e.Entry.Id, StringComparer.Ordinal))
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{language.Language.Id}: {entry.Id} takes {cells} cells: {reason}"));
    }

    private static int Draw(Repository repository, SourceSet set, TranslationSet translations, int size, string seed, string tierName, TextWriter output)
    {
        if (tierName is not (nameof(Tier.B) or nameof(Tier.C))) throw new UsageException($"{TierOption} is neither B nor C: {tierName}");
        var tier = Enum.Parse<Tier>(tierName);
        string language = translations.Language.Id, path = Population.PathOf(language, tier);
        var messages = Tiers.Translated(set).Where(m => Tiers.Of(m) == tier).ToList();
        // The files are the proof of what was read. Only another complete review makes them again.
        if (size == 0)
        {
            int open = messages.Count(m => translations.StateOf(set, m) != EntryState.Reviewed);
            if (open > 0) return Refuse($"{Counted(open)} of tier {tier} have no approval; {Sample} 0 records a tier that was read in full");
        }
        else if (repository.Has(path) || repository.Has(SampleRow.PathOf(language, tier))) return Refuse($"tier {tier} of {language} has its sample already, and a sample is drawn once");
        var git = new Git(repository);
        string head = git.Head();
        if (git.Changed(head).FirstOrDefault(p => p.EndsWith(Repository.CatalogEnding, StringComparison.Ordinal)
                || p.StartsWith($"lang/{language}/", StringComparison.Ordinal) && (p.EndsWith(PoFile.Ending, StringComparison.Ordinal) || p.EndsWith(ReviewLedger.FileName, StringComparison.Ordinal))) is { } changed)
            return Refuse($"{changed} is not as in the last commit, which the sample names");

        var population = new Population(head, tier, seed, size, [.. messages.Select(m => PopulationRow.Of(set, translations, m)).OrderBy(r => r.Id, StringComparer.Ordinal)]);
        repository.Write(path, population.Text, output);
        if (population.Drawn.Count > 0) repository.Write(SampleRow.PathOf(language, tier), SampleRow.TextOf(seed, head, population.Drawn), output);
        else
        {
            if (repository.Has(SampleRow.PathOf(language, tier))) repository.Write(SampleRow.PathOf(language, tier), null, output);
            output.WriteLine($"tier {tier} of {language} has {Counted(messages.Count)}; a reviewer reads all of them");
        }
        return ToolMain.Success;

        int Refuse(string problem)
        {
            output.WriteLine($"{ToolMain.Name}: {problem}");
            return ToolMain.CheckFailed;
        }
    }

    /// <summary>
    /// The sentences in which a reader of a right-to-left language checks the direction: half of them with a name or a path and
    /// a number, a quarter with a measured value, a quarter with a key.
    /// </summary>
    private static void DrawMixed(Repository repository, SourceSet set, TranslationSet translations, int size, string seed, TextWriter output)
    {
        var messages = Tiers.Translated(set).ToList();
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        Take(size / 2, m => Has(m, PlaceholderKind.Name, PlaceholderKind.Path) && Has(m, PlaceholderKind.Count, PlaceholderKind.Number, PlaceholderKind.Size));
        Take(size / 4, m => Has(m, PlaceholderKind.Size, PlaceholderKind.Rate, PlaceholderKind.Duration, PlaceholderKind.TimeLeft));
        Take(size - size / 2 - size / 4, m => Has(m, PlaceholderKind.Key, PlaceholderKind.Command));
        repository.Write($"{ReportFolder}/sample-mixed-{translations.Language.Id}.tsv", SampleRow.TextOf(seed, new Git(repository).Head(), drawn), output);
        if (drawn.Count < size) output.WriteLine($"only {Counted(drawn.Count)} have the placeholders");

        void Take(int count, Func<SourceMessage, bool> fits) =>
            drawn.UnionWith([.. Population.InDrawOrder(seed, messages.Where(m => !drawn.Contains(m.Id) && fits(m)).Select(m => m.Id)).Take(count)]);

        static bool Has(SourceMessage message, params PlaceholderKind[] kinds) => message.Args.Any(a => kinds.Contains(a.Kind));
    }

    private static void WriteSamples(Repository repository, SourceSet set, IReadOnlyList<TranslationSet> languages, TextWriter output)
    {
        output.WriteLine("| Language | Tier | Sampled | Judged | Another meaning | Verdict |");
        output.WriteLine("|---|---|--:|--:|--:|---|");
        foreach (var language in languages)
            foreach (var tier in new[] { Tier.B, Tier.C })
            {
                var review = new TierReview(repository, set, language, tier);
                int open = review.Population is null ? 0 : review.Unapproved.Count(review.Population.Drawn.Contains);
                string verdict = review.Problem ?? (review.Sample.Count == 0 ? review.Unread.Count + review.Unapproved.Count == 0 ? "read in full" : "no sample; a reviewer reads all of them"
                    : open > 0 ? $"{Counted(open)} of the sample have no approval" : "accepted");
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {language.Language.Id} | {tier} | {review.Sample.Count} | {review.Judged} | {review.WithAnotherMeaning} | {verdict} |"));
            }
    }

    private static void WriteNotes(Repository repository, IReadOnlyList<TranslationSet> languages, bool isOpen, TextWriter output)
    {
        foreach (var language in languages)
        {
            var notes = language.Entries.SelectMany(e => TranslatorNote.Of(e.Entry).Select(n => (Entry: e, Note: n))).ToList();
            if (!isOpen)
            {
                repository.Write($"{ReportFolder}/notes-{language.Language.Id}.tsv", TsvFile.Text(notes.Select(n => new[] { n.Entry.Id, n.Note.IsReview ? "review" : "draft", n.Note.Text })), output);
                continue;
            }
            foreach (var (entry, note) in notes.Where(n => n.Note is { IsReview: true, IsAnswered: false }))
                output.WriteLine($"{language.Language.Id}: {entry.Id}, tier {Tiers.Of(entry.Source.Message)}{(entry.Source.Message.Safety ? ", critical for safety" : "")}: {note.Text}");
        }
    }

    /// <summary>The languages that a release offers, as its notes list them.</summary>
    private static void WriteReleaseTable(SourceSet set, TextWriter output)
    {
        output.WriteLine("| Language | State | Reviewed by |");
        output.WriteLine("|---|---|---|");
        foreach (var language in TranslationSet.Translated(set.Languages).Where(l => l.Enabled))
            output.WriteLine($"| {language.Endonym} | {(language.State == LanguageState.Reviewed ? "Reviewed" : "Preview")} | {string.Concat(string.Join(", ", language.Reviewers).Select(c => c == '|' ? "\\|" : c.ToString()))}{(language.Reviewers.Count > 0 ? " " : "")}|");
    }

    private static TranslationSet One(IReadOnlyList<TranslationSet> languages, string option) => languages is [var one] ? one : throw new UsageException($"{option} needs one {LanguageOption}");

    private static string SeedOf(Options options) => options.Needed(Seed) is var seed && !seed.Any(char.IsControl) ? seed : throw new UsageException($"{Seed} has a tab or a line break");

    private static string Counted(int messages) => string.Create(CultureInfo.InvariantCulture, $"{messages} messages");
}

/// <summary>What a drafter or a reviewer has written on an entry (<c>TRANSLATION_GUIDE.md</c> §7.3 and §8.3).</summary>
/// <param name="IsAnswered">A later comment answers the reviewer.</param>
internal sealed record TranslatorNote(bool IsReview, string Text, bool IsAnswered)
{
    public const string Draft = "Draft note:", Review = "Review note:";
    private const string Answer = "Review note answered:";

    public static IEnumerable<TranslatorNote> Of(PoEntry entry)
    {
        foreach (var (i, comment) in entry.Comments.Index())
            if (comment.StartsWith(Draft, StringComparison.Ordinal)) yield return new(IsReview: false, comment[Draft.Length..].Trim(), IsAnswered: false);
            else if (comment.StartsWith(Review, StringComparison.Ordinal))
                yield return new(IsReview: true, comment[Review.Length..].Trim(), entry.Comments.Skip(i + 1).Any(c => c.StartsWith(Answer, StringComparison.Ordinal)));
    }
}
