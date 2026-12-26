using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// <c>review record</c> writes who approved the entries whose mark a change took away; <c>review carry</c> keeps the reviews
/// of entries whose English text got another wording without another meaning (<c>CATALOG_FORMAT.md</c> §6.4 and §6.5).
/// </summary>
internal static class ReviewVerbs
{
    private const string LanguageOption = "--language", Reviewer = "--reviewer", MergeRequest = "--mr", Date = "--date", Base = "--base", Maintainer = "--maintainer";
    private const string Rule = "L10N-REVIEW";

    /// <summary>A reviewer's or maintainer's name in the ledger has at most so many characters.</summary>
    private const int LongestHandle = 40;

    public static Verb Record { get; } = new("review record",
        $"{LanguageOption} <id> {Reviewer} <handle> {MergeRequest} <reference> [{Date} <YYYY-MM-DD>] [{Base} <commit>]", [LanguageOption, Reviewer, MergeRequest, Date, Base], [], RunRecord);

    public static Verb Carry { get; } = new("review carry", $"{Maintainer} <handle> [{Base} <commit>] <ID>…", [Maintainer, Base], [], RunCarry);

    private static int RunRecord(Repository repository, Options options, TextWriter output)
    {
        if (options.Plain.Count > 0) throw new UsageException($"review record takes no argument {options.Plain[0]}");
        string id = options.Needed(LanguageOption), reviewer = Handle(options, Reviewer), reference = options.Needed(MergeRequest), date = options.One(Date) ?? ReviewLedger.Today;
        if (!ReviewLedger.IsDate(date)) throw new UsageException($"{Date} is no date like {ReviewLedger.Today}: {date}");
        if (!IsPlain(reference)) throw new UsageException($"{MergeRequest} has a tab or a line break");

        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        var language = TranslationSet.Named(set.Languages, id);
        var translations = TranslationSet.Read(repository, set, language, _ => true, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        var unrecorded = translations.Entries.Where(e => e.LacksReview).ToList();
        var before = unrecorded.Count == 0 ? [] : EntriesAt(repository, options.One(Base), [.. unrecorded.Select(e => e.File.Source.Path).Distinct()], findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var changed = unrecorded.Where(e => !IsSame(e.Entry, before.GetValueOrDefault(e.Id))).ToList();
        var lines = changed.Where(e => IsInStep(e, findings)).Select(e => new ReviewLine(e.Id, e.Source.Contract, Fingerprint.Of(e.Entry.Texts), reviewer, date, reference, ""));
        int recorded = Write(repository, set, translations, [.. lines], [], findings, output).Count;
        findings.WriteTo(output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{recorded} entries recorded, {changed.Count - recorded} refused"));
        return findings.Errors == 0 ? ToolMain.Success : ToolMain.CheckFailed;
    }

    private static int RunCarry(Repository repository, Options options, TextWriter output)
    {
        string note = $"carried by {Handle(options, Maintainer)} {ReviewLedger.Today}";
        if (options.Plain.Count == 0) throw new UsageException("review carry needs the ID of a message or of an entry");
        var findings = new Findings();
        var set = SourceSet.Read(repository, _ => true, findings);
        if (findings.Errors > 0) return ToolMain.Report(findings, output);
        var sources = options.Plain.SelectMany(id => set.Find(id) is { } message ? set.EntriesOf(message) : set.FindEntry(id) is { } entry ? [entry] : throw new UsageException($"there is no message and no entry {id}"))
            .DistinctBy(e => e.Id).ToList();
        var before = SourcesAt(repository, set, options.One(Base), [.. sources.Select(e => e.Message.Catalog).Distinct()], findings);
        var languages = LanguageTexts.Read(repository, set, set.Languages!.Languages, _ => true, findings).Files;
        if (findings.Errors > 0) return ToolMain.Report(findings, output);

        int carried = 0, refused = 0;
        foreach (var translations in languages)
        {
            // A language that has not reviewed an entry has nothing to carry.
            var reviewed = (from source in sources
                            let entry = translations.Find(source.Id)
                            let line = translations.Ledger.Find(source.Id)
                            where entry is { State: not EntryState.Missing } && line is not null && !line.Fits(source, entry.Entry)
                            select (Entry: entry, Line: line)).ToList();
            var ready = reviewed.Where(r => IsInStep(r.Entry, findings) && MayCarry(r.Entry, r.Line, before.GetValueOrDefault(r.Entry.Id), findings)).ToList();
            int written = Write(repository, set, translations, [.. ready.Select(r => r.Line with { Source = r.Entry.Source.Contract, Note = note })],
                [.. ready.Select(r => r.Entry.Entry with { Flags = EntryNotes.Flags(r.Entry.Source, isFuzzy: false), Previous = null })], findings, output).Count;
            (carried, refused) = (carried + written, refused + reviewed.Count - written);
        }
        findings.WriteTo(output);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{carried} reviews carried, {refused} refused"));
        return findings.Errors == 0 ? ToolMain.Success : ToolMain.CheckFailed;
    }

    /// <summary>
    /// Writes the lines, and the entries that change with them, except where an entry would have an error as an approved one.
    /// Each of those is a finding.
    /// </summary>
    /// <returns>The lines written.</returns>
    private static IReadOnlyList<ReviewLine> Write(Repository repository, SourceSet set, TranslationSet translations, IReadOnlyList<ReviewLine> lines, IReadOnlyList<PoEntry> entries, Findings findings, TextWriter output)
    {
        if (lines.Count == 0) return [];
        var approved = translations.With(set, entries, new ReviewLedger(translations.Ledger, lines));
        var errors = new TranslationRules(set, approved, new TermFinder(set.Glossary), errorsOnly: true).FindingsOf(lines.Select(l => l.Id).ToHashSet(StringComparer.Ordinal));
        foreach (var error in errors.SelectMany(e => e)) findings.Add(error);
        lines = [.. lines.Where(l => !errors.Contains(l.Id))];
        if (lines.Count == 0) return [];

        var good = translations.With(set, entries.Where(e => !errors.Contains(e.Id)), new ReviewLedger(translations.Ledger, lines));
        foreach (var (file, old) in good.Files.Zip(translations.Files))
            if (!file.Po.Entries.SequenceEqual(old.Po.Entries)) repository.Write(file.Source.Path, PoWriter.Write(file.Po), output);
        repository.Write(ReviewLedger.PathOf(translations.Language.Id), good.Ledger.Text, output);
        return lines;
    }

    private static bool IsInStep(TranslatedEntry entry, Findings findings)
    {
        if (entry.IsInStep) return true;
        Refuse(entry, $"the entry is not in step with the English text; run {ToolMain.Name} sync, and let the reviewer see the change", findings);
        return false;
    }

    private static bool MayCarry(TranslatedEntry entry, ReviewLine line, SourceEntry? before, Findings findings)
    {
        string? problem = before is null ? "the base has no such text"
            : line.Source != before.Contract ? "the review was for another text than the one of the base"
            : line.Translation != Fingerprint.Of(entry.Entry.Texts) ? "the translation has changed since its review"
            : entry.Source.ChangesSince(before) is { Count: > 0 } changes ? $"more than the English wording has changed: {string.Join(", ", changes)}"
            : null;
        if (problem is not null) Refuse(entry, problem, findings);
        return problem is null;
    }

    private static void Refuse(TranslatedEntry entry, string problem, Findings findings) =>
        findings.Add(new Finding(entry.File.Source.Path, entry.Entry.Line + 1, 1, FindingLevel.Error, Rule, $"{entry.Id}: {problem}"));

    /// <summary>What a reviewer can change or accept is the same in both.</summary>
    private static bool IsSame(PoEntry entry, PoEntry? before) =>
        before is not null && entry.IsFuzzy == before.IsFuzzy && entry.Texts.SequenceEqual(before.Texts) && entry.English.SequenceEqual(before.English) && EntryNotes.ContractOf(entry) == EntryNotes.ContractOf(before);

    /// <summary>The entries of some translation files at a commit, by their IDs.</summary>
    private static Dictionary<string, PoEntry> EntriesAt(Repository repository, string? commit, IReadOnlyList<string> paths, Findings findings) =>
        Files(repository, commit, paths, findings).SelectMany(f => PoReader.Read(f, findings)?.Entries ?? []).Where(e => !e.IsObsolete).DistinctBy(e => e.Id).ToDictionary(e => e.Id, StringComparer.Ordinal);

    /// <summary>The English texts of some areas at a commit, by the IDs of their entries.</summary>
    private static Dictionary<string, SourceEntry> SourcesAt(Repository repository, SourceSet set, string? commit, IReadOnlyList<SourceCatalog> catalogs, Findings findings)
    {
        var byPath = catalogs.ToDictionary(c => c.Source.Path, c => new CatalogFile(c.Source.Path, c.Component, c.Area), StringComparer.Ordinal);
        return Files(repository, commit, [.. byPath.Keys], findings)
            .SelectMany(f => SourceCatalogReader.Read(f, byPath[f.Path], Repository.KindOf(byPath[f.Path], set.Parts.ExtraComponents)!.Value, findings)?.Messages ?? [])
            .SelectMany(SourceEntry.Of).DistinctBy(e => e.Id).ToDictionary(e => e.Id, StringComparer.Ordinal);
    }

    private static IEnumerable<SourceText> Files(Repository repository, string? commit, IReadOnlyList<string> paths, Findings findings)
    {
        var git = new Git(repository);
        return git.Files(commit ?? git.MergeBase(), paths).Select(f => SourceText.Of(f.Path, Encoding.UTF8.GetBytes(f.Text), findings)).OfType<SourceText>();
    }

    private static string Handle(Options options, string name)
    {
        string handle = options.Needed(name);
        return handle.Length <= LongestHandle && IsPlain(handle) && handle.Trim() == handle ? handle
            : throw new UsageException($"{name} is no name of at most {LongestHandle.ToString(CultureInfo.InvariantCulture)} characters");
    }

    private static bool IsPlain(string text) => !text.Any(char.IsControl);
}
